// SPDX-License-Identifier: Artistic-2.0
using Avalonia;
using VirtualSerialMaster.App;
using VirtualSerialMaster.App.ViewModels;

namespace VirtualSerialMaster.Desktop;

internal static class Program
{
    private const string InstanceName = @"Local\VirtualSerialMaster.Show";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [PortChanger.Argument, var pipe, .. var changes])
            return PortChanger.RunHere(pipe, changes);

        // Two copies would fight over the same ports, so a second one just shows the first.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName, out var isFirst);
        if (!isFirst)
        {
            show.Set();
            return 0;
        }
        new Thread(() =>
        {
            while (show.WaitOne())
                App.App.ShowRunningWindow();
        }) { IsBackground = true }.Start();

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VirtualSerialMaster");
        App.App.CreateMain = () => new MainViewModel(new WindowsPlatform(), new AppFiles(folder));
        return AppBuilder.Configure<App.App>().UseWin32().UseSkia().LogToTrace().StartWithClassicDesktopLifetime(args);
    }
}
