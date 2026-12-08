using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SyncBridge.Core;
using SyncBridge.Core.Engine;

namespace SyncBridge.Desktop.ViewModels;

/// <summary>
/// One row of the folder view: a folder, a file, or an information row ("… 300 more files").
/// A folder's children are created when it is first opened, so huge folders stay fast.
/// </summary>
public sealed partial class ChangeTreeNode : ObservableObject
{
    private const int MaxFilesShown = 2000;
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8A94A3"));
    private static readonly IBrush FolderBrush = new SolidColorBrush(Color.Parse("#E8A33D"));

    private readonly ChangeTreeNode? _parent;
    private readonly TreeFolder? _folder;
    private readonly TreeFile? _file;
    private readonly bool _changesOnly;
    private readonly Action? _onTicksChanged;
    private bool _loaded;
    private bool _syncing;

    private ChangeTreeNode(ChangeTreeNode? parent, TreeFolder? folder, TreeFile? file, string? info, bool changesOnly, Action? onTicksChanged)
    {
        _parent = parent;
        _folder = folder;
        _file = file;
        _changesOnly = changesOnly;
        _onTicksChanged = onTicksChanged;
        Name = folder?.Name ?? file?.Name ?? info ?? "";
        IsInfo = info is not null;
        _isChecked = parent?.IsChecked == true && CanCheck;
        // Folders get a placeholder child so the open arrow shows; real children are made on opening.
        if (folder is not null && !folder.IsExcluded && HasVisibleContent(folder, changesOnly))
            Children.Add(new ChangeTreeNode(this, null, null, "Loading…", changesOnly, null));
    }

    /// <summary>The top level of the folder view for a job.</summary>
    public static List<ChangeTreeNode> CreateRoots(TreeFolder root, bool changesOnly, Action onTicksChanged)
    {
        var holder = new ChangeTreeNode(null, root, null, null, changesOnly, onTicksChanged);
        holder.Load();
        return holder.Children.ToList();
    }

    public string Name { get; }
    public string Path => _folder?.Path ?? _file?.Path ?? "";
    public bool IsFolder => _folder is not null;
    public bool IsInfo { get; }
    public bool IsExcluded => _folder?.IsExcluded == true || _file?.State == TreeFileState.Excluded;
    public bool CanCheck => !IsInfo && !IsExcluded;
    public SyncAction? Action => _file?.Action;
    public ObservableCollection<ChangeTreeNode> Children { get; } = new();

    [ObservableProperty] private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowOpacity))]
    private bool _isSkipped;

    [ObservableProperty] private bool? _isChecked;

    public double RowOpacity => IsSkipped || IsExcluded ? 0.5 : 1.0;

    // ------------------------------------------------------------------ display

    public string Glyph => _file is null ? "" : _file.State switch
    {
        TreeFileState.Change => _file.Action!.Kind switch
        {
            ActionKind.CopyLeftToRight => "→",
            ActionKind.CopyRightToLeft => "←",
            ActionKind.DeleteLeft or ActionKind.DeleteRight => "✕",
            _ => "!",
        },
        TreeFileState.InSync => "=",
        TreeFileState.Excluded => "–",
        _ => "·",
    };

    public IBrush Brush => _folder is not null ? FolderBrush : _file?.State switch
    {
        TreeFileState.Change => _file.Action!.Kind switch
        {
            ActionKind.CopyLeftToRight => StatusBrushes.CopyRight,
            ActionKind.CopyRightToLeft => StatusBrushes.CopyLeft,
            ActionKind.DeleteLeft or ActionKind.DeleteRight => StatusBrushes.Error,
            _ => StatusBrushes.Warning,
        },
        _ => Muted,
    };

    public string Detail
    {
        get
        {
            if (IsInfo) return "";
            if (_folder is { } f)
            {
                if (f.IsExcluded) return "Excluded by a skip rule";
                var parts = new List<string>();
                if (f.CopyRight > 0) parts.Add($"{f.CopyRight:N0} →");
                if (f.CopyLeft > 0) parts.Add($"{f.CopyLeft:N0} ←");
                if (f.Deletes > 0) parts.Add($"{f.Deletes:N0} to delete");
                if (f.Conflicts > 0) parts.Add($"{f.Conflicts:N0} conflict{(f.Conflicts == 1 ? "" : "s")}");
                var changes = parts.Count == 0 ? "no changes" : string.Join(", ", parts);
                var totals = $"{f.TotalFiles:N0} file{(f.TotalFiles == 1 ? "" : "s")}";
                if (f.TotalFolders > 0) totals += $", {f.TotalFolders:N0} folder{(f.TotalFolders == 1 ? "" : "s")}";
                if (f.TotalBytes > 0) totals += $", {Format.Bytes(f.TotalBytes)}";
                if (f.Excluded > 0) totals += $", {f.Excluded:N0} excluded";
                return $"{changes} · {totals}";
            }
            var file = _file!;
            var what = file.State switch
            {
                TreeFileState.Change => file.Action!.Kind switch
                {
                    ActionKind.CopyLeftToRight => file.Action.Right is null ? "Copy →" : "Update →",
                    ActionKind.CopyRightToLeft => file.Action.Left is null ? "Copy ←" : "Update ←",
                    ActionKind.DeleteLeft => "Delete on left",
                    ActionKind.DeleteRight => "Delete on right",
                    _ => "Conflict",
                },
                TreeFileState.InSync => "In sync",
                TreeFileState.OnlyLeft => "Only on the left",
                TreeFileState.OnlyRight => "Only on the right (kept)",
                _ => "Excluded by a skip rule",
            };
            if (IsSkipped) what += " · skipped this time";
            return file.Size > 0 || file.State != TreeFileState.Excluded ? $"{what} · {Format.Bytes(file.Size)}" : what;
        }
    }

    // ------------------------------------------------------------------ the two sides

    /// <summary>What is on the left side: size and date for a file, file count and size for a folder.</summary>
    public string LeftText => SideText(left: true);

    /// <summary>What is on the right side.</summary>
    public string RightText => SideText(left: false);

    private string SideText(bool left)
    {
        if (IsInfo) return "";
        if (IsExcluded) return "excluded";
        if (_folder is { } f)
        {
            var count = left ? f.LeftFiles : f.RightFiles;
            var bytes = left ? f.LeftBytes : f.RightBytes;
            return count == 0 ? "—" : $"{count:N0} file{(count == 1 ? "" : "s")} · {Format.Bytes(bytes)}";
        }
        var entry = left ? _file!.Left : _file!.Right;
        return entry is null ? "—" : $"{Format.Bytes(entry.Size)} · {entry.MtimeUtc.ToLocalTime():d MMM yy HH:mm}";
    }

    /// <summary>Short description of what happens between the two sides.</summary>
    public string ActionText
    {
        get
        {
            if (IsInfo) return "";
            if (_folder is { } f)
            {
                if (f.IsExcluded) return "excluded";
                var parts = new List<string>();
                if (f.CopyRight > 0) parts.Add($"{f.CopyRight:N0} →");
                if (f.CopyLeft > 0) parts.Add($"{f.CopyLeft:N0} ←");
                if (f.Deletes > 0) parts.Add($"{f.Deletes:N0} ✕");
                if (f.Conflicts > 0) parts.Add($"{f.Conflicts:N0} !");
                return parts.Count == 0 ? "in sync" : string.Join("  ", parts);
            }
            var file = _file!;
            var text = file.State switch
            {
                TreeFileState.Change => file.Action!.Kind switch
                {
                    ActionKind.CopyLeftToRight => file.Action.Right is null ? "Copy" : "Update",
                    ActionKind.CopyRightToLeft => file.Action.Left is null ? "Copy" : "Update",
                    ActionKind.DeleteLeft or ActionKind.DeleteRight => "Delete",
                    _ => "Conflict",
                },
                TreeFileState.InSync => "In sync",
                TreeFileState.OnlyLeft or TreeFileState.OnlyRight => "Kept",
                _ => "Excluded",
            };
            return IsSkipped ? text + " (skipped)" : text;
        }
    }

    /// <summary>Full explanation shown when the mouse rests on a row.</summary>
    public string ToolTipText => IsInfo ? Name
        : _file?.Action is { } a ? $"{Path}\n{a.Reason}" + (IsSkipped ? "\nSkipped this time" : "")
        : $"{Path}\n{Detail}";

    // ------------------------------------------------------------------ loading

    partial void OnIsExpandedChanged(bool value)
    {
        if (value) Load();
    }

    private static bool HasVisibleContent(TreeFolder f, bool changesOnly) =>
        changesOnly ? f.Changes > 0 : f.Folders.Count > 0 || f.Files.Count > 0;

    /// <summary>Creates this folder's rows (once).</summary>
    public void Load()
    {
        if (_loaded || _folder is null) return;
        _loaded = true;
        Children.Clear();
        foreach (var sub in _folder.Folders.Values.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            if (!_changesOnly || sub.Changes > 0)
                Children.Add(new ChangeTreeNode(this, sub, null, null, _changesOnly, _onTicksChanged));

        var files = _folder.Files
            .Where(x => !_changesOnly || x.State == TreeFileState.Change)
            .OrderBy(x => x.State == TreeFileState.Change ? 0 : 1)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        foreach (var file in files.Take(MaxFilesShown))
            Children.Add(new ChangeTreeNode(this, null, file, null, _changesOnly, _onTicksChanged));
        if (files.Count > MaxFilesShown)
            Children.Add(new ChangeTreeNode(this, null, null,
                $"… and {files.Count - MaxFilesShown:N0} more files (tick the folder to include them)", _changesOnly, null));
    }

    /// <summary>Opens the folders on the way to every change (used when there are only a few).</summary>
    public void ExpandToChanges()
    {
        if (_folder is null || _folder.Changes == 0) return;
        IsExpanded = true;
        foreach (var c in Children) c.ExpandToChanges();
    }

    public void CollapseAll()
    {
        foreach (var c in Children) c.CollapseAll();
        IsExpanded = false;
    }

    // ------------------------------------------------------------------ ticks

    partial void OnIsCheckedChanged(bool? value)
    {
        if (_syncing) return;
        if (value.HasValue)
            foreach (var c in Children) c.SetFromParent(value.Value);
        _parent?.RecomputeFromChildren();
        Root._onTicksChanged?.Invoke();
    }

    private ChangeTreeNode Root => _parent is null ? this : _parent.Root;

    private void SetFromParent(bool value)
    {
        if (!CanCheck) return;
        _syncing = true;
        IsChecked = value;
        _syncing = false;
        foreach (var c in Children) c.SetFromParent(value);
    }

    private void RecomputeFromChildren()
    {
        if (_parent is null) return; // the hidden top holder has no box
        var states = Children.Where(c => c.CanCheck).Select(c => c.IsChecked).Distinct().ToList();
        bool? state = states.Count == 1 ? states[0] : null;
        if (IsChecked == state) return;
        _syncing = true;
        IsChecked = state;
        _syncing = false;
        _parent.RecomputeFromChildren();
    }

    /// <summary>The ticked rows: a fully ticked folder counts as one item (its contents are not listed).</summary>
    public static List<ChangeTreeNode> Ticked(IEnumerable<ChangeTreeNode> nodes)
    {
        var result = new List<ChangeTreeNode>();
        void Walk(IEnumerable<ChangeTreeNode> list)
        {
            foreach (var n in list)
            {
                if (!n.CanCheck) continue;
                if (n.IsChecked == true) result.Add(n);
                else if (n.IsChecked is null) Walk(n.Children);
            }
        }
        Walk(nodes);
        return result;
    }

    public static void ClearTicks(IEnumerable<ChangeTreeNode> nodes)
    {
        foreach (var n in nodes)
        {
            if (n.CanCheck && n.IsChecked != false)
            {
                n._syncing = true;
                n.IsChecked = false;
                n._syncing = false;
            }
            ClearTicks(n.Children);
        }
    }

    /// <summary>Marks file rows whose change is in <paramref name="keys"/> as skipped this time (opened folders only).</summary>
    public static void MarkSkipped(IEnumerable<ChangeTreeNode> nodes, IReadOnlySet<string> keys)
    {
        foreach (var n in nodes)
        {
            if (n.Action is { } a)
            {
                n.IsSkipped = keys.Contains(a.Key);
                n.OnPropertyChanged(nameof(Detail));
                n.OnPropertyChanged(nameof(ActionText));
                n.OnPropertyChanged(nameof(ToolTipText));
            }
            MarkSkipped(n.Children, keys);
        }
    }
}
