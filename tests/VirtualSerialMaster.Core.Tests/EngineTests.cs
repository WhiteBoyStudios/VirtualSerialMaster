// SPDX-License-Identifier: Artistic-2.0
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.Core.Tests;

public sealed class EngineTests
{
    private static readonly FramingConfig CiV = new() { Type = FramingType.CiV };
    private static readonly FramingConfig Cat = new() { Type = FramingType.Delimiter, Delimiters = [";"] };

    private static MappingConfig Config(FramingConfig framing, SharingMode mode = SharingMode.Arbitrated, int clients = 10) => new()
    {
        Name = "test",
        Device = new DeviceConfig { Port = "COM3" },
        Mode = mode,
        Framing = framing,
        Clients = [.. Enumerable.Range(0, clients).Select(i => new ClientConfig { Port = "COM" + (40 + i) })],
        ReplyTimeoutMs = 2000,
        ReconnectDelayMs = 50,
    };

    private static async Task<bool> Until(Func<bool> condition, int timeoutMs = 5000)
    {
        for (var end = Environment.TickCount64 + timeoutMs; Environment.TickCount64 < end; await Task.Delay(5))
            if (condition())
                return true;
        return condition();
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required MappingEngine Engine { get; init; }
        public required FakeRadio Radio { get; init; }
        public required FakeVirtualPorts Ports { get; init; }

        public static async Task<Rig> StartAsync(MappingConfig config, FakeRadio radio)
        {
            var ports = new FakeVirtualPorts();
            var rig = new Rig { Engine = new MappingEngine(config, radio, ports), Radio = radio, Ports = ports };
            rig.Engine.Start();
            Assert.True(await Until(() => rig.Engine.IsConnected && rig.Engine.GetStatus().Clients.All(c => c.IsReady)));
            return rig;
        }

        public async Task<TestClient> OpenAsync(int index, bool dtr = false, bool rts = false)
        {
            var client = new TestClient(Ports["COM" + (40 + index)].OpenApp(dtr, rts), Engine.Config.Framing);
            Assert.True(await Until(() => Engine.GetStatus().Clients[index].IsOpen));
            return client;
        }

        public void AssertRadioSawOnlyWholeFrames()
        {
            Assert.Equal(0, Radio.CorruptBytes);
            Assert.Equal(0, Radio.Overlaps);
        }

        public ValueTask DisposeAsync() => Engine.DisposeAsync();
    }

    /// <summary>Sends a frame in random pieces, as a program writing byte by byte would.</summary>
    private static async Task WriteInPiecesAsync(TestClient client, byte[] frame)
    {
        for (var i = 0; i < frame.Length;)
        {
            var n = Math.Min(Random.Shared.Next(1, 6), frame.Length - i);
            await client.App.WriteAsync(frame[i..(i + n)]);
            i += n;
            if (Random.Shared.Next(4) == 0)
                await Task.Yield();
        }
    }

    private static async Task AskAsync(TestClient client, bool civ, int id, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var request = civ ? Frames.CiV(id, i) : Frames.Cat(id, i);
            await WriteInPiecesAsync(client, request);
            var reply = await client.ReadFrameAsync();
            Assert.NotNull(reply);
            Assert.Equal(civ ? Frames.CiVReply(request) : Frames.CatReply(request), reply);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Arbitrated_TenClients_EachGetsOnlyItsOwnReplies(bool civ)
    {
        const int count = 2000;
        await using var rig = await Rig.StartAsync(Config(civ ? CiV : Cat), new FakeRadio(civ));
        var clients = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => rig.OpenAsync(i)));

        await Task.WhenAll(clients.Select((c, i) => Task.Run(() => AskAsync(c, civ, i, count)))).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(10 * count, rig.Radio.FramesReceived);
        rig.AssertRadioSawOnlyWholeFrames();
        Assert.All(rig.Engine.GetStatus().Clients, c => Assert.Equal((count, count, 0, 0), (c.Replies, c.RequestsSent, c.Timeouts, c.DroppedFrames)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Broadcast_TenClientsWritingAtOnce_AllReceiveEverythingInTheSameOrder(bool civ)
    {
        const int count = 300;
        await using var rig = await Rig.StartAsync(Config(civ ? CiV : Cat, SharingMode.Broadcast) with { ClientQueueBytes = 1 << 20 }, new FakeRadio(civ));
        var clients = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => rig.OpenAsync(i)));

        var writers = clients.Select((c, i) => Task.Run(async () =>
        {
            for (var n = 0; n < count; n++)
                await WriteInPiecesAsync(c, civ ? Frames.CiV(i, n) : Frames.Cat(i, n));
        }));
        var readers = clients.Select(c => Task.Run(async () =>
        {
            var seen = new List<string>();
            while (seen.Count < 10 * count)
                seen.Add(Convert.ToHexString(await c.ReadFrameAsync() ?? throw new TimeoutException($"Only {seen.Count} frames arrived.")));
            return seen;
        })).ToArray();
        await Task.WhenAll(writers);
        var received = await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(60));

        var expected = Enumerable.Range(0, 10).SelectMany(i => Enumerable.Range(0, count).Select(n =>
            Convert.ToHexString(civ ? Frames.CiVReply(Frames.CiV(i, n)) : Frames.CatReply(Frames.Cat(i, n))))).Order();
        Assert.Equal(expected, received[0].Order());
        Assert.All(received, r => Assert.Equal(received[0], r));
        rig.AssertRadioSawOnlyWholeFrames();
    }

    public static TheoryData<int> EveryPortCount => [.. Enumerable.Range(1, MappingConfig.MaxClients)];

    [Theory]
    [MemberData(nameof(EveryPortCount))]
    public async Task AnyNumberOfPortsFromOneToTen_Works(int ports)
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: ports), new FakeRadio(true));
        Assert.Equal(ports, rig.Engine.GetStatus().Clients.Count);
        var clients = await Task.WhenAll(Enumerable.Range(0, ports).Select(i => rig.OpenAsync(i)));
        await Task.WhenAll(clients.Select((c, i) => AskAsync(c, true, i, 100)));
        Assert.Equal(ports * 100, rig.Radio.FramesReceived);
        rig.AssertRadioSawOnlyWholeFrames();
    }

    [Fact]
    public async Task UnsolicitedFrames_ReachEveryone_AndAreNotTakenForReplies()
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: 3), new FakeRadio(true) { Silent = true });
        var clients = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => rig.OpenAsync(i)));
        var request = Frames.CiV(0, 1);
        await clients[0].App.WriteAsync(request);
        Assert.True(await Until(() => rig.Radio.FramesReceived == 1));

        byte[] dial = [0xFE, 0xFE, 0x00, 0x88, 0x00, 0x00, 0x40, 0x07, 0x14, 0x00, 0xFD];
        byte[] scope = [0xFE, 0xFE, 0xE0, 0x88, 0x27, 0x00, 0x01, 0x02, 0xFD];
        await rig.Radio.SendUnsolicitedAsync(dial);
        await rig.Radio.SendUnsolicitedAsync(scope);
        await rig.Radio.SendUnsolicitedAsync(Frames.CiVReply(request));

        Assert.Equal(dial, await clients[0].ReadFrameAsync());
        Assert.Equal(scope, await clients[0].ReadFrameAsync());
        Assert.Equal(Frames.CiVReply(request), await clients[0].ReadFrameAsync());
        foreach (var other in clients[1..])
        {
            Assert.Equal(dial, await other.ReadFrameAsync());
            Assert.Equal(scope, await other.ReadFrameAsync());
            Assert.Null(await other.ReadFrameAsync(150));
        }
        Assert.Equal(1, rig.Engine.GetStatus().Clients[0].Replies);
    }

    [Theory]
    [InlineData(SharingMode.Arbitrated)]
    [InlineData(SharingMode.Broadcast)]
    public async Task RadioEcho_IsHidden_UnlessAClientAsksForEcho(SharingMode mode)
    {
        var config = Config(CiV, mode, 2);
        config = config with { Clients = [config.Clients[0], config.Clients[1] with { Echo = true }] };
        await using var rig = await Rig.StartAsync(config, new FakeRadio(true) { EchoesCommands = true });
        using var plain = await rig.OpenAsync(0);
        var request = Frames.CiV(0, 5);
        await plain.App.WriteAsync(request);
        Assert.Equal(Frames.CiVReply(request), await plain.ReadFrameAsync());

        plain.Dispose();
        using var wantsEcho = await rig.OpenAsync(1);
        await wantsEcho.App.WriteAsync(request);
        Assert.Equal(request, await wantsEcho.ReadFrameAsync());
        Assert.Equal(Frames.CiVReply(request), await wantsEcho.ReadFrameAsync());
        Assert.Null(await wantsEcho.ReadFrameAsync(100));
    }

    [Fact]
    public async Task KillingThreeClientsMidFrame_LeavesTheOtherSevenUndisturbed()
    {
        await using var rig = await Rig.StartAsync(Config(CiV), new FakeRadio(true) { MaxReplyDelayMs = 1 });
        var clients = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => rig.OpenAsync(i)));
        var survivors = clients[3..].Select((c, i) => Task.Run(() => AskAsync(c, true, i + 3, 400))).ToArray();
        var victims = clients[..3].Select((c, i) => Task.Run(async () =>
        {
            await AskAsync(c, true, i, 50);
            await c.App.WriteAsync(Frames.CiV(i, 99)[..^3]);
            c.Dispose();
        })).ToArray();

        await Task.WhenAll(victims);
        Assert.Contains(survivors, s => !s.IsCompleted); // The kills really happened mid-transfer.
        for (var i = 0; i < 3; i++)
        {
            Assert.True(await Until(() => !rig.Engine.GetStatus().Clients[i].IsOpen));
            using var again = await rig.OpenAsync(i);
            await AskAsync(again, true, i, 20);
        }
        await Task.WhenAll(survivors).WaitAsync(TimeSpan.FromSeconds(60));

        rig.AssertRadioSawOnlyWholeFrames();
        var status = rig.Engine.GetStatus().Clients;
        Assert.All(status.Take(3), c => Assert.Equal(1, c.BrokenFrames));
        Assert.All(status.Skip(3), c => Assert.Equal((400, 0, 0), (c.Replies, c.Timeouts, c.BrokenFrames)));
    }

    [Fact]
    public async Task ClientThatNeverReads_LosesOnlyItsOwnData()
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: 3), new FakeRadio(true));
        var clients = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => rig.OpenAsync(i)));
        byte[] dial = [0xFE, 0xFE, 0x00, 0x88, 0x00, .. new byte[200], 0xFD];
        var good = Task.Run(async () =>
        {
            for (var i = 0; i < 2000; i++)
                Assert.Equal(dial, await clients[1].ReadFrameAsync());
        });
        for (var i = 0; i < 2000; i++)
        {
            await rig.Radio.SendUnsolicitedAsync(dial);
            if (i % 50 == 0)
                await Task.Delay(1);
        }
        await good.WaitAsync(TimeSpan.FromSeconds(30));
        var status = rig.Engine.GetStatus().Clients;
        Assert.True(status[0].DroppedFrames > 0);
        Assert.Equal(0, status[1].DroppedFrames);

        // What it did get is still made of whole frames.
        for (var i = 0; i < 300; i++)
            Assert.Equal(dial, await clients[0].ReadFrameAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnpluggedDevice_ComesBack_WithoutReopeningVirtualPorts_OrSendingOldCommands(bool silently)
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: 10), new FakeRadio(true));
        var clients = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => rig.OpenAsync(i)));
        await Task.WhenAll(clients.Select((c, i) => AskAsync(c, true, i, 20)));

        rig.Radio.Unplug(silently);
        Assert.True(await Until(() => !rig.Engine.IsConnected));
        await clients[0].App.WriteAsync(Frames.CiV(0, 77));
        Assert.True(await Until(() => rig.Engine.GetStatus().Clients[0].RefusedRequests == 1));
        Assert.All(rig.Engine.GetStatus().Clients, c => Assert.True(c.IsReady && c.IsOpen));
        Assert.NotNull(rig.Engine.GetStatus().LastError);

        rig.Radio.PluggedIn = true;
        Assert.True(await Until(() => rig.Engine.IsConnected));
        await Task.WhenAll(clients.Select((c, i) => AskAsync(c, true, i, 20)));

        Assert.Equal(2, rig.Radio.Opens);
        Assert.DoesNotContain(rig.Radio.Received, f => f.SequenceEqual(Frames.CiV(0, 77)));
        Assert.Null(rig.Engine.GetStatus().LastError);
        rig.AssertRadioSawOnlyWholeFrames();
    }

    [Fact]
    public async Task DeviceThatStopsAcceptingData_IsReconnected()
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: 1) with { DeviceWriteTimeoutMs = 200 }, new FakeRadio(true));
        using var client = await rig.OpenAsync(0);
        rig.Radio.StopsAcceptingData = true;
        await client.App.WriteAsync(Frames.CiV(0, 1));
        Assert.True(await Until(() => rig.Radio.Opens == 2));
        rig.Radio.StopsAcceptingData = false;
        Assert.True(await Until(() => rig.Engine.IsConnected));
        await AskAsync(client, true, 0, 5);
    }

    [Fact]
    public async Task UnansweredRequest_TimesOut_AndItsLateReplyStillGoesToItsSender()
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: 2) with { ReplyTimeoutMs = 60 }, new FakeRadio(true) { Silent = true });
        var slow = await rig.OpenAsync(0);
        var other = await rig.OpenAsync(1);
        await slow.App.WriteAsync(Frames.CiV(0, 1));
        Assert.True(await Until(() => rig.Engine.GetStatus().Clients[0].Timeouts == 1));
        rig.Radio.Silent = false;
        await AskAsync(other, true, 1, 1);
        await rig.Radio.SendUnsolicitedAsync(Frames.CiVReply(Frames.CiV(0, 1)));
        Assert.Equal(Frames.CiVReply(Frames.CiV(0, 1)), await slow.ReadFrameAsync());
        Assert.Null(await other.ReadFrameAsync(100));
    }

    [Fact]
    public async Task BusyClient_DoesNotStarveAnother()
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: 2), new FakeRadio(true) { MaxReplyDelayMs = 2 });
        var busy = await rig.OpenAsync(0);
        var quiet = await rig.OpenAsync(1);
        for (var i = 0; i < 60; i++)
            await busy.App.WriteAsync(Frames.CiV(0, i));
        Assert.True(await Until(() => rig.Radio.FramesReceived > 2));
        await AskAsync(quiet, true, 1, 1);
        Assert.True(rig.Engine.GetStatus().Clients[0].RequestsSent < 60);
    }

    [Fact]
    public async Task Lines_IgnoredByDefault()
    {
        await using var rig = await Rig.StartAsync(Config(CiV, clients: 2), new FakeRadio(true));
        await rig.OpenAsync(0, dtr: true, rts: true);
        await Task.Delay(100);
        Assert.Equal([(false, false)], rig.Radio.LineChanges);
    }

    [Fact]
    public async Task Lines_MasterOnly_AndReleasedWhenMasterCloses()
    {
        var config = Config(CiV, clients: 2);
        config = config with { Clients = [config.Clients[0] with { Lines = LinePolicy.Master }, config.Clients[1]] };
        await using var rig = await Rig.StartAsync(config, new FakeRadio(true));
        await rig.OpenAsync(1, dtr: true, rts: true);
        var master = await rig.OpenAsync(0);
        master.App.Rts = true;
        Assert.True(await Until(() => rig.Radio.LineChanges.Count == 2));
        master.Dispose();
        Assert.True(await Until(() => rig.Radio.LineChanges.Count == 3));
        Assert.Equal([(false, false), (false, true), (false, false)], rig.Radio.LineChanges);
    }

    [Fact]
    public async Task Lines_OrCombined_StayOnUntilTheLastOneReleases()
    {
        var config = Config(CiV, clients: 2);
        config = config with { Clients = [.. config.Clients.Select(c => c with { Lines = LinePolicy.OrCombined })] };
        await using var rig = await Rig.StartAsync(config, new FakeRadio(true));
        var a = await rig.OpenAsync(0, dtr: true);
        Assert.True(await Until(() => rig.Radio.LineChanges.Count == 2));
        var b = await rig.OpenAsync(1, dtr: true);
        a.Dispose();
        await Task.Delay(100);
        Assert.Equal(2, rig.Radio.LineChanges.Count);
        b.Dispose();
        Assert.True(await Until(() => rig.Radio.LineChanges.Count == 3));
        Assert.Equal((false, false), rig.Radio.LineChanges[^1]);
    }

    [Fact]
    public async Task QuietGap_KeepsEachClientsBytesTogether()
    {
        var framing = new FramingConfig { Type = FramingType.QuietGap, QuietGapMs = 30 };
        await using var rig = await Rig.StartAsync(Config(framing, SharingMode.Broadcast, 2), new FakeRadio(false) { Silent = true });
        var a = await rig.OpenAsync(0);
        var b = await rig.OpenAsync(1);
        foreach (var piece in new[] { "A1", "A2", "A3;" })
        {
            await a.App.WriteAsync(System.Text.Encoding.ASCII.GetBytes(piece));
            await b.App.WriteAsync(System.Text.Encoding.ASCII.GetBytes(piece.Replace('A', 'B')));
        }
        Assert.True(await Until(() => rig.Radio.FramesReceived == 2));
        Assert.Equal(["A1A2A3;", "B1B2B3;"], rig.Radio.Received.Select(System.Text.Encoding.ASCII.GetString).Order());
    }
}
