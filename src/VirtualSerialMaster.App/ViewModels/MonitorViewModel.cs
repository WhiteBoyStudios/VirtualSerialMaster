// SPDX-License-Identifier: Artistic-2.0
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.App.ViewModels;

public sealed record MonitorLine(string Time, string Port, string Direction, string Hex, string Text);

/// <summary>The traffic monitor. The engine's threads add to a queue; the window empties it a few times a second.</summary>
public sealed partial class MonitorViewModel : ObservableObject
{
    public const int MaxLines = 1000;
    private const string AllPorts = "All ports";
    private readonly ConcurrentQueue<TrafficEvent> _incoming = new();
    private volatile bool _recording;

    public ObservableCollection<MonitorLine> Lines { get; } = [];
    public ObservableCollection<string> Ports { get; } = [AllPorts];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordText))]
    public partial bool IsRecording { get; set; }

    [ObservableProperty] public partial string SelectedPort { get; set; } = AllPorts;
    [ObservableProperty] public partial bool ShowDeliveries { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; } = true;

    public string RecordText => IsRecording ? "Pause" : "Start monitoring";

    partial void OnIsRecordingChanged(bool value) => _recording = value;

    public void SetPorts(IEnumerable<string> ports)
    {
        var selected = SelectedPort;
        Ports.Clear();
        Ports.Add(AllPorts);
        foreach (var port in ports)
            Ports.Add(port);
        SelectedPort = Ports.Contains(selected) ? selected : AllPorts;
    }

    /// <summary>Called on the engine's threads.</summary>
    public void Record(TrafficEvent traffic)
    {
        // Bounded, in case the window is busy or hidden for long.
        if (_recording && _incoming.Count < 4 * MaxLines)
            _incoming.Enqueue(traffic);
    }

    /// <summary>Called on the window's thread.</summary>
    public void ShowNew()
    {
        while (_incoming.TryDequeue(out var t))
        {
            if (t.Kind == TrafficKind.ToClient && !ShowDeliveries)
                continue;
            if (SelectedPort != AllPorts && t.Port != SelectedPort)
                continue;
            Lines.Add(new MonitorLine(t.Time.ToString("HH:mm:ss.fff"), t.Port, t.Kind switch
            {
                TrafficKind.ToDevice => "to radio",
                TrafficKind.FromDevice => "from radio",
                _ => "to program",
            }, ToHex(t.Data.Span), ToText(t.Data.Span)));
        }
        while (Lines.Count > MaxLines)
            Lines.RemoveAt(0);
        IsEmpty = Lines.Count == 0;
    }

    [RelayCommand] private void ToggleRecording() => IsRecording = !IsRecording;

    [RelayCommand]
    private void Clear()
    {
        _incoming.Clear();
        Lines.Clear();
        IsEmpty = true;
    }

    private static string ToHex(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder(data.Length * 3);
        foreach (var b in data)
            text.Append(b.ToString("X2")).Append(' ');
        return text.ToString().TrimEnd();
    }

    private static string ToText(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder(data.Length);
        foreach (var b in data)
            text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
        return text.ToString();
    }
}
