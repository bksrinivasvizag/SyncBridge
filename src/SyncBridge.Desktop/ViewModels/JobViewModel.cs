using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Core;
using SyncBridge.Core.Engine;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;

namespace SyncBridge.Desktop.ViewModels;

/// <summary>Receives progress from the worker thread; the screen reads the latest value a few times a second.</summary>
public sealed class ProgressSink : IProgress<SyncProgress>
{
    private SyncProgress? _latest;
    public void Report(SyncProgress value) => Volatile.Write(ref _latest, value);
    public SyncProgress? Take() => Interlocked.Exchange(ref _latest, null);
}

public partial class JobViewModel : ObservableObject
{
    private const int MaxLogLines = 1000;
    private const int MaxChangeRows = 20000;
    private readonly MainWindowViewModel _owner;
    private CancellationTokenSource? _cts;

    public JobViewModel(SyncJob model, MainWindowViewModel owner)
    {
        Model = model;
        _owner = owner;
        ChangeSelection.SelectionChanged += (_, _) => OnSelectionChanged();
        SetIdleStatus();
    }

    public SyncJob Model { get; }
    public ProgressSink ProgressSink { get; } = new();
    public ObservableCollection<ChangeItemViewModel> Changes { get; } = new();

    /// <summary>Selected rows in the Changes list (several can be selected with Ctrl or Shift).</summary>
    public Avalonia.Controls.Selection.SelectionModel<ChangeItemViewModel> ChangeSelection { get; } = new() { SingleSelect = false };

    /// <summary>Files the person chose to leave out of the next run ("Skip this time").</summary>
    public HashSet<string> SkipThisRun { get; } = new(PathKey.Comparer);
    public ObservableCollection<LogItemViewModel> LogLines { get; } = new();

    /// <summary>When the last run finished (automatic sync ignores file events caused by its own copies).</summary>
    public DateTime LastFinishedUtc { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(SyncCommand), nameof(EditCommand), nameof(DeleteCommand), nameof(StopCommand))]
    private bool _isBusy;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private IBrush _statusBrush = StatusBrushes.Idle;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _progressIndeterminate;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _changesTitle = "Changes";
    [ObservableProperty] private string _planSummary = "Press Analyze to preview what a sync would do, without changing anything.";
    [ObservableProperty] private string? _safetyWarning;

    public string Name => Model.Name;

    public string ModeText => Model.Mode switch
    {
        SyncMode.TwoWay => "Two-way sync",
        SyncMode.Mirror => "Mirror (exact copy)",
        _ => "Backup",
    };

    public string ModeGlyph => Model.Mode == SyncMode.TwoWay ? "⇄" : "→";
    public string LeftCaption => Model.Mode == SyncMode.TwoWay ? "LEFT" : "FROM";
    public string RightCaption => Model.Mode == SyncMode.TwoWay ? "RIGHT" : "TO";
    public string LeftDisplay => Describe(Model.Left);
    public string RightDisplay => Describe(Model.Right);
    public string LeftKind => KindText(Model.Left);
    public string RightKind => KindText(Model.Right);
    public bool HasChanges => Changes.Count > 0;

    public string ModeExplanation => Model.Mode switch
    {
        SyncMode.TwoWay => "New, changed and deleted files are copied both ways.",
        SyncMode.Mirror => "The destination is made an exact copy. Extra files there are removed.",
        _ => "New and changed files are copied. Nothing is deleted at the destination.",
    };

    public string AutoText
    {
        get
        {
            var parts = new List<string>();
            if (Model.AutoOnChange) parts.Add("when files change");
            if (Model.AutoEveryMinutes > 0) parts.Add(Model.AutoEveryMinutes % 60 == 0 ? $"every {Model.AutoEveryMinutes / 60} h" : $"every {Model.AutoEveryMinutes} min");
            if (Model.AutoOnDriveConnect) parts.Add("when the drive is plugged in");
            if (Model.AutoOnStartup) parts.Add("at start-up");
            return parts.Count == 0 ? "Runs only when you press Sync" : "Runs automatically " + string.Join(", ", parts);
        }
    }

    public string HistoryText => Model.KeepHistory
        ? $"Deleted and replaced files are kept for {Model.HistoryDays} days in .syncdata/history"
        : "History is off: deleted and replaced files are not kept";

    public string ExcludeText
    {
        get
        {
            var rules = Model.Excludes.Where(r => !string.IsNullOrWhiteSpace(r) && !r.TrimStart().StartsWith('#')).ToList();
            var own = rules.Where(r => !Core.Filters.FilterSet.DefaultExcludes.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
            if (rules.Count == 0) return "Skips nothing";
            var sample = string.Join(", ", (own.Count > 0 ? own : rules).Take(3));
            return $"Skips {rules.Count} rule{(rules.Count == 1 ? "" : "s")}: {sample}{(rules.Count > 3 ? ", …" : "")}";
        }
    }

    private string Describe(string location) =>
        string.IsNullOrWhiteSpace(location) ? "(not set)" : LocationSpec.Parse(location).Describe(_owner.Accounts);

    private static string KindText(string location) => LocationSpec.Parse(location).Kind switch
    {
        LocationKind.ExternalDrive => "External drive",
        LocationKind.Cloud => "Cloud",
        _ => "Folder",
    };

    public void Refresh()
    {
        foreach (var p in new[]
                 {
                     nameof(Name), nameof(ModeText), nameof(ModeGlyph), nameof(LeftCaption), nameof(RightCaption),
                     nameof(LeftDisplay), nameof(RightDisplay), nameof(LeftKind), nameof(RightKind), nameof(AutoText),
                     nameof(HistoryText), nameof(ModeExplanation), nameof(ExcludeText),
                 })
            OnPropertyChanged(p);
        if (!IsBusy) SetIdleStatus();
    }

    // ------------------------------------------------------------------ commands

    private bool CanStart() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Analyze() => _owner.RunAsync(this, analyzeOnly: true, autoReason: null);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Sync() => _owner.RunAsync(this, analyzeOnly: false, autoReason: null);

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Stop() => Cancel();

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Edit() => _owner.EditJobAsync(this);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task Delete() => _owner.DeleteJobAsync(this);

    [RelayCommand]
    private void ClearLog() => LogLines.Clear();

    public void Cancel() => _cts?.Cancel();

    // ------------------------------------------------------------------ skip and exclude (Changes list)

    private IReadOnlyList<ChangeItemViewModel> Selected => ChangeSelection.SelectedItems.OfType<ChangeItemViewModel>().ToList();

    private bool HasSelection() => !IsBusy && ChangeSelection.SelectedItems.Count > 0;

    public string SkipButtonText => Selected.Count > 0 && Selected.All(c => c.IsSkipped) ? "Don't skip" : "Skip this time";

    private void OnSelectionChanged()
    {
        SkipSelectedCommand.NotifyCanExecuteChanged();
        ExcludeFilesCommand.NotifyCanExecuteChanged();
        ExcludeFoldersCommand.NotifyCanExecuteChanged();
        ExcludeTypesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SkipButtonText));
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnSelectionChanged();
        ExcludeTickedCommand.NotifyCanExecuteChanged();
        SkipTickedCommand.NotifyCanExecuteChanged();
        ClearTicksCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Leaves the selected files out of the next run only (or puts them back).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void SkipSelected()
    {
        var items = Selected;
        var unskip = items.All(c => c.IsSkipped);
        foreach (var c in items)
        {
            c.IsSkipped = !unskip;
            if (unskip) SkipThisRun.Remove(c.Key); else SkipThisRun.Add(c.Key);
        }
        OnPropertyChanged(nameof(SkipButtonText));
        ChangeTreeNode.MarkSkipped(TreeRoots, SkipThisRun);
        UpdateSkipNote();
    }

    [RelayCommand]
    private void ClearSkips()
    {
        SkipThisRun.Clear();
        foreach (var c in Changes) c.IsSkipped = false;
        ChangeTreeNode.MarkSkipped(TreeRoots, SkipThisRun);
        UpdateSkipNote();
    }

    // ------------------------------------------------------------------ folder view

    private SyncPlan? _plan;

    public ObservableCollection<ChangeTreeNode> TreeRoots { get; } = new();

    /// <summary>Folder view (every file and folder) or plain list of changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    private bool _isTreeView = true;

    public bool IsListView
    {
        get => !IsTreeView;
        set => IsTreeView = !value;
    }

    [ObservableProperty] private bool _treeChangesOnly;
    [ObservableProperty] private string _treeTotals = "";
    [ObservableProperty] private string _tickSummary = "Tick folders or files, then choose what to do with them.";

    partial void OnTreeChangesOnlyChanged(bool value) => RebuildTree();

    private void RebuildTree()
    {
        TreeRoots.Clear();
        if (_plan is null)
        {
            TreeTotals = "";
            OnTicksChanged();
            return;
        }
        var root = FolderTree.Build(_plan);
        foreach (var node in ChangeTreeNode.CreateRoots(root, TreeChangesOnly, OnTicksChanged)) TreeRoots.Add(node);
        // With only a few changes, open the folders that hold them.
        if (root.Changes is > 0 and <= 100)
            foreach (var n in TreeRoots) n.ExpandToChanges();
        ChangeTreeNode.MarkSkipped(TreeRoots, SkipThisRun);

        var excluded = _plan.LeftExcluded + _plan.RightExcluded;
        TreeTotals = $"Total: {root.TotalFiles:N0} file{(root.TotalFiles == 1 ? "" : "s")} in {root.TotalFolders:N0} folder{(root.TotalFolders == 1 ? "" : "s")}" +
                     (root.TotalBytes > 0 ? $" ({Format.Bytes(root.TotalBytes)})" : "") +
                     $"  ·  left {_plan.LeftFileCount:N0}, right {_plan.RightFileCount:N0}" +
                     $"  ·  {root.Changes:N0} change{(root.Changes == 1 ? "" : "s")}" +
                     (excluded > 0 ? $"  ·  {excluded:N0} excluded by rules" : "");
        OnTicksChanged();
    }

    private void OnTicksChanged()
    {
        var ticked = ChangeTreeNode.Ticked(TreeRoots);
        var folders = ticked.Count(n => n.IsFolder);
        var files = ticked.Count - folders;
        TickSummary = ticked.Count == 0
            ? "Tick folders or files, then choose what to do with them."
            : $"Ticked: {(folders > 0 ? $"{folders} folder{(folders == 1 ? "" : "s")}" : "")}{(folders > 0 && files > 0 ? " and " : "")}" +
              $"{(files > 0 ? $"{files} file{(files == 1 ? "" : "s")}" : "")}";
        ExcludeTickedCommand.NotifyCanExecuteChanged();
        SkipTickedCommand.NotifyCanExecuteChanged();
        ClearTicksCommand.NotifyCanExecuteChanged();
    }

    private bool HasTicks() => !IsBusy && ChangeTreeNode.Ticked(TreeRoots).Count > 0;

    /// <summary>Always skip the ticked folders and files.</summary>
    [RelayCommand(CanExecute = nameof(HasTicks))]
    private Task ExcludeTicked() =>
        _owner.AddExcludesAsync(this, ChangeTreeNode.Ticked(TreeRoots).Select(n => Core.Filters.FilterSet.RuleForPath(n.Path)),
            "the ticked folders and files");

    /// <summary>Leave the changes inside the ticked folders and files out of the next sync only.</summary>
    [RelayCommand(CanExecute = nameof(HasTicks))]
    private async Task SkipTicked()
    {
        if (_plan is null) return;
        var keys = new HashSet<string>(PathKey.Comparer);
        foreach (var n in ChangeTreeNode.Ticked(TreeRoots))
        {
            if (n.IsFolder)
            {
                var folderKey = PathKey.Of(n.Path);
                foreach (var a in _plan.Actions.Where(a => PathKey.IsUnder(a.Key, folderKey))) keys.Add(a.Key);
            }
            else if (n.Action is { } a) keys.Add(a.Key);
        }
        if (keys.Count == 0)
        {
            await (_owner.Dialogs?.ConfirmAsync("Nothing to skip",
                "The ticked items have no changes, so there is nothing to skip this time. Use Exclude ticked to leave them out for good.",
                "OK", null) ?? Task.CompletedTask);
            return;
        }
        SkipThisRun.UnionWith(keys);
        foreach (var c in Changes) c.IsSkipped = SkipThisRun.Contains(c.Key);
        ChangeTreeNode.MarkSkipped(TreeRoots, SkipThisRun);
        ChangeTreeNode.ClearTicks(TreeRoots);
        OnTicksChanged();
        UpdateSkipNote();
    }

    [RelayCommand(CanExecute = nameof(HasTicks))]
    private void ClearTicks()
    {
        ChangeTreeNode.ClearTicks(TreeRoots);
        OnTicksChanged();
    }

    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var n in TreeRoots) n.CollapseAll();
    }

    [ObservableProperty] private string? _skipNote;

    private void UpdateSkipNote() => SkipNote = SkipThisRun.Count == 0 ? null
        : $"{SkipThisRun.Count:N0} file{(SkipThisRun.Count == 1 ? "" : "s")} will be skipped in the next sync only.";

    /// <summary>Always skip the selected files (adds "/path/to/file" rules).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ExcludeFiles() =>
        _owner.AddExcludesAsync(this, Selected.Select(c => Core.Filters.FilterSet.RuleForPath(c.Path)), "these files");

    /// <summary>Always skip the folders that hold the selected files (adds "/path/to/folder" rules).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ExcludeFolders()
    {
        var folders = Selected.Select(c => PathKey.Parent(c.Path.Replace('\\', '/'))).Where(f => f is not null).ToList();
        if (folders.Count == 0)
            return _owner.Dialogs?.ConfirmAsync("No folder to skip",
                "These files are in the job's top folder, which cannot be skipped. Use Exclude file instead.", "OK", null) ?? Task.CompletedTask;
        return _owner.AddExcludesAsync(this, folders.Select(f => Core.Filters.FilterSet.RuleForPath(f!)), "these folders and everything in them");
    }

    /// <summary>Always skip every file with the same extension as the selected files (adds "*.ext" rules).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ExcludeTypes()
    {
        var rules = Selected.Select(c => Core.Filters.FilterSet.RuleForExtension(c.Path)).Where(r => r is not null).ToList();
        if (rules.Count == 0)
            return _owner.Dialogs?.ConfirmAsync("No file type", "The selected files have no extension (such as .mp4), so there is no type to skip.", "OK", null)
                   ?? Task.CompletedTask;
        return _owner.AddExcludesAsync(this, rules!, "every file of these types, in every folder");
    }

    // ------------------------------------------------------------------ run state

    public void BeginWaiting(CancellationTokenSource cts, string? autoReason)
    {
        _cts = cts;
        IsBusy = true;
        StatusText = autoReason is null ? "Waiting for another job to finish…" : $"Waiting (automatic: {autoReason})…";
        StatusBrush = StatusBrushes.Running;
    }

    public void BeginRunning(bool analyzeOnly)
    {
        IsRunning = true;
        ProgressValue = 0;
        ProgressIndeterminate = true;
        ProgressText = analyzeOnly ? "Analyzing…" : "Starting…";
        StatusText = analyzeOnly ? "Analyzing…" : "Syncing…";
        StatusBrush = StatusBrushes.Running;
    }

    public void ApplyProgress()
    {
        if (!IsRunning) return;
        var p = ProgressSink.Take();
        if (p is null) return;
        ProgressIndeterminate = p.Phase is SyncPhase.Connecting or SyncPhase.Scanning || p.Total == 0;
        ProgressValue = p.Fraction * 100;
        ProgressText = p.Total > 0
            ? $"{p.Message}   ({p.Done:N0} of {p.Total:N0}{(p.BytesTotal > 0 ? $", {Format.Bytes(p.BytesDone)} of {Format.Bytes(p.BytesTotal)}" : "")})"
            : p.Message;
        StatusText = p.Phase switch
        {
            SyncPhase.Scanning => "Scanning…",
            SyncPhase.Copying or SyncPhase.Deleting => $"Syncing… {ProgressValue:0}%",
            _ => StatusText,
        };
    }

    /// <param name="ok">true = success, false = failed, null = neither (stopped, or preview with a warning).</param>
    public void EndRun(string message, bool? ok)
    {
        IsRunning = false;
        IsBusy = false;
        _cts = null;
        LastFinishedUtc = DateTime.UtcNow;
        ProgressText = "";
        StatusText = message;
        StatusBrush = ok switch { true => StatusBrushes.Ok, false => StatusBrushes.Error, _ => StatusBrushes.Warning };
        OnPropertyChanged(nameof(LastRunText));
    }

    public string LastRunText => Model.LastRunUtc is null
        ? "Never synced"
        : $"Last sync {Ago(Model.LastRunUtc.Value)}: {Model.LastResult}";

    private void SetIdleStatus()
    {
        if (Model.LastRunUtc is null)
        {
            StatusText = "Never synced";
            StatusBrush = StatusBrushes.Idle;
        }
        else
        {
            StatusText = $"{Ago(Model.LastRunUtc.Value)}: {Model.LastResult}";
            StatusBrush = Model.LastRunOk ? StatusBrushes.Ok : StatusBrushes.Error;
        }
    }

    private static string Ago(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var span = DateTime.Now - local;
        if (span.TotalMinutes < 1) return "Just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
        if (local.Date == DateTime.Today) return $"Today {local:HH:mm}";
        if (local.Date == DateTime.Today.AddDays(-1)) return $"Yesterday {local:HH:mm}";
        return local.ToString("d MMM HH:mm");
    }

    // ------------------------------------------------------------------ plan and log

    public void ShowPlan(SyncPlan plan, bool executed)
    {
        ChangeSelection.Clear();
        Changes.Clear();
        foreach (var a in plan.Actions.Take(MaxChangeRows))
            Changes.Add(new ChangeItemViewModel(a) { IsSkipped = !executed && SkipThisRun.Contains(a.Key) });
        foreach (var a in plan.SkippedByUser.Take(MaxChangeRows))
            Changes.Add(new ChangeItemViewModel(a) { IsSkipped = true });

        // Forget "skip this time" choices for files that no longer need syncing.
        if (!executed) SkipThisRun.IntersectWith(plan.Actions.Select(a => a.Key));

        ChangesTitle = executed ? "Changes made in the last sync" : "Preview: nothing has been changed yet";
        var summary = plan.Summary();
        if (plan.Actions.Count > MaxChangeRows) summary += $"  (showing the first {MaxChangeRows:N0})";
        var excluded = plan.LeftExcluded + plan.RightExcluded;
        if (excluded > 0) summary += $"  · {excluded:N0} item{(excluded == 1 ? "" : "s")} left out by skip rules";
        if (plan.Warnings.Count > 0) summary += $"  · {plan.Warnings.Count} warning{(plan.Warnings.Count == 1 ? "" : "s")} in the log";
        PlanSummary = summary;
        SafetyWarning = executed ? null : plan.SafetyWarning;
        _plan = plan;
        RebuildTree();
        UpdateSkipNote();
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasPlan));
    }

    /// <summary>An Analyze or Sync result is on screen (the folder view has something to show).</summary>
    public bool HasPlan => _plan is not null;

    public void ClearPlan()
    {
        ChangeSelection.Clear();
        Changes.Clear();
        SkipThisRun.Clear();
        _plan = null;
        RebuildTree();
        OnPropertyChanged(nameof(HasPlan));
        UpdateSkipNote();
        ChangesTitle = "Changes";
        PlanSummary = "Press Analyze to preview what a sync would do, without changing anything.";
        SafetyWarning = null;
        OnPropertyChanged(nameof(HasChanges));
    }

    public void AddLog(LogLine line)
    {
        LogLines.Insert(0, new LogItemViewModel(line));
        while (LogLines.Count > MaxLogLines) LogLines.RemoveAt(LogLines.Count - 1);
    }
}

public sealed partial class ChangeItemViewModel(SyncAction action) : ObservableObject
{
    public string Key => action.Key;

    /// <summary>Left out of the next sync only ("Skip this time").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowOpacity), nameof(SkipLabel))]
    private bool _isSkipped;

    public double RowOpacity => IsSkipped ? 0.45 : 1.0;
    public string SkipLabel => IsSkipped ? "Skipped this time" : "";

    public string Glyph => action.Kind switch
    {
        ActionKind.CopyLeftToRight => "→",
        ActionKind.CopyRightToLeft => "←",
        ActionKind.DeleteLeft or ActionKind.DeleteRight => "✕",
        _ => "!",
    };

    public string What => action.Kind switch
    {
        ActionKind.CopyLeftToRight => action.Right is null ? "Copy" : "Update",
        ActionKind.CopyRightToLeft => action.Left is null ? "Copy" : "Update",
        ActionKind.DeleteLeft => "Delete on left",
        ActionKind.DeleteRight => "Delete on right",
        _ => "Conflict",
    };

    public IBrush Brush => action.Kind switch
    {
        ActionKind.CopyLeftToRight => StatusBrushes.CopyRight,
        ActionKind.CopyRightToLeft => StatusBrushes.CopyLeft,
        ActionKind.DeleteLeft or ActionKind.DeleteRight => StatusBrushes.Error,
        _ => StatusBrushes.Warning,
    };

    public string Path => action.DisplayPath;
    public string Reason => action.IsConflict && action.Kind != ActionKind.Conflict ? "Conflict · " + action.Reason : action.Reason;

    public string Size
    {
        get
        {
            var size = action.TransferBytes > 0 ? action.TransferBytes : (action.Left ?? action.Right)?.Size ?? 0;
            return Format.Bytes(size);
        }
    }
}

public sealed class LogItemViewModel(LogLine line)
{
    public string Text => line.Text;

    public IBrush Brush => line.Level switch
    {
        LogLevel.Error => StatusBrushes.Error,
        LogLevel.Warning => StatusBrushes.Warning,
        _ => Avalonia.Media.Brushes.Transparent,
    };
}
