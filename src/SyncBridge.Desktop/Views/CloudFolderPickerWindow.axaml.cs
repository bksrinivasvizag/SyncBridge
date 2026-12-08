using Avalonia.Controls;
using Avalonia.Input;
using SyncBridge.Desktop.ViewModels;

namespace SyncBridge.Desktop.Views;

public partial class CloudFolderPickerWindow : Window
{
    public CloudFolderPickerWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is CloudFolderPickerViewModel vm) vm.CloseRequested += path => Close(path);
    }

    private void OnFolderDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is CloudFolderPickerViewModel { SelectedFolder: { } folder } vm)
            vm.OpenCommand.Execute(folder);
    }
}
