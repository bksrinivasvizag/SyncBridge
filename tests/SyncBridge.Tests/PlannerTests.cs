using SyncBridge.Core.Engine;
using SyncBridge.Core.Models;

namespace SyncBridge.Tests;

public class PlannerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);

    private static ScanResult Side(params (string Path, long Size, int Minutes)[] files)
    {
        var s = new ScanResult();
        foreach (var f in files) s.Add(new FileEntry(f.Path, f.Size, T0.AddMinutes(f.Minutes)));
        return s;
    }

    private static SyncState State(params (string Path, long Size, int Minutes)[] files)
    {
        var st = new SyncState();
        foreach (var f in files)
            st.Entries[PathKey.Of(f.Path)] = new StateEntry(f.Size, T0.AddMinutes(f.Minutes), f.Size, T0.AddMinutes(f.Minutes));
        return st;
    }

    private static SyncJob Job(SyncMode mode, ConflictPolicy policy = ConflictPolicy.NewerWins) =>
        new() { Mode = mode, Conflicts = policy };

    private static ActionKind? KindFor(SyncPlan plan, string path) =>
        plan.Actions.FirstOrDefault(a => a.Key.Equals(PathKey.Of(path), StringComparison.OrdinalIgnoreCase))?.Kind;

    [Fact]
    public void TwoWay_first_run_copies_in_both_directions_and_deletes_nothing()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            Side(("a.txt", 1, 0), ("same.txt", 5, 0)),
            Side(("b.txt", 2, 0), ("same.txt", 5, 0)),
            new SyncState());

        Assert.Equal(ActionKind.CopyLeftToRight, KindFor(plan, "a.txt"));
        Assert.Equal(ActionKind.CopyRightToLeft, KindFor(plan, "b.txt"));
        Assert.Null(KindFor(plan, "same.txt"));
        Assert.True(plan.UnchangedState.ContainsKey("same.txt"));
        Assert.Equal(0, plan.DeleteOnLeft + plan.DeleteOnRight);
    }

    [Fact]
    public void TwoWay_change_on_left_is_copied_right()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            Side(("doc.txt", 20, 5)),
            Side(("doc.txt", 10, 0)),
            State(("doc.txt", 10, 0)));
        Assert.Equal(ActionKind.CopyLeftToRight, KindFor(plan, "doc.txt"));
        Assert.False(plan.Actions[0].IsConflict);
    }

    [Fact]
    public void TwoWay_change_on_right_is_copied_left()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            Side(("doc.txt", 10, 0)),
            Side(("doc.txt", 30, 9)),
            State(("doc.txt", 10, 0)));
        Assert.Equal(ActionKind.CopyRightToLeft, KindFor(plan, "doc.txt"));
    }

    [Fact]
    public void TwoWay_deletion_on_left_is_repeated_on_right()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            Side(),
            Side(("gone.txt", 10, 0), ("keep.txt", 1, 0)),
            State(("gone.txt", 10, 0)));
        Assert.Equal(ActionKind.DeleteRight, KindFor(plan, "gone.txt"));
        Assert.Equal(ActionKind.CopyRightToLeft, KindFor(plan, "keep.txt"));
    }

    [Fact]
    public void TwoWay_deletion_on_right_is_repeated_on_left()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            Side(("gone.txt", 10, 0)),
            Side(),
            State(("gone.txt", 10, 0)));
        Assert.Equal(ActionKind.DeleteLeft, KindFor(plan, "gone.txt"));
    }

    [Fact]
    public void TwoWay_modified_beats_deleted()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            Side(("x.txt", 99, 30)),
            Side(),
            State(("x.txt", 10, 0)));
        var a = Assert.Single(plan.Actions);
        Assert.Equal(ActionKind.CopyLeftToRight, a.Kind);
        Assert.True(a.IsConflict);
    }

    [Fact]
    public void TwoWay_deleted_on_both_sides_is_forgotten()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay), Side(), Side(), State(("x.txt", 10, 0)));
        Assert.Empty(plan.Actions);
        Assert.Empty(plan.UnchangedState);
    }

    [Theory]
    [InlineData(ConflictPolicy.NewerWins, ActionKind.CopyRightToLeft)]
    [InlineData(ConflictPolicy.LeftWins, ActionKind.CopyLeftToRight)]
    [InlineData(ConflictPolicy.RightWins, ActionKind.CopyRightToLeft)]
    [InlineData(ConflictPolicy.Skip, ActionKind.Conflict)]
    public void TwoWay_conflict_follows_policy(ConflictPolicy policy, ActionKind expected)
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay, policy),
            Side(("c.txt", 11, 5)),
            Side(("c.txt", 12, 10)), // right is newer
            State(("c.txt", 10, 0)));
        var a = Assert.Single(plan.Actions);
        Assert.Equal(expected, a.Kind);
        Assert.True(a.IsConflict);
    }

    [Fact]
    public void Skipped_conflict_keeps_old_state_so_it_is_still_a_conflict_next_time()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay, ConflictPolicy.Skip),
            Side(("c.txt", 11, 5)), Side(("c.txt", 12, 10)), State(("c.txt", 10, 0)));
        Assert.True(plan.UnchangedState.ContainsKey("c.txt"));
    }

    [Fact]
    public void Times_within_tolerance_count_as_equal()
    {
        var left = new ScanResult();
        left.Add(new FileEntry("f.bin", 100, T0));
        var right = new ScanResult();
        right.Add(new FileEntry("f.bin", 100, T0.AddSeconds(1.5))); // FAT/exFAT and cloud round times
        var plan = Planner.Build(Job(SyncMode.Mirror), left, right, new SyncState());
        Assert.Empty(plan.Actions);
    }

    [Fact]
    public void Backup_copies_new_and_changed_but_never_deletes()
    {
        var plan = Planner.Build(Job(SyncMode.Backup),
            Side(("new.txt", 1, 0), ("changed.txt", 2, 5)),
            Side(("changed.txt", 1, 0), ("extra.txt", 3, 0)),
            new SyncState());
        Assert.Equal(ActionKind.CopyLeftToRight, KindFor(plan, "new.txt"));
        Assert.Equal(ActionKind.CopyLeftToRight, KindFor(plan, "changed.txt"));
        Assert.Null(KindFor(plan, "extra.txt"));
        Assert.Equal(0, plan.DeleteOnRight);
    }

    [Fact]
    public void Mirror_removes_extra_files_on_the_right()
    {
        var plan = Planner.Build(Job(SyncMode.Mirror),
            Side(("a.txt", 1, 0)),
            Side(("a.txt", 1, 0), ("extra.txt", 3, 0)),
            new SyncState());
        Assert.Equal(ActionKind.DeleteRight, KindFor(plan, "extra.txt"));
        Assert.Single(plan.Actions);
    }

    [Fact]
    public void Mass_deletion_needs_confirmation()
    {
        var right = Enumerable.Range(0, 40).Select(i => ($"f{i}.txt", 1L, 0)).ToArray();
        var left = right.Take(10).ToArray();
        var plan = Planner.Build(Job(SyncMode.Mirror), Side(left), Side(right), new SyncState());
        Assert.Equal(30, plan.DeleteOnRight);
        Assert.NotNull(plan.SafetyWarning);
    }

    [Fact]
    public void Empty_left_side_needs_confirmation_even_for_a_few_files()
    {
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            Side(),
            Side(("a.txt", 1, 0), ("b.txt", 1, 0)),
            State(("a.txt", 1, 0), ("b.txt", 1, 0)));
        Assert.Equal(2, plan.DeleteOnRight);
        Assert.NotNull(plan.SafetyWarning);
    }

    [Fact]
    public void Small_normal_deletions_pass_the_safety_check()
    {
        var files = Enumerable.Range(0, 100).Select(i => ($"f{i}.txt", 1L, 0)).ToArray();
        var plan = Planner.Build(Job(SyncMode.Mirror), Side(files.Skip(5).ToArray()), Side(files), new SyncState());
        Assert.Equal(5, plan.DeleteOnRight);
        Assert.Null(plan.SafetyWarning);
    }

    [Fact]
    public void Files_under_an_unreadable_folder_are_never_deleted()
    {
        var left = Side(("ok.txt", 1, 0));
        left.UnreadableDirs.Add("Private");
        var plan = Planner.Build(Job(SyncMode.TwoWay),
            left,
            Side(("ok.txt", 1, 0), ("Private/secret.txt", 5, 0)),
            State(("ok.txt", 1, 0), ("Private/secret.txt", 5, 0)));
        Assert.Empty(plan.Actions);
        Assert.True(plan.UnchangedState.ContainsKey("Private/secret.txt"));
    }

    [Fact]
    public void Paths_match_regardless_of_case_and_unicode_form()
    {
        var nfd = "Café.txt"; // how macOS may store "Café.txt"
        var plan = Planner.Build(Job(SyncMode.Mirror),
            Side(("FOLDER/Café.txt", 4, 0)),
            Side(("folder/" + nfd, 4, 0)),
            new SyncState());
        Assert.Empty(plan.Actions);
    }
}
