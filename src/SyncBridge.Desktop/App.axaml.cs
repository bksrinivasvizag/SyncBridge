using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using SyncBridge.Desktop.Services;
using SyncBridge.Desktop.ViewModels;
using SyncBridge.Desktop.Views;

namespace SyncBridge.Desktop;

public partial class App : Application
{
    private AppServices? _services;
    private MainWindowViewModel? _main;
    private MainWindow? _window;
    private AutoSyncService? _auto;
    private TrayIcon? _tray;
    private NativeMenuItem? _pauseItem;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private bool _quitting;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            _services = new AppServices();
            _main = new MainWindowViewModel(_services);
            _window = new MainWindow { DataContext = _main };
            _window.QuitRequested += Quit;

            var startHidden = desktop.Args?.Contains("--minimized") == true;
            if (!startHidden)
            {
                desktop.MainWindow = _window;
                _window.Show();
            }

            _auto = new AutoSyncService(_main);
            CreateTray();
            SingleInstance.ShowRequested += () => Dispatcher.UIThread.Post(ShowWindow);
            SingleInstance.QuitRequested += () => Dispatcher.UIThread.Post(Quit);
            // Cmd+Q on macOS, and signing out or shutting down on either system, arrive here.
            // Never cancel it: that would block the log-out. Tidy up quickly and let it go ahead.
            desktop.ShutdownRequested += (_, _) => PrepareForExit();
            desktop.Exit += (_, _) => PrepareForExit();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void CreateTray()
    {
        if (_main is null) return;
        var open = new NativeMenuItem("Open SyncBridge");
        open.Click += (_, _) => ShowWindow();
        var syncAll = new NativeMenuItem("Sync all jobs now");
        syncAll.Click += (_, _) => _main.SyncAllUnattended();
        _pauseItem = new NativeMenuItem("Pause automatic sync")
        {
            ToggleType = NativeMenuItemToggleType.CheckBox,
            IsChecked = _main.AutoPaused,
        };
        _pauseItem.Click += (_, _) => _main.AutoPaused = !_main.AutoPaused;
        var quit = new NativeMenuItem("Quit SyncBridge");
        quit.Click += (_, _) => Quit();

        var menu = new NativeMenu();
        menu.Items.Add(open);
        menu.Items.Add(syncAll);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(quit);

        _tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SyncBridge/Assets/syncbridge.ico"))),
            ToolTipText = "SyncBridge",
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(this, new TrayIcons { _tray });

        _main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.TrayStatus)) _tray.ToolTipText = _main.TrayStatus;
            if (e.PropertyName == nameof(MainWindowViewModel.AutoPaused)) _pauseItem.IsChecked = _main.AutoPaused;
        };
    }

    private void ShowWindow()
    {
        if (_window is null || _desktop is null) return;
        _desktop.MainWindow ??= _window;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>Quit chosen in the tray menu, from the window, or asked for by "SyncBridge --quit".</summary>
    private void Quit()
    {
        PrepareForExit();
        _window?.Close();
        _desktop?.Shutdown();
    }

    /// <summary>Stops running jobs and rclone. Safe to call more than once; takes at most a few seconds.</summary>
    private void PrepareForExit()
    {
        if (_quitting) return;
        _quitting = true;
        if (_window is not null) _window.AllowClose = true; // otherwise closing the window would hide it and cancel the exit
        _main?.CancelAll();
        _auto?.Dispose();
        if (_tray is not null) _tray.IsVisible = false;
        try
        {
            // Run on a worker thread: waiting here on the UI thread for UI-thread work would deadlock.
            if (_services is not null) Task.Run(() => _services.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception) { /* exiting anyway */ }
    }
}
