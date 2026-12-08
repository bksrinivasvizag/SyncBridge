using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;

namespace SyncBridge.Desktop.ViewModels;

public partial class JobEditorViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private readonly bool _isNew;
    private bool _nameTouched;
    private IPickers? _pickers;
    private LocationSpec? _leftSpec;
    private LocationSpec? _rightSpec;

    public JobEditorViewModel(MainWindowViewModel main, SyncJob job, bool isNew)
    {
        _main = main;
        _isNew = isNew;
        WindowTitle = isNew ? "New sync job" : $"Edit “{job.Name}”";
        _name = isNew ? "" : job.Name;
        _nameTouched = !isNew;
        _mode = job.Mode;
        _conflictIndex = (int)job.Conflicts;
        _excludesText = string.Join(Environment.NewLine, job.Excludes);
        _keepHistory = job.KeepHistory;
        _historyDays = job.HistoryDays;
        _autoOnChange = job.AutoOnChange;
        _autoEvery = job.AutoEveryMinutes > 0;
        _autoEveryMinutes = job.AutoEveryMinutes > 0 ? job.AutoEveryMinutes : 60;
        _autoOnDriveConnect = job.AutoOnDriveConnect;
        _autoOnStartup = job.AutoOnStartup;
        _maxDeletePercent = job.MaxDeletePercent;

        Left = new LocationEditorViewModel("Left", main.Services.Rclone, job.Left, main.Accounts);
        Right = new LocationEditorViewModel("Right", main.Services.Rclone, job.Right, main.Accounts);
        Left.FolderPicked += SuggestName;
        Right.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LocationEditorViewModel.Kind) && Right.IsDrive) AutoOnDriveConnect = true;
        };
        UpdateTitles();
    }

    public string WindowTitle { get; }
    public LocationEditorViewModel Left { get; }
    public LocationEditorViewModel Right { get; }

    public IPickers? Pickers
    {
        get => _pickers;
        set
        {
            _pickers = value;
            Left.Pickers = value;
            Right.Pickers = value;
        }
    }

    public event Action<bool>? CloseRequested;

    [ObservableProperty] private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTwoWay), nameof(IsBackup), nameof(IsMirror))]
    private SyncMode _mode;

    public bool IsTwoWay { get => Mode == SyncMode.TwoWay; set { if (value) Mode = SyncMode.TwoWay; } }
    public bool IsBackup { get => Mode == SyncMode.Backup; set { if (value) Mode = SyncMode.Backup; } }
    public bool IsMirror { get => Mode == SyncMode.Mirror; set { if (value) Mode = SyncMode.Mirror; } }

    [ObservableProperty] private int _conflictIndex;
    [ObservableProperty] private string _excludesText;
    [ObservableProperty] private bool _keepHistory;
    [ObservableProperty] private decimal? _historyDays;
    [ObservableProperty] private bool _autoOnChange;
    [ObservableProperty] private bool _autoEvery;
    [ObservableProperty] private decimal? _autoEveryMinutes;
    [ObservableProperty] private bool _autoOnDriveConnect;
    [ObservableProperty] private bool _autoOnStartup;
    [ObservableProperty] private decimal? _maxDeletePercent;
    [ObservableProperty] private string? _error;

    // ------------------------------------------------------------------ skip list helpers

    public sealed record ExcludePreset(string Label, string[] Rules);

    public ExcludePreset[] CommonExcludes { get; } =
    [
        new("Temporary files (*.tmp, *.temp, ~$*)", ["*.tmp", "*.temp", "~$*"]),
        new("Windows system files (Thumbs.db, desktop.ini, Recycle Bin)", ["Thumbs.db", "desktop.ini", "$RECYCLE.BIN", "System Volume Information"]),
        new("Mac system files (.DS_Store, ._*, .Trashes)", [".DS_Store", "._*", ".Trashes", ".Spotlight-V100", ".fseventsd", ".TemporaryItems"]),
        new("Video editing caches (Adobe Media Cache, Peak Files, Auto-Save)", ["Media Cache Files", "Media Cache", "Peak Files", "Adobe Premiere Pro Auto-Save", "Adobe Premiere Pro Captured Audio"]),
        new("Cache folders (cache, .cache)", ["cache", ".cache"]),
        new("Programming folders (node_modules, .git)", ["node_modules", ".git"]),
    ];

    [ObservableProperty] private ExcludePreset? _selectedPreset;
    [ObservableProperty] private string? _excludeNote;

    partial void OnSelectedPresetChanged(ExcludePreset? value)
    {
        if (value is null) return;
        AddRules(value.Rules);
        // Reset the picker so the same entry can be chosen again.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectedPreset = null);
    }

    private void AddRules(IEnumerable<string> rules)
    {
        var lines = ExcludesText.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var added = new List<string>();
        foreach (var r in rules)
            if (!lines.Contains(r, StringComparer.OrdinalIgnoreCase)) { lines.Add(r); added.Add(r); }
        ExcludesText = string.Join(Environment.NewLine, lines);
        ExcludeNote = added.Count == 0 ? "Those are already in the list." : "Added: " + string.Join(", ", added);
    }

    /// <summary>The local folder to browse for "Add folder…" / "Add file…": the left side, or the right if the left is in the cloud.</summary>
    private string? BrowseRoot()
    {
        foreach (var side in new[] { Left, Right })
        {
            var (spec, _) = side.Build();
            if (spec is null) continue;
            var root = spec.Kind switch
            {
                LocationKind.Folder => spec.Path,
                LocationKind.ExternalDrive => DriveLocator.FindDriveRoot(spec.DriveName ?? "") is { } r
                    ? Path.Combine(r, spec.Path.Replace('/', Path.DirectorySeparatorChar)) : null,
                _ => null,
            };
            if (root is not null && Directory.Exists(root)) return Path.GetFullPath(root);
        }
        return null;
    }

    [RelayCommand]
    private Task AddExcludedFolder() => AddExcludedPathAsync(folder: true);

    [RelayCommand]
    private Task AddExcludedFile() => AddExcludedPathAsync(folder: false);

    private async Task AddExcludedPathAsync(bool folder)
    {
        if (Pickers is null) return;
        var root = BrowseRoot();
        if (root is null)
        {
            ExcludeNote = "Choose a folder on this computer or a connected drive first (above), then browse inside it. " +
                          "For cloud folders, type the path, starting with /.";
            return;
        }
        var picked = folder
            ? await Pickers.PickFolderAsync("Choose a folder to skip", root)
            : await Pickers.PickFileAsync("Choose a file to skip", root);
        if (picked is null) return;
        var full = Path.GetFullPath(picked).TrimEnd(Path.DirectorySeparatorChar);
        var rootFull = root.TrimEnd(Path.DirectorySeparatorChar);
        if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            ExcludeNote = $"Pick something inside {root}.";
            return;
        }
        AddRules([Core.Filters.FilterSet.RuleForPath(full[(rootFull.Length + 1)..])]);
    }

    public string[] ConflictChoices { get; } =
    [
        "Newer file wins (the other is kept in history)",
        "Left side always wins",
        "Right side always wins",
        "Skip and show the conflict",
    ];

    partial void OnModeChanged(SyncMode value) => UpdateTitles();

    partial void OnNameChanged(string value) => _nameTouched = value.Length > 0;

    private void UpdateTitles()
    {
        Left.Title = Mode == SyncMode.TwoWay ? "Left" : "From";
        Right.Title = Mode == SyncMode.TwoWay ? "Right" : "To";
    }

    private void SuggestName(string path)
    {
        if (_nameTouched) return;
        var leaf = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(leaf)) leaf = path.TrimEnd('\\', '/', ':') + " drive";
        Name = leaf;
        _nameTouched = false;
    }

    public async Task RefreshAccountsAsync()
    {
        await _main.LoadAccountsAsync();
        Left.SetAccounts(_main.Accounts);
        Right.SetAccounts(_main.Accounts);
    }

    [RelayCommand]
    private void Save()
    {
        Error = Validate();
        if (Error is null) CloseRequested?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(false);

    private string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) return "Give the job a name.";
        var (left, leftError) = Left.Build();
        if (leftError is not null) return leftError;
        var (right, rightError) = Right.Build();
        if (rightError is not null) return rightError;

        if (Overlaps(left!, right!))
            return "The two folders are the same, or one is inside the other. Pick two separate folders.";

        if (AutoEvery && (AutoEveryMinutes is null or < 1)) return "Enter how many minutes between automatic runs.";
        _leftSpec = left;
        _rightSpec = right;
        return null;
    }

    private static bool Overlaps(LocationSpec a, LocationSpec b)
    {
        static string? LocalPath(LocationSpec s) => s.Kind switch
        {
            LocationKind.Folder => Path.GetFullPath(s.Path),
            LocationKind.ExternalDrive => DriveLocator.FindDriveRoot(s.DriveName ?? "") is { } root
                ? Path.GetFullPath(Path.Combine(root, s.Path.Replace('/', Path.DirectorySeparatorChar)))
                : null,
            _ => null,
        };

        if (a.Kind == LocationKind.Cloud && b.Kind == LocationKind.Cloud)
        {
            if (a.Account != b.Account) return false;
            return Nested(a.Path, b.Path, '/');
        }
        var pa = LocalPath(a);
        var pb = LocalPath(b);
        if (pa is null || pb is null)
            return a.Kind == b.Kind && a.DriveName == b.DriveName && Nested(a.Path, b.Path, '/');
        return Nested(pa, pb, Path.DirectorySeparatorChar);
    }

    private static bool Nested(string a, string b, char sep)
    {
        a = a.TrimEnd(sep);
        b = b.TrimEnd(sep);
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase) || a.Length == 0 || b.Length == 0) return true;
        return a.StartsWith(b + sep, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a + sep, StringComparison.OrdinalIgnoreCase);
    }

    public void ApplyTo(SyncJob job)
    {
        job.Name = Name.Trim();
        job.Left = _leftSpec!.ToString();
        job.Right = _rightSpec!.ToString();
        job.Mode = Mode;
        job.Conflicts = (ConflictPolicy)Math.Clamp(ConflictIndex, 0, 3);
        job.Excludes = ExcludesText.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        job.KeepHistory = KeepHistory;
        job.HistoryDays = (int)Math.Clamp(HistoryDays ?? 30, 1, 3650);
        job.AutoOnChange = AutoOnChange;
        job.AutoEveryMinutes = AutoEvery ? (int)Math.Clamp(AutoEveryMinutes ?? 60, 1, 7 * 24 * 60) : 0;
        job.AutoOnDriveConnect = AutoOnDriveConnect;
        job.AutoOnStartup = AutoOnStartup;
        job.MaxDeletePercent = (int)Math.Clamp(MaxDeletePercent ?? 50, 1, 100);
    }
}
