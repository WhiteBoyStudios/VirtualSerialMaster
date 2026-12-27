// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

/// <summary>Protocol knowledge the arbiter needs to tell a reply from an echo or an unsolicited message.</summary>
public abstract class ReplyMatcher
{
    public virtual bool ExpectsReply(ReadOnlySpan<byte> request) => true;

    /// <summary>True if a reply that arrives too late can still be recognised as the requester's.</summary>
    public virtual bool NamesRequester => false;

    public virtual bool IsEcho(ReadOnlySpan<byte> request, ReadOnlySpan<byte> frame) => request.SequenceEqual(frame);

    public abstract bool IsReply(ReadOnlySpan<byte> request, ReadOnlySpan<byte> frame);

    public static ReplyMatcher Create(FramingConfig framing) => framing.Type switch
    {
        FramingType.CiV => new CiVReplyMatcher(),
        FramingType.Delimiter when framing.IsSemicolonCat => new KenwoodReplyMatcher(),
        _ => new AnyReplyMatcher(),
    };
}

/// <summary>
/// A CI-V reply is addressed back to the sender and is either OK (FB), not good (FA), or repeats the command it
/// answers. Anything else, such as a dial change sent to address 00 or scope data, was not asked for.
/// </summary>
public sealed class CiVReplyMatcher : ReplyMatcher
{
    public override bool NamesRequester => true;

    private const byte Ok = 0xFB, NotGood = 0xFA, Broadcast = 0x00;

    public override bool ExpectsReply(ReadOnlySpan<byte> request)
    {
        var r = Strip(request);
        return r.Length < 1 || r[0] != Broadcast;
    }

    public override bool IsEcho(ReadOnlySpan<byte> request, ReadOnlySpan<byte> frame) =>
        Strip(request).SequenceEqual(Strip(frame));

    public override bool IsReply(ReadOnlySpan<byte> request, ReadOnlySpan<byte> frame)
    {
        var q = Strip(request);
        var a = Strip(frame);
        if (q.Length < 3 || a.Length < 3 || a[0] != q[1] || a[1] != q[0])
            return false;
        var body = a[2..];
        return body.Length == 1 && body[0] is Ok or NotGood || body.StartsWith(q[2..]);
    }

    // Without the FE run and the trailing FD: to, from, command, data.
    private static ReadOnlySpan<byte> Strip(ReadOnlySpan<byte> frame)
    {
        frame = frame.TrimStart(CiVSplitter.Preamble);
        return frame.Length > 0 && frame[^1] == CiVSplitter.End ? frame[..^1] : frame;
    }
}

/// <summary>Kenwood, Yaesu and Elecraft: a reply starts with the two command letters, or is an error such as "?;".</summary>
public sealed class KenwoodReplyMatcher : ReplyMatcher
{
    public override bool IsReply(ReadOnlySpan<byte> request, ReadOnlySpan<byte> frame)
    {
        if (frame.Length == 2 && frame[0] is (byte)'?' or (byte)'E' or (byte)'O')
            return true;
        return request.Length >= 3 && frame.Length >= 3 && Upper(request[0]) == Upper(frame[0]) && Upper(request[1]) == Upper(frame[1]);
    }

    private static byte Upper(byte b) => b is >= (byte)'a' and <= (byte)'z' ? (byte)(b - 32) : b;
}

/// <summary>Unknown protocol: the first frame after a request is taken as its reply.</summary>
public sealed class AnyReplyMatcher : ReplyMatcher
{
    public override bool IsReply(ReadOnlySpan<byte> request, ReadOnlySpan<byte> frame) => true;
}
