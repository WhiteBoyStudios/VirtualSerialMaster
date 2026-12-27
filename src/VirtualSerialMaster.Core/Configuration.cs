// SPDX-License-Identifier: Artistic-2.0
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VirtualSerialMaster.Core;

public enum FramingType { CiV, Delimiter, QuietGap }

public enum SharingMode
{
    /// <summary>One request at a time; its reply goes to the application that asked.</summary>
    Arbitrated,
    /// <summary>Everything the device sends goes to every application; whole frames are sent to it one at a time.</summary>
    Broadcast,
}

public enum LinePolicy
{
    /// <summary>The application's DTR and RTS never reach the device.</summary>
    Ignore,
    /// <summary>Only this port's DTR and RTS reach the device. At most one port per mapping.</summary>
    Master,
    /// <summary>The device's line is on while any port with this policy has it on. Can't be combined with Master.</summary>
    OrCombined,
}

// The first two have the values Windows uses.
public enum SerialParity { None, Odd, Even, Mark, Space }
public enum SerialStopBits { One, OnePointFive, Two }
public enum SerialFlow { None, RtsCts, XonXoff }

public sealed record DeviceConfig
{
    public string Port { get; init; } = "";
    public int BaudRate { get; init; } = 19200;
    public int DataBits { get; init; } = 8;
    public SerialParity Parity { get; init; } = SerialParity.None;
    public SerialStopBits StopBits { get; init; } = SerialStopBits.One;
    public SerialFlow FlowControl { get; init; } = SerialFlow.None;

    /// <summary>State of DTR and RTS while no virtual port controls them. Off by default: on many radios they key the transmitter.</summary>
    public bool IdleDtr { get; init; }
    public bool IdleRts { get; init; }
}

public sealed record FramingConfig
{
    public FramingType Type { get; init; } = FramingType.CiV;

    /// <summary>For Delimiter. Any of these ends a frame. \r, \n, \\ and \xNN are understood.</summary>
    public IReadOnlyList<string> Delimiters { get; init; } = [";"];

    /// <summary>For QuietGap: silence that ends a frame.</summary>
    public int QuietGapMs { get; init; } = 20;

    /// <summary>For the other types: silence after which an unfinished frame is thrown away.</summary>
    public int PartialTimeoutMs { get; init; } = 500;

    [JsonIgnore]
    public bool IsSemicolonCat => Type == FramingType.Delimiter && Delimiters is [";"];

    public IReadOnlyList<byte[]> ParseDelimiters() => [.. Delimiters.Select(Unescape)];

    private static byte[] Unescape(string text)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\')
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(text[i].ToString()));
                continue;
            }
            i++;
            switch (i < text.Length ? text[i] : '\0')
            {
                case 'r': bytes.Add(13); break;
                case 'n': bytes.Add(10); break;
                case '\\': bytes.Add((byte)'\\'); break;
                case 'x' when i + 2 < text.Length && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value):
                    bytes.Add(value);
                    i += 2;
                    break;
                default: throw new FormatException($"Unknown escape in delimiter \"{text}\". Use \\r, \\n, \\\\ or \\xNN.");
            }
        }
        return [.. bytes];
    }
}

public sealed record ClientConfig
{
    public string Port { get; init; } = "";
    public LinePolicy Lines { get; init; } = LinePolicy.Ignore;

    /// <summary>Repeat each command back to the application, for programs that expect the radio's CI-V echo.</summary>
    public bool Echo { get; init; }
}

public sealed record MappingConfig
{
    public const int MaxClients = 10;

    public string Name { get; init; } = "";
    public DeviceConfig Device { get; init; } = new();
    public SharingMode Mode { get; init; } = SharingMode.Arbitrated;
    public FramingConfig Framing { get; init; } = new();
    public IReadOnlyList<ClientConfig> Clients { get; init; } = [];

    /// <summary>Arbitrated: how long to wait for a reply before the next request is sent.</summary>
    public int ReplyTimeoutMs { get; init; } = 300;

    /// <summary>Arbitrated: also give each reply to the applications that didn't ask.</summary>
    public bool RepliesToAll { get; init; }

    /// <summary>
    /// Hide the device's own echo of what was sent to it. By default only for CI-V, where addresses make an echo
    /// unmistakable. Elsewhere a genuine reply can be identical to the command.
    /// </summary>
    public bool? SuppressEcho { get; init; }

    [JsonIgnore]
    public bool HidesEcho => SuppressEcho ?? Framing.Type == FramingType.CiV;

    /// <summary>Data waiting for one application. When full, new frames for that application are dropped.</summary>
    public int ClientQueueBytes { get; init; } = 65536;

    /// <summary>Requests one application may have waiting. When full, that application's writes wait.</summary>
    public int ClientQueueRequests { get; init; } = 64;

    public int ReconnectDelayMs { get; init; } = 1000;

    /// <summary>A write to the device that takes longer than this counts as a disconnect.</summary>
    public int DeviceWriteTimeoutMs { get; init; } = 5000;

    public void Validate()
    {
        void Require(bool ok, string problem)
        {
            if (!ok)
                throw new InvalidDataException($"Mapping \"{Name}\": {problem}");
        }

        Require(!string.IsNullOrWhiteSpace(Device?.Port), "the device needs a port.");
        Require(Device!.BaudRate > 0, "the baud rate must be above 0.");
        Require(Device.DataBits is >= 5 and <= 8, "data bits must be 5 to 8.");
        Require(Clients is { Count: >= 1 and <= MaxClients }, $"there must be 1 to {MaxClients} virtual ports.");
        Require(Clients.All(c => !string.IsNullOrWhiteSpace(c?.Port)), "every virtual port needs a name.");
        Require(Clients.Select(c => c.Port).Append(Device.Port).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Clients.Count + 1,
            "the same COM port is used twice.");
        var masters = Clients.Count(c => c.Lines == LinePolicy.Master);
        Require(masters <= 1, "only one virtual port can be the DTR/RTS master.");
        Require(masters == 0 || Clients.All(c => c.Lines != LinePolicy.OrCombined), "Master and OrCombined can't be mixed.");
        Require(Device.FlowControl != SerialFlow.RtsCts || Clients.All(c => c.Lines == LinePolicy.Ignore),
            "with RTS/CTS flow control the driver owns RTS, so every virtual port must use Ignore.");
        Require(ReplyTimeoutMs > 0 && ReconnectDelayMs > 0 && DeviceWriteTimeoutMs > 0, "timeouts must be above 0.");
        Require(ClientQueueBytes >= FrameSplitter.MaxFrameLength, $"the client queue must be at least {FrameSplitter.MaxFrameLength} bytes.");
        Require(ClientQueueRequests > 0, "the request queue must hold at least 1.");
        Require(Framing is { QuietGapMs: > 0, PartialTimeoutMs: > 0 }, "framing times must be above 0.");
        if (Framing!.Type == FramingType.Delimiter)
        {
            IReadOnlyList<byte[]> parsed = [];
            try { parsed = Framing.ParseDelimiters(); }
            catch (FormatException e) { Require(false, e.Message); }
            Require(parsed.Count > 0 && parsed.All(d => d.Length > 0), "delimiters can't be empty.");
        }
    }
}

public sealed record SplitterConfig
{
    public IReadOnlyList<MappingConfig> Mappings { get; init; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    public static SplitterConfig Parse(string json)
    {
        SplitterConfig config;
        try { config = JsonSerializer.Deserialize<SplitterConfig>(json, Options) ?? throw new InvalidDataException("The configuration is empty."); }
        catch (JsonException e) { throw new InvalidDataException($"The configuration can't be read: {e.Message}", e); }
        config.Validate();
        return config;
    }

    public static SplitterConfig Load(string path) => Parse(File.ReadAllText(path));

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Writes a temporary file first, so a crash can't leave a half-written configuration.</summary>
    public void Save(string path)
    {
        Validate();
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, ToJson());
        File.Move(temporary, path, overwrite: true);
    }

    public void Validate()
    {
        foreach (var mapping in Mappings)
            mapping.Validate();
        var duplicate = Mappings.SelectMany(m => m.Clients.Select(c => c.Port).Append(m.Device.Port))
            .GroupBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null)
            throw new InvalidDataException($"{duplicate.Key} is used by more than one mapping.");
    }
}
