// SPDX-License-Identifier: Artistic-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using VirtualSerialMaster.App.ViewModels;
using VirtualSerialMaster.App.Views;

namespace VirtualSerialMaster.App;

public sealed class App : Application
{
    private MainWindow? _window;
    private bool _exiting;

    /// <summary>Set by the program before the app starts.</summary>
    public static Func<MainViewModel>? CreateMain { get; set; }

    /// <summary>Another copy was started: show this one instead.</summary>
    public static void ShowRunningWindow() => Dispatcher.UIThread.Post(() => (Current as App)?.ShowWindow());

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && CreateMain != null)
        {
            var main = CreateMain();
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _window = new MainWindow { DataContext = main };
            _window.Closing += (_, e) =>
            {
                if (_exiting || e.CloseReason == WindowCloseReason.OSShutdown)
                    return;
                e.Cancel = true;
                if (main.CloseToTray)
                    _ = HideAsync(main);
                else
                    _ = ExitAsync(desktop, main);
            };
            AddTrayIcon(desktop, main);
            main.StartAll();
            var minimized = desktop.Args?.Contains("--minimized") == true || main.StartMinimized;
            if (!minimized)
                _window.Show();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void AddTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel main)
    {
        var open = new NativeMenuItem("Open");
        open.Click += (_, _) => ShowWindow();
        var exit = new NativeMenuItem("Exit and stop sharing");
        exit.Click += (_, _) => _ = ExitAsync(desktop, main);
        var tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://VirtualSerialMaster.App/Assets/icon.ico"))),
            Menu = new NativeMenu { open, new NativeMenuItemSeparator(), exit },
        };
        tray.Bind(TrayIcon.ToolTipTextProperty, new Binding(nameof(MainViewModel.TrayText)) { Source = main });
        tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(this, [tray]);
    }

    private async Task HideAsync(MainViewModel main)
    {
        if (await main.ConfirmHideAsync() && !_exiting)
            _window?.Hide();
    }

    private void ShowWindow()
    {
        if (_window == null || _exiting)
            return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private async Task ExitAsync(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel main)
    {
        if (_exiting)
            return;
        _exiting = true;
        _window?.Hide();
        // Bounded, so a driver that hangs can't keep the program from closing.
        await Task.WhenAny(main.StopAllAsync(), Task.Delay(TimeSpan.FromSeconds(8)));
        desktop.Shutdown();
    }
}
