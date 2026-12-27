// SPDX-License-Identifier: Artistic-2.0
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using VirtualSerialMaster.App.ViewModels;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.App.Views;

public sealed partial class MainWindow : Window, IDialogs
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel main)
                main.Dialogs = this;
        };
        _timer.Tick += (_, _) =>
        {
            if (DataContext is not MainViewModel main)
                return;
            // Follow new lines only if the user is already at the end, so scrolling back stays put.
            var scroll = TrafficList.Scroll;
            var atEnd = scroll == null || scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 30;
            var before = main.Monitor.Lines.Count;
            main.Refresh();
            if (atEnd && main.Monitor.IsRecording && main.Monitor.Lines.Count > 0 && (main.Monitor.Lines.Count != before || before == MonitorViewModel.MaxLines))
                TrafficList.ScrollIntoView(main.Monitor.Lines.Count - 1);
        };
        _timer.Start();
    }

    public async Task<MappingConfig?> EditAsync(EditorViewModel editor)
    {
        await new EditorWindow { DataContext = editor }.ShowDialog(this);
        return editor.Result;
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirm) => new ConfirmWindow(title, message, confirm).ShowDialog<bool>(this);

    private static readonly FilePickerFileType Json = new("Radio configuration") { Patterns = ["*.json"] };

    public async Task<string?> PickFileToOpenAsync() =>
        (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open a radio configuration", FileTypeFilter = [Json] })).FirstOrDefault()?.TryGetLocalPath();

    public async Task<string?> PickFileToSaveAsync() =>
        (await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save a copy", SuggestedFileName = "radios.json", DefaultExtension = "json", FileTypeChoices = [Json] }))?.TryGetLocalPath();
}
