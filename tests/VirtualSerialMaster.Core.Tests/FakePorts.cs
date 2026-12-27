// SPDX-License-Identifier: Artistic-2.0
using System.IO.Pipelines;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.Core.Tests;

/// <summary>A virtual COM port that behaves like the real driver: 64 KB each way, writers wait when it is full,
/// data for a closed port is discarded, and closing drops what the application hadn't read.</summary>
public sealed class FakeVirtualPort : IClientConnection
{
    private const int Capacity = 65536;
    private readonly Pipe _toHost = NewPipe();
    private volatile AppSide? _app;

    private static Pipe NewPipe() => new(new PipeOptions(pauseWriterThreshold: Capacity, resumeWriterThreshold: Capacity / 2, useSynchronizationContext: false));

    public AppSide OpenApp(bool dtr = false, bool rts = false)
    {
        if (_app != null)
            throw new IOException("Access denied: the port is already open.");
        return _app = new AppSide(this) { Dtr = dtr, Rts = rts };
    }

    public ClientLineState GetState() => _app is { } app ? new ClientLineState(true, app.Dtr, app.Rts) : default;

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel) => await ReadPipe(_toHost.Reader, buffer, cancel);

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel)
    {
        if (_app is { } app)
            await app.ToApp.Writer.WriteAsync(data, cancel);
    }

    public void Dispose() { }

    internal static async ValueTask<int> ReadPipe(PipeReader reader, Memory<byte> buffer, CancellationToken cancel)
    {
        var result = await reader.ReadAsync(cancel);
        var count = (int)Math.Min(result.Buffer.Length, buffer.Length);
        var part = result.Buffer.Slice(0, count);
        var offset = 0;
        foreach (var segment in part)
        {
            segment.CopyTo(buffer[offset..]);
            offset += segment.Length;
        }
        reader.AdvanceTo(part.End);
        return count;
    }

    public sealed class AppSide(FakeVirtualPort port) : IDisposable
    {
        internal Pipe ToApp { get; } = NewPipe();
        public volatile bool Dtr, Rts;

        public async Task WriteAsync(byte[] data, CancellationToken cancel = default) => await port._toHost.Writer.WriteAsync(data, cancel);
        public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => await ReadPipe(ToApp.Reader, buffer, cancel);

        /// <summary>Closing at any moment, as when the program is killed.</summary>
        public void Dispose()
        {
            port._app = null;
            ToApp.Reader.Complete();
        }
    }
}

public sealed class FakeVirtualPorts : IClientFactory
{
    private readonly Dictionary<string, FakeVirtualPort> _ports = [];

    public FakeVirtualPort this[string name]
    {
        get
        {
            lock (_ports)
                return _ports.TryGetValue(name, out var port) ? port : _ports[name] = new FakeVirtualPort();
        }
    }

    public ValueTask<IClientConnection> OpenAsync(string portName, CancellationToken cancel) => new(this[portName]);
}

/// <summary>
/// A simulated radio that checks every byte it receives with its own strict parser, separate from the engine's.
/// Any byte that isn't part of a perfect frame is counted as corruption.
/// </summary>
public sealed class FakeRadio(bool civ) : IDeviceFactory
{
    private volatile Connection? _connection;
    private readonly Lock _lock = new();

    public bool EchoesCommands { get; init; }
    public int MaxReplyDelayMs { get; init; }
    public volatile bool PluggedIn = true;
    public volatile bool Silent;
    public volatile bool StopsAcceptingData;
    public int FramesReceived, CorruptBytes, Overlaps, Opens;
    public List<byte[]> Received { get; } = [];
    public List<(bool Dtr, bool Rts)> LineChanges { get; } = [];

    public ValueTask<IDeviceConnection> OpenAsync(CancellationToken cancel)
    {
        if (!PluggedIn)
            throw new IOException("COM3 isn't present.");
        Interlocked.Increment(ref Opens);
        return new(_connection = new Connection(this));
    }

    /// <param name="silently">The pending read just hangs, as some USB drivers do, so only the health check can tell.</param>
    public void Unplug(bool silently = false)
    {
        PluggedIn = false;
        if (!silently)
            _connection?.FromRadio.Writer.Complete(new IOException("The device was removed."));
    }

    public Task SendUnsolicitedAsync(byte[] data) => _connection!.SendAsync(data);

    private sealed class Connection(FakeRadio radio) : IDeviceConnection
    {
        private readonly List<byte> _partial = [];
        private readonly SemaphoreSlim _sending = new(1);
        private int _busy;
        internal Pipe FromRadio { get; } = new(new PipeOptions(useSynchronizationContext: false));

        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel) =>
            // Small random reads, so frames arrive in pieces.
            FakeVirtualPort.ReadPipe(FromRadio.Reader, buffer[..Random.Shared.Next(1, 40)], cancel);

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1)
                Interlocked.Increment(ref radio.Overlaps);
            if (radio.StopsAcceptingData)
                await Task.Delay(Timeout.Infinite, cancel);
            if (!radio.PluggedIn)
                throw new IOException("The device was removed.");
            foreach (var b in data.ToArray())
                Accept(b);
            Interlocked.Exchange(ref _busy, 0);
        }

        public void SetLines(bool dtr, bool rts)
        {
            lock (radio._lock)
                radio.LineChanges.Add((dtr, rts));
        }

        public void CheckHealth()
        {
            if (!radio.PluggedIn)
                throw new IOException("The device was removed.");
        }

        public void Dispose() { }

        public async Task SendAsync(byte[] data)
        {
            await _sending.WaitAsync();
            try { await FromRadio.Writer.WriteAsync(data); }
            catch (Exception) when (!radio.PluggedIn) { }
            finally { _sending.Release(); }
        }

        private void Accept(byte b)
        {
            _partial.Add(b);
            if (radio.IsBad(_partial))
            {
                Interlocked.Add(ref radio.CorruptBytes, _partial.Count);
                _partial.Clear();
            }
            else if (b == (radio.IsCiV ? 0xFD : (byte)';'))
            {
                var frame = _partial.ToArray();
                _partial.Clear();
                Interlocked.Increment(ref radio.FramesReceived);
                lock (radio._lock)
                    radio.Received.Add(frame);
                _ = AnswerAsync(frame);
            }
        }

        private async Task AnswerAsync(byte[] frame)
        {
            if (radio.EchoesCommands)
                await SendAsync(frame);
            if (radio.Silent)
                return;
            if (radio.MaxReplyDelayMs > 0)
                await Task.Delay(Random.Shared.Next(radio.MaxReplyDelayMs + 1));
            // The reply repeats the whole request, so a client can check that it got the answer to its own question.
            await SendAsync(radio.IsCiV
                ? [0xFE, 0xFE, frame[3], frame[2], .. frame[4..^1], 0x5A, 0xFD]
                : [.. frame[..^1], (byte)'R', (byte)';']);
        }
    }

    private bool IsCiV => civ;

    private bool IsBad(List<byte> p)
    {
        var last = p[^1];
        if (!civ)
            return last is not ((>= (byte)'0' and <= (byte)'9') or (>= (byte)'A' and <= (byte)'Z') or (byte)';') || p.Count == 1 && last == ';';
        return p.Count switch
        {
            <= 2 => last != 0xFE,
            3 => last != 0x88,
            4 => last is < 0xE0 or > 0xEF,
            5 => last >= 0xFA,
            _ => last == 0xFE,
        };
    }
}

public static class Frames
{
    /// <summary>A CI-V "read" holding the client and sequence number, padded to a varying length.</summary>
    public static byte[] CiV(int client, int sequence) =>
        [0xFE, 0xFE, 0x88, 0xE0, 0x1A, 0x05, (byte)client, (byte)(sequence / 100 % 100), (byte)(sequence % 100), .. Enumerable.Repeat((byte)client, sequence % 7), 0xFD];

    public static byte[] CiVReply(byte[] request) => [0xFE, 0xFE, request[3], request[2], .. request[4..^1], 0x5A, 0xFD];

    public static byte[] Cat(int client, int sequence) =>
        System.Text.Encoding.ASCII.GetBytes($"M{(char)('A' + client)}{sequence:D5}{new string((char)('A' + client), sequence % 7)};");

    public static byte[] CatReply(byte[] request) => [.. request[..^1], (byte)'R', (byte)';'];
}

public sealed class TestClient(FakeVirtualPort.AppSide app, FramingConfig framing) : IDisposable
{
    private readonly FrameSplitter _splitter = FrameSplitter.Create(framing);
    private readonly Queue<Frame> _frames = new();
    private Task<int>? _pending;
    private readonly byte[] _buffer = new byte[4096];

    public FakeVirtualPort.AppSide App => app;

    public async Task<byte[]?> ReadFrameAsync(int timeoutMs = 5000)
    {
        while (_frames.Count == 0)
        {
            _pending ??= app.ReadAsync(_buffer);
            if (await Task.WhenAny(_pending, Task.Delay(timeoutMs)) != _pending)
                return null;
            var output = new List<Frame>();
            _splitter.Push(_buffer.AsSpan(0, await _pending), output);
            _pending = null;
            output.ForEach(_frames.Enqueue);
        }
        var frame = _frames.Dequeue();
        Assert.True(frame.IsComplete, "The client received a damaged frame: " + Convert.ToHexString(frame.Data));
        return frame.Data;
    }

    public void Dispose() => app.Dispose();
}
