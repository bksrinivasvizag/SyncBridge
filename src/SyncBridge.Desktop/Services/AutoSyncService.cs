using Avalonia.Threading;
using SyncBridge.Core.Filters;
using SyncBridge.Core.Locations;
using SyncBridge.Desktop.ViewModels;

namespace SyncBridge.Desktop.Services;

/// <summary>
/// Starts jobs automatically: when watched files change, on a timer, when an external drive is plugged in,
/// and when the app starts. Checks run every few seconds on the UI thread and are cheap.
/// </summary>
public sealed class AutoSyncService : IDisposable
{
    private static readonly TimeSpan TickEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ChangeQuietPeriod = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ChangeMaxDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan IgnoreAfterRun = TimeSpan.FromSeconds(10);

    private readonly MainWindowViewModel _main;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, Watch> _watches = new();
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private HashSet<string> _drives;
    private bool _startupDone;

    private sealed class Watch
    {
        public readonly List<FileSystemWatcher> Watchers = new();
        public readonly object Lock = new();
        public DateTime? FirstChangeUtc;
        public DateTime LastChangeUtc;
    }

    public AutoSyncService(MainWindowViewModel main)
    {
        _main = main;
        _drives = CurrentDrives();
        _main.JobsChanged += RebuildWatchers;
        RebuildWatchers();
        _timer = new DispatcherTimer(TickEvery, DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
    }

    private static HashSet<string> CurrentDrives() =>
        DriveLocator.ListDrives().Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void Tick()
    {
        var now = DateTime.UtcNow;

        var drives = CurrentDrives();
        var plugged = drives.Except(_drives, StringComparer.OrdinalIgnoreCase).ToList();
        var drivesChanged = !drives.SetEquals(_drives);
        _drives = drives;
        if (drivesChanged) RebuildWatchers();

        var startupDue = !_startupDone && now - _startedUtc >= StartupDelay;
        if (_main.AutoPaused)
        {
            if (startupDue) _startupDone = true;
            return;
        }

        foreach (var vm in _main.Jobs.ToList())
        {
            if (vm.IsBusy) continue;
            var job = vm.Model;
            var left = LocationSpec.Parse(job.Left);
            var right = LocationSpec.Parse(job.Right);
            // Skip quietly while a drive is unplugged; the run happens once it is back.
            if (!LocationResolver.IsPresent(left) || !LocationResolver.IsPresent(right)) continue;

            string? reason = null;
            if (startupDue && job.AutoOnStartup) reason = "app started";

            if (reason is null && job.AutoOnDriveConnect && plugged.Count > 0 &&
                plugged.Any(d => IsOnDrive(left, d) || IsOnDrive(right, d)))
                reason = "drive plugged in";

            if (reason is null && job.AutoEveryMinutes > 0)
            {
                var last = job.LastRunUtc ?? DateTime.MinValue;
                if (now - last >= TimeSpan.FromMinutes(job.AutoEveryMinutes)) reason = "schedule";
            }

            if (reason is null && _watches.TryGetValue(job.Id, out var w))
            {
                lock (w.Lock)
                {
                    if (w.FirstChangeUtc is { } first &&
                        (now - w.LastChangeUtc >= ChangeQuietPeriod || now - first >= ChangeMaxDelay))
                        reason = "files changed";
                }
            }

            if (reason is null) continue;
            if (_watches.TryGetValue(job.Id, out var watch))
                lock (watch.Lock) watch.FirstChangeUtc = null;
            _ = _main.RunAsync(vm, analyzeOnly: false, autoReason: reason);
        }

        if (startupDue) _startupDone = true;
    }

    private static bool IsOnDrive(LocationSpec spec, string drive) =>
        spec.Kind == LocationKind.ExternalDrive && string.Equals(spec.DriveName, drive, StringComparison.OrdinalIgnoreCase);

    private void RebuildWatchers()
    {
        foreach (var w in _watches.Values)
            foreach (var fsw in w.Watchers) fsw.Dispose();
        _watches.Clear();

        foreach (var vm in _main.Jobs)
        {
            var job = vm.Model;
            if (!job.AutoOnChange) continue;
            var watch = new Watch();
            foreach (var location in new[] { job.Left, job.Right })
            {
                string? root;
                try
                {
                    var spec = LocationSpec.Parse(location);
                    if (spec.Kind == LocationKind.Cloud) continue; // cloud folders are checked by the timer instead
                    root = _main.Services.Resolver.Open(spec).LocalRoot;
                }
                catch (Exception) { continue; } // drive not connected yet
                if (root is null || !Directory.Exists(root)) continue;

                try
                {
                    var fsw = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    FileSystemEventHandler onChange = (_, e) => OnChanged(vm, watch, e.Name);
                    fsw.Changed += onChange;
                    fsw.Created += onChange;
                    fsw.Deleted += onChange;
                    fsw.Renamed += (_, e) => OnChanged(vm, watch, e.Name);
                    fsw.Error += (_, _) => OnChanged(vm, watch, null); // buffer overflow: something changed
                    fsw.EnableRaisingEvents = true;
                    watch.Watchers.Add(fsw);
                }
                catch (Exception) { /* folder not watchable (e.g. some network shares) */ }
            }
            if (watch.Watchers.Count > 0) _watches[job.Id] = watch;
        }
    }

    private static void OnChanged(JobViewModel vm, Watch watch, string? relativeName)
    {
        if (relativeName is not null)
        {
            var name = relativeName.Replace('\\', '/');
            if (name.StartsWith(FilterSet.DataFolder, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(FilterSet.PartialSuffix, StringComparison.OrdinalIgnoreCase))
                return;
        }
        // Our own copies cause file events too; ignore them.
        if (vm.IsBusy || DateTime.UtcNow - vm.LastFinishedUtc < IgnoreAfterRun) return;
        lock (watch.Lock)
        {
            var now = DateTime.UtcNow;
            watch.FirstChangeUtc ??= now;
            watch.LastChangeUtc = now;
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _main.JobsChanged -= RebuildWatchers;
        foreach (var w in _watches.Values)
            foreach (var fsw in w.Watchers) fsw.Dispose();
        _watches.Clear();
    }
}
