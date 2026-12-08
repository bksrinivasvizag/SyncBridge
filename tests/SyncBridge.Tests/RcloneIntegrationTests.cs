using SyncBridge.Core;
using SyncBridge.Core.Engine;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Tests;

/// <summary>
/// Runs the cloud code path against real rclone, using an "alias" account that points at a temporary folder.
/// A private rclone config file is used, so the person's own rclone accounts are never read or changed.
/// Skipped (passes trivially) when rclone is not installed.
/// </summary>
public sealed class RcloneIntegrationTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "syncbridge-rclone", Guid.NewGuid().ToString("N")[..8]);
    private string _cloudDir = "";
    private string _local = "";
    private RcloneHost? _rclone;
    private SyncRunner? _runner;
    private readonly List<string> _errors = new();

    private bool Available => _rclone is not null;

    public Task InitializeAsync()
    {
        if (RcloneHost.Locate(null) is null)
        {
            // Set SYNCBRIDGE_REQUIRE_RCLONE=1 to make sure these tests really ran.
            if (Environment.GetEnvironmentVariable("SYNCBRIDGE_REQUIRE_RCLONE") == "1")
                throw new InvalidOperationException("rclone was not found, so the cloud tests could not run.");
            return Task.CompletedTask;
        }
        _cloudDir = Path.Combine(_root, "fake-cloud");
        _local = Path.Combine(_root, "local");
        Directory.CreateDirectory(_cloudDir);
        Directory.CreateDirectory(_local);
        var conf = Path.Combine(_root, "rclone.conf");
        File.WriteAllText(conf, $"[fakecloud]\ntype = alias\nremote = {_cloudDir.Replace('\\', '/')}\n");
        Environment.SetEnvironmentVariable("RCLONE_CONFIG", conf); // inherited by the rclone process

        _rclone = new RcloneHost(null, Path.Combine(_root, "logs"));
        var log = new FileLog(Path.Combine(_root, "logs"));
        log.LineWritten += l => { if (l.Level == LogLevel.Error) lock (_errors) _errors.Add(l.Message); };
        _runner = new SyncRunner(new LocationResolver(_rclone), new StateStore(Path.Combine(_root, "state")), log);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_rclone is not null) await _rclone.DisposeAsync();
        Environment.SetEnvironmentVariable("RCLONE_CONFIG", null);
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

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

    private string CloudFolder => Path.Combine(_cloudDir, "Backups", "Docs");

    private async Task<SyncResult> Sync(SyncJob job)
    {
        var r = await _runner!.SyncAsync(job, _ => Task.FromResult(true), null, CancellationToken.None);
        Assert.True(r.Ok, r.Message + " | " + string.Join(" | ", r.Errors) + " | " + string.Join(" | ", _errors));
        return r;
    }

    [Fact]
    public async Task Lists_accounts_from_rclone()
    {
        if (!Available) return;
        var accounts = await _rclone!.ListAccountsAsync(CancellationToken.None);
        var a = Assert.Single(accounts, x => x.Name == "fakecloud");
        Assert.Equal("alias", a.Type);
    }

    [Fact]
    public async Task Two_way_sync_with_a_cloud_folder()
    {
        if (!Available) return;
        var job = new SyncJob
        {
            Name = "cloud test",
            Left = _local,
            Right = LocationSpec.InCloud("fakecloud", "Backups/Docs").ToString(),
            Mode = SyncMode.TwoWay,
        };
        Write(_local, "a.txt", "A1", 60);
        Write(_local, "sub/deep/b.txt", "B1", 60);
        Write(_local, "Thumbs.db", "skip", 60);

        // First run creates the cloud folder and uploads.
        var r = await Sync(job);
        Assert.Equal(2, r.Copied);
        Assert.Equal("A1", Read(CloudFolder, "a.txt"));
        Assert.Equal("B1", Read(CloudFolder, "sub/deep/b.txt"));
        Assert.Null(Read(CloudFolder, "Thumbs.db"));
        var localTime = File.GetLastWriteTimeUtc(Path.Combine(_local, "a.txt"));
        var cloudTime = File.GetLastWriteTimeUtc(Path.Combine(CloudFolder, "a.txt"));
        Assert.True((localTime - cloudTime).Duration() < TimeSpan.FromSeconds(2), "modified time kept on upload");

        // Nothing to do on a second run.
        r = await Sync(job);
        Assert.Equal(0, r.Copied + r.Deleted);

        // Change locally, add in the cloud, delete in the cloud.
        Write(_local, "a.txt", "A2-changed", 0);
        Write(CloudFolder, "from-cloud.txt", "C1", 5);
        File.Delete(Path.Combine(CloudFolder, "sub", "deep", "b.txt"));

        r = await Sync(job);
        Assert.Equal(2, r.Copied);  // a.txt up, from-cloud.txt down
        Assert.Equal(1, r.Deleted); // b.txt removed locally
        Assert.Equal("A2-changed", Read(CloudFolder, "a.txt"));
        Assert.Equal("C1", Read(_local, "from-cloud.txt"));
        Assert.Null(Read(_local, "sub/deep/b.txt"));

        // The replaced cloud version and the deleted local file were kept in history.
        var cloudHistory = Directory.GetFiles(Path.Combine(CloudFolder, ".syncdata", "history"), "*", SearchOption.AllDirectories);
        Assert.Contains(cloudHistory, f => File.ReadAllText(f) == "A1");
        var localHistory = Directory.GetFiles(Path.Combine(_local, ".syncdata", "history"), "*", SearchOption.AllDirectories);
        Assert.Contains(localHistory, f => File.ReadAllText(f) == "B1");

        // History folders are not synced to the other side.
        r = await Sync(job);
        Assert.Equal(0, r.Copied + r.Deleted);
    }

    [Fact]
    public async Task Mirror_to_cloud_removes_extras_and_cleans_old_history()
    {
        if (!Available) return;
        var job = new SyncJob
        {
            Name = "mirror test",
            Left = _local,
            Right = LocationSpec.InCloud("fakecloud", "Backups/Docs").ToString(),
            Mode = SyncMode.Mirror,
            HistoryDays = 30,
        };
        Write(_local, "keep.txt", "K", 30);
        Write(CloudFolder, "extra.txt", "X", 30);
        Write(CloudFolder, ".syncdata/history/2020-01-01_000000/ancient.txt", "old", 30);

        var r = await Sync(job);
        Assert.Equal(1, r.Copied);
        Assert.Equal(1, r.Deleted);
        Assert.Null(Read(CloudFolder, "extra.txt"));
        Assert.False(Directory.Exists(Path.Combine(CloudFolder, ".syncdata", "history", "2020-01-01_000000")), "old history purged");
        var history = Directory.GetFiles(Path.Combine(CloudFolder, ".syncdata", "history"), "*", SearchOption.AllDirectories);
        Assert.Contains(history, f => File.ReadAllText(f) == "X");
    }

    [Fact]
    public async Task Backup_from_cloud_to_local_drive()
    {
        if (!Available) return;
        Write(CloudFolder, "photo.jpg", new string('p', 50_000), 100);
        Write(CloudFolder, "album/2.jpg", new string('q', 20_000), 100);
        var job = new SyncJob
        {
            Name = "download test",
            Left = LocationSpec.InCloud("fakecloud", "Backups/Docs").ToString(),
            Right = _local,
            Mode = SyncMode.Backup,
        };
        var r = await Sync(job);
        Assert.Equal(2, r.Copied);
        Assert.Equal(50_000, new FileInfo(Path.Combine(_local, "photo.jpg")).Length);

        // A changed cloud file replaces the local copy; the old one goes to history.
        Write(CloudFolder, "photo.jpg", "new", 0);
        r = await Sync(job);
        Assert.Equal(1, r.Copied);
        Assert.Equal("new", Read(_local, "photo.jpg"));
        var history = Directory.GetFiles(Path.Combine(_local, ".syncdata", "history"), "*", SearchOption.AllDirectories);
        Assert.Single(history);
    }

    [Fact]
    public async Task Folder_picker_lists_and_creates_cloud_folders()
    {
        if (!Available) return;
        Directory.CreateDirectory(Path.Combine(_cloudDir, "Music"));
        Directory.CreateDirectory(Path.Combine(_cloudDir, "Backups", "PC"));
        var top = await _rclone!.ListFoldersAsync("fakecloud", "", CancellationToken.None);
        Assert.Equal(["Backups", "Music"], top);

        await _rclone.MkdirAsync("fakecloud:Backups", "New folder", CancellationToken.None);
        var inBackups = await _rclone.ListFoldersAsync("fakecloud", "Backups", CancellationToken.None);
        Assert.Contains("New folder", inBackups);
        Assert.Contains("PC", inBackups);
    }

    [Fact]
    public async Task Adding_an_account_walks_rclone_setup_and_verifies_it()
    {
        if (!Available) return;
        var target = Path.Combine(_root, "made-target");
        Directory.CreateDirectory(target);
        var (ok, output) = await _rclone!.CreateAccountAsync("made", "alias", ["remote=" + target.Replace('\\', '/')], null, CancellationToken.None);
        Assert.True(ok, output);
        var accounts = await _rclone.ListAccountsAsync(CancellationToken.None);
        Assert.Contains(accounts, a => a.Name == "made" && a.Type == "alias");
    }

    [Fact]
    public async Task Failed_account_setup_leaves_nothing_behind()
    {
        if (!Available) return;
        var (ok, output) = await _rclone!.CreateAccountAsync("broken", "no-such-service", [], null, CancellationToken.None);
        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(output));
        var accounts = await _rclone.ListAccountsAsync(CancellationToken.None);
        Assert.DoesNotContain(accounts, a => a.Name == "broken");
    }

    [Fact]
    public async Task Missing_account_gives_a_clear_error()
    {
        if (!Available) return;
        var job = new SyncJob
        {
            Name = "bad account",
            Left = _local,
            Right = LocationSpec.InCloud("no-such-account", "x").ToString(),
            Mode = SyncMode.Backup,
        };
        var r = await _runner!.SyncAsync(job, null, null, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("no-such-account", r.Message);
    }
}
