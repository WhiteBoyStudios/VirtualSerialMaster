// SPDX-License-Identifier: Artistic-2.0
using Avalonia.Controls;

namespace VirtualSerialMaster.App.Views;

public sealed partial class ConfirmWindow : Window
{
    public ConfirmWindow() : this("", "", "") { }

    public ConfirmWindow(string title, string message, string confirm)
    {
        InitializeComponent();
        Title = title;
        Message.Text = message;
        Yes.Content = confirm;
        Yes.Click += (_, _) => Close(true);
        No.Click += (_, _) => Close(false);
    }
}
