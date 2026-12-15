// The Merge Conflicts view model against a scripted git service and a recording sync service: what
// each file in conflict offers, Finish and Abort, the three-pane comparison, and that the view shows
// itself when a merge is first seen (start-up recovery, or a Sync that stopped on conflicts).
// Invented paths and text.

using System.Text;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using FakeGit = ThIDE.Tests.SourceControlViewModelTests.FakeGit;
using FakeSync = ThIDE.Tests.SourceControlViewModelTests.FakeSync;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class ConflictsViewModelTests
{
    private static readonly string Top = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-conflicts-vm", "area"));
    private static readonly string Root = Path.Combine(Top, "cave");

    private static GitFileEntry U(string path, char x = 'U', char y = 'U') => new(path, GitFileState.Conflicted, x, y);

    private static GitSnapshot Snap(GitOperation op, params GitFileEntry[] entries) => Snap(Root, op, entries);

    private static GitSnapshot Snap(string root, GitOperation op, params GitFileEntry[] entries)
    {
        var g = Path.Combine(Top, ".git");
        var repo = new GitRepository(root, Top, g, g, "MH", "RM", "RA", "CP", "RV");
        var status = new RepoStatus(new GitBranchInfo("main", "0123456789abcdef", "origin/main", 1, 1), entries, op);
        return new GitSnapshot(GitRepoState.Ready, root, repo, status, new GitStatusIndex(Top, status));
    }

    private readonly Dictionary<string, byte[]> _disk = new();

    private void OnDisk(string repoPath, string text) => _disk[GitChangeGroups.FullPath(Top, repoPath)] = Encoding.UTF8.GetBytes(text);

    private ConflictsViewModel Vm(FakeGit git, FakeSync? sync = null) =>
        new(git, sync ?? new FakeSync(), documents: null, readFile: p => _disk.TryGetValue(p, out var b) ? b : null);

    [Fact]
    public void Each_file_offers_what_its_conflict_allows() => UiThread.Run(() =>
    {
        OnDisk("cave/a.th", "survey a\n<<<<<<< HEAD\nx\n=======\ny\n>>>>>>> z\nendsurvey\n");
        OnDisk("cave/b.th", "survey b\nendsurvey\n");
        _disk[GitChangeGroups.FullPath(Top, "cave/scan.png")] = [0x89, 0x50, 0, 0, 1];
        var git = new FakeGit
        {
            Current = Snap(GitOperation.Merge, U("cave/a.th"), U("cave/b.th", 'U', 'D'), U("cave/c.th", 'D', 'U'), U("cave/scan.png"), U("cave/gone.th", 'D', 'D')),
        };

        var vm = Vm(git);

        Assert.Equal(["a.th", "b.th", "c.th", "gone.th", "scan.png"], vm.Items.Select(i => i.Name));
        var (a, b, c, gone, scan) = (vm.Items[0], vm.Items[1], vm.Items[2], vm.Items[3], vm.Items[4]);

        Assert.Equal(Tr.Get("Git_ConflictKind_BothModified"), a.KindText);
        Assert.Equal(Tr.Plural("Git_Conflict_BlocksLeft", 1), a.DetailText);
        Assert.Equal((Tr.Get("Git_Conflict_KeepMine"), Tr.Get("Git_Conflict_TakeTheirs")), (a.KeepMineLabel, a.TakeTheirsLabel));
        Assert.True(a.CanEdit && a.CanMarkResolved && a.CanCompare && a.CanTakeTheirs);

        // Deleted by them: keep the file, or accept the deletion.
        Assert.Equal((Tr.Get("Git_Conflict_KeepFile"), Tr.Get("Git_Conflict_AcceptDeletion")), (b.KeepMineLabel, b.TakeTheirsLabel));
        // Deleted by me: accept the deletion, or restore their version.
        Assert.Equal((Tr.Get("Git_Conflict_AcceptDeletion"), Tr.Get("Git_Conflict_RestoreFile")), (c.KeepMineLabel, c.TakeTheirsLabel));
        Assert.False(c.CanEdit);   // not on disk
        // Deleted on both sides: one button says it all.
        Assert.False(gone.CanTakeTheirs);
        // A binary file: mine or theirs only.
        Assert.Equal(Tr.Get("Git_Conflict_Binary"), scan.DetailText);
        Assert.False(scan.CanEdit || scan.CanMarkResolved || scan.CanCompare);

        Assert.True(vm.IsMerging && vm.HasConflicts && vm.CanAbort);
        Assert.False(vm.CanFinish);
        Assert.Equal(string.Format(Tr.Get("Git_ConflictsFmt"), 5), vm.CountText);
        Assert.Equal(Tr.Get("Git_Conflicts_Intro"), vm.GuidanceText);
    });

    [Fact]
    public void With_nothing_left_in_conflict_Finish_is_the_next_step() => UiThread.Run(() =>
    {
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge) });

        Assert.True(vm.AllResolved);
        Assert.True(vm.CanFinish);
        Assert.Equal(Tr.Get("Git_Conflicts_AllResolved"), vm.GuidanceText);
    });

    [Fact]
    public void Without_a_merge_there_is_nothing_to_finish_or_abort() => UiThread.Run(() =>
    {
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.None) });

        Assert.False(vm.IsMerging || vm.CanFinish || vm.CanAbort || vm.HasConflicts);
        Assert.Equal(Tr.Get("Git_Conflicts_None"), vm.GuidanceText);
    });

    [Fact]
    public void Busy_greys_out_finish_and_abort() => UiThread.Run(() =>
    {
        var sync = new FakeSync { IsBusy = true };
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge) }, sync);
        Assert.False(vm.CanFinish || vm.CanAbort);
        sync.IsBusy = false;
        sync.Raise();
        Assert.True(vm.CanFinish && vm.CanAbort);
    });

    [Fact]
    public void The_commands_go_to_the_sync_service_with_the_file_and_the_side() => UiThread.Run(() =>
    {
        OnDisk("cave/a.th", "survey a\nendsurvey\n");
        var sync = new FakeSync();
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge, U("cave/a.th"), U("cave/gone.th", 'D', 'D')) }, sync);

        vm.KeepMineCommand.Execute(vm.Items[0]);
        vm.TakeTheirsCommand.Execute(vm.Items[0]);
        vm.MarkResolvedCommand.Execute(vm.Items[0]);
        vm.TakeTheirsCommand.Execute(vm.Items[1]);   // both deleted: no "theirs" to take
        vm.FinishCommand.Execute(null);
        vm.AbortCommand.Execute(null);

        Assert.Equal(["take-Mine:cave/a.th", "take-Theirs:cave/a.th", "resolved:cave/a.th", "finish", "abort"], sync.Calls);
    });

    [Fact]
    public void Compare_shows_mine_the_ancestor_and_theirs() => UiThread.Run(() =>
    {
        var sync = new FakeSync { Versions = new ConflictTexts("base\n", "mine\n", null) };
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge, U("cave/a.th")) }, sync);
        MergeCompareRequest? shown = null;
        vm.CompareRequested += (_, r) => shown = r;

        vm.CompareFileCommand.Execute(Path.Combine(Root, "a.th"));

        Assert.NotNull(shown);
        Assert.Equal(("mine\n", "base\n", (string?)null), (shown!.Mine, shown.Ancestor, shown.Theirs));
        Assert.Equal(Tr.Get("Git_Merge_Theirs"), shown.TheirsLabel);
        Assert.Equal(string.Format(Tr.Get("Git_Merge_TitleFmt"), "a.th"), shown.Title);
    });

    [Fact]
    public void Compare_of_a_file_not_in_conflict_says_so() => UiThread.Run(() =>
    {
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge) }, new FakeSync { Versions = null });
        string? failed = null;
        vm.CompareFailed += (_, m) => failed = m;

        vm.CompareFileCommand.Execute(Path.Combine(Root, "a.th"));

        Assert.Equal(Tr.Get("Git_Merge_NotInConflict"), failed);
    });

    // ---- Combine Additions -------------------------------------------------------------------

    [Fact]
    public void Combine_is_offered_for_survey_files_both_sides_changed_with_blocks_left() => UiThread.Run(() =>
    {
        const string block = "<<<<<<< HEAD\n  input b.th\n=======\n  input c.th\n>>>>>>> z\n";
        OnDisk("cave/a.th", "survey a\n" + block + "endsurvey\n");
        OnDisk("cave/done.th", "survey a\nendsurvey\n");
        OnDisk("cave/notes.txt", block);
        OnDisk("cave/b.th", "survey b\n" + block + "endsurvey\n");
        var sync = new FakeSync();
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge, U("cave/a.th"), U("cave/b.th", 'A', 'A'), U("cave/done.th"), U("cave/notes.txt")) }, sync);

        Assert.Equal([true, false, false, false], vm.Items.Select(i => i.CanCombine));   // a.th, b.th (both added), done.th (no blocks), notes.txt
        vm.CombineAdditionsCommand.Execute(vm.Items[0]);
        vm.CombineAdditionsCommand.Execute(vm.Items[1]);
        Assert.Equal(["combine:cave/a.th"], sync.Calls);
    });

    private const string Ancestor = "survey cave\n  input a.th\nendsurvey\n";
    private const string Working = "survey cave\n  input a.th\n<<<<<<< HEAD\n  input b.th\n=======\n  input c.th\n>>>>>>> origin/main\nendsurvey\n";

    [Fact]
    public void One_block_from_the_editor_is_combined_from_the_three_versions() => UiThread.Run(() =>
    {
        var sync = new FakeSync
        {
            Versions = new ConflictTexts(Ancestor, "survey cave\n  input a.th\n  input b.th\nendsurvey\n", "survey cave\n  input a.th\n  input c.th\nendsurvey\n"),
        };
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge, U("cave/a.th")) }, sync);
        var block = Assert.Single(Therion.Core.ConflictMarkerScanner.Scan(Working).Blocks);

        var text = vm.CombineBlockAsync(Path.Combine(Root, "a.th"), Working, block).GetAwaiter().GetResult();

        Assert.Equal("  input b.th\n  input c.th\n", text);
    });

    [Fact]
    public void A_block_that_is_not_only_additions_is_refused_with_the_reason() => UiThread.Run(() =>
    {
        var sync = new FakeSync
        {
            Versions = new ConflictTexts(Ancestor, "survey cave\n  input b.th\nendsurvey\n", "survey cave\n  input c.th\nendsurvey\n"),
        };
        var vm = Vm(new FakeGit { Current = Snap(GitOperation.Merge, U("cave/a.th")) }, sync);
        const string working = "survey cave\n<<<<<<< HEAD\n  input b.th\n=======\n  input c.th\n>>>>>>> origin/main\nendsurvey\n";
        var block = Assert.Single(Therion.Core.ConflictMarkerScanner.Scan(working).Blocks);
        string? failed = null;
        vm.CombineFailed += (_, m) => failed = m;

        var text = vm.CombineBlockAsync(Path.Combine(Root, "a.th"), working, block).GetAwaiter().GetResult();

        Assert.Null(text);
        Assert.Equal(GitSyncService.RefusalText(CombineRefusal.NotOnlyAdditions, 2), failed);
        Assert.StartsWith(Tr.Get("Git_Combine_Why_NotOnlyAdditions"), failed);
    });

    // ---- the view shows itself ---------------------------------------------------------------

    [Fact]
    public void A_project_opened_mid_merge_shows_the_conflicts_view_once() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Snap(GitOperation.Merge, U("cave/a.th")) };
        var vm = Vm(git);
        var shown = 0;
        vm.ShowRequested += (_, _) => shown++;

        git.Raise();              // the first status after the project opened
        git.Raise();              // a later refresh of the same merge
        Assert.Equal(1, shown);

        git.Current = Snap(GitOperation.None);
        git.Raise();              // finished
        git.Current = Snap(GitOperation.Merge, U("cave/a.th"));
        git.Raise();              // a new merge stopped on conflicts
        Assert.Equal(2, shown);

        git.Current = Snap(Path.Combine(Top, "other"), GitOperation.Merge);
        git.Raise();              // another project, also mid-merge
        Assert.Equal(3, shown);
    });

    [Fact]
    public void A_status_that_is_not_ready_does_not_count_as_the_merge_ending() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Snap(GitOperation.Merge) };
        var vm = Vm(git);
        var shown = 0;
        vm.ShowRequested += (_, _) => shown++;
        git.Raise();
        var merging = git.Current;
        git.Current = merging with { State = GitRepoState.Error };
        git.Raise();
        git.Current = merging;
        git.Raise();
        Assert.Equal(1, shown);
    });

    [Fact]
    public void Source_control_blocks_sync_while_merging_and_holds_the_same_conflicts() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Snap(GitOperation.Merge, U("cave/a.th")) };
        var sc = new SourceControlViewModel(git, null, _ => Task.FromResult(true), new FakeSync());

        Assert.False(sc.CanSync);
        Assert.Equal(Tr.Get("Git_Block_MergeInProgress"), sc.SyncTooltip);
        Assert.Equal("a.th", Assert.Single(sc.Conflicts.Items).Name);
        var shown = 0;
        sc.Conflicts.ShowRequested += (_, _) => shown++;
        sc.OpenConflictsViewCommand.Execute(null);
        Assert.Equal(1, shown);
    });

    [Fact]
    public void A_revert_that_stopped_on_conflicts_is_finished_or_aborted_as_a_revert() => UiThread.Run(() =>
    {
        OnDisk("cave/a.th", "survey a\n<<<<<<< HEAD\nx\n=======\ny\n>>>>>>> parent\nendsurvey\n");
        var git = new FakeGit { Current = Snap(GitOperation.Revert, U("cave/a.th")) };
        var vm = Vm(git);
        var shown = 0;
        vm.ShowRequested += (_, _) => shown++;
        git.Raise();

        Assert.Equal(1, shown);
        Assert.True(vm.IsMerging && vm.IsReverting && vm.CanAbort);
        Assert.Equal(Tr.Get("Git_FinishRevert"), vm.FinishLabel);
        Assert.Equal(Tr.Get("Git_AbortRevert"), vm.AbortLabel);
        Assert.Equal(Tr.Get("Git_Conflicts_IntroRevert"), vm.GuidanceText);

        git.Current = Snap(GitOperation.Revert);
        git.Raise();
        Assert.True(vm.CanFinish);
        Assert.Equal(Tr.Get("Git_Conflicts_AllResolvedRevert"), vm.GuidanceText);
    });

    [Fact]
    public void Work_brought_back_with_conflicts_shows_the_view_with_nothing_to_finish() => UiThread.Run(() =>
    {
        OnDisk("cave/a.th", "survey a\n<<<<<<< Updated upstream\nx\n=======\ny\n>>>>>>> Stashed changes\nendsurvey\n");
        var git = new FakeGit { Current = Snap(GitOperation.None) };
        var vm = Vm(git);
        var shown = 0;
        vm.ShowRequested += (_, _) => shown++;
        git.Raise();
        Assert.Equal(0, shown);

        git.Current = Snap(GitOperation.None, U("cave/a.th"));
        git.Raise();
        Assert.Equal(1, shown);
        Assert.True(vm.HasConflicts);
        Assert.False(vm.IsMerging);
        Assert.Equal(Tr.Get("Git_Conflicts_IntroStash"), vm.GuidanceText);

        var sc = new SourceControlViewModel(git, null, _ => Task.FromResult(true), new FakeSync());
        Assert.True(sc.ShowConflicts);
        Assert.False(sc.IsMerging);
    });
}
