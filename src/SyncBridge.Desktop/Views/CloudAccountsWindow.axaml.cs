using Avalonia.Controls;
using Avalonia.Interactivity;
using SyncBridge.Desktop.ViewModels;

namespace SyncBridge.Desktop.Views;

public partial class CloudAccountsWindow : Window
{
    public CloudAccountsWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is CloudAccountsViewModel vm) vm.Pickers = new WindowPickers(this);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
