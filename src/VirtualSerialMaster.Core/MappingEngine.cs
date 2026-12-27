// SPDX-License-Identifier: Artistic-2.0
using System.Diagnostics;

namespace VirtualSerialMaster.Core;

/// <summary>
/// Shares one physical serial device between up to ten virtual ports. Only this class writes to the device, one
/// whole frame at a time, so frames from different applications can't mix.
/// </summary>
public sealed class MappingEngine : IAsyncDisposable
{
    private static readonly TimeSpan HealthInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Remembered = TimeSpan.FromSeconds(1);

    private readonly IDeviceFactory _deviceFactory;
    private readonly ClientPort[] _clients;
    private readonly RequestQueue _requests;
    private readonly ReplyMatcher _matcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _tasks = [];

    private readonly Lock _exchangeLock = new();
    private readonly List<Sent> _echoes = [];
    private readonly List<Sent> _late = [];
    private Exchange? _current;

    private readonly Lock _linesLock = new();
    private IDeviceConnection? _device;
    private (bool Dtr, bool Rts)? _lines;

    private volatile int _session; // Even: disconnected. Odd: connected.
    private volatile string? _lastError;
    private long _fromDevice, _toDevice, _noise;

    private sealed record Sent(Request Request, long At);

    private sealed record Exchange(Request Request)
    {
        public TaskCompletionSource Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public MappingEngine(MappingConfig config, IDeviceFactory deviceFactory, IClientFactory clientFactory)
    {
        config.Validate();
        Config = config;
        _deviceFactory = deviceFactory;
        _matcher = ReplyMatcher.Create(config.Framing);
        _requests = new RequestQueue(config.Clients.Count, config.ClientQueueRequests);
        _clients = [.. config.Clients.Select((c, i) => new ClientPort(this, i, c, clientFactory))];
    }

    public MappingConfig Config { get; }

    /// <summary>Every frame sent and received, for a traffic monitor. Handlers run on the engine's threads and must be quick.</summary>
    public event Action<TrafficEvent>? Traffic;

    public bool IsConnected => (_session & 1) == 1;

    public void Start()
    {
        if (_tasks.Count > 0)
            throw new InvalidOperationException("Already started.");
        _tasks.Add(Task.Run(() => RunDeviceAsync(_stop.Token)));
        foreach (var client in _clients)
            _tasks.Add(Task.Run(() => client.RunAsync(_stop.Token)));
    }

    public MappingStatus GetStatus() => new(
        Config.Name, Config.Device.Port, IsConnected, (_session + 1) / 2, Interlocked.Read(ref _fromDevice), Interlocked.Read(ref _toDevice),
        Interlocked.Read(ref _noise), _lastError, [.. _clients.Select(c => c.GetStatus())]);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(_tasks).ConfigureAwait(false);
    }

    internal void Report(TrafficKind kind, string port, byte[] data)
    {
        try { Traffic?.Invoke(new TrafficEvent(DateTimeOffset.Now, kind, port, data)); }
        catch (Exception) { /* A faulty monitor must not stop the radio. */ }
    }

    internal async ValueTask SubmitAsync(ClientPort client, byte[] frame, CancellationToken cancel)
    {
        // Held-back commands must not reach a device that comes back later: one of them could be "transmit".
        var session = _session;
        if ((session & 1) == 0)
            client.CountRefused();
        else
            await _requests.AddAsync(new Request(client, frame, session), cancel).ConfigureAwait(false);
    }

    internal void UpdateLines()
    {
        lock (_linesLock)
        {
            if (_device == null || Config.Device.FlowControl == SerialFlow.RtsCts && _lines != null)
                return;
            var wanted = GetWantedLines();
            if (wanted == _lines)
                return;
            try
            {
                _device.SetLines(wanted.Dtr, wanted.Rts);
                _lines = wanted;
            }
            catch (Exception e)
            {
                _lastError = e.Message; // A lost device is noticed by the read loop or the health check.
            }
        }
    }

    private (bool Dtr, bool Rts) GetWantedLines()
    {
        var idle = (Config.Device.IdleDtr, Config.Device.IdleRts);
        var master = _clients.FirstOrDefault(c => c.Config.Lines == LinePolicy.Master);
        if (master != null)
            return master.Lines is { IsOpen: true } state ? (state.Dtr, state.Rts) : idle;
        var sharing = _clients.Where(c => c.Config.Lines == LinePolicy.OrCombined).Select(c => c.Lines).Where(l => l.IsOpen).ToList();
        return (idle.IdleDtr || sharing.Any(l => l.Dtr), idle.IdleRts || sharing.Any(l => l.Rts));
    }

    private async Task RunDeviceAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                var device = await _deviceFactory.OpenAsync(cancel).ConfigureAwait(false);
                lock (_linesLock)
                {
                    _device = device;
                    _lines = null;
                }
                UpdateLines();
                _lastError = null;
                Interlocked.Increment(ref _session);
                try
                {
                    await Supervisor.RunUntilFirstEndsAsync(cancel, device.Dispose,
                        stop => ReceiveAsync(device, stop),
                        stop => SendAsync(device, stop),
                        stop => WatchAsync(device, stop)).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Increment(ref _session);
                    lock (_linesLock)
                        _device = null;
                    Forget();
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception e) { _lastError = e.Message; }

            if (!cancel.IsCancellationRequested)
                await Supervisor.DelayAsync(Config.ReconnectDelayMs, cancel).ConfigureAwait(false);
        }
    }

    private void Forget()
    {
        foreach (var request in _requests.Clear())
            request.Client.CountRefused();
        lock (_exchangeLock)
        {
            _current = null;
            _echoes.Clear();
            _late.Clear();
        }
    }

    private static async Task WatchAsync(IDeviceConnection device, CancellationToken cancel)
    {
        while (true)
        {
            await Task.Delay(HealthInterval, cancel).ConfigureAwait(false);
            device.CheckHealth();
        }
    }

    private async Task SendAsync(IDeviceConnection device, CancellationToken cancel)
    {
        while (true)
        {
            var request = await _requests.TakeAsync(cancel).ConfigureAwait(false);
            if (request.Session != _session)
            {
                request.Client.CountRefused();
                continue;
            }

            var exchange = Config.Mode == SharingMode.Arbitrated && _matcher.ExpectsReply(request.Data) ? new Exchange(request) : null;
            lock (_exchangeLock)
            {
                _current = exchange;
                if (Config.HidesEcho)
                    _echoes.Add(new Sent(request, Stopwatch.GetTimestamp()));
            }
            if (request.Client.Config.Echo)
                request.Client.Deliver(request.Data);

            // Before writing, or a quick reply would show up in the monitor ahead of its command.
            Report(TrafficKind.ToDevice, request.Client.Config.Port, request.Data);

            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                limit.CancelAfter(Config.DeviceWriteTimeoutMs);
                try
                {
                    // Also bounded outside the call, in case the driver ignores cancellation.
                    await device.WriteAsync(request.Data, limit.Token).AsTask()
                        .WaitAsync(TimeSpan.FromMilliseconds(Config.DeviceWriteTimeoutMs + 500), cancel).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    throw new TimeoutException("The device stopped accepting data.");
                }
            }
            Interlocked.Add(ref _toDevice, request.Data.Length);
            Interlocked.Increment(ref request.Client.Sent);

            if (exchange != null)
                await WaitForReplyAsync(exchange, cancel).ConfigureAwait(false);
            else if (Config.Framing.Type == FramingType.QuietGap)
                await Task.Delay(Config.Framing.QuietGapMs, cancel).ConfigureAwait(false); // Keeps this frame apart from the next.
        }
    }

    private async Task WaitForReplyAsync(Exchange exchange, CancellationToken cancel)
    {
        try
        {
            await exchange.Answered.Task.WaitAsync(TimeSpan.FromMilliseconds(Config.ReplyTimeoutMs), cancel).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_exchangeLock)
            {
                if (_current != exchange)
                    return; // Answered at the last moment.
                _current = null;
                if (_matcher.NamesRequester)
                    _late.Add(new Sent(exchange.Request, Stopwatch.GetTimestamp()));
            }
            Interlocked.Increment(ref exchange.Request.Client.Timeouts);
        }
    }

    private Task ReceiveAsync(IDeviceConnection device, CancellationToken cancel)
    {
        // Without frames to recognise, broadcast passes data on as it comes instead of waiting for a pause.
        if (Config is { Mode: SharingMode.Broadcast, HidesEcho: false, Framing.Type: FramingType.QuietGap })
            return ReceiveRawAsync(device, cancel);
        return FrameReader.RunAsync(device.ReadAsync, Config.Framing, () => true, CountReceived, frame =>
        {
            OnDeviceFrame(frame);
            return ValueTask.CompletedTask;
        }, cancel);
    }

    private async Task ReceiveRawAsync(IDeviceConnection device, CancellationToken cancel)
    {
        var buffer = new byte[4096];
        while (true)
        {
            var count = await device.ReadAsync(buffer, cancel).ConfigureAwait(false);
            if (count == 0)
                throw new EndOfStreamException("The device was closed.");
            CountReceived(count);
            OnDeviceFrame(new Frame(buffer[..count], true));
        }
    }

    private void CountReceived(int count) => Interlocked.Add(ref _fromDevice, count);

    private void OnDeviceFrame(Frame frame)
    {
        Report(TrafficKind.FromDevice, Config.Device.Port, frame.Data);
        if (!frame.IsComplete)
        {
            Interlocked.Increment(ref _noise);
            if (Config.Mode == SharingMode.Broadcast)
                DeliverToAll(frame.Data);
            return;
        }

        ClientPort? owner = null;
        lock (_exchangeLock)
        {
            if (TakeEcho(frame.Data))
                return;
            if (Config.Mode == SharingMode.Arbitrated)
                owner = TakeOwner(frame.Data);
        }

        if (owner == null)
        {
            DeliverToAll(frame.Data);
            return;
        }
        Interlocked.Increment(ref owner.Replies);
        if (Config.RepliesToAll)
            DeliverToAll(frame.Data);
        else
            owner.Deliver(frame.Data);
    }

    private bool TakeEcho(byte[] frame)
    {
        _echoes.RemoveAll(IsOld);
        var index = _echoes.FindIndex(e => _matcher.IsEcho(e.Request.Data, frame));
        if (index < 0)
            return false;
        _echoes.RemoveRange(0, index + 1); // Echoes come in order, so earlier ones aren't coming any more.
        return true;
    }

    private ClientPort? TakeOwner(byte[] frame)
    {
        if (_current is { } current && _matcher.IsReply(current.Request.Data, frame))
        {
            _current = null;
            current.Answered.TrySetResult();
            return current.Request.Client;
        }
        _late.RemoveAll(IsOld);
        var index = _late.FindIndex(l => _matcher.IsReply(l.Request.Data, frame));
        if (index < 0)
            return null;
        var client = _late[index].Request.Client;
        _late.RemoveAt(index);
        return client;
    }

    private static bool IsOld(Sent sent) => Stopwatch.GetElapsedTime(sent.At) > Remembered;

    private void DeliverToAll(byte[] data)
    {
        foreach (var client in _clients)
            client.Deliver(data);
    }
}
