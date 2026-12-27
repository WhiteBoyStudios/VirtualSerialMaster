// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

internal static class Supervisor
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Runs the loops of one connection until any of them ends, then closes the connection and stops the others.
    /// Closing and stopping are time-limited, because a driver can hang when its device is pulled out.
    /// </summary>
    public static async Task RunUntilFirstEndsAsync(CancellationToken cancel, Action close, params Func<CancellationToken, Task>[] loops)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var tasks = loops.Select(loop => Task.Run(() => loop(stop.Token), CancellationToken.None)).ToArray();
        var first = await Task.WhenAny(tasks).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        var closing = Task.Run(close, CancellationToken.None);
        var all = Task.WhenAll([.. tasks, closing]);
        _ = all.ContinueWith(t => t.Exception, TaskContinuationOptions.ExecuteSynchronously); // Observed even if abandoned.
        await Task.WhenAny(all, Task.Delay(StopTimeout, CancellationToken.None)).ConfigureAwait(false);
        await first.ConfigureAwait(false);
    }

    public static async Task DelayAsync(int milliseconds, CancellationToken cancel)
    {
        try { await Task.Delay(milliseconds, cancel).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }
}
