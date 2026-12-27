// SPDX-License-Identifier: Artistic-2.0
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.App.ViewModels;

/// <summary>Windows the main view-model needs opened. The view does it; tests answer directly.</summary>
public interface IDialogs
{
    Task<MappingConfig?> EditAsync(EditorViewModel editor);
    Task<bool> ConfirmAsync(string title, string message, string confirm);
    Task<string?> PickFileToOpenAsync();
    Task<string?> PickFileToSaveAsync();
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IPlatform _platform;
    private readonly AppFiles _files;
    private AppSettings _settings;

    public MainViewModel(IPlatform platform, AppFiles files)
    {
        _platform = platform;
        _files = files;
        _settings = files.LoadSettings();
        CloseToTray = _settings.CloseToTray;
        StartMinimized = _settings.StartMinimized;
        StartsWithWindows = platform.StartsWithWindows;
        foreach (var mapping in files.LoadConfig().Mappings)
            Devices.Add(new DeviceViewModel(mapping, platform, this));
        Message = files.LoadProblem;
        OnDevicesChanged();
        _loaded = true;
    }

    private readonly bool _loaded;

    public IDialogs? Dialogs { get; set; }
    public ObservableCollection<DeviceViewModel> Devices { get; } = [];
    public MonitorViewModel Monitor { get; } = new();

    [ObservableProperty] public partial bool HasNoDevices { get; set; }
    [ObservableProperty] public partial string? UnusedPortsText { get; set; }
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial string TrayText { get; set; } = "VirtualSerialMaster";
    [ObservableProperty] public partial bool CloseToTray { get; set; }
    [ObservableProperty] public partial bool StartMinimized { get; set; }
    [ObservableProperty] public partial bool StartsWithWindows { get; set; }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial bool IsBusy { get; set; }

    partial void OnCloseToTrayChanged(bool value) => SaveSettings();
    partial void OnStartMinimizedChanged(bool value) => SaveSettings();

    partial void OnStartsWithWindowsChanged(bool value)
    {
        if (!_loaded)
            return;
        try { _platform.StartsWithWindows = value; }
        catch (Exception e) { Message = $"Couldn't change the startup setting: {e.Message}"; }
    }

    /// <summary>Starts every radio the user hadn't stopped.</summary>
    public void StartAll()
    {
        foreach (var device in Devices.Where(d => !_settings.Stopped.Contains(d.Name)))
            device.Start();
    }

    public Task StopAllAsync() => Task.WhenAll(Devices.Select(d => d.StopAsync()));

    public void Refresh()
    {
        foreach (var device in Devices)
            device.Update();
        Monitor.ShowNew();
        var running = Devices.Where(d => d.IsRunning).ToList();
        var connected = running.Count(d => d.Health == Health.Good);
        TrayText = running.Count == 0 ? "VirtualSerialMaster: nothing shared" : $"VirtualSerialMaster: {connected} of {running.Count} connected";
    }

    public void SaveSettings()
    {
        if (!_loaded)
            return;
        _settings = _settings with { CloseToTray = CloseToTray, StartMinimized = StartMinimized, Stopped = [.. Devices.Where(d => !d.IsRunning).Select(d => d.Name)] };
        try { _files.SaveSettings(_settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = $"Couldn't save your settings: {e.Message}"; }
    }

    private bool CanAdd => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddAsync() => EditAsync(null);

    public async Task EditAsync(DeviceViewModel? device)
    {
        if (IsBusy || Dialogs == null)
            return;
        var others = Devices.Where(d => d != device).Select(d => d.Config).ToList();
        if (await Dialogs.EditAsync(new EditorViewModel(_platform, others, device?.Config)) is not { } config)
            return;

        var existing = _platform.GetVirtualPorts();
        var wanted = config.Clients.Select(c => c.Port).ToList();
        var create = wanted.Except(existing, StringComparer.OrdinalIgnoreCase).ToList();
        var remove = (device?.Config.Clients.Select(c => c.Port) ?? []).Except(wanted, StringComparer.OrdinalIgnoreCase).Intersect(existing, StringComparer.OrdinalIgnoreCase).ToList();
        if (remove.Count > 0 && !await Dialogs.ConfirmAsync("Remove virtual ports?", $"{Join(remove)} will be removed from Windows. Programs set to use {(remove.Count == 1 ? "it" : "them")} will need another port.", "Remove"))
            return;

        await ReplaceAsync(device, config, create, remove);
    }

    public async Task RemoveAsync(DeviceViewModel device)
    {
        if (IsBusy || Dialogs == null)
            return;
        var remove = device.Config.Clients.Select(c => c.Port).Intersect(_platform.GetVirtualPorts(), StringComparer.OrdinalIgnoreCase).ToList();
        var ports = remove.Count == 0 ? "" : $" {Join(remove)} will also be removed from Windows.";
        if (await Dialogs.ConfirmAsync($"Remove {device.Name}?", $"Programs will no longer be able to share it.{ports}", "Remove"))
            await ReplaceAsync(device, null, [], remove);
    }

    // Stops the radio, changes Windows' ports, and only then saves. If Windows' part fails, everything goes back.
    private async Task ReplaceAsync(DeviceViewModel? old, MappingConfig? config, IReadOnlyList<string> create, IReadOnlyList<string> remove)
    {
        IsBusy = true;
        Message = null;
        var wasRunning = old?.IsRunning ?? true;
        try
        {
            if (old != null)
                await old.StopAsync();
            if (create.Count + remove.Count > 0)
                await _platform.ChangeVirtualPortsAsync(create, remove);

            var index = old == null ? Devices.Count : Devices.IndexOf(old);
            var mappings = Devices.Select(d => d.Config).ToList();
            if (old != null)
                mappings.RemoveAt(index);
            if (config != null)
                mappings.Insert(index, config);
            _files.SaveConfig(new SplitterConfig { Mappings = mappings });

            if (old != null)
                Devices.RemoveAt(index);
            if (config != null)
            {
                var added = new DeviceViewModel(config, _platform, this);
                Devices.Insert(index, added);
                if (wasRunning)
                    added.Start();
            }
            OnDevicesChanged();
            SaveSettings();
        }
        catch (Exception e)
        {
            Message = Explain(e, "That didn't work");
            if (wasRunning)
                old?.Start();
        }
        finally { IsBusy = false; }
    }

    /// <summary>This driver's ports that no radio here uses, for example left over from another setup.</summary>
    private List<string> FindUnusedPorts()
    {
        try
        {
            return [.. _platform.GetVirtualPorts().Except(Devices.SelectMany(d => d.Config.Clients).Select(c => c.Port), StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception) { return []; } // Only a hint, so never a reason not to start.
    }

    private void ShowUnusedPorts()
    {
        var unused = FindUnusedPorts();
        UnusedPortsText = unused.Count == 0 ? null : $"No radio here uses {Join(unused)}.";
    }

    [RelayCommand]
    private async Task RemoveUnusedPortsAsync()
    {
        if (IsBusy || Dialogs == null)
            return;
        var unused = FindUnusedPorts();
        if (unused.Count > 0 && await Dialogs.ConfirmAsync("Remove unused virtual ports?", $"{Join(unused)} will be removed from Windows. Close any program that uses {(unused.Count == 1 ? "it" : "them")} first.", "Remove"))
        {
            IsBusy = true;
            Message = null;
            try { await _platform.ChangeVirtualPortsAsync([], unused); }
            catch (Exception e) { Message = Explain(e, "That didn't work"); }
            finally { IsBusy = false; }
        }
        ShowUnusedPorts();
    }

    /// <summary>The first time, explains that closing the window doesn't stop sharing. False if the user would rather leave it open.</summary>
    public async Task<bool> ConfirmHideAsync()
    {
        if (_settings.ToldAboutTray || Dialogs == null)
            return true;
        if (!await Dialogs.ConfirmAsync("Sharing will continue", "Your radios stay shared while the window is closed. To open it again, click the VirtualSerialMaster icon near the clock, or start the program again. To stop sharing, right-click the icon and choose Exit and stop sharing.", "Close the window"))
            return false;
        _settings = _settings with { ToldAboutTray = true };
        SaveSettings();
        return true;
    }

    private static string Explain(Exception e, string otherwise) =>
        e is OperationCanceledException ? "Nothing was changed, because Windows wasn't given administrator permission." : $"{otherwise}: {e.Message}";

    private void OnDevicesChanged()
    {
        ShowUnusedPorts();
        HasNoDevices = Devices.Count == 0;
        Monitor.SetPorts(Devices.SelectMany(d => d.Config.Clients.Select(c => c.Port).Prepend(d.Config.Device.Port)));
    }

    [RelayCommand] private void DismissMessage() => Message = null;

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (IsBusy || Dialogs == null || await Dialogs.PickFileToOpenAsync() is not { } path)
            return;
        List<DeviceViewModel> stopped = [];
        try
        {
            var config = SplitterConfig.Load(path);
            var existing = _platform.GetVirtualPorts();
            var wanted = config.Mappings.SelectMany(m => m.Clients).Select(c => c.Port).ToList();
            var create = wanted.Except(existing, StringComparer.OrdinalIgnoreCase).ToList();
            var remove = Devices.SelectMany(d => d.Config.Clients).Select(c => c.Port).Except(wanted, StringComparer.OrdinalIgnoreCase).Intersect(existing, StringComparer.OrdinalIgnoreCase).ToList();
            var ports = remove.Count == 0 ? "" : $" {Join(remove)} will be removed from Windows.";
            if (Devices.Count > 0 && !await Dialogs.ConfirmAsync("Replace your radios?", $"The radios in the file will replace the ones you have now.{ports}", "Replace"))
                return;
            IsBusy = true;
            stopped = [.. Devices.Where(d => d.IsRunning)];
            await StopAllAsync();
            if (create.Count + remove.Count > 0)
                await _platform.ChangeVirtualPortsAsync(create, remove);
            _files.SaveConfig(config);
            stopped = [];
            Devices.Clear();
            foreach (var mapping in config.Mappings)
            {
                var device = new DeviceViewModel(mapping, _platform, this);
                Devices.Add(device);
                device.Start();
            }
            OnDevicesChanged();
            SaveSettings();
            Message = null;
        }
        catch (Exception e)
        {
            Message = Explain(e, "Couldn't open that file");
            foreach (var device in stopped)
                device.Start();
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Dialogs == null || await Dialogs.PickFileToSaveAsync() is not { } path)
            return;
        try { new SplitterConfig { Mappings = [.. Devices.Select(d => d.Config)] }.Save(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = $"Couldn't save the file: {e.Message}"; }
    }

    private static string Join(IReadOnlyList<string> ports) =>
        ports.Count == 1 ? ports[0] : string.Join(", ", ports.Take(ports.Count - 1)) + " and " + ports[^1];
}
