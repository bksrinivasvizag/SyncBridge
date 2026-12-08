using SyncBridge.Core.Filters;

namespace SyncBridge.Core.Models;

/// <summary>How files move between the two sides of a job.</summary>
public enum SyncMode
{
    /// <summary>Changes on either side are copied to the other side, deletions included.</summary>
    TwoWay,
    /// <summary>Left is copied to right. Nothing is ever deleted on the right.</summary>
    Backup,
    /// <summary>Right becomes an exact copy of left: extra files on the right are removed.</summary>
    Mirror,
}

/// <summary>What to do when the same file changed on both sides since the last sync.</summary>
public enum ConflictPolicy
{
    NewerWins,
    LeftWins,
    RightWins,
    Skip,
}

/// <summary>A saved sync job (left folder, right folder, mode and options).</summary>
public sealed class SyncJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "New job";

    /// <summary>Location string, see <see cref="Locations.LocationSpec"/>.</summary>
    public string Left { get; set; } = "";
    public string Right { get; set; } = "";

    public SyncMode Mode { get; set; } = SyncMode.Backup;
    public ConflictPolicy Conflicts { get; set; } = ConflictPolicy.NewerWins;

    /// <summary>Exclude patterns, one per entry. See <see cref="FilterSet"/>.</summary>
    public List<string> Excludes { get; set; } = new(FilterSet.DefaultExcludes);

    /// <summary>Move deleted and replaced files into .syncdata/history instead of removing them.</summary>
    public bool KeepHistory { get; set; } = true;
    public int HistoryDays { get; set; } = 30;

    public bool AutoOnChange { get; set; }
    /// <summary>Run every N minutes. 0 = off.</summary>
    public int AutoEveryMinutes { get; set; }
    public bool AutoOnDriveConnect { get; set; }
    public bool AutoOnStartup { get; set; }

    /// <summary>Stop and ask when a run would delete more than this share of a side's files.</summary>
    public int MaxDeletePercent { get; set; } = 50;

    /// <summary>Parallel transfers. 0 = automatic (1 for local disks, 4 when a cloud side is involved).</summary>
    public int ParallelTransfers { get; set; }

    /// <summary>Two files count as identical when sizes match and modified times differ by at most this many seconds.</summary>
    public int TimeToleranceSeconds { get; set; } = 2;

    public DateTime? LastRunUtc { get; set; }
    public bool LastRunOk { get; set; }
    public string? LastResult { get; set; }

    public SyncJob Clone()
    {
        var copy = (SyncJob)MemberwiseClone();
        copy.Excludes = new List<string>(Excludes);
        return copy;
    }
}
