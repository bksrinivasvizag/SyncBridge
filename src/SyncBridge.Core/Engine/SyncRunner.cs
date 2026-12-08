using System.Diagnostics;
using SyncBridge.Core.FileSystems;
using SyncBridge.Core.Filters;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;

namespace SyncBridge.Core.Engine;

public enum SyncPhase { Connecting, Scanning, Copying, Deleting, Finishing, Done }

public sealed record SyncProgress(SyncPhase Phase, string Message, int Done = 0, int Total = 0, long BytesDone = 0, long BytesTotal = 0)
{
    public double Fraction => BytesTotal > 0 ? (double)BytesDone / BytesTotal : Total > 0 ? (double)Done / Total : 0;
}

public sealed class SyncResult
{
    public bool Ok { get; set; }
    public bool Cancelled { get; set; }
    public string Message { get; set; } = "";
    public int Copied { get; set; }
    public int Deleted { get; set; }
    public int Skipped { get; set; }
    /// <summary>Changes left out because the person chose "Skip this time".</summary>
    public int SkippedByUser { get; set; }
    public long Bytes { get; set; }
    public List<string> Errors { get; } = new();
    public TimeSpan Duration { get; set; }
    public SyncPlan? Plan { get; set; }
}

/// <summary>Both sides of a job, opened and checked.</summary>
public sealed record OpenedJob(SyncJob Job, ISyncFileSystem Left, ISyncFileSystem Right);

/// <summary>Analyzes and runs jobs.</summary>
public sealed class SyncRunner(LocationResolver resolver, StateStore stateStore, ILog logSink)
{
    private readonly StateStore _states = stateStore;
    private readonly ILog _log = logSink;

    /// <summary>Scans both sides and works out what a sync would do. Changes nothing.</summary>
    public async Task<(SyncPlan Plan, OpenedJob Opened)> AnalyzeAsync(SyncJob job, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new SyncProgress(SyncPhase.Connecting, "Opening folders…"));
        var opened = new OpenedJob(job, resolver.Open(job.Left), resolver.Open(job.Right));
        var state = _states.Load(job);

        await EnsureRootAsync(opened.Left, "left", job, state, ct);
        await EnsureRootAsync(opened.Right, "right", job, state, ct);

        var filter = new FilterSet(job.Excludes);
        int leftCount = 0, rightCount = 0;
        void Report() => progress?.Report(new SyncProgress(SyncPhase.Scanning, $"Scanning… {leftCount:N0} files on the left, {rightCount:N0} on the right"));
        Report();

        var leftTask = opened.Left.ScanAsync(filter, new Progress<int>(n => { leftCount = n; Report(); }), ct);
        var rightTask = opened.Right.ScanAsync(filter, new Progress<int>(n => { rightCount = n; Report(); }), ct);
        await Task.WhenAll(leftTask, rightTask);

        var plan = Planner.Build(job, leftTask.Result, rightTask.Result, state);
        _log.Info(job, $"Analyzed: {plan.LeftFileCount:N0} files on the left, {plan.RightFileCount:N0} on the right. {plan.Summary()}");
        foreach (var w in plan.Warnings.Take(50)) _log.Warn(job, w);
        if (plan.SafetyWarning is not null) _log.Warn(job, "Safety check: " + plan.SafetyWarning);
        return (plan, opened);
    }

    /// <summary>
    /// Scans, plans and carries out a sync.
    /// <paramref name="confirmSafety"/> is asked when the plan would delete an unusual number of files;
    /// when it is null (automatic runs) such a plan is not carried out.
    /// </summary>
    /// <param name="skipThisRun">Files (path keys) to leave out of this run only. They stay pending for the next run.</param>
    public async Task<SyncResult> SyncAsync(SyncJob job, Func<SyncPlan, Task<bool>>? confirmSafety,
        IProgress<SyncProgress>? progress, CancellationToken ct, IReadOnlySet<string>? skipThisRun = null)
    {
        var sw = Stopwatch.StartNew();
        var result = new SyncResult();
        try
        {
            var (plan, opened) = await AnalyzeAsync(job, progress, ct);
            result.Plan = plan;
            if (skipThisRun is { Count: > 0 })
            {
                plan.SkipForThisRun(skipThisRun);
                if (plan.SkippedByUser.Count > 0) _log.Info(job, $"Skipping {plan.SkippedByUser.Count:N0} file(s) this time, as you chose.");
            }

            if (plan.SafetyWarning is not null)
            {
                var go = confirmSafety is not null && await confirmSafety(plan);
                if (!go)
                {
                    result.Message = "Stopped by the safety check: " + plan.SafetyWarning;
                    _log.Warn(job, result.Message);
                    return Finish(job, result, sw);
                }
                _log.Info(job, "Safety check confirmed by user.");
            }

            await new Execution(this, opened, plan, result, progress).RunAsync(ct);
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
            result.Message = "Stopped.";
            _log.Warn(job, "Run stopped by user.");
        }
        catch (Exception ex)
        {
            result.Message = ex is LocationUnavailableException or Rclone.RcloneException or IOException or UnauthorizedAccessException
                ? ex.Message
                : $"{ex.GetType().Name}: {ex.Message}";
            if (ex is UnauthorizedAccessException && OperatingSystem.IsMacOS())
                result.Message += " macOS may be blocking access: open System Settings > Privacy & Security > Files and Folders, " +
                                  "and allow SyncBridge (or add it to Full Disk Access).";
            _log.Error(job, result.Message);
        }
        return Finish(job, result, sw);
    }

    private SyncResult Finish(SyncJob job, SyncResult result, Stopwatch sw)
    {
        result.Duration = sw.Elapsed;
        if (!result.Cancelled && string.IsNullOrEmpty(result.Message))
        {
            if (result.Errors.Count == 0)
            {
                result.Ok = true;
                result.Message = result.Copied + result.Deleted == 0 ? "Everything is in sync." : Done(result);
            }
            else
            {
                result.Message = $"Finished with {result.Errors.Count:N0} error{(result.Errors.Count == 1 ? "" : "s")} (see Log). {Done(result)}";
            }
            if (result.Skipped > 0) result.Message += $" {result.Skipped:N0} conflict{(result.Skipped == 1 ? "" : "s")} skipped.";
            if (result.SkippedByUser > 0) result.Message += $" {result.SkippedByUser:N0} file{(result.SkippedByUser == 1 ? "" : "s")} skipped this time, as you chose.";
            if (result.Ok) _log.Info(job, result.Message); else _log.Warn(job, result.Message);
        }

        job.LastRunUtc = DateTime.UtcNow;
        job.LastRunOk = result.Ok;
        job.LastResult = result.Message;
        return result;
    }

    private static string Done(SyncResult r)
    {
        var parts = new List<string>();
        if (r.Copied > 0) parts.Add($"copied {r.Copied:N0} file{(r.Copied == 1 ? "" : "s")} ({Format.Bytes(r.Bytes)})");
        if (r.Deleted > 0) parts.Add($"deleted {r.Deleted:N0}");
        if (parts.Count == 0) parts.Add("nothing changed");
        var text = string.Join(", ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..] + " in " + Format.Duration(r.Duration) + ".";
    }

    private async Task EnsureRootAsync(ISyncFileSystem fs, string side, SyncJob job, SyncState state, CancellationToken ct)
    {
        if (await fs.RootExistsAsync(ct)) return;
        if (state.Entries.Count > 0)
            throw new LocationUnavailableException(
                $"The {side} folder is missing: {fs.Display}. It existed at the last sync, so nothing was changed. " +
                "Is the drive connected, or was the folder moved or renamed?");
        _log.Info(job, $"Creating the {side} folder {fs.Display}");
        await fs.CreateRootAsync(ct);
    }

    /// <summary>Carries out one plan: copies first, then deletions, then tidies up.</summary>
    private sealed class Execution
    {
        private readonly SyncRunner _runner;
        private readonly OpenedJob _opened;
        private readonly SyncPlan _plan;
        private readonly SyncResult _result;
        private readonly IProgress<SyncProgress>? _progress;
        private readonly SyncJob _job;
        private readonly SyncState _oldState;
        private readonly SyncState _state;
        private readonly string? _stamp;
        private readonly Stopwatch _sinceSave = Stopwatch.StartNew();
        private readonly int _total;
        private readonly long _bytesTotal;
        private int _done;
        private long _bytesDone;

        public Execution(SyncRunner runner, OpenedJob opened, SyncPlan plan, SyncResult result, IProgress<SyncProgress>? progress)
        {
            _runner = runner;
            _opened = opened;
            _plan = plan;
            _result = result;
            _progress = progress;
            _job = opened.Job;
            _oldState = runner._states.Load(_job);
            _state = new SyncState { Left = _job.Left, Right = _job.Right, Mode = _job.Mode, Entries = new(plan.UnchangedState, PathKey.Comparer) };
            _stamp = _job.KeepHistory ? History.NewStamp() : null;
            _total = plan.Actions.Count(a => a.IsCopy || a.IsDelete);
            _bytesTotal = plan.BytesToTransfer;
        }

        private ILog Log => _runner._log;

        public async Task RunAsync(CancellationToken ct)
        {
            var copies = _plan.Actions.Where(a => a.IsCopy).ToList();
            var deletes = _plan.Actions.Where(a => a.IsDelete).ToList();
            var skipped = _plan.Actions.Where(a => a.Kind == ActionKind.Conflict).ToList();
            _result.Skipped = skipped.Count;
            foreach (var a in skipped) KeepOldState(a);
            // Files skipped "this time" keep their old record, so the next run still sees them as changed.
            _result.SkippedByUser = _plan.SkippedByUser.Count;
            foreach (var a in _plan.SkippedByUser) KeepOldState(a);

            var emptiedLeft = new List<string>();
            var emptiedRight = new List<string>();
            try
            {
                var parallel = _job.ParallelTransfers > 0 ? _job.ParallelTransfers
                    : _opened.Left.IsCloud || _opened.Right.IsCloud ? 4 : 1;
                await Parallel.ForEachAsync(copies,
                    new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct },
                    async (a, token) => await CopyAsync(a, token));

                // Deletions come after copies, so a failed copy never leaves a file missing on both sides.
                foreach (var a in deletes)
                {
                    ct.ThrowIfCancellationRequested();
                    var parent = await DeleteAsync(a, ct);
                    if (parent is not null) (a.Kind == ActionKind.DeleteLeft ? emptiedLeft : emptiedRight).Add(parent);
                }
            }
            catch (OperationCanceledException)
            {
                SavePartialState();
                throw;
            }

            _progress?.Report(new SyncProgress(SyncPhase.Finishing, "Finishing…", _done, _total, _bytesDone, _bytesTotal));
            if (emptiedLeft.Count > 0) await _opened.Left.RemoveEmptyFoldersAsync(emptiedLeft, ct);
            if (emptiedRight.Count > 0) await _opened.Right.RemoveEmptyFoldersAsync(emptiedRight, ct);

            lock (_state) _runner._states.Save(_job, _state);

            if (_job.KeepHistory)
            {
                try
                {
                    await _opened.Left.CleanupHistoryAsync(_job.HistoryDays, ct);
                    await _opened.Right.CleanupHistoryAsync(_job.HistoryDays, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn(_job, "Could not clean up old history: " + ex.Message);
                }
            }
            _progress?.Report(new SyncProgress(SyncPhase.Done, "Done", _done, _total, _bytesDone, _bytesTotal));
        }

        private async Task CopyAsync(SyncAction a, CancellationToken ct)
        {
            var toRight = a.Kind == ActionKind.CopyLeftToRight;
            var src = toRight ? a.Left! : a.Right!;
            var existing = toRight ? a.Right : a.Left;
            var (from, to) = toRight ? (_opened.Left, _opened.Right) : (_opened.Right, _opened.Left);
            var arrow = toRight ? "→" : "←";
            _progress?.Report(new SyncProgress(SyncPhase.Copying, $"{arrow} {a.DisplayPath}", _done, _total,
                Interlocked.Read(ref _bytesDone), _bytesTotal));
            try
            {
                var targetPath = existing?.Path ?? src.Path;
                await to.CopyFromAsync(from, src.Path, targetPath, src.MtimeUtc, existing is not null, _stamp, ct);
                var copied = src with { Path = targetPath };
                lock (_state) _state.Entries[a.Key] = toRight ? StateEntry.From(src, copied) : StateEntry.From(copied, src);
                lock (_result)
                {
                    _result.Copied++;
                    _result.Bytes += src.Size;
                }
                Log.Detail(_job, $"Copied {arrow} {a.DisplayPath} ({a.Reason})");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Fail(a, $"Could not copy {a.DisplayPath}: {ex.Message}");
            }
            Interlocked.Add(ref _bytesDone, src.Size);
            Interlocked.Increment(ref _done);
            Checkpoint();
        }

        /// <summary>Returns the parent folder of the deleted file, so it can be removed if now empty.</summary>
        private async Task<string?> DeleteAsync(SyncAction a, CancellationToken ct)
        {
            var onLeft = a.Kind == ActionKind.DeleteLeft;
            var entry = onLeft ? a.Left! : a.Right!;
            var fs = onLeft ? _opened.Left : _opened.Right;
            var side = onLeft ? "left" : "right";
            _progress?.Report(new SyncProgress(SyncPhase.Deleting, $"✕ {entry.Path}", _done, _total, _bytesDone, _bytesTotal));
            string? parent = null;
            try
            {
                await fs.DeleteAsync(entry.Path, _stamp, ct);
                lock (_state) _state.Entries.Remove(a.Key);
                _result.Deleted++;
                parent = PathKey.Parent(entry.Path);
                Log.Detail(_job, $"{(_stamp is null ? "Deleted" : "Moved to history")} on the {side}: {entry.Path} ({a.Reason})");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Fail(a, $"Could not delete {entry.Path} on the {side}: {ex.Message}");
            }
            Interlocked.Increment(ref _done);
            Checkpoint();
            return parent;
        }

        private void Fail(SyncAction a, string message)
        {
            KeepOldState(a);
            lock (_result) _result.Errors.Add(message);
            Log.Error(_job, message);
        }

        /// <summary>A failed or skipped file keeps its previous state, so the next run decides with the same knowledge.</summary>
        private void KeepOldState(SyncAction a)
        {
            lock (_state)
            {
                if (_oldState.Entries.TryGetValue(a.Key, out var s)) _state.Entries[a.Key] = s;
                else _state.Entries.Remove(a.Key);
            }
        }

        private void Checkpoint()
        {
            if (_sinceSave.Elapsed < TimeSpan.FromSeconds(30)) return;
            lock (_state)
            {
                if (_sinceSave.Elapsed < TimeSpan.FromSeconds(30)) return;
                SavePartialState();
            }
        }

        /// <summary>Saves finished work on top of the old state, so an interrupted run loses nothing.</summary>
        private void SavePartialState()
        {
            lock (_state)
            {
                var snapshot = new SyncState
                {
                    Left = _state.Left, Right = _state.Right, Mode = _state.Mode,
                    Entries = new(_oldState.Entries, PathKey.Comparer),
                };
                foreach (var (k, v) in _state.Entries) snapshot.Entries[k] = v;
                _runner._states.Save(_job, snapshot);
                _sinceSave.Restart();
            }
        }
    }
}
