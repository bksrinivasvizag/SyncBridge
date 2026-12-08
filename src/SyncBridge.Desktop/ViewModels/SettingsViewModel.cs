using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Core.Storage;
using SyncBridge.Desktop.Services;

namespace SyncBridge.Desktop.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public SettingsViewModel(MainWindowViewModel main)
    {
        _main = main;
        _startWithSystem = StartupManager.IsSupported && StartupManager.IsEnabled();
        _closeToTray = main.Services.Settings.CloseToTray;
        _logDays = main.Services.Settings.LogDays;
        _autoBackup = main.Services.Settings.AutoBackup;
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.BackupStatus)) OnPropertyChanged(nameof(BackupStatus));
        };
        if (string.IsNullOrEmpty(main.BackupStatus)) main.BackUpAutomatically();
    }

    public IPickers? Pickers { get; set; }

    public bool StartupSupported => StartupManager.IsSupported;
    public string StartupLabel => $"Start SyncBridge when I sign in to {Platform.SystemName} (in the background)";
    public string DataFolder => _main.Services.Paths.DataDir;
    public string? Error { get; private set; }

    [ObservableProperty] private bool _startWithSystem;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private decimal? _logDays;

    public bool AutoPaused
    {
        get => _main.AutoPaused;
        set
        {
            _main.AutoPaused = value;
            OnPropertyChanged();
        }
    }

    partial void OnStartWithSystemChanged(bool value)
    {
        try
        {
            StartupManager.SetEnabled(value);
            Error = null;
        }
        catch (Exception ex)
        {
            Error = "Could not change the start-up setting: " + ex.Message;
        }
        OnPropertyChanged(nameof(Error));
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        _main.Services.Settings.CloseToTray = value;
        _main.Services.SaveSettings();
    }

    partial void OnLogDaysChanged(decimal? value)
    {
        _main.Services.Settings.LogDays = (int)Math.Clamp(value ?? 30, 1, 3650);
        _main.Services.SaveSettings();
    }

    [RelayCommand]
    private void OpenDataFolder() => Platform.Open(DataFolder);

    // ------------------------------------------------------------------ jobs backup

    [ObservableProperty] private bool _autoBackup;
    [ObservableProperty] private string? _backupMessage;

    public string BackupFolder => _main.Services.Settings.EffectiveBackupFolder;
    public string BackupStatus => _main.BackupStatus;

    partial void OnAutoBackupChanged(bool value)
    {
        _main.Services.Settings.AutoBackup = value;
        _main.Services.SaveSettings();
        _main.BackUpAutomatically();
    }

    [RelayCommand]
    private async Task ChangeBackupFolder()
    {
        if (Pickers is null) return;
        var folder = await Pickers.PickFolderAsync("Choose where to keep automatic backups of your jobs", BackupFolder);
        if (folder is null) return;
        _main.Services.Settings.BackupFolder = folder;
        _main.Services.SaveSettings();
        OnPropertyChanged(nameof(BackupFolder));
        _main.BackupStatus = "";
        _main.BackUpAutomatically();
        BackupMessage = "Automatic backups now go to " + folder;
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        Directory.CreateDirectory(BackupFolder);
        Platform.Open(BackupFolder);
    }

    [RelayCommand]
    private async Task BackupNow()
    {
        if (Pickers is null) return;
        var path = await Pickers.PickSaveFileAsync("Save a backup of your jobs", JobsBackup.SuggestedFileName, BackupFolder);
        if (path is null) return;
        try
        {
            JobsBackup.Save(path, JobsBackup.Create(_main.Jobs.Select(j => j.Model), _main.Services.Settings));
            BackupMessage = $"Saved {_main.Jobs.Count} job{(_main.Jobs.Count == 1 ? "" : "s")} to {path}";
        }
        catch (Exception ex)
        {
            BackupMessage = "Could not save the backup: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task Restore()
    {
        if (Pickers is null) return;
        var path = await Pickers.PickFileAsync("Choose a SyncBridge backup to restore", BackupFolder);
        if (path is null) return;
        JobsBackupFile backup;
        try
        {
            backup = JobsBackup.Read(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            BackupMessage = ex.Message;
            return;
        }
        if (await _main.RestoreJobsAsync(backup, path)) BackupMessage = "Jobs restored from " + Path.GetFileName(path);
    }
}
