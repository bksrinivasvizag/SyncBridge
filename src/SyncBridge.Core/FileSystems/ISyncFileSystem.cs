using SyncBridge.Core.Filters;
using SyncBridge.Core.Models;

namespace SyncBridge.Core.FileSystems;

/// <summary>One side of a job: a local folder, a folder on an external drive, or a cloud folder.</summary>
public interface ISyncFileSystem
{
    /// <summary>Human readable location, e.g. "D:\Photos" or "Google Drive (gdrive) › Backups".</summary>
    string Display { get; }

    /// <summary>Location as an rclone path: a local path or "remote:path".</summary>
    string RcloneFs { get; }

    /// <summary>Local root folder, or null for cloud locations.</summary>
    string? LocalRoot { get; }

    bool IsCloud { get; }

    Task<bool> RootExistsAsync(CancellationToken ct);
    Task CreateRootAsync(CancellationToken ct);

    Task<ScanResult> ScanAsync(FilterSet filter, IProgress<int>? filesFound, CancellationToken ct);

    /// <summary>Copies a file from <paramref name="source"/> into this side, replacing any file already there.</summary>
    /// <param name="historyStamp">When set and a file is replaced, the old version is kept under .syncdata/history/&lt;stamp&gt;.</param>
    Task CopyFromAsync(ISyncFileSystem source, string sourcePath, string targetPath, DateTime mtimeUtc,
        bool targetExists, string? historyStamp, CancellationToken ct);

    /// <summary>Deletes a file, or moves it to .syncdata/history/&lt;stamp&gt; when <paramref name="historyStamp"/> is set.</summary>
    Task DeleteAsync(string path, string? historyStamp, CancellationToken ct);

    /// <summary>Removes the given folders (and their parents) if they are empty. Errors are ignored.</summary>
    Task RemoveEmptyFoldersAsync(IEnumerable<string> folders, CancellationToken ct);

    /// <summary>Removes saved history older than <paramref name="days"/> days.</summary>
    Task CleanupHistoryAsync(int days, CancellationToken ct);
}

public static class History
{
    public const string StampFormat = "yyyy-MM-dd_HHmmss";

    public static string Folder => FilterSet.DataFolder + "/history";

    public static string NewStamp() => DateTime.Now.ToString(StampFormat, System.Globalization.CultureInfo.InvariantCulture);

    public static string PathFor(string stamp, string relativePath) => $"{Folder}/{stamp}/{relativePath}";

    public static bool TryParseStamp(string name, out DateTime when) =>
        DateTime.TryParseExact(name, StampFormat, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeLocal, out when);
}
