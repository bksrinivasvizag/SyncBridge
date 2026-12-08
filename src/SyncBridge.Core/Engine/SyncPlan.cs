using SyncBridge.Core.Models;

namespace SyncBridge.Core.Engine;

public enum ActionKind
{
    CopyLeftToRight,
    CopyRightToLeft,
    DeleteLeft,
    DeleteRight,
    /// <summary>Changed on both sides and the conflict policy is Skip: nothing is done.</summary>
    Conflict,
}

/// <param name="Key">Normalised path key.</param>
/// <param name="Left">The file on the left now, if any.</param>
/// <param name="Right">The file on the right now, if any.</param>
/// <param name="IsConflict">The file changed on both sides; the conflict policy picked this action.</param>
public sealed record SyncAction(ActionKind Kind, string Key, FileEntry? Left, FileEntry? Right, string Reason, bool IsConflict = false)
{
    /// <summary>Path to show to people (the existing name on whichever side has the file).</summary>
    public string DisplayPath => Left?.Path ?? Right?.Path ?? Key;

    public long TransferBytes => Kind switch
    {
        ActionKind.CopyLeftToRight => Left?.Size ?? 0,
        ActionKind.CopyRightToLeft => Right?.Size ?? 0,
        _ => 0,
    };

    public bool IsCopy => Kind is ActionKind.CopyLeftToRight or ActionKind.CopyRightToLeft;
    public bool IsDelete => Kind is ActionKind.DeleteLeft or ActionKind.DeleteRight;
}

/// <summary>Everything a run would do, worked out before anything is touched.</summary>
public sealed class SyncPlan
{
    public required SyncJob Job { get; init; }
    public List<SyncAction> Actions { get; } = new();

    /// <summary>State the job should remember after the run for files that need no action.</summary>
    public Dictionary<string, StateEntry> UnchangedState { get; } = new(PathKey.Comparer);

    public int LeftFileCount { get; set; }
    public int RightFileCount { get; set; }

    /// <summary>Items the job's skip rules left out, per side.</summary>
    public int LeftExcluded { get; set; }
    public int RightExcluded { get; set; }

    /// <summary>The items left out by skip rules on either side (each path once), for the folder view.</summary>
    public List<(string Path, bool IsFolder)> ExcludedPaths { get; } = new();

    /// <summary>Every file found on each side (by path key), for the folder view's "all files".</summary>
    public IReadOnlyDictionary<string, FileEntry> LeftFiles { get; set; } = new Dictionary<string, FileEntry>();
    public IReadOnlyDictionary<string, FileEntry> RightFiles { get; set; } = new Dictionary<string, FileEntry>();

    /// <summary>Changes the person chose to skip for this run only; they stay pending for the next run.</summary>
    public List<SyncAction> SkippedByUser { get; } = new();

    /// <summary>Moves the given files out of this run (the "Skip this time" choice).</summary>
    public void SkipForThisRun(IReadOnlySet<string> keys)
    {
        if (keys.Count == 0) return;
        foreach (var a in Actions.Where(a => keys.Contains(a.Key)).ToList())
        {
            Actions.Remove(a);
            SkippedByUser.Add(a);
        }
    }
    public List<string> Warnings { get; } = new();

    /// <summary>Set when the plan deletes an unusual number of files; a person has to confirm before it runs.</summary>
    public string? SafetyWarning { get; set; }

    public int CopyToRight => Actions.Count(a => a.Kind == ActionKind.CopyLeftToRight);
    public int CopyToLeft => Actions.Count(a => a.Kind == ActionKind.CopyRightToLeft);
    public int DeleteOnLeft => Actions.Count(a => a.Kind == ActionKind.DeleteLeft);
    public int DeleteOnRight => Actions.Count(a => a.Kind == ActionKind.DeleteRight);
    public int Conflicts => Actions.Count(a => a.IsConflict || a.Kind == ActionKind.Conflict);
    public long BytesToTransfer => Actions.Sum(a => a.TransferBytes);
    public bool IsEmpty => Actions.All(a => a.Kind == ActionKind.Conflict);

    public string Summary()
    {
        if (Actions.Count == 0) return "Everything is in sync.";
        var parts = new List<string>();
        if (CopyToRight > 0) parts.Add($"{CopyToRight} to copy →");
        if (CopyToLeft > 0) parts.Add($"{CopyToLeft} to copy ←");
        if (DeleteOnRight > 0) parts.Add($"{DeleteOnRight} to delete on the right");
        if (DeleteOnLeft > 0) parts.Add($"{DeleteOnLeft} to delete on the left");
        if (Conflicts > 0) parts.Add($"{Conflicts} conflict{(Conflicts == 1 ? "" : "s")}");
        var s = string.Join(", ", parts);
        if (BytesToTransfer > 0) s += $" ({Format.Bytes(BytesToTransfer)})";
        return s;
    }
}
