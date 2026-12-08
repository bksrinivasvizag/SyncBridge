using SyncBridge.Core.Models;

namespace SyncBridge.Core.Engine;

public enum TreeFileState
{
    /// <summary>Will be copied, updated, deleted, or is a conflict.</summary>
    Change,
    /// <summary>Same on both sides.</summary>
    InSync,
    /// <summary>Only on the left, and the job leaves it that way.</summary>
    OnlyLeft,
    /// <summary>Only on the right, and the job leaves it that way (for example extra files in a backup).</summary>
    OnlyRight,
    /// <summary>Left out by a skip rule.</summary>
    Excluded,
}

/// <param name="Left">The file on the left side, if it is there.</param>
/// <param name="Right">The file on the right side, if it is there.</param>
public sealed record TreeFile(string Name, string Path, string Key, TreeFileState State, SyncAction? Action, long Size,
    FileEntry? Left = null, FileEntry? Right = null);

/// <summary>One folder in the folder view, with totals for everything inside it.</summary>
public sealed class TreeFolder(string name, string path)
{
    public string Name { get; } = name;
    public string Path { get; } = path;

    /// <summary>The folder itself is left out by a skip rule (its contents were not scanned).</summary>
    public bool IsExcluded { get; set; }

    public Dictionary<string, TreeFolder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<TreeFile> Files { get; } = new();

    public int TotalFiles { get; set; }
    public int TotalFolders { get; set; }
    public int CopyRight { get; set; }
    public int CopyLeft { get; set; }
    public int Deletes { get; set; }
    public int Conflicts { get; set; }
    public int InSync { get; set; }
    public int OneSide { get; set; }
    public int Excluded { get; set; }
    public long TotalBytes { get; set; }
    public long ChangeBytes { get; set; }

    /// <summary>Files (and their size) inside this folder on each side.</summary>
    public int LeftFiles { get; set; }
    public int RightFiles { get; set; }
    public long LeftBytes { get; set; }
    public long RightBytes { get; set; }

    public int Changes => CopyRight + CopyLeft + Deletes + Conflicts;
}

/// <summary>Builds the folder view from a plan: every file on either side, plus what the skip rules left out.</summary>
public static class FolderTree
{
    public static TreeFolder Build(SyncPlan plan)
    {
        var root = new TreeFolder("", "");
        var actions = new Dictionary<string, SyncAction>(PathKey.Comparer);
        foreach (var a in plan.Actions.Concat(plan.SkippedByUser)) actions.TryAdd(a.Key, a);

        var keys = new HashSet<string>(plan.LeftFiles.Keys, PathKey.Comparer);
        keys.UnionWith(plan.RightFiles.Keys);
        keys.UnionWith(actions.Keys);

        foreach (var key in keys)
        {
            plan.LeftFiles.TryGetValue(key, out var l);
            plan.RightFiles.TryGetValue(key, out var r);
            actions.TryGetValue(key, out var action);
            var path = l?.Path ?? r?.Path ?? action?.DisplayPath ?? key;
            var state = action is not null ? TreeFileState.Change
                : l is not null && r is not null ? TreeFileState.InSync
                : l is not null ? TreeFileState.OnlyLeft
                : TreeFileState.OnlyRight;
            var size = l?.Size ?? r?.Size ?? 0;
            AddFile(root, path, key, state, action, size, l, r);
        }

        foreach (var (path, isFolder) in plan.ExcludedPaths)
        {
            if (isFolder)
            {
                var chain = EnsureFolders(root, path.Replace('\\', '/').Trim('/'));
                var folder = chain[^1];
                if (folder.IsExcluded) continue;
                folder.IsExcluded = true;
                foreach (var f in chain.Take(chain.Count - 1)) f.Excluded++;
                folder.Excluded++;
            }
            else
            {
                AddFile(root, path, PathKey.Of(path), TreeFileState.Excluded, null, 0);
            }
        }

        CountFolders(root);
        return root;
    }

    private static void AddFile(TreeFolder root, string path, string key, TreeFileState state, SyncAction? action, long size,
        FileEntry? left = null, FileEntry? right = null)
    {
        path = path.Replace('\\', '/').Trim('/');
        var slash = path.LastIndexOf('/');
        var chain = EnsureFolders(root, slash < 0 ? "" : path[..slash]);
        chain[^1].Files.Add(new TreeFile(slash < 0 ? path : path[(slash + 1)..], path, key, state, action, size, left, right));
        foreach (var f in chain)
        {
            if (left is not null) { f.LeftFiles++; f.LeftBytes += left.Size; }
            if (right is not null) { f.RightFiles++; f.RightBytes += right.Size; }
            switch (state)
            {
                case TreeFileState.Excluded:
                    f.Excluded++;
                    continue;
                case TreeFileState.InSync:
                    f.InSync++;
                    break;
                case TreeFileState.OnlyLeft or TreeFileState.OnlyRight:
                    f.OneSide++;
                    break;
                default:
                    switch (action!.Kind)
                    {
                        case ActionKind.CopyLeftToRight: f.CopyRight++; break;
                        case ActionKind.CopyRightToLeft: f.CopyLeft++; break;
                        case ActionKind.DeleteLeft or ActionKind.DeleteRight: f.Deletes++; break;
                        default: f.Conflicts++; break;
                    }
                    f.ChangeBytes += action.TransferBytes;
                    break;
            }
            f.TotalFiles++;
            f.TotalBytes += size;
        }
    }

    /// <summary>Returns the chain of folders from the root down to <paramref name="folderPath"/>, creating any missing.</summary>
    private static List<TreeFolder> EnsureFolders(TreeFolder root, string folderPath)
    {
        var chain = new List<TreeFolder> { root };
        if (folderPath.Length == 0) return chain;
        var current = root;
        var walked = "";
        foreach (var part in folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            walked = walked.Length == 0 ? part : walked + "/" + part;
            if (!current.Folders.TryGetValue(part.Normalize(System.Text.NormalizationForm.FormC), out var next))
            {
                next = new TreeFolder(part, walked);
                current.Folders[part.Normalize(System.Text.NormalizationForm.FormC)] = next;
            }
            current = next;
            chain.Add(current);
        }
        return chain;
    }

    private static int CountFolders(TreeFolder folder)
    {
        var count = 0;
        foreach (var sub in folder.Folders.Values) count += 1 + CountFolders(sub);
        folder.TotalFolders = count;
        return count;
    }
}
