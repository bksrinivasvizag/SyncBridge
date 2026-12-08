using SyncBridge.Core.Engine;
using SyncBridge.Core.Models;

namespace SyncBridge.Tests;

public class FolderTreeTests
{
    private static readonly DateTime T = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static ScanResult Side(params (string Path, long Size)[] files)
    {
        var s = new ScanResult();
        foreach (var f in files) s.Add(new FileEntry(f.Path, f.Size, T));
        return s;
    }

    [Fact]
    public void Shows_every_file_and_folder_with_totals()
    {
        var left = Side(("Photos/2026/a.jpg", 100), ("Photos/2026/b.jpg", 200), ("Docs/plan.txt", 10), ("top.txt", 5));
        left.AddExcluded("cache", isFolder: true);
        left.AddExcluded("Photos/Thumbs.db", isFolder: false);
        var right = Side(("Photos/2026/a.jpg", 100), ("Docs/plan.txt", 99), ("Old/extra.txt", 7));
        var plan = Planner.Build(new SyncJob { Mode = SyncMode.Backup }, left, right, new SyncState());

        var root = FolderTree.Build(plan);

        Assert.Equal(5, root.TotalFiles);            // a.jpg, b.jpg, plan.txt, top.txt, extra.txt (a.jpg and plan.txt are on both sides, counted once)
        Assert.Equal(5, root.TotalFolders);          // Photos, Photos/2026, Docs, Old, cache
        Assert.Equal(3, root.Changes);               // b.jpg copy, plan.txt update, top.txt copy
        Assert.Equal(2, root.Excluded);

        var photos = root.Folders["Photos"];
        Assert.Equal(2, photos.TotalFiles);
        Assert.Equal(1, photos.CopyRight);
        Assert.Equal(1, photos.InSync);
        Assert.Equal(1, photos.Excluded);
        Assert.Contains(photos.Files, f => f.Name == "Thumbs.db" && f.State == TreeFileState.Excluded);

        Assert.Equal(4, root.LeftFiles);
        Assert.Equal(3, root.RightFiles);
        Assert.Equal(2, photos.LeftFiles);
        Assert.Equal(1, photos.RightFiles);
        var plan2 = root.Folders["Docs"].Files.Single();
        Assert.Equal(10, plan2.Left!.Size);
        Assert.Equal(99, plan2.Right!.Size);
        Assert.Null(root.Folders["Old"].Files.Single().Left);

        Assert.True(root.Folders["cache"].IsExcluded);
        Assert.Equal(TreeFileState.OnlyRight, root.Folders["Old"].Files.Single().State);
        Assert.Equal(TreeFileState.Change, root.Files.Single(f => f.Name == "top.txt").State);
    }

    [Fact]
    public void Deletions_and_folder_paths_are_counted_per_folder()
    {
        var left = Side(("keep.txt", 1));
        var right = Side(("keep.txt", 1), ("Music/old/a.mp3", 50), ("Music/old/b.mp3", 60));
        var plan = Planner.Build(new SyncJob { Mode = SyncMode.Mirror }, left, right, new SyncState());
        var root = FolderTree.Build(plan);
        var old = root.Folders["Music"].Folders["old"];
        Assert.Equal("Music/old", old.Path);
        Assert.Equal(2, old.Deletes);
        Assert.Equal(2, root.Folders["Music"].Deletes);
        Assert.Equal(2, root.Deletes);
    }
}
