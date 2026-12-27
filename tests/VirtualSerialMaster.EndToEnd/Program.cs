// SPDX-License-Identifier: Artistic-2.0
// Tests the splitter through real Windows COM ports, without a radio. The simulated radio holds the far end of one
// more virtual port, which the engine opens as if it were the physical device. Each client is a separate process.
//
//   vsm-e2e run <radio port> <first client port> [frames per client] [clients, 1 to 10]     e.g. vsm-e2e run COM50 COM40 2000 10
//
// The ports must already exist, and must all be virtual-com ports: anything else is refused.
using System.Diagnostics;
using System.Text;
using Vcns.VirtualCom;
using VirtualSerialMaster.Core;
using VirtualSerialMaster.Windows;

if (args is ["client", var clientPort, var clientId, var clientCount, var clientProtocol, var clientMode, var clientTotal])
    return await ClientAsync(clientPort, int.Parse(clientId), int.Parse(clientCount), clientProtocol == "civ", clientMode, int.Parse(clientTotal));
if (args is not ["run", var radioPort, var firstPort, .. var rest])
{
    Console.Error.WriteLine("vsm-e2e run <radio port> <first client port> [frames per client] [clients, 1 to 10]");
    return 2;
}

var count = rest.Length > 0 ? int.Parse(rest[0]) : 2000;
var clientsWanted = rest.Length > 1 ? int.Parse(rest[1]) : 10;
if (clientsWanted is < 1 or > 10)
{
    Console.Error.WriteLine("Choose 1 to 10 clients.");
    return 2;
}
var victimCount = Math.Min(3, clientsWanted - 1);
var first = int.Parse(firstPort[3..]);
var ports = Enumerable.Range(first, clientsWanted).Select(n => $"COM{n}").ToArray();
foreach (var port in ports.Append(radioPort))
{
    if (!VirtualComDevices.List().Any(p => string.Equals(p.PortName, port, StringComparison.OrdinalIgnoreCase) && p.IsRunning))
    {
        Console.Error.WriteLine($"{port} is not a running virtual-com port. Refusing to continue.");
        return 2;
    }
}

var failures = 0;
foreach (var civ in new[] { true, false })
{
    await TestAsync($"arbitrated {(civ ? "CI-V" : "CAT ;")}: {clientsWanted} processes", civ, SharingMode.Arbitrated, async rig =>
    {
        var results = await Task.WhenAll(rig.StartClients(Enumerable.Range(0, clientsWanted), count, "ask").Select(FinishAsync));
        rig.Check(results.All(r => r.Code == 0), string.Join("; ", results.Where(r => r.Code != 0).Select(r => r.Output)));
        rig.Check(rig.Radio.Frames == clientsWanted * count, $"the radio got {rig.Radio.Frames} of {clientsWanted * count} frames");
    });
    await TestAsync($"broadcast {(civ ? "CI-V" : "CAT ;")}: {clientsWanted} processes", civ, SharingMode.Broadcast, async rig =>
    {
        var each = Math.Min(count, 500);
        var results = await Task.WhenAll(rig.StartClients(Enumerable.Range(0, clientsWanted), each, "broadcast").Select(FinishAsync));
        rig.Check(results.All(r => r.Code == 0), string.Join("; ", results.Where(r => r.Code != 0).Select(r => r.Output)));
        rig.Check(rig.Radio.Frames == clientsWanted * each, $"the radio got {rig.Radio.Frames} of {clientsWanted * each} frames");
    });
}
if (victimCount > 0)
    await TestAsync($"kill {victimCount} of {clientsWanted} processes mid-transfer", true, SharingMode.Arbitrated, async rig =>
{
    var victims = rig.StartClients(Enumerable.Range(0, victimCount), int.MaxValue, "ask").ToList();
    var survivors = rig.StartClients(Enumerable.Range(victimCount, clientsWanted - victimCount), count, "ask").ToList();
    rig.Check(await UntilAsync(() => rig.Engine.GetStatus().Clients.All(c => c.Replies > 20)), "not every client got going");
    rig.Check(survivors.All(p => !p.HasExited), "the survivors finished before the kill");
    victims.ForEach(p => p.Kill());
    var results = await Task.WhenAll(survivors.Select(FinishAsync));
    rig.Check(results.All(r => r.Code == 0), string.Join("; ", results.Where(r => r.Code != 0).Select(r => r.Output)));
    var again = await Task.WhenAll(rig.StartClients(Enumerable.Range(0, victimCount), 50, "ask").Select(FinishAsync));
    rig.Check(again.All(r => r.Code == 0), "a killed client's port didn't work again");
});
await TestAsync("device lost and found while the clients stay open", true, SharingMode.Arbitrated, async rig =>
{
    var clients = rig.StartClients(Enumerable.Range(0, clientsWanted), count, "retry").ToList();
    rig.Check(await UntilAsync(() => rig.Engine.GetStatus().Clients.All(c => c.Replies > 20)), "not every client got going");
    rig.Device.Unplug();
    rig.Check(await UntilAsync(() => !rig.Engine.IsConnected), "the loss wasn't noticed");
    await Task.Delay(1500);
    rig.Check(rig.Engine.GetStatus().Clients.All(c => c.IsOpen), "a virtual port was closed");
    rig.Device.Plug();
    rig.Check(await UntilAsync(() => rig.Engine.IsConnected), "the device wasn't reopened");
    var results = await Task.WhenAll(clients.Select(FinishAsync));
    rig.Check(results.All(r => r.Code == 0), string.Join("; ", results.Where(r => r.Code != 0).Select(r => r.Output)));
}, allowBrokenAtRadio: true);
await TestAsync("DTR/RTS of a client don't reach the device", true, SharingMode.Arbitrated, async rig =>
{
    var client = SerialDevice.Open(new DeviceConfig { Port = ports[0], IdleDtr = true, IdleRts = true });
    rig.Check(await UntilAsync(() => rig.Engine.GetStatus().Clients[0].IsOpen), "the client wasn't noticed");
    await Task.Delay(200);
    var lines = rig.Radio.GetState();
    rig.Check(!lines.Dtr && !lines.Rts, $"the device saw DTR={lines.Dtr} RTS={lines.Rts}");
    rig.Check(lines.BaudRate == 19200, $"the device was set to {lines.BaudRate} baud");
    client.Dispose();
});

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;

async Task TestAsync(string name, bool civ, SharingMode mode, Func<Rig, Task> body, bool allowBrokenAtRadio = false)
{
    var problems = new List<string>();
    var clock = Stopwatch.StartNew();
    try
    {
        using var radio = new Radio(radioPort, civ);
        var config = new MappingConfig
        {
            Name = name,
            Device = new DeviceConfig { Port = radioPort },
            Mode = mode,
            Framing = civ ? new FramingConfig() : new FramingConfig { Type = FramingType.Delimiter },
            Clients = [.. ports.Select(p => new ClientConfig { Port = p })],
            ReplyTimeoutMs = 2000,
            ReconnectDelayMs = 200,
        };
        var device = new PluggableDevice(new SerialDevice(config.Device));
        await using var engine = new MappingEngine(config, device, new VirtualComClients());
        engine.Start();
        if (!await UntilAsync(() => engine.IsConnected && engine.GetStatus().Clients.All(c => c.IsReady)))
            throw new IOException("The engine didn't start: " + engine.GetStatus().LastError + string.Join(", ", engine.GetStatus().Clients.Select(c => c.LastError)));
        await body(new Rig(engine, radio, device, ports, civ, problems)).WaitAsync(TimeSpan.FromMinutes(3));
        if (radio.Corrupt > 0 && !allowBrokenAtRadio)
            problems.Add($"{radio.Corrupt} damaged frames reached the radio");
    }
    catch (Exception e) { problems.Add(e.Message); }

    if (problems.Count > 0)
        failures++;
    Console.WriteLine($"{(problems.Count == 0 ? "PASS" : "FAIL")}  {name}  ({clock.Elapsed.TotalSeconds:F1} s)");
    problems.ForEach(p => Console.WriteLine("      " + p));
}

static async Task<bool> UntilAsync(Func<bool> condition)
{
    for (var end = Environment.TickCount64 + 15000; Environment.TickCount64 < end; await Task.Delay(10))
        if (condition())
            return true;
    return false;
}

static async Task<(int Code, string Output)> FinishAsync(Process process)
{
    var output = await process.StandardOutput.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, output.Trim());
}

// A separate program with its own settings: 4800 baud and both lines on, which must make no difference to anyone.
static async Task<int> ClientAsync(string port, int id, int count, bool civ, string mode, int clients)
{
    try
    {
        using var connection = SerialDevice.Open(new DeviceConfig { Port = port, BaudRate = 4800, IdleDtr = true, IdleRts = true });
        var splitter = FrameSplitter.Create(civ ? new FramingConfig() : new FramingConfig { Type = FramingType.Delimiter });
        var frames = new Queue<Frame>();
        var buffer = new byte[4096];
        Task<int>? pending = null;

        async Task<byte[]?> NextAsync(int timeoutMs)
        {
            while (frames.Count == 0)
            {
                pending ??= connection.ReadAsync(buffer, default).AsTask();
                if (await Task.WhenAny(pending, Task.Delay(timeoutMs)) != pending)
                    return null;
                var output = new List<Frame>();
                splitter.Push(buffer.AsSpan(0, await pending), output);
                pending = null;
                output.ForEach(frames.Enqueue);
            }
            var frame = frames.Dequeue();
            return frame.IsComplete ? frame.Data : throw new InvalidDataException("damaged frame " + Convert.ToHexString(frame.Data));
        }

        if (mode == "broadcast")
        {
            await Task.Delay(3000); // Until all the processes have their ports open.
            var writing = Task.Run(async () =>
            {
                for (var i = 0; i < count; i++)
                    await connection.WriteAsync(Protocol.Request(civ, id, i), default);
            });
            var expected = Enumerable.Range(0, clients).SelectMany(c => Enumerable.Range(0, count).Select(i => Convert.ToHexString(Protocol.Reply(civ, Protocol.Request(civ, c, i))))).ToHashSet();
            while (expected.Count > 0)
            {
                var frame = await NextAsync(20000) ?? throw new TimeoutException($"{expected.Count} frames never came");
                if (!expected.Remove(Convert.ToHexString(frame)))
                    throw new InvalidDataException("unexpected frame " + Convert.ToHexString(frame));
            }
            await writing;
            return 0;
        }

        for (var i = 0; i < count; i++)
        {
            var request = Protocol.Request(civ, id, i);
            await connection.WriteAsync(request, default);
            var reply = await NextAsync(mode == "retry" ? 1000 : 10000);
            if (reply == null && mode == "retry")
            {
                i--;
                continue;
            }
            if (reply == null || !reply.AsSpan().SequenceEqual(Protocol.Reply(civ, request)))
                throw new InvalidDataException($"wrong reply to {i}: " + (reply == null ? "none" : Convert.ToHexString(reply)));
        }
        return 0;
    }
    catch (Exception e)
    {
        Console.WriteLine($"{port}: {e.Message}");
        return 1;
    }
}

internal static class Protocol
{
    public static byte[] Request(bool civ, int client, int n) => civ
        ? [0xFE, 0xFE, 0x88, 0xE0, 0x1A, 0x05, (byte)client, (byte)(n / 10000 % 100), (byte)(n / 100 % 100), (byte)(n % 100), .. Enumerable.Repeat((byte)client, n % 7), 0xFD]
        : Encoding.ASCII.GetBytes($"M{(char)('A' + client)}{n:D6}{new string((char)('A' + client), n % 7)};");

    public static byte[] Reply(bool civ, byte[] request) => civ
        ? [0xFE, 0xFE, request[3], request[2], .. request[4..^1], 0x5A, 0xFD]
        : [.. request[..^1], (byte)'R', (byte)';'];
}

internal sealed class Radio : IDisposable
{
    private readonly VirtualComHost _host;
    private readonly Task _loop;
    public int Frames, Corrupt;

    public Radio(string port, bool civ)
    {
        _host = VirtualComHost.Open(port);
        _loop = Task.Run(() => RunAsync(civ));
    }

    public VirtualComPortState GetState() => _host.GetState();

    private async Task RunAsync(bool civ)
    {
        var frame = new List<byte>();
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                var count = await _host.Stream.ReadAsync(buffer);
                if (count == 0)
                    return;
                for (var i = 0; i < count; i++)
                {
                    frame.Add(buffer[i]);
                    if (buffer[i] != (civ ? 0xFD : (byte)';'))
                        continue;
                    var request = frame.ToArray();
                    frame.Clear();
                    if (IsIntact(civ, request))
                    {
                        Interlocked.Increment(ref Frames);
                        await _host.Stream.WriteAsync(Protocol.Reply(civ, request));
                    }
                    else
                    {
                        Interlocked.Increment(ref Corrupt);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    // Rebuilds the frame from the client and sequence number inside it: any missing, extra or foreign byte shows.
    private static bool IsIntact(bool civ, byte[] f)
    {
        try
        {
            var (client, n) = civ
                ? (f[6], f[7] * 10000 + f[8] * 100 + f[9])
                : (f[1] - 'A', int.Parse(Encoding.ASCII.GetString(f, 2, 6)));
            return f.AsSpan().SequenceEqual(Protocol.Request(civ, client, n));
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or FormatException) { return false; }
    }

    public void Dispose()
    {
        _host.Dispose();
        _loop.Wait(2000);
    }
}

/// <summary>Stands in for pulling out the USB cable: the open connection fails, and opening fails until it is back.</summary>
internal sealed class PluggableDevice(SerialDevice inner) : IDeviceFactory
{
    private volatile bool _present = true;

    public void Unplug() => _present = false;
    public void Plug() => _present = true;

    public async ValueTask<IDeviceConnection> OpenAsync(CancellationToken cancel) =>
        _present ? new Connection(this, await inner.OpenAsync(cancel)) : throw new IOException("Unplugged.");

    private sealed class Connection(PluggableDevice owner, IDeviceConnection connection) : IDeviceConnection
    {
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel) => connection.ReadAsync(buffer, cancel);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel) =>
            owner._present ? connection.WriteAsync(data, cancel) : throw new IOException("Unplugged.");
        public void SetLines(bool dtr, bool rts) => connection.SetLines(dtr, rts);
        public void CheckHealth()
        {
            if (!owner._present)
                throw new IOException("Unplugged.");
            connection.CheckHealth();
        }
        public void Dispose() => connection.Dispose();
    }
}

internal sealed record Rig(MappingEngine Engine, Radio Radio, PluggableDevice Device, string[] Ports, bool CiV, List<string> Problems)
{
    public void Check(bool ok, string problem)
    {
        if (!ok)
            Problems.Add(problem);
    }

    public IEnumerable<Process> StartClients(IEnumerable<int> ids, int count, string mode) => ids.Select(id => Process.Start(
        new ProcessStartInfo(Environment.ProcessPath!, ["client", Ports[id], id.ToString(), count.ToString(), CiV ? "civ" : "cat", mode, Ports.Length.ToString()])
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!).ToList();
}
