using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace SyncBridge.Desktop.Views;

/// <summary>A simple message box with one or two buttons.</summary>
public sealed class MessageDialog : Window
{
    private MessageDialog(string title, string message, string okText, string? cancelText)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var ok = new Button { Content = okText, IsDefault = true, Classes = { "accent" }, MinWidth = 90 };
        ok.Click += (_, _) => Close(true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (cancelText is not null)
        {
            var cancel = new Button { Content = cancelText, IsCancel = true, MinWidth = 90 };
            cancel.Click += (_, _) => Close(false);
            buttons.Children.Add(cancel);
        }
        buttons.Children.Add(ok);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = title, FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                buttons,
            },
        };
    }

    public static async Task<bool> ShowAsync(Window owner, string title, string message, string okText, string? cancelText)
    {
        var dialog = new MessageDialog(title, message, okText, cancelText);
        return await dialog.ShowDialog<bool>(owner);
    }
}
