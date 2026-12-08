using SyncBridge.Core.Models;

namespace SyncBridge.Core.Engine;

/// <summary>
/// Works out what a run must do from the two scans and the saved state. Pure logic, no file access.
/// </summary>
public static class Planner
{
    public static SyncPlan Build(SyncJob job, ScanResult left, ScanResult right, SyncState state)
    {
        var plan = new SyncPlan
        {
            Job = job, LeftFileCount = left.Files.Count, RightFileCount = right.Files.Count,
            LeftExcluded = left.ExcludedCount, RightExcluded = right.ExcludedCount,
            LeftFiles = left.Files, RightFiles = right.Files,
        };
        var seenExcluded = new HashSet<string>(PathKey.Comparer);
        foreach (var e in left.ExcludedPaths.Concat(right.ExcludedPaths))
            if (seenExcluded.Add(PathKey.Of(e.Path))) plan.ExcludedPaths.Add(e);
        plan.Warnings.AddRange(left.Warnings.Select(w => "Left: " + w));
        plan.Warnings.AddRange(right.Warnings.Select(w => "Right: " + w));

        var tolerance = TimeSpan.FromSeconds(Math.Max(0, job.TimeToleranceSeconds));
        var unreadable = left.UnreadableDirs.Concat(right.UnreadableDirs).ToList();

        var keys = new HashSet<string>(PathKey.Comparer);
        keys.UnionWith(left.Files.Keys);
        keys.UnionWith(right.Files.Keys);
        if (job.Mode == SyncMode.TwoWay) keys.UnionWith(state.Entries.Keys);

        foreach (var key in keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            // Never act on files inside a folder we could not read: they would look deleted.
            if (unreadable.Any(d => PathKey.IsUnder(key, d)))
            {
                if (state.Entries.TryGetValue(key, out var keep)) plan.UnchangedState[key] = keep;
                continue;
            }

            left.Files.TryGetValue(key, out var l);
            right.Files.TryGetValue(key, out var r);
            state.Entries.TryGetValue(key, out var s);

            if (l is not null && r is not null && Same(l, r, tolerance))
            {
                plan.UnchangedState[key] = StateEntry.From(l, r);
                continue;
            }

            var action = job.Mode switch
            {
                SyncMode.Backup => PlanBackup(key, l, r),
                SyncMode.Mirror => PlanMirror(key, l, r),
                _ => PlanTwoWay(job, key, l, r, s, tolerance),
            };

            if (action is null)
            {
                // Nothing to do. Remember the pair only when both exist (backup mode leaves extras on the right).
                if (l is not null && r is not null && s is not null) plan.UnchangedState[key] = s;
                continue;
            }

            if (action.Kind == ActionKind.Conflict && s is not null) plan.UnchangedState[key] = s;
            plan.Actions.Add(action);
        }

        CheckSafety(job, plan, left, right, state);
        return plan;
    }

    private static SyncAction? PlanBackup(string key, FileEntry? l, FileEntry? r)
    {
        if (l is null) return null; // extra files on the right are kept
        return new SyncAction(ActionKind.CopyLeftToRight, key, l, r, r is null ? "New on the left" : "Changed on the left");
    }

    private static SyncAction? PlanMirror(string key, FileEntry? l, FileEntry? r)
    {
        if (l is null && r is not null) return new SyncAction(ActionKind.DeleteRight, key, l, r, "Not on the left");
        if (l is null) return null;
        return new SyncAction(ActionKind.CopyLeftToRight, key, l, r, r is null ? "New on the left" : "Different on the right");
    }

    private static SyncAction? PlanTwoWay(SyncJob job, string key, FileEntry? l, FileEntry? r, StateEntry? s, TimeSpan tol)
    {
        if (s is null)
        {
            // Never seen in sync before: nothing gets deleted, only copied.
            if (l is not null && r is null) return new SyncAction(ActionKind.CopyLeftToRight, key, l, r, "New on the left");
            if (l is null && r is not null) return new SyncAction(ActionKind.CopyRightToLeft, key, l, r, "New on the right");
            if (l is null || r is null) return null;
            return ResolveConflict(job, key, l, r, tol, "Different on both sides (first sync)");
        }

        var leftChanged = l is null || !Same(l, s.LeftSize, s.LeftMtimeUtc, tol);
        var rightChanged = r is null || !Same(r, s.RightSize, s.RightMtimeUtc, tol);

        if (!leftChanged && !rightChanged) return null;

        if (leftChanged && !rightChanged)
            return l is not null
                ? new SyncAction(ActionKind.CopyLeftToRight, key, l, r, "Changed on the left")
                : r is not null ? new SyncAction(ActionKind.DeleteRight, key, l, r, "Deleted on the left") : null;

        if (!leftChanged && rightChanged)
            return r is not null
                ? new SyncAction(ActionKind.CopyRightToLeft, key, l, r, "Changed on the right")
                : l is not null ? new SyncAction(ActionKind.DeleteLeft, key, l, r, "Deleted on the right") : null;

        // Changed on both sides.
        if (l is null && r is null) return null;
        if (l is not null && r is null) return new SyncAction(ActionKind.CopyLeftToRight, key, l, r, "Changed on the left, deleted on the right (kept the change)", IsConflict: true);
        if (l is null && r is not null) return new SyncAction(ActionKind.CopyRightToLeft, key, l, r, "Changed on the right, deleted on the left (kept the change)", IsConflict: true);
        return ResolveConflict(job, key, l!, r!, tol, "Changed on both sides");
    }

    private static SyncAction ResolveConflict(SyncJob job, string key, FileEntry l, FileEntry r, TimeSpan tol, string why)
    {
        switch (job.Conflicts)
        {
            case ConflictPolicy.LeftWins:
                return new SyncAction(ActionKind.CopyLeftToRight, key, l, r, why + ": left wins", IsConflict: true);
            case ConflictPolicy.RightWins:
                return new SyncAction(ActionKind.CopyRightToLeft, key, l, r, why + ": right wins", IsConflict: true);
            case ConflictPolicy.NewerWins:
                var diff = l.MtimeUtc - r.MtimeUtc;
                if (diff > tol) return new SyncAction(ActionKind.CopyLeftToRight, key, l, r, why + ": left is newer", IsConflict: true);
                if (-diff > tol) return new SyncAction(ActionKind.CopyRightToLeft, key, l, r, why + ": right is newer", IsConflict: true);
                return new SyncAction(ActionKind.Conflict, key, l, r, why + ": same time, different size. Skipped", IsConflict: true);
            default:
                return new SyncAction(ActionKind.Conflict, key, l, r, why + ": skipped", IsConflict: true);
        }
    }

    private static void CheckSafety(SyncJob job, SyncPlan plan, ScanResult left, ScanResult right, SyncState state)
    {
        var messages = new List<string>();

        // A side that suddenly looks empty usually means a disconnected drive or a moved folder.
        var known = state.Entries.Count > 0 ? $", but it had {state.Entries.Count:N0} files at the last sync" : "";
        if (left.Files.Count == 0 && plan.DeleteOnRight > 0)
            messages.Add($"The left side is empty{known}. Every file on the right would be deleted.");
        if (right.Files.Count == 0 && plan.DeleteOnLeft > 0)
            messages.Add($"The right side is empty{known}. Every file on the left would be deleted.");

        var pct = Math.Clamp(job.MaxDeletePercent, 1, 100);
        if (left.Files.Count > 0 && TooMany(plan.DeleteOnRight, right.Files.Count, pct))
            messages.Add($"{plan.DeleteOnRight:N0} of {right.Files.Count:N0} files on the right would be deleted.");
        if (right.Files.Count > 0 && TooMany(plan.DeleteOnLeft, left.Files.Count, pct))
            messages.Add($"{plan.DeleteOnLeft:N0} of {left.Files.Count:N0} files on the left would be deleted.");

        if (messages.Count > 0) plan.SafetyWarning = string.Join(" ", messages);
    }

    private static bool TooMany(int deletes, int total, int pct) =>
        deletes >= 10 && total > 0 && deletes * 100.0 / total > pct;

    internal static bool Same(FileEntry a, FileEntry b, TimeSpan tol) => Same(a, b.Size, b.MtimeUtc, tol);

    internal static bool Same(FileEntry a, long size, DateTime mtimeUtc, TimeSpan tol) =>
        a.Size == size && (a.MtimeUtc - mtimeUtc).Duration() <= tol;
}
