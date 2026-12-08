using System.Text;

namespace SyncBridge.Core.Models;

/// <summary>One file found on one side of a job.</summary>
/// <param name="Path">Relative path as it exists on that side, with '/' separators.</param>
public sealed record FileEntry(string Path, long Size, DateTime MtimeUtc);

/// <summary>Result of scanning one side.</summary>
public sealed class ScanResult
{
    public Dictionary<string, FileEntry> Files { get; } = new(PathKey.Comparer);

    /// <summary>Folders that could not be read. Files under them are left alone, never treated as deleted.</summary>
    public HashSet<string> UnreadableDirs { get; } = new(PathKey.Comparer);

    public List<string> Warnings { get; } = new();

    /// <summary>Files and folders left out because of the job's skip rules (a skipped folder counts once).</summary>
    public int ExcludedCount { get; set; }

    /// <summary>The items left out by skip rules (first <see cref="MaxExcludedPaths"/>), for showing in the folder view.</summary>
    public List<(string Path, bool IsFolder)> ExcludedPaths { get; } = new();

    public const int MaxExcludedPaths = 10000;

    public void AddExcluded(string path, bool isFolder)
    {
        ExcludedCount++;
        if (ExcludedPaths.Count < MaxExcludedPaths) ExcludedPaths.Add((path, isFolder));
    }

    public void Add(FileEntry entry)
    {
        var key = PathKey.Of(entry.Path);
        if (!Files.TryAdd(key, entry))
            Warnings.Add($"Two files differ only by letter case or accents, skipped the second one: {entry.Path}");
    }
}

/// <summary>Normalises relative paths so the same file matches on Windows, macOS and cloud drives.</summary>
public static class PathKey
{
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static string Of(string relativePath) =>
        relativePath.Replace('\\', '/').Trim('/').Normalize(NormalizationForm.FormC);

    public static string? Parent(string relativePath)
    {
        var i = relativePath.LastIndexOf('/');
        return i <= 0 ? null : relativePath[..i];
    }

    /// <summary>True if <paramref name="path"/> is <paramref name="dir"/> or lies inside it.</summary>
    public static bool IsUnder(string path, string dir) =>
        path.Equals(dir, StringComparison.OrdinalIgnoreCase) ||
        (path.Length > dir.Length && path[dir.Length] == '/' && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase));
}
