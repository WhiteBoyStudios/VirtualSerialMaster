// SPDX-License-Identifier: Artistic-2.0
using Avalonia.Controls;
using VirtualSerialMaster.App.ViewModels;

namespace VirtualSerialMaster.App.Views;

public sealed partial class EditorWindow : Window
{
    public EditorWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is EditorViewModel editor)
                editor.CloseRequested += Close;
        };
        Opened += (_, _) => NameBox.Focus();
    }
}
