// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

/// <summary>Frames waiting for one application. Adding never waits, so a stalled application can't hold up others.</summary>
internal sealed class OutputQueue(int capacityBytes)
{
    private readonly Queue<byte[]> _frames = new();
    private readonly SemaphoreSlim _available = new(0);
    private int _bytes;

    public bool TryAdd(byte[] frame)
    {
        lock (_frames)
        {
            if (_bytes + frame.Length > capacityBytes)
                return false;
            _frames.Enqueue(frame);
            _bytes += frame.Length;
        }
        _available.Release();
        return true;
    }

    public async ValueTask<byte[]> TakeAsync(CancellationToken cancel)
    {
        while (true)
        {
            await _available.WaitAsync(cancel).ConfigureAwait(false);
            lock (_frames)
            {
                if (_frames.TryDequeue(out var frame)) // Empty if the queue was cleared after the signal.
                {
                    _bytes -= frame.Length;
                    return frame;
                }
            }
        }
    }

    public void Clear()
    {
        lock (_frames)
        {
            _frames.Clear();
            _bytes = 0;
        }
    }
}
