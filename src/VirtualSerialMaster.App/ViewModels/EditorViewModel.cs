// SPDX-License-Identifier: Artistic-2.0
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.App.ViewModels;

public sealed record Choice<T>(string Text, T Value)
{
    public override string ToString() => Text;
}

public enum CommandFormat { CiV, Semicolon, CarriageReturn, CrLf, Custom, Pause }

public sealed partial class ClientEditViewModel : ObservableObject
{
    [ObservableProperty] public partial string Port { get; set; } = "";
    [ObservableProperty] public partial Choice<LinePolicy> Lines { get; set; } = EditorViewModel.AllLines[0];
    [ObservableProperty] public partial bool Echo { get; set; }
    public IReadOnlyList<Choice<LinePolicy>> LineChoices => EditorViewModel.AllLines;
}

/// <summary>The window for adding or changing a radio.</summary>
public sealed partial class EditorViewModel : ObservableObject
{
    private readonly MappingConfig _original;
    private readonly IReadOnlyList<MappingConfig> _others;
    private readonly IReadOnlyList<string> _existing;
    private readonly IReadOnlySet<int> _taken;

    public static IReadOnlyList<Choice<LinePolicy>> AllLines { get; } =
    [
        new("Ignore (safest)", LinePolicy.Ignore),
        new("Only this program controls them", LinePolicy.Master),
        new("On while any program has them on", LinePolicy.OrCombined),
    ];

    public IReadOnlyList<Choice<CommandFormat>> Formats { get; } =
    [
        new("Icom CI-V", CommandFormat.CiV),
        new("Kenwood, Yaesu or Elecraft (;)", CommandFormat.Semicolon),
        new("Text lines ending in CR", CommandFormat.CarriageReturn),
        new("Text lines ending in CR LF", CommandFormat.CrLf),
        new("Another ending", CommandFormat.Custom),
        new("No ending, split by pauses", CommandFormat.Pause),
    ];

    public IReadOnlyList<Choice<SharingMode>> Modes { get; } =
    [
        new("Reply to the program that asked", SharingMode.Arbitrated),
        new("Send everything to every program", SharingMode.Broadcast),
    ];

    public IReadOnlyList<int> BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400];
    public IReadOnlyList<int> DataBitChoices { get; } = [7, 8];
    public IReadOnlyList<Choice<SerialParity>> Parities { get; } = [new("None", SerialParity.None), new("Odd", SerialParity.Odd), new("Even", SerialParity.Even)];
    public IReadOnlyList<Choice<SerialStopBits>> StopBitChoices { get; } = [new("1", SerialStopBits.One), new("1.5", SerialStopBits.OnePointFive), new("2", SerialStopBits.Two)];
    public IReadOnlyList<Choice<SerialFlow>> Flows { get; } = [new("None", SerialFlow.None), new("RTS/CTS", SerialFlow.RtsCts), new("XON/XOFF", SerialFlow.XonXoff)];

    public EditorViewModel(IPlatform platform, IReadOnlyList<MappingConfig> others, MappingConfig? config)
    {
        IsNew = config == null;
        _others = others;
        _existing = platform.GetVirtualPorts();
        _taken = platform.GetTakenPortNumbers();
        _original = config ?? new MappingConfig { Name = "" };

        var used = others.Select(o => o.Device.Port).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ports = platform.GetPhysicalPorts().Where(p => !used.Contains(p.Name))
            .Select(p => new Choice<string>(p.Description.Length == 0 ? p.Name : $"{p.Name}  {p.Description}", p.Name)).ToList();
        var d = _original.Device;
        if (d.Port.Length > 0 && ports.All(p => p.Value != d.Port))
            ports.Insert(0, new Choice<string>($"{d.Port}  (not plugged in)", d.Port));
        DevicePorts = ports;

        Name = _original.Name;
        DevicePort = ports.FirstOrDefault(p => p.Value == d.Port) ?? (IsNew ? null : ports.FirstOrDefault());
        BaudRate = d.BaudRate;
        if (!BaudRates.Contains(BaudRate))
            BaudRates = [.. BaudRates.Append(BaudRate).Order()];
        if (!DataBitChoices.Contains(d.DataBits))
            DataBitChoices = [.. DataBitChoices.Append(d.DataBits).Order()];
        DataBits = d.DataBits;
        if (Parities.All(p => p.Value != d.Parity))
            Parities = [.. Parities, new(d.Parity.ToString(), d.Parity)];
        Parity = Parities.First(p => p.Value == d.Parity);
        StopBits = StopBitChoices.First(p => p.Value == d.StopBits);
        Flow = Flows.First(p => p.Value == d.FlowControl);
        IdleDtr = d.IdleDtr;
        IdleRts = d.IdleRts;
        Mode = Modes.First(m => m.Value == _original.Mode);
        ReplyTimeoutMs = _original.ReplyTimeoutMs;
        RepliesToAll = _original.RepliesToAll;

        var framing = _original.Framing;
        var format = framing.Type switch
        {
            FramingType.CiV => CommandFormat.CiV,
            FramingType.QuietGap => CommandFormat.Pause,
            _ => framing.Delimiters switch
            {
                [";"] => CommandFormat.Semicolon,
                [@"\r"] => CommandFormat.CarriageReturn,
                [@"\r\n"] => CommandFormat.CrLf,
                _ => CommandFormat.Custom,
            },
        };
        Format = Formats.First(f => f.Value == format);
        CustomEnding = format == CommandFormat.Custom ? framing.Delimiters[0] : "";
        PauseMs = framing.QuietGapMs;

        foreach (var c in _original.Clients)
            Clients.Add(new ClientEditViewModel { Port = c.Port, Lines = AllLines.First(l => l.Value == c.Lines), Echo = c.Echo });
        PortCount = IsNew ? 2 : Clients.Count;
    }

    public bool IsNew { get; }
    public string Title => IsNew ? "Add a radio" : $"Change {_original.Name}";
    public IReadOnlyList<Choice<string>> DevicePorts { get; }
    public bool HasNoPorts => DevicePorts.Count == 0;
    public ObservableCollection<ClientEditViewModel> Clients { get; } = [];

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial Choice<string>? DevicePort { get; set; }
    [ObservableProperty] public partial int BaudRate { get; set; }
    [ObservableProperty] public partial Choice<SharingMode> Mode { get; set; }
    [ObservableProperty] public partial string CustomEnding { get; set; } = "";
    [ObservableProperty] public partial int? PauseMs { get; set; }
    [ObservableProperty] public partial int DataBits { get; set; }
    [ObservableProperty] public partial Choice<SerialParity> Parity { get; set; }
    [ObservableProperty] public partial Choice<SerialStopBits> StopBits { get; set; }
    [ObservableProperty] public partial Choice<SerialFlow> Flow { get; set; }
    [ObservableProperty] public partial int? ReplyTimeoutMs { get; set; }
    [ObservableProperty] public partial bool RepliesToAll { get; set; }
    [ObservableProperty] public partial bool IdleDtr { get; set; }
    [ObservableProperty] public partial bool IdleRts { get; set; }
    [ObservableProperty] public partial string? Problem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom), nameof(IsPause))]
    public partial Choice<CommandFormat> Format { get; set; }

    public bool IsCustom => Format.Value == CommandFormat.Custom;
    public bool IsPause => Format.Value == CommandFormat.Pause;

    [ObservableProperty] public partial int? PortCount { get; set; }

    /// <summary>Set when the user confirms with valid settings.</summary>
    public MappingConfig? Result { get; private set; }

    public event Action? CloseRequested;

    partial void OnPortCountChanged(int? value)
    {
        if (value is not >= 1 or > MappingConfig.MaxClients)
            return; // The box is being edited.
        while (Clients.Count > value)
            Clients.RemoveAt(Clients.Count - 1);
        while (Clients.Count < value)
            Clients.Add(new ClientEditViewModel { Port = SuggestPort() });
    }

    // Prefers a virtual port that exists and isn't in use, because it needs no administrator permission.
    private string SuggestPort()
    {
        var used = _others.SelectMany(o => o.Clients).Select(c => c.Port)
            .Concat(Clients.Select(c => c.Port)).Concat(DevicePorts.Select(p => p.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var spare = _existing.Where(p => !used.Contains(p)).OrderBy(Number).FirstOrDefault();
        if (spare != null)
            return spare;
        var start = Clients.Count > 0 ? Number(Clients[^1].Port) + 1 : 20;
        for (var n = Math.Max(start, 1); ; n++)
            if (!_taken.Contains(n) && !used.Contains($"COM{n}"))
                return $"COM{n}";
    }

    private static int Number(string port) => port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && int.TryParse(port.AsSpan(3), out var n) ? n : 0;

    private MappingConfig Build()
    {
        var framing = _original.Framing with
        {
            Type = Format.Value switch { CommandFormat.CiV => FramingType.CiV, CommandFormat.Pause => FramingType.QuietGap, _ => FramingType.Delimiter },
            Delimiters = Format.Value switch
            {
                CommandFormat.CarriageReturn => [@"\r"],
                CommandFormat.CrLf => [@"\r\n"],
                // A hand-written file may list several endings; keep the ones this window doesn't show.
                CommandFormat.Custom => [CustomEnding, .. _original.Framing.Delimiters.Skip(1)],
                _ => [";"],
            },
            QuietGapMs = PauseMs ?? 0,
        };
        return _original with
        {
            Name = Name.Trim(),
            Device = _original.Device with
            {
                Port = DevicePort?.Value ?? "", BaudRate = BaudRate, DataBits = DataBits, Parity = Parity.Value,
                StopBits = StopBits.Value, FlowControl = Flow.Value, IdleDtr = IdleDtr, IdleRts = IdleRts,
            },
            Mode = Mode.Value,
            Framing = framing,
            ReplyTimeoutMs = ReplyTimeoutMs ?? 0,
            RepliesToAll = RepliesToAll,
            Clients = [.. Clients.Select(c => new ClientConfig { Port = c.Port.Trim().ToUpperInvariant(), Lines = c.Lines.Value, Echo = c.Echo })],
        };
    }

    [RelayCommand]
    private void Save()
    {
        var config = Build();
        Problem = FindProblem(config);
        if (Problem != null)
            return;
        Result = config;
        CloseRequested?.Invoke();
    }

    [RelayCommand] private void Cancel() => CloseRequested?.Invoke();

    private string? FindProblem(MappingConfig config)
    {
        if (config.Name.Length == 0)
            return "Give the radio a name.";
        if (_others.Any(o => string.Equals(o.Name, config.Name, StringComparison.OrdinalIgnoreCase)))
            return $"There is already a radio called {config.Name}.";
        if (config.Device.Port.Length == 0)
            return "Choose the port your radio is connected to.";
        if (PortCount is not (>= 1 and <= MappingConfig.MaxClients))
            return $"Choose 1 to {MappingConfig.MaxClients} virtual ports.";
        foreach (var port in config.Clients.Select(c => c.Port))
        {
            if (Number(port) is < 1 or > 256 || port != $"COM{Number(port)}")
                return $"\"{port}\" isn't a port name. Use COM1 to COM256.";
            if (!_existing.Contains(port, StringComparer.OrdinalIgnoreCase) && _taken.Contains(Number(port)))
                return $"{port} already belongs to another device. Choose another number.";
        }
        try
        {
            new SplitterConfig { Mappings = [.. _others, config] }.Validate();
            return null;
        }
        catch (InvalidDataException e)
        {
            var text = e.Message;
            var prefix = $"Mapping \"{config.Name}\": ";
            return text.StartsWith(prefix) ? char.ToUpper(text[prefix.Length]) + text[(prefix.Length + 1)..] : text;
        }
    }
}
