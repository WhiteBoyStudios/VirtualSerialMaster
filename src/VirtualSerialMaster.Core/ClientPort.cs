// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

/// <summary>One virtual port: keeps its connection open and moves its data, independently of every other port.</summary>
internal sealed class ClientPort(MappingEngine engine, int index, ClientConfig config, IClientFactory factory)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private readonly OutputQueue _output = new(engine.Config.ClientQueueBytes);
    private volatile bool _ready;
    private volatile bool _open;
    private volatile string? _lastError;
    private long _fromClient, _toClient, _dropped, _refused, _broken;
    internal long Sent, Replies, Timeouts;

    public int Index => index;
    public ClientConfig Config => config;
    public ClientLineState Lines { get; private set; }

    public async Task RunAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                using var connection = await factory.OpenAsync(config.Port, cancel).ConfigureAwait(false);
                _ready = true;
                _lastError = null;
                await Supervisor.RunUntilFirstEndsAsync(cancel, connection.Dispose,
                    stop => FrameReader.RunAsync(connection.ReadAsync, engine.Config.Framing, () => _open, OnBytes, frame => OnFrameAsync(frame, stop), stop),
                    stop => WriteAsync(connection, stop),
                    stop => PollAsync(connection, stop)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception e) { _lastError = e.Message; }

            _ready = false;
            SetState(default);
            if (!cancel.IsCancellationRequested)
                await Supervisor.DelayAsync(engine.Config.ReconnectDelayMs, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Queues data for the application. Never waits.</summary>
    public void Deliver(byte[] data)
    {
        if (!_open)
            return;
        if (_output.TryAdd(data))
            engine.Report(TrafficKind.ToClient, config.Port, data);
        else
            Interlocked.Increment(ref _dropped);
    }

    public void CountRefused() => Interlocked.Increment(ref _refused);

    public ClientStatus GetStatus() => new(
        config.Port, _ready, _open, Interlocked.Read(ref _fromClient), Interlocked.Read(ref _toClient), Interlocked.Read(ref Sent),
        Interlocked.Read(ref Replies), Interlocked.Read(ref _dropped), Interlocked.Read(ref _refused), Interlocked.Read(ref _broken),
        Interlocked.Read(ref Timeouts), _lastError);

    private void OnBytes(int count)
    {
        // Data proves an application is there, perhaps before the next poll notices. Its reply must not be missed.
        _open = true;
        Interlocked.Add(ref _fromClient, count);
    }

    private ValueTask OnFrameAsync(Frame frame, CancellationToken cancel)
    {
        if (!frame.IsComplete)
        {
            Interlocked.Increment(ref _broken);
            return ValueTask.CompletedTask;
        }
        return engine.SubmitAsync(this, frame.Data, cancel);
    }

    private async Task WriteAsync(IClientConnection connection, CancellationToken cancel)
    {
        while (true)
        {
            var frame = await _output.TakeAsync(cancel).ConfigureAwait(false);
            await connection.WriteAsync(frame, cancel).ConfigureAwait(false);
            Interlocked.Add(ref _toClient, frame.Length);
        }
    }

    private async Task PollAsync(IClientConnection connection, CancellationToken cancel)
    {
        while (true)
        {
            SetState(connection.GetState());
            await Task.Delay(PollInterval, cancel).ConfigureAwait(false);
        }
    }

    private void SetState(ClientLineState state)
    {
        if (_open && !state.IsOpen)
            _output.Clear(); // Whatever opens the port next must not see the last application's data.
        _open = state.IsOpen;
        if (state != Lines)
        {
            Lines = state;
            engine.UpdateLines();
        }
    }
}
