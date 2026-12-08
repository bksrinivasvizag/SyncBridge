using SyncBridge.Core.Filters;
using SyncBridge.Core.Models;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Core.FileSystems;

/// <summary>A folder in a cloud account (OneDrive, Google Drive, …) reached through rclone.</summary>
public sealed class RcloneFileSystem(RcloneHost rclone, string remote, string path, string display) : ISyncFileSystem
{
    public string Remote { get; } = remote;
    public string Path { get; } = path.Replace('\\', '/').Trim('/');
    public string Display { get; } = display;
    public string RcloneFs => $"{Remote}:{Path}";
    public string? LocalRoot => null;
    public bool IsCloud => true;

    public async Task<bool> RootExistsAsync(CancellationToken ct)
    {
        if (Path.Length == 0) return true;
        var parent = PathKey.Parent(Path) ?? "";
        var name = Path[(Path.LastIndexOf('/') + 1)..];
        try
        {
            var dirs = await rclone.ListAsync($"{Remote}:{parent}", recurse: false, dirsOnly: true, ct);
            return dirs.Any(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (RcloneException ex) when (ex.IsNotFound)
        {
            return false;
        }
    }

    public Task CreateRootAsync(CancellationToken ct) => rclone.MkdirAsync(RcloneFs, "", ct);

    public async Task<ScanResult> ScanAsync(FilterSet filter, IProgress<int>? filesFound, CancellationToken ct)
    {
        var result = new ScanResult();
        var items = await rclone.ListAsync(RcloneFs, recurse: true, dirsOnly: false, ct);
        foreach (var item in items)
        {
            if (item.IsDir) continue;
            // Google Docs, Sheets and Slides have no real size and cannot be copied as files.
            if (item.Size < 0) continue;
            if (filter.IsExcluded(item.Path))
            {
                if (!FilterSet.IsInternal(item.Path)) result.AddExcluded(item.Path, false);
                continue;
            }
            result.Add(new FileEntry(item.Path, item.Size, item.ModTime.UtcDateTime));
        }
        filesFound?.Report(result.Files.Count);
        return result;
    }

    public async Task CopyFromAsync(ISyncFileSystem source, string sourcePath, string targetPath, DateTime mtimeUtc,
        bool targetExists, string? historyStamp, CancellationToken ct)
    {
        // Keep the old version first (server-side copy, nothing is downloaded), then overwrite.
        if (targetExists && historyStamp is not null)
            await rclone.CopyFileAsync(RcloneFs, targetPath, RcloneFs, History.PathFor(historyStamp, targetPath), ct);
        await rclone.CopyFileAsync(source.RcloneFs, sourcePath, RcloneFs, targetPath, ct);
    }

    public async Task DeleteAsync(string path, string? historyStamp, CancellationToken ct)
    {
        if (historyStamp is not null)
            await rclone.MoveFileAsync(RcloneFs, path, RcloneFs, History.PathFor(historyStamp, path), ct);
        else
            await rclone.DeleteFileAsync(RcloneFs, path, ct);
    }

    public async Task RemoveEmptyFoldersAsync(IEnumerable<string> folders, CancellationToken ct)
    {
        foreach (var folder in folders.Distinct(PathKey.Comparer).OrderByDescending(f => f.Length))
        {
            var rel = folder;
            while (!string.IsNullOrEmpty(rel))
            {
                try { await rclone.RmdirAsync(RcloneFs, rel, ct); }
                catch (RcloneException) { break; } // not empty, or already gone
                rel = PathKey.Parent(rel);
            }
        }
    }

    public async Task CleanupHistoryAsync(int days, CancellationToken ct)
    {
        var cutoff = DateTime.Now.AddDays(-Math.Max(0, days));
        List<RcloneItem> dirs;
        try
        {
            dirs = await rclone.ListAsync($"{RcloneFs}/{History.Folder}".Replace(":/", ":"), recurse: false, dirsOnly: true, ct);
        }
        catch (RcloneException)
        {
            return; // no history yet
        }
        foreach (var d in dirs)
        {
            if (History.TryParseStamp(d.Name, out var when) && when < cutoff)
            {
                try { await rclone.PurgeAsync(RcloneFs, $"{History.Folder}/{d.Name}", ct); }
                catch (RcloneException) { /* try again next run */ }
            }
        }
    }
}
