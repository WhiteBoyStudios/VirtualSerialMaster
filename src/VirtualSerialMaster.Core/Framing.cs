// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

/// <param name="IsComplete">False for bytes that don't form a frame: line noise or an abandoned partial frame.</param>
public readonly record struct Frame(byte[] Data, bool IsComplete);

/// <summary>Turns a byte stream into whole frames. Not thread-safe: each stream has its own splitter.</summary>
public abstract class FrameSplitter
{
    /// <summary>Longest accepted frame. Longer input is reported as incomplete, so memory use stays bounded.</summary>
    public const int MaxFrameLength = 4096;

    protected List<byte> Buffer { get; } = new(64);

    public bool HasPartial => Buffer.Count > 0;

    /// <summary>True if silence ends a frame, rather than abandoning it.</summary>
    public virtual bool SilenceEndsFrame => false;

    public abstract void Push(ReadOnlySpan<byte> data, List<Frame> output);

    /// <summary>Takes whatever is buffered. Call after the line has been silent for the configured time.</summary>
    public Frame? Flush()
    {
        if (Buffer.Count == 0)
            return null;
        var frame = new Frame([.. Buffer], SilenceEndsFrame);
        Buffer.Clear();
        return frame;
    }

    protected void Emit(List<Frame> output, bool complete)
    {
        if (Buffer.Count == 0)
            return;
        output.Add(new Frame([.. Buffer], complete));
        Buffer.Clear();
    }

    public static FrameSplitter Create(FramingConfig config) => config.Type switch
    {
        FramingType.CiV => new CiVSplitter(),
        FramingType.Delimiter => new DelimiterSplitter(config.ParseDelimiters()),
        FramingType.QuietGap => new QuietGapSplitter(),
        _ => throw new ArgumentOutOfRangeException(nameof(config)),
    };
}

/// <summary>
/// Icom CI-V: FE FE, addresses, command, data, FD. Extra leading FE bytes are kept, because Icom's power-on
/// command needs a long run of them to wake the radio.
/// </summary>
public sealed class CiVSplitter : FrameSplitter
{
    public const byte Preamble = 0xFE;
    public const byte End = 0xFD;

    private bool _inBody;
    private bool _bodyHasPreamble;

    public override void Push(ReadOnlySpan<byte> data, List<Frame> output)
    {
        if (Buffer.Count == 0)
            _inBody = _bodyHasPreamble = false;

        foreach (var b in data)
        {
            if (b == Preamble)
            {
                if (_inBody)
                {
                    // FE never occurs inside a frame, so the sender was cut off and a new frame is starting.
                    Emit(output, complete: false);
                    _inBody = false;
                }
                else if (Buffer.Count > 0 && Buffer[0] != Preamble)
                {
                    Emit(output, complete: false);
                }
                Buffer.Add(b);
                _bodyHasPreamble = Buffer.Count >= 2;
            }
            else
            {
                if (!_inBody && Buffer.Count > 0 && Buffer[0] == Preamble)
                    _inBody = true;
                Buffer.Add(b);
                if (b == End)
                {
                    Emit(output, _inBody && _bodyHasPreamble && IsWellFormed());
                    _inBody = _bodyHasPreamble = false;
                    continue;
                }
            }

            if (Buffer.Count >= MaxFrameLength)
            {
                Emit(output, complete: false);
                _inBody = _bodyHasPreamble = false;
            }
        }
    }

    private bool IsWellFormed()
    {
        var start = 0;
        while (Buffer[start] == Preamble)
            start++;
        return Buffer.Count - start >= 4; // to, from, command, FD
    }
}

/// <summary>Frames that end with one of a set of byte sequences, such as ";" or CR LF.</summary>
public sealed class DelimiterSplitter(IReadOnlyList<byte[]> delimiters) : FrameSplitter
{
    public override void Push(ReadOnlySpan<byte> data, List<Frame> output)
    {
        foreach (var b in data)
        {
            Buffer.Add(b);
            if (EndsWithDelimiter())
                Emit(output, complete: true);
            else if (Buffer.Count >= MaxFrameLength)
                Emit(output, complete: false);
        }
    }

    private bool EndsWithDelimiter()
    {
        foreach (var delimiter in delimiters)
        {
            var offset = Buffer.Count - delimiter.Length;
            if (offset < 0)
                continue;
            var match = true;
            for (var i = 0; i < delimiter.Length && match; i++)
                match = Buffer[offset + i] == delimiter[i];
            if (match)
                return true;
        }
        return false;
    }
}

/// <summary>For protocols without a frame marker: a pause in the data ends the frame.</summary>
public sealed class QuietGapSplitter : FrameSplitter
{
    public override bool SilenceEndsFrame => true;

    public override void Push(ReadOnlySpan<byte> data, List<Frame> output)
    {
        foreach (var b in data)
        {
            Buffer.Add(b);
            if (Buffer.Count >= MaxFrameLength)
                Emit(output, complete: true);
        }
    }
}
