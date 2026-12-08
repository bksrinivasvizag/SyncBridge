using System.Text;
using SyncBridge.Core;
using SyncBridge.Core.Engine;
using SyncBridge.Core.Filters;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Tests;

/// <summary>Skip rules made from the Changes list, and "Skip this time".</summary>
public sealed class ExcludeAndSkipTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "syncbridge-exclude", Guid.NewGuid().ToString("N")[..8]);
    private readonly string _left;
    private readonly string _right;
    private readonly SyncRunner _runner;

    public ExcludeAndSkipTests()
    {
        _left = Path.Combine(_root, "left");
        _right = Path.Combine(_root, "right");
        Directory.CreateDirectory(_left);
        Directory.CreateDirectory(_right);
        _runner = new SyncRunner(new LocationResolver(new RcloneHost(null, Path.Combine(_root, "logs"))),
            new StateStore(Path.Combine(_root, "state")), new FileLog(Path.Combine(_root, "logs")));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    private static void Write(string root, string rel, string content)
    {
        var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
    }

    private bool Exists(string root, string rel) => File.Exists(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public void Rules_made_from_the_changes_list()
    {
        Assert.Equal("/Videos/2026/clip.mp4", FilterSet.RuleForPath(@"Videos\2026\clip.mp4"));
        Assert.Equal("/Videos/2026", FilterSet.RuleForPath("Videos/2026/"));
        Assert.Equal("*.mp4", FilterSet.RuleForExtension("Videos/clip.MP4"));
        Assert.Null(FilterSet.RuleForExtension("Videos/README"));

        var f = new FilterSet([FilterSet.RuleForPath("Videos/2026"), FilterSet.RuleForPath("docs/one.txt"), "*.mp4"]);
        Assert.True(f.IsExcluded("Videos/2026/a.jpg"));
        Assert.False(f.IsExcluded("Videos/2025/a.jpg"));
        Assert.True(f.IsExcluded("docs/one.txt"));
        Assert.False(f.IsExcluded("docs/two.txt"));
        Assert.True(f.IsExcluded("Music/song.MP4"));
    }

    [Fact]
    public void Rule_typed_on_Windows_matches_Mac_style_accented_names()
    {
        var rule = FilterSet.RuleForPath("docs/Café menu.txt");                        // one character for é
        var macPath = "docs/Café menu.txt";                                       // e + accent, as macOS may store it
        Assert.True(new FilterSet([rule]).IsExcluded(macPath));
        Assert.True(new FilterSet(["Café*"]).IsExcludedEntry("docs/" + "Café menu.txt".Normalize(NormalizationForm.FormD), "Café menu.txt"));
    }

    [Fact]
    public void Internal_history_is_not_counted_as_excluded()
    {
        Assert.True(FilterSet.IsInternal(".syncdata"));
        Assert.True(FilterSet.IsInternal(".syncdata/history/x.txt"));
        Assert.True(FilterSet.IsInternal("big.iso.syncpart"));
        Assert.False(FilterSet.IsInternal("Thumbs.db"));
    }

    [Fact]
    public async Task Analysis_counts_what_the_rules_left_out()
    {
        Write(_left, "keep.txt", "k");
        Write(_left, "Thumbs.db", "t");
        Write(_left, "cache/a.bin", "a");
        Write(_left, "cache/b.bin", "b");
        var job = new SyncJob { Left = _left, Right = _right, Mode = SyncMode.Backup };
        job.Excludes.Add("cache");
        var (plan, _) = await _runner.AnalyzeAsync(job, null, CancellationToken.None);
        Assert.Single(plan.Actions);
        Assert.Equal(2, plan.LeftExcluded); // Thumbs.db and the cache folder (a skipped folder counts once)
    }

    [Fact]
    public async Task Skip_this_time_leaves_the_file_for_the_next_run()
    {
        Write(_left, "a.txt", "A");
        Write(_left, "b.txt", "B");
        var job = new SyncJob { Left = _left, Right = _right, Mode = SyncMode.Backup };

        var skip = new HashSet<string>(PathKey.Comparer) { PathKey.Of("b.txt") };
        var r = await _runner.SyncAsync(job, null, null, CancellationToken.None, skip);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(1, r.Copied);
        Assert.Equal(1, r.SkippedByUser);
        Assert.Contains("skipped this time", r.Message);
        Assert.True(Exists(_right, "a.txt"));
        Assert.False(Exists(_right, "b.txt"));

        r = await _runner.SyncAsync(job, null, null, CancellationToken.None);
        Assert.Equal(1, r.Copied);
        Assert.True(Exists(_right, "b.txt"));
    }

    [Fact]
    public async Task Skipped_deletion_in_two_way_stays_pending()
    {
        Write(_left, "x.txt", "X");
        Write(_left, "keep.txt", "K"); // so the left side is not empty (that would trip the safety check instead)
        var job = new SyncJob { Left = _left, Right = _right, Mode = SyncMode.TwoWay };
        await _runner.SyncAsync(job, null, null, CancellationToken.None);
        File.Delete(Path.Combine(_left, "x.txt"));

        var skip = new HashSet<string>(PathKey.Comparer) { PathKey.Of("x.txt") };
        var r = await _runner.SyncAsync(job, null, null, CancellationToken.None, skip);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(1, r.SkippedByUser);
        Assert.Equal(0, r.Deleted);
        Assert.True(Exists(_right, "x.txt"), "skipped deletion must not happen");
        Assert.False(Exists(_left, "x.txt"), "and the file must not be copied back either");

        r = await _runner.SyncAsync(job, null, null, CancellationToken.None);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(1, r.Deleted);
        Assert.False(Exists(_right, "x.txt"));
    }

    [Fact]
    public async Task Excluding_a_folder_in_mirror_mode_protects_it_at_the_destination()
    {
        Write(_left, "a.txt", "A");
        Write(_right, "Keep/old.txt", "only on the destination");
        var job = new SyncJob { Left = _left, Right = _right, Mode = SyncMode.Mirror };
        job.Excludes.Add(FilterSet.RuleForPath("Keep"));
        var r = await _runner.SyncAsync(job, null, null, CancellationToken.None);
        Assert.Equal(0, r.Deleted);
        Assert.True(Exists(_right, "Keep/old.txt"));
    }
}
