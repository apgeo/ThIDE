// SyncEngine against a fake git and a scripted user: every branch of Sync and of the single steps.

namespace Therion.Vcs.Tests;

public class SyncEngineTests
{
    private static readonly string Top = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-sync-fake", "area"));
    private static readonly string Project = Path.Combine(Top, "cave");

    private readonly FakeGit _git = new();
    private readonly FakeUser _user = new();
    private FakeProbe _probe = new(false);
    private Func<string, long?> _size = _ => 1000;

    private SyncEngine Engine() => new(_git, _user, _probe, new SyncScope(Top, Project), fileSize: _size);

    // ---- what stops Sync before it starts -------------------------------------------

    public static TheoryData<string, SyncBlock> Blocks => new()
    {
        { "detached", SyncBlock.Detached },
        { "merging", SyncBlock.MergeInProgress },
        { "rebasing", SyncBlock.OperationInProgress },
        { "reverting", SyncBlock.RevertInProgress },
        { "conflict", SyncBlock.Conflicts },
        { "no-upstream", SyncBlock.NoUpstream },
        { "gone", SyncBlock.UpstreamGone },
        { "no-commit", SyncBlock.NoCommit },
    };

    [Theory]
    [MemberData(nameof(Blocks))]
    public async Task Sync_does_nothing_while_something_is_in_the_way(string scene, SyncBlock expected)
    {
        _git.Status = scene switch
        {
            "detached" => new RepoStatus(new GitBranchInfo(null, "abc1234def", null, 0, 0), []),
            "merging" => FakeGit.Ready() with { Operation = GitOperation.Merge },
            "rebasing" => FakeGit.Ready() with { Operation = GitOperation.Rebase },
            "reverting" => FakeGit.Ready() with { Operation = GitOperation.Revert },
            "conflict" => FakeGit.Ready(0, 0, FakeGit.Conflicted("cave/a.th")),
            "no-upstream" => new RepoStatus(new GitBranchInfo("main", "abc1234def", null, 0, 0), []),
            "gone" => new RepoStatus(new GitBranchInfo("main", "abc1234def", "origin/main", 0, 0, UpstreamGone: true), []),
            _ => new RepoStatus(new GitBranchInfo("main", null, "origin/main", 0, 0), []),
        };

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Blocked, result.Outcome);
        Assert.Equal(expected, result.Block);
        Assert.Equal(["status"], _git.Calls);
        Assert.Empty(_user.Asked);
    }

    // ---- identity ----------------------------------------------------------------------

    [Fact]
    public async Task A_missing_identity_is_asked_once_and_saved_globally_by_default()
    {
        _git.Identity = new GitIdentity(null, null);

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Equal("identity", _user.Asked[0]);
        Assert.Equal(("Ana", false), (_git.WrittenIdentity!.Value.Identity.Name, _git.WrittenIdentity.Value.Local));
    }

    [Fact]
    public async Task Only_this_project_writes_the_identity_to_the_repository()
    {
        _git.Identity = new GitIdentity("Ana", null);
        _user.Identity = new IdentityAnswer(new GitIdentity("Ana", "ana@club.invalid"), OnlyThisProject: true);

        await Engine().CommitAsync();

        Assert.True(_git.WrittenIdentity!.Value.Local);
    }

    [Fact]
    public async Task Cancelling_the_identity_question_stops_before_saving_anything()
    {
        _git.Identity = new GitIdentity(null, null);
        _user.Identity = null;

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Cancelled, result.Outcome);
        Assert.DoesNotContain("save", _user.Asked);
        Assert.Null(_git.WrittenIdentity);
    }

    [Fact]
    public async Task An_identity_git_refuses_to_store_is_reported()
    {
        _git.Identity = new GitIdentity(null, null);
        _git.WriteIdentity = () => new GitOpResult(false, "could not lock config file");

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.Equal("could not lock config file", result.Message);
        Assert.False(result.RemoteUnreachable);
    }

    // ---- save and commit ---------------------------------------------------------------

    [Fact]
    public async Task Cancel_on_save_commits_nothing()
    {
        _git.Status = FakeGit.Ready(0, 0, FakeGit.Modified("cave/a.th"));
        _user.Save = false;

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Cancelled, result.Outcome);
        Assert.DoesNotContain("commit", _git.Calls);
        Assert.DoesNotContain("fetch", _git.Calls);
    }

    [Fact]
    public async Task Nothing_changed_means_no_sheet_and_nothing_to_push()
    {
        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.DoesNotContain("sheet", _user.Asked);
        Assert.Equal(1, _git.Count("fetch"));
        Assert.DoesNotContain("merge", _git.Calls);
        Assert.DoesNotContain("push", _git.Calls);
        Assert.False(result.Committed);
    }

    [Fact]
    public async Task The_sheet_offers_only_the_opened_folder_ticks_everything_and_suggests_a_message()
    {
        _git.Status = FakeGit.Ready(0, 0, FakeGit.Modified("cave/a.th"), FakeGit.Untracked("cave/new.th"), FakeGit.Modified("other/b.th"));

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        var sheet = _user.LastSheet!;
        Assert.Equal(["cave/a.th", "cave/new.th"], sheet.Files.Select(f => f.Entry.Path));
        Assert.All(sheet.Files, f => Assert.True(sheet.IsTicked(f)));
        Assert.Equal("Add new.th; update a.th", sheet.SuggestedMessage);
        Assert.Equal(["cave/a.th", "cave/new.th"], _git.Committed!.Select(f => f.Path));
        Assert.True(result.Committed);
        Assert.True(result.Pushed);   // the commit made the branch 1 ahead
    }

    [Fact]
    public async Task Files_over_50_MB_are_flagged_on_the_sheet()
    {
        _git.Status = FakeGit.Ready(0, 0, FakeGit.Untracked("cave/scan.tif"), FakeGit.Modified("cave/a.th"), FakeGit.Deleted("cave/old.th"));
        _size = p => p.EndsWith("scan.tif", StringComparison.Ordinal) ? 60L * 1024 * 1024 : 2000;

        await Engine().CommitAsync();

        var files = _user.LastSheet!.Files;
        Assert.True(files.Single(f => f.Entry.Path == "cave/scan.tif").IsLarge);
        Assert.False(files.Single(f => f.Entry.Path == "cave/a.th").IsLarge);
        Assert.Null(files.Single(f => f.Entry.Path == "cave/old.th").Size);
    }

    [Fact]
    public async Task Cancel_on_the_sheet_stops_Sync()
    {
        _git.Status = FakeGit.Ready(0, 0, FakeGit.Modified("cave/a.th"));
        _user.Sheet = _ => null;

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Cancelled, result.Outcome);
        Assert.DoesNotContain("commit", _git.Calls);
        Assert.DoesNotContain("fetch", _git.Calls);
    }

    [Fact]
    public async Task Unticking_every_file_commits_nothing_but_still_syncs()
    {
        _git.Status = FakeGit.Ready(0, 0, FakeGit.Modified("cave/a.th"));
        _user.Sheet = s => new CommitAnswer([], s.SuggestedMessage);

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.DoesNotContain("commit", _git.Calls);
        Assert.Contains("fetch", _git.Calls);
    }

    [Fact]
    public async Task An_empty_message_commits_nothing()
    {
        _git.Status = FakeGit.Ready(0, 0, FakeGit.Modified("cave/a.th"));
        _user.Sheet = s => new CommitAnswer(s.Files.Select(f => f.Entry).ToList(), "  ");

        Assert.Equal(SyncOutcome.Cancelled, (await Engine().CommitAsync()).Outcome);
        Assert.DoesNotContain("commit", _git.Calls);
    }

    [Fact]
    public async Task A_failed_commit_stops_Sync_with_git_s_words()
    {
        _git.Status = FakeGit.Ready(0, 0, FakeGit.Modified("cave/a.th"));
        _git.Commit = () => new GitOpResult(false, "pre-commit hook said no");

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.Equal("pre-commit hook said no", result.Message);
        Assert.DoesNotContain("fetch", _git.Calls);
    }

    [Fact]
    public async Task Commit_alone_ticks_only_the_preselected_files_and_works_before_the_first_commit()
    {
        _git.Status = new RepoStatus(new GitBranchInfo("main", null, null, 0, 0), [FakeGit.Untracked("cave/a.th"), FakeGit.Untracked("cave/b.th")]);

        var result = await Engine().CommitAsync(new HashSet<string> { "cave/b.th" });

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Equal(["cave/b.th"], _git.Committed!.Select(f => f.Path));
        Assert.DoesNotContain("fetch", _git.Calls);
    }

    [Fact]
    public async Task Commit_alone_with_nothing_changed_says_so()
    {
        var result = await Engine().CommitAsync();
        Assert.True(result.NothingToCommit);
        Assert.DoesNotContain("sheet", _user.Asked);
    }

    // ---- fetch -------------------------------------------------------------------------

    [Fact]
    public async Task A_failed_fetch_marks_the_remote_unreachable()
    {
        _git.Fetch = _ => new GitOpResult(false, "Could not resolve host: example.invalid");

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.True(result.RemoteUnreachable);
        Assert.Contains("Could not resolve host", result.Message);
    }

    [Fact]
    public async Task A_cancelled_sign_in_is_reported_as_such()
    {
        _git.Fetch = _ => new GitOpResult(false, "could not read Username", SignInCancelled: true);

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.SignInCancelled, result.Outcome);
        Assert.False(result.RemoteUnreachable);
    }

    [Fact]
    public async Task A_quiet_fetch_that_needed_a_sign_in_is_not_called_offline()
    {
        _git.Fetch = _ => new GitOpResult(false, "could not read Username", SignInNeeded: true);

        var result = await Engine().FetchAsync(interactive: false);

        Assert.True(result.SignInNeeded);
        Assert.False(result.RemoteUnreachable);
    }

    [Fact]
    public async Task Fetch_alone_can_run_without_asking()
    {
        var result = await Engine().FetchAsync(interactive: false);
        Assert.True(result.Fetched);
        Assert.Equal(["fetch"], _git.Calls);
    }

    // ---- merge -------------------------------------------------------------------------

    [Fact]
    public async Task Behind_merges_and_reports_the_files_changed_on_disk()
    {
        _git.Status = FakeGit.Ready(0, 2);
        _git.Incoming = ["cave/north.th"];
        _git.MergeChanged = ["cave/north.th", "cave/index.th"];

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.True(result.Merged);
        Assert.Equal([Path.Combine(Top, "cave", "north.th"), Path.Combine(Top, "cave", "index.th")], result.ChangedPaths);
        Assert.Null(result.Automation);
        Assert.True(result.Pushed);   // the fake's merge leaves a merge commit to push
    }

    [Fact]
    public async Task A_merge_reports_the_commit_it_started_from()
    {
        _git.Status = FakeGit.Ready(0, 2);

        var result = await Engine().SyncAsync();

        Assert.True(result.Merged);
        Assert.Equal("abc1234def", result.MergedFrom);
    }

    [Fact]
    public async Task Without_a_merge_there_is_no_start_commit()
    {
        _git.Status = FakeGit.Ready(1, 0);

        var result = await Engine().SyncAsync();

        Assert.False(result.Merged);
        Assert.Null(result.MergedFrom);
    }

    [Fact]
    public async Task Every_push_is_confirmed_with_what_the_remote_already_has()
    {
        _git.Status = FakeGit.Ready(1, 0);

        await Engine().SyncAsync();

        var plan = Assert.Single(_user.Plans);
        Assert.Equal(new PushPlan("origin", "https://example.invalid/club/cave.git", "@{upstream}"), plan);
        Assert.Equal(1, _git.Count("push"));
    }

    [Fact]
    public async Task A_push_the_app_stops_is_not_made()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _user.Push = _ => false;

        var sync = await Engine().SyncAsync();
        var push = await Engine().PushAsync();

        Assert.Equal(SyncOutcome.Cancelled, sync.Outcome);
        Assert.Equal(SyncOutcome.Cancelled, push.Outcome);
        Assert.Equal(0, _git.Count("push"));
        Assert.Equal(2, _user.Plans.Count);
    }

    [Fact]
    public async Task Publishing_a_branch_compares_with_the_remote_default_branch()
    {
        _git.Status = new RepoStatus(new GitBranchInfo("side", "abc1234def", null, 0, 0), []);
        _user.Push = _ => false;

        var result = await Engine().PublishBranchAsync();

        Assert.Equal(SyncOutcome.Cancelled, result.Outcome);
        Assert.Equal("refs/remotes/origin/HEAD", Assert.Single(_user.Plans).Before);
        Assert.DoesNotContain(_git.Calls, c => c.StartsWith("publish", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_merge_that_would_overwrite_uncommitted_work_stops_before_merging_and_names_the_files()
    {
        // Unticked on the sheet, and changed upstream as well; plus a change outside the project.
        _git.Status = FakeGit.Ready(0, 1, FakeGit.Modified("cave/a.th"), FakeGit.Untracked("other/x.th"), FakeGit.Modified("cave/b.th"));
        _git.Incoming = ["cave/a.th", "other/x.th", "cave/c.th"];
        _user.Sheet = s => new CommitAnswer(s.Files.Where(f => f.Entry.Path == "cave/b.th").Select(f => f.Entry).ToList(), "Update b.th");

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.WouldOverwrite, result.Outcome);
        Assert.Equal(["cave/a.th", "other/x.th"], result.Files);
        Assert.DoesNotContain("merge", _git.Calls);
        Assert.DoesNotContain("push", _git.Calls);
    }

    [Fact]
    public async Task A_conflict_stops_with_the_conflicted_files_and_what_changed_on_disk()
    {
        _git.Status = FakeGit.Ready(0, 1);
        _git.WorktreeChanged = ["cave/a.th", "cave/b.th"];
        _git.Merge = _ =>
        {
            _git.Status = FakeGit.Ready(0, 1, FakeGit.Conflicted("cave/a.th")) with { Operation = GitOperation.Merge };
            return new GitOpResult(false, "CONFLICT (content): Merge conflict in cave/a.th");
        };

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Conflicts, result.Outcome);
        Assert.Equal(["cave/a.th"], result.Files);
        Assert.Equal(2, result.ChangedPaths.Count);
        Assert.DoesNotContain("push", _git.Calls);
    }

    [Fact]
    public async Task Conflicts_resolved_without_asking_commit_the_merge_and_sync_goes_on()
    {
        _git.Status = FakeGit.Ready(0, 1);
        _git.Merge = _ =>
        {
            _git.Status = FakeGit.Ready(0, 1, FakeGit.Conflicted("cave/a.th")) with { Operation = GitOperation.Merge };
            return new GitOpResult(false, "CONFLICT (content): Merge conflict in cave/a.th");
        };
        IReadOnlyList<string>? offered = null;
        _user.Resolve = files =>
        {
            offered = files;
            _git.Status = FakeGit.Ready(0, 1) with { Operation = GitOperation.Merge };
            return Task.FromResult<IReadOnlyList<string>>(["cave/a.th"]);
        };

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Equal(["cave/a.th"], offered);
        Assert.Equal(["cave/a.th"], result.AutoResolved);
        Assert.True(result.Merged);
        Assert.True(result.Pushed);
        Assert.True(_git.Calls.IndexOf("commit-merge") < _git.Calls.IndexOf("push"));
    }

    [Fact]
    public async Task Conflicts_left_after_the_pass_stop_sync_and_say_what_was_resolved()
    {
        _git.Status = FakeGit.Ready(0, 1);
        _git.Merge = _ =>
        {
            _git.Status = FakeGit.Ready(0, 1, FakeGit.Conflicted("cave/a.th"), FakeGit.Conflicted("cave/b.th")) with { Operation = GitOperation.Merge };
            return new GitOpResult(false, "CONFLICT");
        };
        _user.Resolve = files =>
        {
            _git.Status = FakeGit.Ready(0, 1, FakeGit.Conflicted("cave/b.th")) with { Operation = GitOperation.Merge };
            return Task.FromResult<IReadOnlyList<string>>(["cave/a.th"]);
        };

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Conflicts, result.Outcome);
        Assert.Equal(["cave/b.th"], result.Files);
        Assert.Equal(["cave/a.th"], result.AutoResolved);
        Assert.DoesNotContain("commit-merge", _git.Calls);
        Assert.DoesNotContain("push", _git.Calls);
    }

    [Fact]
    public async Task A_merge_git_refuses_for_another_reason_is_a_failure()
    {
        _git.Status = FakeGit.Ready(0, 1);
        _git.Merge = _ => new GitOpResult(false, "fatal: refusing to merge unrelated histories");

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.False(result.RemoteUnreachable);
    }

    [Fact]
    public async Task An_upstream_that_vanished_on_fetch_blocks_the_rest()
    {
        _git.Fetch = _ => { _git.Status = _git.Status with { Branch = _git.Status.Branch with { UpstreamGone = true } }; return GitOpResult.Ok; };

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Blocked, result.Outcome);
        Assert.Equal(SyncBlock.UpstreamGone, result.Block);
    }

    [Fact]
    public async Task Pull_merges_but_never_pushes()
    {
        _git.Status = FakeGit.Ready(3, 1);

        var result = await Engine().PullAsync();

        Assert.True(result.Merged);
        Assert.DoesNotContain("push", _git.Calls);
        Assert.DoesNotContain("save", _user.Asked);
    }

    // ---- push --------------------------------------------------------------------------

    [Fact]
    public async Task A_rejected_push_fetches_merges_and_pushes_once_more()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _git.Push = n =>
        {
            if (n > 0) return new PushResult(PushKind.Pushed, GitOpResult.Ok);
            _git.Status = _git.Status with { Branch = _git.Status.Branch with { Behind = 1 } };   // someone pushed meanwhile
            return new PushResult(PushKind.Rejected, new GitOpResult(false, "! [rejected] main -> main (fetch first)"));
        };

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Equal(2, _git.Count("fetch"));
        Assert.Equal(1, _git.Count("merge"));
        Assert.Equal(2, _git.Count("push"));
        Assert.True(result.Pushed);
    }

    [Fact]
    public async Task A_second_rejection_is_reported_not_retried_again()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _git.Push = _ => new PushResult(PushKind.Rejected, new GitOpResult(false, "rejected"));

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.PushRejected, result.Outcome);
        Assert.Equal(2, _git.Count("push"));
    }

    [Fact]
    public async Task A_push_that_fails_otherwise_is_a_failure_and_marks_the_remote_unreachable()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _git.Push = _ => new PushResult(PushKind.Failed, new GitOpResult(false, "Permission denied (publickey)."));

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.Equal(1, _git.Count("push"));
    }

    [Fact]
    public async Task Push_alone_reports_a_rejection_without_merging()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _git.Push = _ => new PushResult(PushKind.Rejected, new GitOpResult(false, "rejected"));

        var result = await Engine().PushAsync();

        Assert.Equal(SyncOutcome.PushRejected, result.Outcome);
        Assert.DoesNotContain("fetch", _git.Calls);
        Assert.DoesNotContain("merge", _git.Calls);
    }

    [Fact]
    public async Task Push_alone_with_nothing_to_push_does_nothing()
    {
        var result = await Engine().PushAsync();
        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.DoesNotContain("push", _git.Calls);
    }

    // ---- the public-remote check -----------------------------------------------------------

    [Fact]
    public async Task A_remote_anyone_can_read_is_warned_about_once()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _probe = new FakeProbe(true);

        await Engine().SyncAsync();
        _git.Status = FakeGit.Ready(1, 0);
        await Engine().SyncAsync();

        Assert.Single(_user.Asked, a => a.StartsWith("public:", StringComparison.Ordinal));
        Assert.Equal(1, _probe.Calls);
        Assert.Equal(2, _git.Count("push"));
    }

    [Fact]
    public async Task Declining_the_warning_pushes_nothing_and_asks_again_next_time()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _probe = new FakeProbe(true);
        _user.PushToPublic = false;

        var result = await Engine().SyncAsync();

        Assert.Equal(SyncOutcome.Cancelled, result.Outcome);
        Assert.DoesNotContain("push", _git.Calls);
        Assert.Empty(_user.Checked);
    }

    [Fact]
    public async Task A_private_remote_is_checked_once_and_never_warned_about()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _probe = new FakeProbe(false);

        await Engine().SyncAsync();

        Assert.DoesNotContain(_user.Asked, a => a.StartsWith("public:", StringComparison.Ordinal));
        Assert.Contains("https://example.invalid/club/cave.git", _user.Checked);
    }

    [Fact]
    public async Task When_the_check_cannot_tell_it_is_tried_again_next_time()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _probe = new FakeProbe(null);

        await Engine().SyncAsync();

        Assert.Empty(_user.Checked);
        Assert.Equal(1, _git.Count("push"));
    }

    [Fact]
    public async Task The_check_can_be_turned_off()
    {
        _git.Status = FakeGit.Ready(1, 0);
        _probe = new FakeProbe(true);
        _user.CheckPublicRemotes = false;

        await Engine().SyncAsync();

        Assert.Equal(0, _probe.Calls);
        Assert.Equal(1, _git.Count("push"));
    }

    // ---- publish -----------------------------------------------------------------------

    [Fact]
    public async Task Publish_pushes_the_branch_to_origin_and_checks_the_remote_first()
    {
        _git.Status = new RepoStatus(new GitBranchInfo("main", "abc1234def", null, 0, 0), []);
        _git.Remotes = ["backup", "origin"];
        _probe = new FakeProbe(false);

        var result = await Engine().PublishBranchAsync();

        Assert.True(result.Pushed);
        Assert.Contains("publish:origin:main", _git.Calls);
        Assert.Equal(1, _probe.Calls);
    }

    [Fact]
    public async Task Publish_without_a_remote_says_to_add_one()
    {
        _git.Status = new RepoStatus(new GitBranchInfo("main", "abc1234def", null, 0, 0), []);
        _git.Remotes = [];

        var result = await Engine().PublishBranchAsync();

        Assert.Equal(SyncBlock.NoRemote, result.Block);
    }

    [Fact]
    public async Task Publish_needs_a_branch_and_a_commit()
    {
        _git.Status = new RepoStatus(new GitBranchInfo(null, "abc1234def", null, 0, 0), []);
        Assert.Equal(SyncBlock.Detached, (await Engine().PublishBranchAsync()).Block);
        _git.Status = new RepoStatus(new GitBranchInfo("main", null, null, 0, 0), []);
        Assert.Equal(SyncBlock.NoCommit, (await Engine().PublishBranchAsync()).Block);
    }

    // ---- after a pull: the project's automation ---------------------------------------------

    [Fact]
    public async Task A_pull_that_changes_hooks_tasks_or_macros_reports_them_with_the_diff()
    {
        _git.Status = FakeGit.Ready(0, 1);
        _git.MergeChanged = ["cave/.thide/hooks.json", "cave/.thide/macros/fix.json", "cave/.thide/snippets.json", "cave/a.th", "other/.thide/tasks.json"];

        var result = await Engine().SyncAsync();

        Assert.Equal(["cave/.thide/hooks.json", "cave/.thide/macros/fix.json"], result.Automation!.Paths);
        Assert.Equal(_git.Diff, result.Automation.Diff);
    }

    [Theory]
    [InlineData(".thide/hooks.json", "", true)]
    [InlineData(".thide/tasks.json", "", true)]
    [InlineData(".thide/macros/a/b.json", "", true)]
    [InlineData(".thide/snippets.json", "", false)]
    [InlineData("caves/south/.thide/hooks.json", "caves/south", true)]
    [InlineData(".thide/hooks.json", "caves/south", false)]
    [InlineData("caves/south/x/.thide/hooks.json", "caves/south", false)]
    public void Automation_files_are_the_projects_hooks_tasks_and_macros(string path, string prefix, bool expected) =>
        Assert.Equal(expected, SyncEngine.IsAutomationFile(path, prefix));

    // ---- abort and discard ---------------------------------------------------------------------

    [Fact]
    public async Task Abort_runs_merge_abort_and_reports_the_files_it_put_back()
    {
        _git.Status = FakeGit.Ready(0, 1, FakeGit.Conflicted("cave/a.th")) with { Operation = GitOperation.Merge };
        _git.WorktreeChanged = ["cave/a.th"];

        var result = await Engine().AbortMergeAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Contains("abort", _git.Calls);
        Assert.Equal([Path.Combine(Top, "cave", "a.th")], result.ChangedPaths);
    }

    [Fact]
    public async Task Abort_without_a_merge_does_nothing()
    {
        await Engine().AbortMergeAsync();
        Assert.DoesNotContain("abort", _git.Calls);
    }

    [Fact]
    public async Task Discard_touches_only_tracked_files_the_last_commit_has()
    {
        var files = new[]
        {
            FakeGit.Modified("cave/a.th"), FakeGit.Deleted("cave/b.th"), FakeGit.Untracked("cave/new.th"),
            new GitFileEntry("cave/staged-new.th", GitFileState.Added, 'A', '.'),
            FakeGit.Conflicted("cave/c.th"),
        };

        var result = await Engine().DiscardAsync(files);

        Assert.Contains("discard:cave/a.th,cave/b.th", _git.Calls);
        Assert.Equal(2, result.ChangedPaths.Count);
    }

    [Fact]
    public async Task Discard_of_nothing_runs_nothing()
    {
        await Engine().DiscardAsync([FakeGit.Untracked("cave/new.th")]);
        Assert.Empty(_git.Calls);
    }
}

public class SyncEngineRevisionMergeTests
{
    private static readonly string Top = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-sync-fake", "area"));
    private static readonly string Project = Path.Combine(Top, "cave");

    private readonly FakeGit _git = new();
    private readonly FakeUser _user = new();

    private SyncEngine Engine() => new(_git, _user, new FakeProbe(false), new SyncScope(Top, Project));

    [Fact]
    public async Task A_branch_from_a_file_is_merged_without_an_upstream_a_fetch_or_a_push()
    {
        _git.Status = new RepoStatus(new GitBranchInfo("main", "abc1234def", null, 0, 0), []);
        _git.MergeChanged = ["cave/south.th", "cave/.thide/hooks.json"];

        var result = await Engine().MergeRevisionAsync("refs/thide/bundles/received/main");

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.True(result.Merged);
        Assert.Equal("abc1234def", result.MergedFrom);
        Assert.Contains("merge:refs/thide/bundles/received/main", _git.Calls);
        Assert.Contains("incoming:refs/thide/bundles/received/main", _git.Calls);
        Assert.DoesNotContain("fetch", _git.Calls);
        Assert.DoesNotContain(_git.Calls, c => c.StartsWith("push", StringComparison.Ordinal));
        Assert.Equal(["cave/.thide/hooks.json"], result.Automation!.Paths);
        Assert.Contains(Path.Combine(Top, "cave", "south.th"), result.ChangedPaths);
    }

    [Fact]
    public async Task A_merge_in_progress_stops_it_and_a_conflict_is_reported_with_its_files()
    {
        _git.Status = FakeGit.Ready() with { Operation = GitOperation.Merge };
        Assert.Equal(SyncBlock.MergeInProgress, (await Engine().MergeRevisionAsync("refs/thide/bundles/received/main")).Block);

        _git.Status = FakeGit.Ready();
        _git.Merge = _ =>
        {
            _git.Status = FakeGit.Ready(0, 0, FakeGit.Conflicted("cave/a.th")) with { Operation = GitOperation.Merge };
            return new GitOpResult(false, "CONFLICT (content): Merge conflict in cave/a.th");
        };
        var result = await Engine().MergeRevisionAsync("refs/thide/bundles/received/main");
        Assert.Equal(SyncOutcome.Conflicts, result.Outcome);
        Assert.Equal(["cave/a.th"], result.Files);
        Assert.False(result.Merged);
    }
}
