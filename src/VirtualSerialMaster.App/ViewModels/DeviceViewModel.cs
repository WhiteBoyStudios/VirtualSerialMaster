// SPDX-License-Identifier: Artistic-2.0
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.App.ViewModels;

public enum Health { Off, Waiting, Good }

/// <summary>One virtual port's row in the status table.</summary>
public sealed partial class ClientRowViewModel(ClientConfig config) : ObservableObject
{
    private long _lastBytes;

    public string Port => config.Port;
    public string Lines => config.Lines switch
    {
        LinePolicy.Master => "Controls radio",
        LinePolicy.OrCombined => "Shared",
        _ => "Ignored",
    };

    [ObservableProperty] public partial Health Health { get; set; }
    [ObservableProperty] public partial string State { get; set; } = "Stopped";
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial long Sent { get; set; }
    [ObservableProperty] public partial string BytesOut { get; set; } = "0 B";
    [ObservableProperty] public partial string BytesIn { get; set; } = "0 B";
    [ObservableProperty] public partial long Timeouts { get; set; }
    [ObservableProperty] public partial long Dropped { get; set; }
    [ObservableProperty] public partial bool HasProblems { get; set; }
    [ObservableProperty] public partial string? Problem { get; set; }

    public void Update(ClientStatus? status)
    {
        if (status == null)
        {
            (Health, State, IsActive, Problem) = (Health.Off, "Stopped", false, null);
            return;
        }
        (Health, State) = status switch
        {
            { IsReady: false } => (Health.Waiting, "Not available"),
            { IsOpen: true } => (Health.Good, "Program connected"),
            _ => (Health.Off, "Free"),
        };
        var bytes = status.BytesFromClient + status.BytesToClient;
        IsActive = bytes != _lastBytes;
        _lastBytes = bytes;
        Sent = status.RequestsSent;
        BytesOut = Format(status.BytesFromClient);
        BytesIn = Format(status.BytesToClient);
        Timeouts = status.Timeouts;
        // Three kinds of loss that a user needs to see but not to tell apart at a glance; the tooltip does that.
        Dropped = status.DroppedFrames + status.RefusedRequests + status.BrokenFrames;
        HasProblems = Timeouts + Dropped > 0;
        Problem = status.LastError ?? (Dropped == 0 ? null :
            $"Not delivered to this program: {status.DroppedFrames}. Not sent because the radio was away: {status.RefusedRequests}. Unfinished commands thrown away: {status.BrokenFrames}.");
    }

    internal static string Format(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / 1024.0 / 1024.0:F1} MB",
    };
}

/// <summary>One radio: its engine while running, and its card in the window.</summary>
public sealed partial class DeviceViewModel : ObservableObject
{
    private readonly IPlatform _platform;
    private readonly MainViewModel _owner;
    private MappingEngine? _engine;

    // Commands in a row without an answer before the card says so.
    private const int SilentAfter = 3;
    private long _replies, _timeoutsAtLastReply;

    public DeviceViewModel(MappingConfig config, IPlatform platform, MainViewModel owner)
    {
        Config = config;
        _platform = platform;
        _owner = owner;
        Clients = [.. config.Clients.Select(c => new ClientRowViewModel(c))];
    }

    public MappingConfig Config { get; }
    public ObservableCollection<ClientRowViewModel> Clients { get; }
    public string Name => Config.Name;

    public string Summary
    {
        get
        {
            var ports = Config.Clients.Count == 1 ? "1 virtual port" : $"{Config.Clients.Count} virtual ports";
            var mode = Config.Mode == SharingMode.Arbitrated ? "replies go to the program that asked" : "every program receives everything";
            return $"{Config.Device.Port} at {Config.Device.BaudRate} baud, {ports}, {mode}";
        }
    }

    [ObservableProperty] public partial Health Health { get; set; }
    [ObservableProperty] public partial string State { get; set; } = "Stopped";
    [ObservableProperty] public partial string? Problem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartStopText))]
    [NotifyCanExecuteChangedFor(nameof(StartStopCommand))]
    public partial bool IsRunning { get; set; }

    public string StartStopText => IsRunning ? "Stop" : "Start";

    public void Start()
    {
        if (_engine != null)
            return;
        _engine = new MappingEngine(Config, _platform.CreateDevice(Config.Device), _platform.CreateClients());
        (_replies, _timeoutsAtLastReply) = (0, 0);
        _engine.Traffic += _owner.Monitor.Record;
        _engine.Start();
        IsRunning = true;
        Update();
    }

    public async Task StopAsync()
    {
        if (_engine is not { } engine)
            return;
        _engine = null;
        State = "Stopping";
        await Task.Run(async () => await engine.DisposeAsync());
        engine.Traffic -= _owner.Monitor.Record;
        IsRunning = false;
        Update();
    }

    public void Update()
    {
        if (_engine?.GetStatus() is not { } status)
        {
            if (!IsRunning)
                (Health, State, Problem) = (Health.Off, "Stopped", null);
            foreach (var client in Clients)
                client.Update(null);
            return;
        }
        var replies = status.Clients.Sum(c => c.Replies);
        var timeouts = status.Clients.Sum(c => c.Timeouts);
        if (replies != _replies)
            (_replies, _timeoutsAtLastReply) = (replies, timeouts);
        var isSilent = status.IsConnected && timeouts - _timeoutsAtLastReply >= SilentAfter;
        // An open port proves nothing about what is on the other end of it.
        (Health, State) = status switch
        {
            { IsConnected: false } => (Health.Waiting, "Waiting for the radio"),
            _ when isSilent => (Health.Waiting, "No answer"),
            { BytesFromDevice: 0 } => (Health.Good, "Port open"),
            _ => (Health.Good, "Connected"),
        };
        Problem = isSilent
            ? $"{Config.Device.Port} is open, but nothing on it answers. Check that this is the radio's port, that the radio is on, and that the baud rate and address match."
            : status.LastError;
        foreach (var (client, i) in Clients.Select((c, i) => (c, i)))
            client.Update(status.Clients[i]);
    }

    [RelayCommand]
    private async Task StartStopAsync()
    {
        if (IsRunning)
            await StopAsync();
        else
            Start();
        _owner.SaveSettings();
    }

    [RelayCommand]
    private Task EditAsync() => _owner.EditAsync(this);

    [RelayCommand]
    private Task RemoveAsync() => _owner.RemoveAsync(this);
}
