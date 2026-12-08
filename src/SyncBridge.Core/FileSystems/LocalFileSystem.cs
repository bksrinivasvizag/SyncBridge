using SyncBridge.Core.Filters;
using SyncBridge.Core.Models;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Core.FileSystems;

/// <summary>A folder on this computer, a network share or an external drive.</summary>
public sealed class LocalFileSystem(string root, string display, RcloneHost? rclone) : ISyncFileSystem
{
    private const int BufferSize = 1 << 20;

    public string Root { get; } = Path.GetFullPath(root);
    public string Display { get; } = display;
    public string RcloneFs => Root;
    public string? LocalRoot => Root;
    public bool IsCloud => false;

    private string Full(string relativePath) =>
        Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public Task<bool> RootExistsAsync(CancellationToken ct) => Task.FromResult(Directory.Exists(Root));

    public Task CreateRootAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Root);
        return Task.CompletedTask;
    }

    public Task<ScanResult> ScanAsync(FilterSet filter, IProgress<int>? filesFound, CancellationToken ct) =>
        Task.Run(() => Scan(filter, filesFound, ct), ct);

    private ScanResult Scan(FilterSet filter, IProgress<int>? filesFound, CancellationToken ct)
    {
        var result = new ScanResult();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0, // include hidden and system files; filters decide what to skip
            ReturnSpecialDirectories = false,
        };

        var pending = new Stack<(DirectoryInfo Dir, string Rel)>();
        pending.Push((new DirectoryInfo(Root), ""));

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, rel) = pending.Pop();
            try
            {
                foreach (var info in dir.EnumerateFileSystemInfos("*", options))
                {
                    var childRel = rel.Length == 0 ? info.Name : rel + "/" + info.Name;
                    if (filter.IsExcludedEntry(childRel, info.Name))
                    {
                        if (!FilterSet.IsInternal(childRel)) result.AddExcluded(childRel, info is DirectoryInfo);
                        continue;
                    }

                    if (info is DirectoryInfo sub)
                    {
                        // Do not follow junctions or symbolic links: they can loop or point outside the job.
                        if (sub.LinkTarget is not null)
                        {
                            result.Warnings.Add($"Skipped linked folder {childRel}");
                            continue;
                        }
                        pending.Push((sub, childRel));
                    }
                    else if (info is FileInfo file)
                    {
                        result.Add(new FileEntry(childRel, file.Length, file.LastWriteTimeUtc));
                        if (result.Files.Count % 2000 == 0) filesFound?.Report(result.Files.Count);
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                if (rel.Length == 0) throw; // cannot read the root at all
                result.UnreadableDirs.Add(PathKey.Of(rel));
                result.Warnings.Add($"Could not read folder {rel}: {ex.Message}");
            }
        }

        filesFound?.Report(result.Files.Count);
        return result;
    }

    public async Task CopyFromAsync(ISyncFileSystem source, string sourcePath, string targetPath, DateTime mtimeUtc,
        bool targetExists, string? historyStamp, CancellationToken ct)
    {
        var target = Full(targetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        if (source is LocalFileSystem local)
        {
            var src = local.Full(sourcePath);
            var tmp = target + FilterSet.PartialSuffix;
            try
            {
                await using (var input = new FileStream(src, FileMode.Open, FileAccess.Read,
                                 FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize,
                                 FileOptions.Asynchronous))
                {
                    await input.CopyToAsync(output, BufferSize, ct);
                }
                File.SetLastWriteTimeUtc(tmp, mtimeUtc);

                if (File.Exists(target)) PrepareToReplace(targetPath, historyStamp);
                File.Move(tmp, target, overwrite: true);
            }
            catch
            {
                TryDelete(tmp);
                throw;
            }
            return;
        }

        // Cloud to local: rclone downloads into a temporary name and renames when complete.
        if (rclone is null) throw new InvalidOperationException("rclone is needed to copy from a cloud location.");
        if (File.Exists(target)) PrepareToReplace(targetPath, historyStamp);
        await rclone.CopyFileAsync(source.RcloneFs, sourcePath, RcloneFs, targetPath, ct);
    }

    /// <summary>Clears read-only and keeps the current version in history (if enabled) before it is replaced.</summary>
    private void PrepareToReplace(string relativePath, string? historyStamp)
    {
        var target = Full(relativePath);
        ClearReadOnly(target);
        if (historyStamp is not null) MoveToHistory(relativePath, historyStamp);
    }

    public Task DeleteAsync(string path, string? historyStamp, CancellationToken ct)
    {
        var full = Full(path);
        if (!File.Exists(full)) return Task.CompletedTask;
        ClearReadOnly(full);
        if (historyStamp is not null) MoveToHistory(path, historyStamp);
        else File.Delete(full);
        return Task.CompletedTask;
    }

    private void MoveToHistory(string relativePath, string stamp)
    {
        var from = Full(relativePath);
        var to = Full(History.PathFor(stamp, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        HideDataFolder();
        if (File.Exists(to)) to = UniqueName(to);
        File.Move(from, to);
    }

    private void HideDataFolder()
    {
        var data = Path.Combine(Root, FilterSet.DataFolder);
        if (!OperatingSystem.IsWindows() || !Directory.Exists(data)) return;
        try
        {
            var info = new DirectoryInfo(data);
            if (!info.Attributes.HasFlag(FileAttributes.Hidden)) info.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception) { /* cosmetic only */ }
    }

    public Task RemoveEmptyFoldersAsync(IEnumerable<string> folders, CancellationToken ct)
    {
        foreach (var folder in folders.Distinct(PathKey.Comparer).OrderByDescending(f => f.Length))
        {
            var rel = folder;
            while (!string.IsNullOrEmpty(rel))
            {
                var full = Full(rel);
                try
                {
                    if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any()) break;
                    Directory.Delete(full);
                }
                catch (Exception) { break; }
                rel = PathKey.Parent(rel);
            }
        }
        return Task.CompletedTask;
    }

    public Task CleanupHistoryAsync(int days, CancellationToken ct)
    {
        var folder = Full(History.Folder);
        if (!Directory.Exists(folder)) return Task.CompletedTask;
        var cutoff = DateTime.Now.AddDays(-Math.Max(0, days));
        foreach (var dir in Directory.EnumerateDirectories(folder))
        {
            if (History.TryParseStamp(Path.GetFileName(dir), out var when) && when < cutoff)
            {
                try { DeleteTree(dir); }
                catch (Exception) { /* try again next run */ }
            }
        }
        return Task.CompletedTask;
    }

    private static void DeleteTree(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            ClearReadOnly(f);
        Directory.Delete(dir, recursive: true);
    }

    private static void ClearReadOnly(string file)
    {
        try
        {
            if (!File.Exists(file)) return;
            var attrs = File.GetAttributes(file);
            if (attrs.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
        }
        catch (Exception) { /* the move or delete will report the real problem */ }
    }

    private static string UniqueName(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception) { /* leftover .syncpart files are excluded from scans */ }
    }
}
