using SyncBridge.Core;
using SyncBridge.Core.Engine;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Tests;

/// <summary>End-to-end runs on real temporary folders.</summary>
public sealed class RunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "syncbridge-tests", Guid.NewGuid().ToString("N")[..8]);
    private readonly string _left;
    private readonly string _right;
    private readonly SyncRunner _runner;
    private readonly List<LogLine> _log = new();

    public RunnerTests()
    {
        _left = Path.Combine(_root, "left");
        _right = Path.Combine(_root, "right");
        Directory.CreateDirectory(_left);
        var log = new FileLog(Path.Combine(_root, "logs"));
        log.LineWritten += l => { lock (_log) _log.Add(l); };
        _runner = new SyncRunner(new LocationResolver(new RcloneHost(null, Path.Combine(_root, "logs"))),
            new StateStore(Path.Combine(_root, "state")), log);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    private SyncJob Job(SyncMode mode) => new() { Name = "test", Left = _left, Right = _right, Mode = mode };

    private static void Write(string root, string rel, string content, int minutesAgo = 0)
    {
        var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-minutesAgo));
    }

    private static string? Read(string root, string rel)
    {
        var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(p) ? File.ReadAllText(p) : null;
    }

    private static IEnumerable<string> HistoryFiles(string root)
    {
        var h = Path.Combine(root, ".syncdata", "history");
        return Directory.Exists(h) ? Directory.EnumerateFiles(h, "*", SearchOption.AllDirectories) : [];
    }

    private async Task<SyncResult> Sync(SyncJob job, bool confirm = false)
    {
        var r = await _runner.SyncAsync(job, confirm ? _ => Task.FromResult(true) : null, null, CancellationToken.None);
        Assert.True(r.Ok || r.Message.Contains("safety", StringComparison.OrdinalIgnoreCase), r.Message + " " + string.Join("; ", r.Errors));
        return r;
    }

    [Fact]
    public async Task Two_way_sync_round_trip_with_history()
    {
        var job = Job(SyncMode.TwoWay);
        Write(_left, "docs/a.txt", "A1", 60);
        Write(_left, "docs/sub/b.txt", "B1", 60);
        Directory.CreateDirectory(_right);
        Write(_right, "music/c.mp3", "C1", 60);

        var first = await Sync(job);
        Assert.Equal(3, first.Copied);
        Assert.Equal("A1", Read(_right, "docs/a.txt"));
        Assert.Equal("C1", Read(_left, "music/c.mp3"));
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(_left, "docs", "a.txt")),
            File.GetLastWriteTimeUtc(Path.Combine(_right, "docs", "a.txt")));

        // Second run: nothing to do.
        var second = await Sync(job);
        Assert.Equal(0, second.Copied + second.Deleted);

        // Edit on the left, delete on the right.
        Write(_left, "docs/a.txt", "A2-longer", 0);
        File.Delete(Path.Combine(_right, "docs", "sub", "b.txt"));

        var third = await Sync(job);
        Assert.Equal(1, third.Copied);
        Assert.Equal(1, third.Deleted);
        Assert.Equal("A2-longer", Read(_right, "docs/a.txt"));
        Assert.Null(Read(_left, "docs/sub/b.txt"));
        Assert.False(Directory.Exists(Path.Combine(_left, "docs", "sub")), "emptied folder should be removed");

        // Old versions were kept, not destroyed.
        Assert.Contains(HistoryFiles(_right), f => File.ReadAllText(f) == "A1");
        Assert.Contains(HistoryFiles(_left), f => File.ReadAllText(f) == "B1");
    }

    [Fact]
    public async Task Backup_creates_missing_destination_and_keeps_extras()
    {
        var job = Job(SyncMode.Backup);
        Write(_left, "a.txt", "A");
        var r = await Sync(job);
        Assert.Equal(1, r.Copied);
        Write(_right, "only-on-backup.txt", "X");
        File.Delete(Path.Combine(_left, "a.txt"));

        r = await Sync(job);
        Assert.Equal(0, r.Deleted);
        Assert.Equal("A", Read(_right, "a.txt"));
        Assert.Equal("X", Read(_right, "only-on-backup.txt"));
    }

    [Fact]
    public async Task Mirror_removes_extras_into_history()
    {
        var job = Job(SyncMode.Mirror);
        Write(_left, "a.txt", "A");
        Directory.CreateDirectory(_right);
        Write(_right, "extra.txt", "X");
        var r = await Sync(job);
        Assert.Equal(1, r.Copied);
        Assert.Equal(1, r.Deleted);
        Assert.Null(Read(_right, "extra.txt"));
        Assert.Contains(HistoryFiles(_right), f => File.ReadAllText(f) == "X");
    }

    [Fact]
    public async Task Missing_folder_after_a_sync_stops_the_run()
    {
        var job = Job(SyncMode.TwoWay);
        Write(_left, "a.txt", "A");
        await Sync(job);
        Directory.Delete(_right, recursive: true); // like an unplugged drive

        var r = await _runner.SyncAsync(job, null, null, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("missing", r.Message);
        Assert.Equal("A", Read(_left, "a.txt"));
    }

    [Fact]
    public async Task Emptied_side_is_held_back_by_safety_check()
    {
        var job = Job(SyncMode.TwoWay);
        for (var i = 0; i < 5; i++) Write(_left, $"f{i}.txt", "x");
        await Sync(job);
        foreach (var f in Directory.GetFiles(_right)) File.Delete(f);

        var r = await _runner.SyncAsync(job, null, null, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("safety", r.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(5, Directory.GetFiles(_left).Length);

        // A person confirming it lets it through.
        r = await Sync(job, confirm: true);
        Assert.Equal(5, r.Deleted);
    }

    [Fact]
    public async Task Excluded_files_are_not_copied()
    {
        var job = Job(SyncMode.Backup);
        job.Excludes.Add("*.tmp");
        Write(_left, "keep.txt", "k");
        Write(_left, "skip.tmp", "s");
        Write(_left, "Thumbs.db", "t");
        await Sync(job);
        Assert.NotNull(Read(_right, "keep.txt"));
        Assert.Null(Read(_right, "skip.tmp"));
        Assert.Null(Read(_right, "Thumbs.db"));
    }

    [Fact]
    public async Task Cancelled_run_keeps_finished_work()
    {
        var job = Job(SyncMode.Backup);
        for (var i = 0; i < 50; i++) Write(_left, $"f{i:00}.bin", new string('x', 10_000));
        using var cts = new CancellationTokenSource();
        var count = 0;
        var progress = new SyncProgressSink(p => { if (p.Phase == SyncPhase.Copying && ++count == 10) cts.Cancel(); });
        var r = await _runner.SyncAsync(job, null, progress, cts.Token);
        Assert.True(r.Cancelled);

        var next = await Sync(job);
        Assert.Equal(50, Directory.GetFiles(_right).Length);
        Assert.True(next.Copied < 50, "files finished before the stop should not be copied again");
    }

    /// <summary>Synchronous progress sink (Progress&lt;T&gt; posts asynchronously).</summary>
    private sealed class SyncProgressSink(Action<SyncProgress> onReport) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => onReport(value);
    }
}
