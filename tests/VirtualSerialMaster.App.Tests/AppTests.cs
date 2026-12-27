// SPDX-License-Identifier: Artistic-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VirtualSerialMaster.App.ViewModels;
using VirtualSerialMaster.App.Views;
using VirtualSerialMaster.Core;
using VirtualSerialMaster.Core.Tests;

[assembly: AvaloniaTestApplication(typeof(VirtualSerialMaster.App.Tests.TestApp))]

namespace VirtualSerialMaster.App.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

internal sealed class FakePlatform : IPlatform
{
    public List<PhysicalPort> Physical { get; } = [new("COM4", "Silicon Labs CP210x USB to UART Bridge"), new("COM7", "IC-7300MK2 Serial Port A (CI-V)")];
    public List<string> Virtual { get; } = [];
    public HashSet<int> Taken { get; } = [4, 7];
    public FakeRadio Radio { get; } = new(true);
    public FakeVirtualPorts Ports { get; } = new();
    public Exception? NextFailure { get; set; }
    public List<string> Changes { get; } = [];

    public IReadOnlyList<PhysicalPort> GetPhysicalPorts() => Physical;
    public IReadOnlyList<string> GetVirtualPorts() => [.. Virtual];
    public IReadOnlySet<int> GetTakenPortNumbers() => Taken;
    public IDeviceFactory CreateDevice(DeviceConfig config) => Radio;
    public IClientFactory CreateClients() => Ports;
    public bool StartsWithWindows { get; set; }

    public Task ChangeVirtualPortsAsync(IReadOnlyList<string> create, IReadOnlyList<string> remove)
    {
        if (NextFailure is { } failure)
            return Task.FromException(failure);
        Changes.AddRange(create.Select(p => "+" + p).Concat(remove.Select(p => "-" + p)));
        Virtual.AddRange(create);
        Virtual.RemoveAll(remove.Contains);
        return Task.CompletedTask;
    }
}

internal sealed class FakeDialogs(Action<EditorViewModel>? fill = null) : IDialogs
{
    public bool Answer { get; set; } = true;
    public string? File { get; set; }
    public List<string> Asked { get; } = [];

    public Task<MappingConfig?> EditAsync(EditorViewModel editor)
    {
        fill?.Invoke(editor);
        editor.SaveCommand.Execute(null);
        Assert.Null(editor.Problem);
        return Task.FromResult(editor.Result);
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirm)
    {
        Asked.Add(message);
        return Task.FromResult(Answer);
    }

    public Task<string?> PickFileToOpenAsync() => Task.FromResult(File);
    public Task<string?> PickFileToSaveAsync() => Task.FromResult(File);
}

public sealed class AppTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vsm").FullName;
    private readonly FakePlatform _platform = new();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private MainViewModel Create(Action<EditorViewModel>? fill = null) => new(_platform, new AppFiles(_folder)) { Dialogs = new FakeDialogs(fill) };

    private static void Icom(EditorViewModel e, int ports)
    {
        e.Name = "IC-7300MK2";
        e.DevicePort = e.DevicePorts.First(p => p.Value == "COM7");
        e.BaudRate = 115200;
        e.PortCount = ports;
    }

    private static async Task<bool> Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        return condition();
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    public async Task AddingARadio_MakesTheChosenNumberOfPorts_StartsIt_AndRemembersIt(int count)
    {
        var main = Create(e => Icom(e, count));
        await main.AddCommand.ExecuteAsync(null);

        Assert.Null(main.Message);
        var expected = Enumerable.Range(20, count).Select(n => $"COM{n}").ToList();
        Assert.Equal(expected, _platform.Virtual);
        Assert.Equal(expected, main.Devices.Single().Clients.Select(c => c.Port));
        Assert.True(await Until(() => { main.Refresh(); return main.Devices[0].Health == Health.Good; }));
        await main.StopAllAsync();

        var again = Create();
        Assert.Equal(count, again.Devices.Single().Config.Clients.Count);
        Assert.Equal(115200, again.Devices.Single().Config.Device.BaudRate);
    }

    [AvaloniaFact]
    public void NewRadio_PrefersSpareVirtualPorts_ThenFreeNumbers()
    {
        _platform.Virtual.AddRange(["COM41", "COM40"]);
        _platform.Taken.UnionWith([40, 41, 42]);
        var editor = new EditorViewModel(_platform, [], null) { PortCount = 4 };
        Assert.Equal(["COM40", "COM41", "COM43", "COM44"], editor.Clients.Select(c => c.Port));
    }

    [AvaloniaFact]
    public async Task ChangingTheCount_AddsAndRemovesOnlyTheDifference()
    {
        var count = 3;
        var main = Create(e => Icom(e, count));
        await main.AddCommand.ExecuteAsync(null);
        _platform.Changes.Clear();
        count = 5;
        await main.EditAsync(main.Devices[0]);
        count = 2;
        await main.EditAsync(main.Devices[0]);
        Assert.Equal(["+COM23", "+COM24", "-COM22", "-COM23", "-COM24"], _platform.Changes);
        Assert.True(main.Devices.Single().IsRunning);
        await main.StopAllAsync();
    }

    [AvaloniaFact]
    public async Task DecliningPermission_ChangesNothing_AndKeepsSharing()
    {
        var count = 2;
        var main = Create(e => Icom(e, count));
        await main.AddCommand.ExecuteAsync(null);
        _platform.NextFailure = new OperationCanceledException();
        count = 4;
        await main.EditAsync(main.Devices[0]);
        Assert.Contains("administrator permission", main.Message);
        Assert.Equal(2, main.Devices.Single().Config.Clients.Count);
        Assert.True(main.Devices[0].IsRunning);
        Assert.Equal(2, new AppFiles(_folder).LoadConfig().Mappings.Single().Clients.Count);
        await main.StopAllAsync();
    }

    [AvaloniaFact]
    public async Task RemovingARadio_AsksFirst_AndRemovesItsPorts()
    {
        var main = Create(e => Icom(e, 2));
        await main.AddCommand.ExecuteAsync(null);
        var dialogs = (FakeDialogs)main.Dialogs!;
        dialogs.Answer = false;
        await main.RemoveAsync(main.Devices[0]);
        Assert.Single(main.Devices);
        dialogs.Answer = true;
        await main.RemoveAsync(main.Devices[0]);
        Assert.Empty(main.Devices);
        Assert.Empty(_platform.Virtual);
        Assert.Contains("COM20 and COM21", dialogs.Asked[0]);
    }

    [AvaloniaFact]
    public async Task LeftoverPorts_AreOfferedForRemoval_AndChosenOnesStay()
    {
        _platform.Virtual.AddRange(["COM40", "COM41", "COM42", "COM100", "COM50"]);
        var main = Create(e => Icom(e, 2));
        await main.AddCommand.ExecuteAsync(null);
        Assert.Contains("COM42, COM50 and COM100", main.UnusedPortsText);
        var dialogs = (FakeDialogs)main.Dialogs!;

        dialogs.Answer = false;
        await main.RemoveUnusedPortsCommand.ExecuteAsync(null);
        Assert.Equal(5, _platform.Virtual.Count);

        dialogs.Answer = true;
        _platform.NextFailure = new OperationCanceledException();
        await main.RemoveUnusedPortsCommand.ExecuteAsync(null);
        Assert.Contains("administrator permission", main.Message);
        Assert.NotNull(main.UnusedPortsText);

        _platform.NextFailure = null;
        await main.RemoveUnusedPortsCommand.ExecuteAsync(null);
        Assert.Equal(["COM40", "COM41"], _platform.Virtual);
        Assert.Null(main.UnusedPortsText);
        Assert.True(main.Devices[0].IsRunning);
        await main.StopAllAsync();
    }

    [AvaloniaFact]
    public async Task OpeningAFile_RemovesPortsTheOldRadiosUsed_AndAFailureKeepsThemSharing()
    {
        var count = 1;
        var main = Create(e => Icom(e, count));
        await main.AddCommand.ExecuteAsync(null);
        ((FakeDialogs)main.Dialogs!).File = Path.Combine(_folder, "copy.json");
        await main.ExportCommand.ExecuteAsync(null);
        count = 3;
        await main.EditAsync(main.Devices[0]);

        _platform.NextFailure = new OperationCanceledException();
        await main.ImportCommand.ExecuteAsync(null);
        Assert.Equal(3, main.Devices.Single().Config.Clients.Count);
        Assert.True(main.Devices[0].IsRunning);

        _platform.NextFailure = null;
        await main.ImportCommand.ExecuteAsync(null);
        Assert.Equal(["COM20"], _platform.Virtual);
        Assert.True(main.Devices.Single().IsRunning);
        await main.StopAllAsync();
    }

    [AvaloniaFact]
    public async Task ClosingTheWindow_IsExplainedOnce()
    {
        var main = Create();
        var dialogs = (FakeDialogs)main.Dialogs!;
        dialogs.Answer = false;
        Assert.False(await main.ConfirmHideAsync());
        dialogs.Answer = true;
        Assert.True(await main.ConfirmHideAsync());
        Assert.True(await Create().ConfirmHideAsync());
        Assert.True(await main.ConfirmHideAsync());
        Assert.Equal(2, dialogs.Asked.Count);
    }

    [AvaloniaFact]
    public async Task ARadioThatNeverAnswers_IsNotShownAsConnected()
    {
        var main = Create(e => Icom(e, 1));
        await main.AddCommand.ExecuteAsync(null);
        var device = main.Devices[0];
        Assert.True(await Until(() => { main.Refresh(); return device.State == "Port open" && device.Clients[0].State == "Free"; }));

        _platform.Radio.Silent = true;
        using var app = new TestClient(_platform.Ports["COM20"].OpenApp(), new FramingConfig());
        for (var i = 0; i < 3; i++)
            await app.App.WriteAsync(Frames.CiV(1, i));
        Assert.True(await Until(() => { main.Refresh(); return device.State == "No answer"; }));
        Assert.Equal(Health.Waiting, device.Health);
        Assert.Contains("COM7 is open, but nothing on it answers", device.Problem);

        _platform.Radio.Silent = false;
        await app.App.WriteAsync(Frames.CiV(1, 9));
        Assert.True(await Until(() => { main.Refresh(); return device.State == "Connected"; }));
        Assert.Null(device.Problem);
        await main.StopAllAsync();
    }

    [AvaloniaFact]
    public async Task AStoppedRadio_StaysStoppedNextTime()
    {
        var main = Create(e => Icom(e, 1));
        await main.AddCommand.ExecuteAsync(null);
        await main.Devices[0].StartStopCommand.ExecuteAsync(null);
        var again = Create();
        again.StartAll();
        Assert.False(again.Devices[0].IsRunning);
    }

    [AvaloniaFact]
    public void AnUnreadableFile_IsKept()
    {
        File.WriteAllText(Path.Combine(_folder, "config.json"), "{ broken");
        var main = Create();
        Assert.Contains("couldn't be read", main.Message);
        Assert.Contains(Directory.GetFiles(_folder), f => f.Contains("unreadable"));
    }

    [AvaloniaFact]
    public async Task ExportThenImport_GivesTheSameRadios()
    {
        var main = Create(e => Icom(e, 2));
        await main.AddCommand.ExecuteAsync(null);
        ((FakeDialogs)main.Dialogs!).File = Path.Combine(_folder, "copy.json");
        await main.ExportCommand.ExecuteAsync(null);
        await main.RemoveAsync(main.Devices[0]);
        await main.ImportCommand.ExecuteAsync(null);
        Assert.Null(main.Message);
        Assert.Equal(["COM20", "COM21"], _platform.Virtual);
        Assert.True(main.Devices.Single().IsRunning);
        await main.StopAllAsync();
    }

    [AvaloniaTheory]
    [InlineData("name", "Give the radio a name")]
    [InlineData("port", "Choose the port")]
    [InlineData("taken", "already belongs")]
    [InlineData("bad", "isn't a port name")]
    [InlineData("twice", "used twice")]
    [InlineData("count", "Choose 1 to 10")]
    public void TheEditor_ExplainsMistakes(string mistake, string expected)
    {
        var editor = new EditorViewModel(_platform, [], null);
        Icom(editor, 2);
        switch (mistake)
        {
            case "name": editor.Name = " "; break;
            case "port": editor.DevicePort = null; break;
            case "taken": editor.Clients[0].Port = "COM4"; break;
            case "bad": editor.Clients[0].Port = "COM999"; break;
            case "twice": editor.Clients[0].Port = "com21"; break;
            case "count": editor.PortCount = null; break;
        }
        editor.SaveCommand.Execute(null);
        Assert.Null(editor.Result);
        Assert.Contains(expected, editor.Problem);
    }

    [AvaloniaFact]
    public void TheEditor_KeepsSettingsItDoesNotShow()
    {
        var config = new MappingConfig
        {
            Name = "x", Device = new DeviceConfig { Port = "COM9", BaudRate = 31250, DataBits = 6, Parity = SerialParity.Mark },
            Framing = new FramingConfig { Type = FramingType.Delimiter, Delimiters = ["!", "?"], PartialTimeoutMs = 777 },
            Clients = [new ClientConfig { Port = "COM30", Echo = true, Lines = LinePolicy.Master }], ReconnectDelayMs = 1234, SuppressEcho = true,
        };
        var editor = new EditorViewModel(_platform, [], config);
        editor.SaveCommand.Execute(null);
        Assert.Null(editor.Problem);
        Assert.Equal(new SplitterConfig { Mappings = [config] }.ToJson(), new SplitterConfig { Mappings = [editor.Result!] }.ToJson());
    }

    [AvaloniaFact]
    public async Task TheWindows_ShowLiveStatusAndTraffic()
    {
        _platform.Virtual.AddRange(["COM40", "COM41", "COM42", "COM43", "COM44"]);
        var main = Create(e => Icom(e, 3));
        await main.AddCommand.ExecuteAsync(null);
        var window = new MainWindow { DataContext = main };
        window.Show();
        main.Monitor.IsRecording = true;
        Assert.True(await Until(() => { main.Refresh(); return main.Devices[0].Clients.All(c => c.State == "Free"); }));

        using var a = new TestClient(_platform.Ports["COM40"].OpenApp(), new FramingConfig());
        using var b = new TestClient(_platform.Ports["COM41"].OpenApp(), new FramingConfig());
        for (var i = 0; i < 12; i++)
        {
            foreach (var client in new[] { a, b })
            {
                await client.App.WriteAsync(Frames.CiV(1, i));
                Assert.Equal(Frames.CiVReply(Frames.CiV(1, i)), await client.ReadFrameAsync());
            }
        }
        Assert.True(await Until(() => { main.Refresh(); return main.Devices[0].Clients.Take(2).All(c => c.Sent == 12); }));
        Assert.Equal(["Program connected", "Program connected", "Free"], main.Devices[0].Clients.Select(c => c.State));
        Assert.Equal(48, main.Monitor.Lines.Count);
        Assert.All(main.Monitor.Lines.Chunk(2), pair => Assert.Equal(["to radio", "from radio"], pair.Select(l => l.Direction)));

        var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            for (var i = 0; i < 3; i++)
            {
                tabs.SelectedIndex = i;
                Capture(window, $"main-{i}-{theme}");
            }
        }
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;

        var editor = new EditorWindow { DataContext = new EditorViewModel(_platform, [], main.Devices[0].Config) };
        editor.Show();
        var count = editor.FindControl<NumericUpDown>("PortCountBox")!;
        Assert.Equal(3, count.Value);
        count.Value = 5; // Through the control, so its binding is tested too.
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(5, ((EditorViewModel)editor.DataContext!).Clients.Count);
        Capture(editor, "editor");
        editor.GetVisualDescendants().OfType<Expander>().First().IsExpanded = true;
        editor.Height = 1150;
        Capture(editor, "editor-more");
        var confirm = new ConfirmWindow("Remove?", "COM43 and COM44 will be removed from Windows. Programs set to use them will need another port.", "Remove");
        confirm.Show();
        Capture(confirm, "confirm");
        confirm.Close();
        editor.Close();
        await main.StopAllAsync();
        window.Close();
    }

    // Set VSM_SCREENSHOTS to a folder to keep the pictures.
    private static void Capture(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("VSM_SCREENSHOTS") is { } folder)
            frame.Save(Path.Combine(folder, name + ".png"));
    }
}
