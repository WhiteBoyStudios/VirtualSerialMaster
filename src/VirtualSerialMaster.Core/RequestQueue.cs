// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

/// <param name="Session">The device connection the request was meant for. It is never sent on a later one.</param>
internal sealed record Request(ClientPort Client, byte[] Data, int Session);

/// <summary>
/// Requests waiting for the device, taken from each application in turn so a busy one can't starve the rest.
/// Adding waits only while that application's own share is full.
/// </summary>
internal sealed class RequestQueue
{
    private readonly Queue<Request>[] _queues;
    private readonly SemaphoreSlim[] _space;
    private readonly SemaphoreSlim _available = new(0);
    private int _next;

    public RequestQueue(int clients, int capacityPerClient)
    {
        _queues = [.. Enumerable.Range(0, clients).Select(_ => new Queue<Request>())];
        _space = [.. Enumerable.Range(0, clients).Select(_ => new SemaphoreSlim(capacityPerClient, capacityPerClient))];
    }

    public async ValueTask AddAsync(Request request, CancellationToken cancel)
    {
        var index = request.Client.Index;
        await _space[index].WaitAsync(cancel).ConfigureAwait(false);
        lock (_queues)
            _queues[index].Enqueue(request);
        _available.Release();
    }

    public async ValueTask<Request> TakeAsync(CancellationToken cancel)
    {
        while (true)
        {
            await _available.WaitAsync(cancel).ConfigureAwait(false);
            lock (_queues)
            {
                for (var i = 0; i < _queues.Length; i++)
                {
                    var index = (_next + i) % _queues.Length;
                    if (!_queues[index].TryDequeue(out var request))
                        continue;
                    _next = (index + 1) % _queues.Length;
                    _space[index].Release();
                    return request;
                }
            }
        }
    }

    /// <summary>Drops everything waiting and reports it, so it can be counted.</summary>
    public List<Request> Clear()
    {
        var dropped = new List<Request>();
        lock (_queues)
        {
            for (var i = 0; i < _queues.Length; i++)
            {
                var count = _queues[i].Count;
                if (count == 0)
                    continue;
                dropped.AddRange(_queues[i]);
                _queues[i].Clear();
                _space[i].Release(count);
            }
        }
        return dropped;
    }
}
