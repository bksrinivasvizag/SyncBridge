using Avalonia.Controls;
using SyncBridge.Desktop.ViewModels;

namespace SyncBridge.Desktop.Views;

public partial class MainWindow : Window, IDialogs
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Set when the app is quitting; otherwise closing the window hides it to the tray.</summary>
    public bool AllowClose { get; set; }

    public event Action? QuitRequested;

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm) vm.Dialogs = this;
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // A new installation with no jobs: offer the latest automatic backup.
        if (Vm is { } vm) await vm.OfferRestoreIfEmptyAsync();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            if (Vm?.Services.Settings.CloseToTray == true) Hide();
            else QuitRequested?.Invoke();
        }
        base.OnClosing(e);
    }

    public async Task<bool> EditJobAsync(JobEditorViewModel editor)
    {
        var window = new JobEditorWindow { DataContext = editor };
        return await window.ShowDialog<bool>(this);
    }

    public Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? cancelText = "Cancel") =>
        MessageDialog.ShowAsync(this, title, message, okText, cancelText);

    public async Task ShowCloudAccountsAsync(CloudAccountsViewModel accounts)
    {
        var window = new CloudAccountsWindow { DataContext = accounts };
        await window.ShowDialog(this);
    }

    public async Task ShowSettingsAsync(SettingsViewModel settings)
    {
        var window = new SettingsWindow { DataContext = settings };
        await window.ShowDialog(this);
    }
}
