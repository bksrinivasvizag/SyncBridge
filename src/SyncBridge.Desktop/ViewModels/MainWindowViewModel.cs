using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Core;
using SyncBridge.Core.Engine;
using SyncBridge.Core.Models;
using SyncBridge.Core.Rclone;
using SyncBridge.Desktop.Services;

namespace SyncBridge.Desktop.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly ConcurrentQueue<LogLine> _pendingLog = new();
    private readonly DispatcherTimer _uiTimer;

    public MainWindowViewModel(AppServices services)
    {
        Services = services;
        foreach (var job in services.Store.LoadJobs()) Jobs.Add(new JobViewModel(job, this));
        Jobs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoJobs));
        _selectedJob = Jobs.FirstOrDefault();
        _autoPaused = services.Settings.AutoSyncPaused;
        services.Log.LineWritten += line => _pendingLog.Enqueue(line);

        // Progress and log lines arrive from worker threads; apply them to the screen a few times a second.
        _uiTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Tick());
        _uiTimer.Start();
        _ = LoadAccountsAsync();
    }

    public AppServices Services { get; }
    public IDialogs? Dialogs { get; set; }
    public ObservableCollection<JobViewModel> Jobs { get; } = new();

    /// <summary>Cloud accounts, used to show friendly names such as "Google Drive (gdrive)".</summary>
    public IReadOnlyList<CloudAccount> Accounts { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private JobViewModel? _selectedJob;

    [ObservableProperty] private bool _autoPaused;
    [ObservableProperty] private string _trayStatus = "SyncBridge";

    public bool HasSelection => SelectedJob is not null;
    public bool HasNoJobs => Jobs.Count == 0;

    /// <summary>Raised when jobs are added, edited or removed (automatic sync rebuilds its watchers).</summary>
    public event Action? JobsChanged;

    partial void OnAutoPausedChanged(bool value)
    {
        Services.Settings.AutoSyncPaused = value;
        Services.SaveSettings();
    }

    private void Tick()
    {
        var byId = Jobs.ToDictionary(j => j.Model.Id);
        var count = 0;
        while (count++ < 2000 && _pendingLog.TryDequeue(out var line))
            if (byId.TryGetValue(line.JobId, out var vm)) vm.AddLog(line);

        var running = 0;
        foreach (var j in Jobs)
        {
            j.ApplyProgress();
            if (j.IsRunning) running++;
        }
        TrayStatus = running > 0 ? $"SyncBridge: {running} job{(running == 1 ? "" : "s")} running"
            : AutoPaused ? "SyncBridge: automatic sync paused" : "SyncBridge";
    }

    public async Task LoadAccountsAsync()
    {
        if (!Services.Rclone.IsAvailable) return;
        try
        {
            Accounts = await Services.Rclone.ListAccountsAsync(CancellationToken.None);
            foreach (var j in Jobs) j.Refresh();
        }
        catch (Exception) { /* shown as account names instead of friendly names */ }
    }

    public void SaveJobs()
    {
        Services.Store.SaveJobs(Jobs.Select(j => j.Model));
        BackUpAutomatically();
    }

    /// <summary>Result of the last automatic backup, shown in Settings.</summary>
    [ObservableProperty] private string _backupStatus = "";

    /// <summary>Saves a copy of the jobs in the backup folder if they changed (not for routine sync results).</summary>
    public void BackUpAutomatically()
    {
        var settings = Services.Settings;
        if (!settings.AutoBackup) { BackupStatus = "Automatic backup is off."; return; }
        try
        {
            var written = Core.Storage.JobsBackup.SaveAutomatic(settings.EffectiveBackupFolder, Jobs.Select(j => j.Model).ToList(), settings);
            if (written is not null) BackupStatus = $"Last backup: {DateTime.Now:d MMM HH:mm}, {Jobs.Count} job{(Jobs.Count == 1 ? "" : "s")}.";
            else if (string.IsNullOrEmpty(BackupStatus)) BackupStatus = "Backup is up to date.";
        }
        catch (Exception ex)
        {
            BackupStatus = "Could not save the automatic backup: " + ex.Message;
        }
    }

    /// <summary>Adds (or replaces) jobs from a backup after the person confirms, then saves.</summary>
    public async Task<bool> RestoreJobsAsync(Core.Storage.JobsBackupFile backup, string source)
    {
        if (Dialogs is null) return false;
        if (backup.Jobs.Count == 0)
        {
            await Dialogs.ConfirmAsync("Nothing to restore", "That backup has no jobs in it.", "OK", null);
            return false;
        }
        var names = string.Join("\n", backup.Jobs.Take(15).Select(j => "    • " + j.Name)) +
                    (backup.Jobs.Count > 15 ? $"\n    … and {backup.Jobs.Count - 15} more" : "");
        var when = backup.CreatedUtc == default ? "" : $" from {backup.CreatedUtc.ToLocalTime():d MMM yyyy HH:mm}";
        var from = string.IsNullOrEmpty(backup.Computer) || backup.Computer == "?" ? "" : $" (made on {backup.Computer})";
        var accounts = backup.CloudAccounts.Count == 0 ? "" :
            "\n\nSome jobs use cloud accounts: " + string.Join(", ", backup.CloudAccounts) +
            ". Sign-ins are not in backups; if they are missing on this computer, add them in Cloud accounts with the same names.";
        var ok = await Dialogs.ConfirmAsync("Restore jobs",
            $"Restore {backup.Jobs.Count} job{(backup.Jobs.Count == 1 ? "" : "s")}{when}{from}?\n\n{names}\n\n" +
            "Jobs you have now are kept; a job that is in the backup too is replaced by the backup's version." + accounts,
            "Restore", "Cancel");
        if (!ok) return false;

        var (merged, added, replaced) = Core.Storage.JobsBackup.Merge(Jobs.Select(j => j.Model), backup.Jobs);
        var selectedId = SelectedJob?.Model.Id;
        Jobs.Clear();
        foreach (var job in merged) Jobs.Add(new JobViewModel(job, this));
        SelectedJob = Jobs.FirstOrDefault(j => j.Model.Id == selectedId) ?? Jobs.FirstOrDefault();
        SaveJobs();
        JobsChanged?.Invoke();
        await LoadAccountsAsync();
        await Dialogs.ConfirmAsync("Jobs restored",
            $"Restored from {Path.GetFileName(source)}: {added} added, {replaced} replaced.\n\n" +
            "The first sync of a restored job works like a first sync: it copies what is missing and deletes nothing.",
            "OK", null);
        return true;
    }

    private bool _restoreOffered;

    /// <summary>On a new installation with no jobs, offers to restore the newest automatic backup (once).</summary>
    public async Task OfferRestoreIfEmptyAsync()
    {
        if (_restoreOffered || Jobs.Count > 0 || Dialogs is null) return;
        _restoreOffered = true;
        var found = Core.Storage.JobsBackup.FindLatest(Services.Settings.EffectiveBackupFolder);
        if (found is null) return;
        var (path, backup) = found.Value;
        if (Services.Settings.DismissedRestoreUtc == backup.CreatedUtc) return;
        if (!await RestoreJobsAsync(backup, path))
        {
            Services.Settings.DismissedRestoreUtc = backup.CreatedUtc;
            Services.SaveSettings();
        }
    }

    // ------------------------------------------------------------------ job management

    [RelayCommand]
    private async Task NewJob()
    {
        if (Dialogs is null) return;
        var job = new SyncJob();
        var editor = new JobEditorViewModel(this, job, isNew: true);
        if (!await Dialogs.EditJobAsync(editor)) return;
        editor.ApplyTo(job);
        var vm = new JobViewModel(job, this);
        Jobs.Add(vm);
        SelectedJob = vm;
        SaveJobs();
        JobsChanged?.Invoke();
    }

    public async Task EditJobAsync(JobViewModel vm)
    {
        if (Dialogs is null || vm.IsBusy) return;
        var editor = new JobEditorViewModel(this, vm.Model, isNew: false);
        if (!await Dialogs.EditJobAsync(editor)) return;
        var before = (vm.Model.Left, vm.Model.Right, vm.Model.Mode);
        editor.ApplyTo(vm.Model);
        if (before != (vm.Model.Left, vm.Model.Right, vm.Model.Mode))
        {
            // New places or a new mode: start fresh, so nothing is deleted based on the old pairing.
            Services.States.Delete(vm.Model.Id);
            vm.ClearPlan();
        }
        vm.Refresh();
        SaveJobs();
        JobsChanged?.Invoke();
    }

    public async Task DeleteJobAsync(JobViewModel vm)
    {
        if (Dialogs is null || vm.IsBusy) return;
        var ok = await Dialogs.ConfirmAsync("Delete job",
            $"Delete the job “{vm.Name}”?\n\nOnly the job is removed. No files are deleted from either side.", "Delete job");
        if (!ok) return;
        var index = Jobs.IndexOf(vm);
        Jobs.Remove(vm);
        Services.States.Delete(vm.Model.Id);
        SelectedJob = Jobs.Count == 0 ? null : Jobs[Math.Clamp(index, 0, Jobs.Count - 1)];
        SaveJobs();
        JobsChanged?.Invoke();
    }

    /// <summary>Adds skip rules to a job (after the person confirms them), saves it and refreshes the preview.</summary>
    public async Task AddExcludesAsync(JobViewModel vm, IEnumerable<string> rules, string what)
    {
        if (Dialogs is null || vm.IsBusy) return;
        var existing = new HashSet<string>(vm.Model.Excludes.Select(r => r.Trim()), StringComparer.OrdinalIgnoreCase);
        var add = rules.Select(r => r.Trim()).Where(r => r.Length > 0 && !existing.Contains(r))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (add.Count == 0)
        {
            await Dialogs.ConfirmAsync("Already skipped", "The job already skips these.", "OK", null);
            return;
        }
        var shown = string.Join("\n", add.Take(12).Select(r => "    " + r)) + (add.Count > 12 ? $"\n    … and {add.Count - 12} more" : "");
        var ok = await Dialogs.ConfirmAsync("Always skip these?",
            $"From now on “{vm.Name}” will leave out {what}:\n\n{shown}\n\n" +
            "Nothing is deleted. Files already copied stay where they are. You can remove these rules later under Edit.",
            "Always skip", "Cancel");
        if (!ok) return;
        vm.Model.Excludes.AddRange(add);
        vm.Refresh();
        SaveJobs();
        JobsChanged?.Invoke();
        await RunAsync(vm, analyzeOnly: true, autoReason: null);
    }

    [RelayCommand]
    private void SyncAll()
    {
        foreach (var j in Jobs.ToList()) _ = RunAsync(j, analyzeOnly: false, autoReason: null);
    }

    /// <summary>Runs every job without asking questions (used from the tray menu).</summary>
    public void SyncAllUnattended()
    {
        foreach (var j in Jobs.ToList()) _ = RunAsync(j, analyzeOnly: false, autoReason: "tray menu");
    }

    [RelayCommand]
    private async Task OpenCloudAccounts()
    {
        if (Dialogs is null) return;
        await Dialogs.ShowCloudAccountsAsync(new CloudAccountsViewModel(Services));
        await LoadAccountsAsync();
    }

    [RelayCommand]
    private async Task OpenSettings()
    {
        if (Dialogs is null) return;
        await Dialogs.ShowSettingsAsync(new SettingsViewModel(this));
    }

    [RelayCommand]
    private void OpenLogs()
    {
        Directory.CreateDirectory(Services.Paths.LogDir);
        Platform.Open(Services.Paths.LogDir);
    }

    // ------------------------------------------------------------------ running

    /// <summary>
    /// Analyzes or syncs a job. Jobs run one at a time; later requests wait their turn.
    /// <paramref name="autoReason"/> is set for automatic runs, which never ask questions.
    /// </summary>
    public async Task RunAsync(JobViewModel? vm, bool analyzeOnly, string? autoReason)
    {
        if (vm is null || vm.IsBusy) return;
        using var cts = new CancellationTokenSource();
        vm.BeginWaiting(cts, autoReason);
        try
        {
            await _runGate.WaitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            vm.EndRun("Cancelled before it started.", ok: null);
            return;
        }

        try
        {
            vm.BeginRunning(analyzeOnly);
            var job = vm.Model;
            if (analyzeOnly)
            {
                var (plan, _) = await Task.Run(() => Services.Runner.AnalyzeAsync(job, vm.ProgressSink, cts.Token));
                vm.ShowPlan(plan, executed: false);
                vm.EndRun(plan.SafetyWarning is null ? $"Preview: {plan.Summary()}" : $"Preview: {plan.Summary()}  ⚠ {plan.SafetyWarning}",
                    ok: plan.SafetyWarning is null ? true : null);
            }
            else
            {
                Func<SyncPlan, Task<bool>>? confirm = autoReason is null ? ConfirmSafetyAsync : null;
                var skip = new HashSet<string>(vm.SkipThisRun, PathKey.Comparer);
                var result = await Task.Run(() => Services.Runner.SyncAsync(job, confirm, vm.ProgressSink, cts.Token, skip));
                // "Skip this time" applies to one run: forget the choices once a run has gone through.
                if (!result.Cancelled && result.Plan is not null && (result.Ok || result.Copied + result.Deleted > 0)) vm.SkipThisRun.Clear();
                if (result.Plan is not null) vm.ShowPlan(result.Plan, executed: result.Ok || result.Copied + result.Deleted > 0);
                vm.EndRun(result.Message, result.Cancelled ? null : result.Ok);
                SaveJobs();
            }
        }
        catch (OperationCanceledException)
        {
            vm.EndRun("Stopped.", ok: null);
        }
        catch (Exception ex)
        {
            vm.EndRun(ex.Message, ok: false);
            Services.Log.Write(vm.Model, LogLevel.Error, ex.Message);
        }
        finally
        {
            _runGate.Release();
        }
    }

    private Task<bool> ConfirmSafetyAsync(SyncPlan plan) =>
        Dispatcher.UIThread.InvokeAsync(() => Dialogs?.ConfirmAsync(
            "Many files would be deleted",
            $"{plan.SafetyWarning}\n\nThis can happen when a drive is not connected properly or a folder was moved.\n\n" +
            (plan.Job.KeepHistory
                ? $"Deleted files are kept in the .syncdata/history folder for {plan.Job.HistoryDays} days."
                : "History is turned off for this job, so deleted files cannot be recovered by SyncBridge.") +
            "\n\nContinue and delete them?",
            "Delete them", "Cancel") ?? Task.FromResult(false));

    public void CancelAll()
    {
        foreach (var j in Jobs) j.Cancel();
    }
}
