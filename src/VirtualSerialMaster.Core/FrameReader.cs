// SPDX-License-Identifier: Artistic-2.0
using System.Diagnostics;

namespace VirtualSerialMaster.Core;

/// <summary>Reads a stream and reports its frames, ending or abandoning unfinished ones after a silence.</summary>
internal static class FrameReader
{
    private static readonly TimeSpan ClosedGrace = TimeSpan.FromMilliseconds(50);

    /// <param name="isOpen">
    /// Whether the sender is still there. If it has gone, its unfinished frame is abandoned at once so it can't be
    /// joined to the first bytes of whatever opens the port next.
    /// </param>
    public static async Task RunAsync(
        Func<Memory<byte>, CancellationToken, ValueTask<int>> read,
        FramingConfig framing,
        Func<bool> isOpen,
        Action<int> onBytes,
        Func<Frame, ValueTask> onFrame,
        CancellationToken cancel)
    {
        var splitter = FrameSplitter.Create(framing);
        var silence = TimeSpan.FromMilliseconds(splitter.SilenceEndsFrame ? framing.QuietGapMs : framing.PartialTimeoutMs);
        var frames = new List<Frame>();
        var buffer = new byte[4096];
        while (true)
        {
            var pending = read(buffer, cancel).AsTask();
            var waiting = Stopwatch.StartNew();
            while (splitter.HasPartial && !pending.IsCompleted)
            {
                var step = silence < ClosedGrace ? silence : ClosedGrace;
                try { await pending.WaitAsync(step, cancel).ConfigureAwait(false); }
                catch (TimeoutException) when (!pending.IsCompleted)
                {
                    if (waiting.Elapsed >= silence || !splitter.SilenceEndsFrame && !isOpen())
                    {
                        if (splitter.Flush() is { } last)
                            await onFrame(last).ConfigureAwait(false);
                    }
                }
            }

            var count = await pending.ConfigureAwait(false);
            if (count == 0)
                throw new EndOfStreamException("The port was closed.");
            onBytes(count);
            frames.Clear();
            splitter.Push(buffer.AsSpan(0, count), frames);
            foreach (var frame in frames)
                await onFrame(frame).ConfigureAwait(false);
        }
    }
}
