// The Source Control panel and status-bar widget, against a scripted git service.

using Therion.Vcs;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class SourceControlViewModelTests
{
    private static readonly string Top = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-scvm", "area"));
    private static readonly string Root = Path.Combine(Top, "cave");

    internal sealed class FakeGit : IGitService
    {
        public GitSnapshot Current { get; set; } = GitSnapshot.Nothing;
        public event EventHandler? Changed;
        public int Allowed;
        public HeadVersion Head = new(true, "survey a\nendsurvey\n");
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        public void RequestRefresh(bool refreshIndex = false) { }
        public Task<GitSnapshot> RefreshAsync(bool refreshIndex = false) => Task.FromResult(Current);
        public Task AllowGitHereAsync() { Allowed++; return Task.CompletedTask; }
        public Task<HeadVersion> ReadHeadVersionAsync(string fullPath, CancellationToken ct = default) => Task.FromResult(Head);
    }

    private static GitFileEntry E(string path, GitFileState state, string? old = null) => new(path, state, '.', '.', old);

    private static GitSnapshot Ready(GitBranchInfo branch, params GitFileEntry[] entries)
    {
        var g = Path.Combine(Top, ".git");
        var repo = new GitRepository(Root, Top, g, g, "MH", "RM", "RA", "CP", "RV");
        var status = new RepoStatus(branch, entries);
        return new GitSnapshot(GitRepoState.Ready, Root, repo, status, new GitStatusIndex(Top, status));
    }

    private static readonly GitBranchInfo Main = new("main", "0123456789abcdef", "origin/main", 2, 1);

    [Fact]
    public void Nothing_to_show_outside_a_repository() => UiThread.Run(() =>
    {
        var vm = new SourceControlViewModel(new FakeGit(), null, _ => Task.FromResult(true));
        Assert.False(vm.IsActive);
        Assert.True(vm.HasMessage);
        Assert.Empty(vm.Groups);
    });

    [Fact]
    public void Not_allowed_offers_allow_git_here() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = GitSnapshot.Nothing with { State = GitRepoState.NotAllowed, Root = Root } };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true));

        Assert.True(vm.IsActive);
        Assert.True(vm.CanAllowGit);
        Assert.Equal(ThIDE.Resources.Tr.Get("Git_Status_AllowHere"), vm.StatusBarText);
    });

    [Fact]
    public async Task Allow_git_asks_first_and_a_no_changes_nothing()
    {
        var git = new FakeGit { Current = GitSnapshot.Nothing with { State = GitRepoState.NotAllowed, Root = Root } };
        string? askedFor = null;
        bool answer = false;
        await UiThread.RunAsync(async () =>
        {
            var vm = new SourceControlViewModel(git, null, f => { askedFor = f; return Task.FromResult(answer); });

            await vm.AllowGitCommand.ExecuteAsync(null);
            Assert.Equal(Root, askedFor);
            Assert.Equal(0, git.Allowed);

            answer = true;
            await vm.AllowGitCommand.ExecuteAsync(null);
            Assert.Equal(1, git.Allowed);
        });
    }

    [Fact]
    public void Ready_shows_branch_ahead_behind_and_groups() => UiThread.Run(() =>
    {
        var git = new FakeGit
        {
            Current = Ready(Main,
                E("cave/b.th", GitFileState.Modified),
                E("cave/new name.th", GitFileState.Renamed, "cave/old name.th"),
                E("cave/out/", GitFileState.Ignored),
                E("other/x.th", GitFileState.Untracked),
                E("cave/index.th", GitFileState.Conflicted)),
        };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true));

        Assert.True(vm.IsReady);
        Assert.Equal("main", vm.BranchText);
        Assert.Equal("↑2 ↓1", vm.AheadBehindText);
        Assert.StartsWith("main", vm.StatusBarText);
        Assert.Contains("↑2 ↓1", vm.StatusBarText);
        Assert.True(vm.HasConflicts);
        // Conflicts are listed by the conflicts section, with their own actions.
        Assert.Equal(["project", "other"], vm.Groups.Select(g => g.Id));
        Assert.Equal("index.th", Assert.Single(vm.Conflicts.Items).Name);
        Assert.Equal(["b.th", "new name.th"], vm.Groups[0].Items.Select(i => i.Name));
        Assert.Contains("old name.th", vm.Groups[0].Items[1].Folder);
        Assert.Equal("x.th", Assert.Single(vm.Groups[1].Items).Name);
        Assert.False(vm.HasNoChanges);
    });

    [Fact]
    public void Detached_head_and_no_upstream() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Ready(new GitBranchInfo(null, "abcdef0123456789", null, 0, 0)) };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true));

        Assert.Contains("abcdef0", vm.BranchText);
        Assert.Equal("", vm.AheadBehindText);
        Assert.True(vm.HasNoChanges);
        Assert.Contains(ThIDE.Resources.Tr.Get("Git_Tip_NoUpstream"), vm.StatusBarTooltip);
    });

    [Fact]
    public void A_rebase_in_progress_is_named_and_left_to_the_terminal() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Ready(Main) };
        git.Current = git.Current with { Status = git.Current.Status with { Operation = GitOperation.Rebase } };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true));

        Assert.True(vm.HasOperation);
        Assert.Contains(ThIDE.Resources.Tr.Get("Git_Op_Rebase"), vm.OperationText);
        Assert.Contains(ThIDE.Resources.Tr.Get("Git_Op_Rebase"), vm.StatusBarText);
    });

    [Fact]
    public void A_merge_in_progress_is_ThIDE_s_to_resolve_not_left_to_the_terminal() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Ready(Main) };
        git.Current = git.Current with { Status = git.Current.Status with { Operation = GitOperation.Merge } };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true));

        Assert.False(vm.HasOperation);
        Assert.True(vm.IsMerging);
        Assert.Contains(ThIDE.Resources.Tr.Get("Git_Op_Merge"), vm.StatusBarText);
        Assert.Contains(ThIDE.Resources.Tr.Get("Git_Block_MergeInProgress"), vm.StatusBarTooltip);
    });

    [Fact]
    public void Open_tabs_take_their_files_git_state() => UiThread.Run(() =>
    {
        var docs = new ScriptedDocumentService();
        var changed = new FileDocumentViewModel(Path.Combine(Top, "cave", "b.th"), "x", new MeasurementsViewModel());
        var clean = new FileDocumentViewModel(Path.Combine(Top, "cave", "c.th"), "x", new MeasurementsViewModel());
        docs.Documents.Add(changed);
        var git = new FakeGit { Current = Ready(Main, E("cave/b.th", GitFileState.Modified)) };
        var vm = new SourceControlViewModel(git, docs, _ => Task.FromResult(true));

        docs.Documents.Add(clean);

        Assert.Equal(GitFileState.Modified, changed.GitState);
        Assert.True(changed.CanCompareWithLastCommit);
        Assert.Equal(GitFileState.Unchanged, clean.GitState);
        Assert.False(clean.CanCompareWithLastCommit);

        git.Current = GitSnapshot.Nothing;
        git.Raise();
        Assert.Equal(GitFileState.Unchanged, changed.GitState);
    });

    [Fact]
    public async Task Compare_puts_the_last_commit_against_the_editor_buffer()
    {
        await UiThread.RunAsync(async () =>
        {
            var docs = new ScriptedDocumentService();
            var path = Path.Combine(Top, "cave", "b.th");
            var doc = new FileDocumentViewModel(path, "survey a\nendsurvey\n", new MeasurementsViewModel())
            {
                DocumentText = "survey a\n  # edited\nendsurvey\n",
            };
            docs.Documents.Add(doc);
            var git = new FakeGit { Current = Ready(Main, E("cave/b.th", GitFileState.Modified)) };
            var vm = new SourceControlViewModel(git, docs, _ => Task.FromResult(true));
            CompareRequest? shown = null;
            vm.CompareRequested += (_, c) => shown = c;

            await vm.CompareFileCommand.ExecuteAsync(path);

            Assert.NotNull(shown);
            Assert.Equal("survey a\nendsurvey\n", shown!.LeftText);
            Assert.Equal(doc.DocumentText, shown.RightText);
            Assert.Equal(ThIDE.Resources.Tr.Get("Git_Diff_EditorUnsaved"), shown.RightLabel);
            Assert.Equal(ThIDE.Resources.Tr.Get("Git_Diff_Head"), shown.LeftLabel);
        });
    }

    [Fact]
    public async Task Compare_reports_why_it_cannot_run()
    {
        await UiThread.RunAsync(async () =>
        {
            var git = new FakeGit { Current = GitSnapshot.Nothing with { State = GitRepoState.NotAllowed, Root = Root } };
            var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true));
            string? failure = null;
            vm.CompareFailed += (_, m) => failure = m;

            await vm.CompareFileCommand.ExecuteAsync(Path.Combine(Root, "a.th"));

            Assert.Equal(ThIDE.Resources.Tr.Get("Git_Panel_NotAllowed"), failure);
        });
    }

    [Fact]
    public void Explorer_badges_a_file_by_letter_and_a_folder_by_a_dot()
    {
        var file = new WorkspaceTreeNode { Kind = "th", FullPath = "/x/a.th", GitState = GitFileState.Untracked };
        var folder = new WorkspaceTreeNode { Kind = "folder", FullPath = "/x", GitState = GitFileState.Modified };
        var ignored = new WorkspaceTreeNode { Kind = "folder", FullPath = "/x/out", GitState = GitFileState.Ignored };

        Assert.Equal("U", file.GitBadge);
        Assert.Equal("•", folder.GitBadge);
        Assert.Equal("", ignored.GitBadge);
        Assert.Equal("", new WorkspaceTreeNode { Kind = "th" }.GitBadge);
    }

    [Fact]
    public async Task Show_Changes_in_Mapiah_is_for_sketches_only_and_asks_the_link()
    {
        await UiThread.RunAsync(async () =>
        {
            var git = new FakeGit { Current = Ready(Main, E("cave/plan.th2", GitFileState.Modified), E("cave/b.th", GitFileState.Modified),
                E("cave/gone.th2", GitFileState.Deleted)) };
            var link = new MapiahLinkViewModelTests.FakeLink();
            var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true), null, null, link);
            var items = vm.Groups.SelectMany(g => g.Items).ToDictionary(i => i.Name);

            Assert.True(items["plan.th2"].CanShowInMapiah);
            Assert.False(items["b.th"].CanShowInMapiah);
            Assert.False(items["gone.th2"].CanShowInMapiah);   // not on disk

            await vm.ShowChangesInMapiahCommand.ExecuteAsync(items["b.th"]);
            Assert.Empty(link.Shown);
            await vm.ShowChangesInMapiahCommand.ExecuteAsync(items["plan.th2"]);
            Assert.Equal([items["plan.th2"].FullPath], link.Shown);

            string? failure = null;
            vm.ShowInMapiahFailed += (_, m) => failure = m;
            link.ShowResult = false;
            await vm.ShowChangesInMapiahCommand.ExecuteAsync(items["plan.th2"]);
            Assert.NotNull(failure);
        });
    }

    // ---- sync state ------------------------------------------------------------------------

    internal sealed class FakeSync : IGitSyncService
    {
        public bool IsBusy { get; set; }
        public string StageText { get; set; } = "";
        public int? ProgressPercent { get; set; }
        public bool IsOffline { get; set; }
        public string OfflineMessage { get; set; } = "";
        public bool SignInNeeded { get; set; }
        public string LastMessage { get; set; } = "";
        public event EventHandler? StateChanged;
        public void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
        public readonly List<string> Calls = [];
        public IReadOnlyList<GitFileEntry>? Discarded;
        private Task Call(string name) { Calls.Add(name); return Task.CompletedTask; }
        public Task SyncAsync() => Call("sync");
        public Task CommitAsync() => Call("commit");
        public Task FetchAsync() => Call("fetch");
        public Task PullAsync() => Call("pull");
        public Task PushAsync() => Call("push");
        public Task PublishBranchAsync() => Call("publish");
        public Task AbortMergeAsync() => Call("abort");
        public Task DiscardAsync(IReadOnlyList<GitFileEntry> files) { Discarded = files; return Call("discard"); }
        public Task CloneAsync() => Call("clone");
        public Task PutUnderGitAsync() => Call("init");
        public Task AddRemoteAsync() => Call("add-remote");
        public void CancelCurrent() => Calls.Add("cancel");
        public Task TakeSideAsync(GitFileEntry file, ConflictSide side) => Call($"take-{side}:{file.Path}");
        public Task MarkResolvedAsync(GitFileEntry file) => Call("resolved:" + file.Path);
        public Task CombineAdditionsAsync(GitFileEntry file) => Call("combine:" + file.Path);
        public Task FinishMergeAsync() => Call("finish");
        public Task PutWorkAsideAsync() => Call("stash");
        public Task ShowWorkAsideAsync() => Call("stash-list");
        public Task UndoLastCommitAsync() => Call("undo");
        public Task AmendLastCommitAsync() => Call("amend");
        public Task RevertCommitAsync(CommitInfo commit) => Call("revert:" + commit.Oid);
        public Task CreateTagAtAsync(CommitInfo commit) => Call("tag-at:" + commit.Oid);
        public IReadOnlyList<BranchInfo> Branches = [];
        public Task<IReadOnlyList<BranchInfo>> ListBranchesAsync() { Calls.Add("list-branches"); return Task.FromResult(Branches); }
        public Task ShowBranchesAsync() => Call("branches");
        public Task SwitchBranchAsync(BranchInfo branch) => Call("switch:" + branch.Name);
        public Task CreateBranchAsync(CommitInfo? start = null) => Call("new-branch:" + (start?.Oid ?? "HEAD"));
        public Task DeleteBranchAsync(BranchInfo branch) => Call("delete-branch:" + branch.Name);
        public Task ShowTagsAsync() => Call("tags");
        public Task CreateTagAsync() => Call("new-tag");
        public Task AddToGitIgnoreAsync(string fullPath, IgnoreKind kind) => Call($"ignore-{kind}:{fullPath}");
        public ChangeRange? LastIncoming { get; set; }
#pragma warning disable CS0067
        public event EventHandler<ChangeRange>? WhatChangedRequested;
        public event EventHandler<PastVersionChoice>? PastBuildRequested;
#pragma warning restore CS0067
        public void ShowLastIncoming() => Calls.Add("last-incoming");
        public Task ExportBundleAsync() => Call("export-bundle");
        public Task ImportBundleAsync() => Call("import-bundle");
        public Task CommitRawImportAsync(IReadOnlyList<string> fullPaths) => Call("raw:" + string.Join(",", fullPaths));
        public ConflictTexts? Versions;
        public Task<ConflictTexts?> ReadConflictVersionsAsync(string fullPath) { Calls.Add("versions:" + fullPath); return Task.FromResult(Versions); }
    }

    [Fact]
    public void Sync_is_offered_on_a_branch_with_an_upstream_and_nothing_in_progress() => UiThread.Run(() =>
    {
        var vm = new SourceControlViewModel(new FakeGit { Current = Ready(Main) }, null, _ => Task.FromResult(true), new FakeSync());
        Assert.True(vm.CanSync);
        Assert.True(vm.CanCommit);
        Assert.False(vm.CanPublish);
        Assert.Equal(ThIDE.Resources.Tr.Get("Git_Sync_Tip"), vm.SyncTooltip);
    });

    [Fact]
    public void Without_an_upstream_Sync_says_why_and_Publish_is_offered() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Ready(new GitBranchInfo("main", "0123456789abcdef", null, 0, 0)) };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true), new FakeSync());
        Assert.False(vm.CanSync);
        Assert.True(vm.CanPublish);
        Assert.Equal(ThIDE.Resources.Tr.Get("Git_Block_NoUpstream"), vm.SyncTooltip);
    });

    [Fact]
    public void A_merge_in_progress_offers_abort_and_blocks_sync() => UiThread.Run(() =>
    {
        var snap = Ready(Main, E("a.th", GitFileState.Conflicted));
        var git = new FakeGit { Current = snap with { Status = snap.Status with { Operation = GitOperation.Merge } } };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true), new FakeSync());
        Assert.True(vm.IsMerging);
        Assert.False(vm.CanSync);
        Assert.False(vm.CanCommit);
        Assert.Equal(ThIDE.Resources.Tr.Get("Git_Block_MergeInProgress"), vm.SyncTooltip);
    });

    [Fact]
    public void Offline_shows_in_the_status_bar_with_git_s_words_in_the_tooltip() => UiThread.Run(() =>
    {
        var sync = new FakeSync { IsOffline = true, OfflineMessage = "Could not resolve host" };
        var vm = new SourceControlViewModel(new FakeGit { Current = Ready(Main) }, null, _ => Task.FromResult(true), sync);
        Assert.True(vm.IsOffline);
        Assert.EndsWith(ThIDE.Resources.Tr.Get("Git_Offline"), vm.StatusBarText);
        Assert.Contains("Could not resolve host", vm.StatusBarTooltip);
    });

    [Fact]
    public void While_an_operation_runs_its_stage_shows_and_nothing_else_starts() => UiThread.Run(() =>
    {
        var sync = new FakeSync();
        var vm = new SourceControlViewModel(new FakeGit { Current = Ready(Main) }, null, _ => Task.FromResult(true), sync);
        sync.IsBusy = true;
        sync.StageText = "Fetching…";
        sync.ProgressPercent = 40;
        sync.Raise();
        Assert.True(vm.IsBusy);
        Assert.Equal("Fetching…", vm.StageText);
        Assert.True(vm.HasProgress);
        Assert.Equal(40, vm.ProgressValue);
        Assert.False(vm.CanSync);
        vm.CancelOperationCommand.Execute(null);
        Assert.Contains("cancel", sync.Calls);
    });

    [Fact]
    public void A_folder_outside_any_repository_offers_put_under_git() => UiThread.Run(() =>
    {
        var vm = new SourceControlViewModel(new FakeGit { Current = GitSnapshot.Nothing with { Root = Root } }, null, _ => Task.FromResult(true), new FakeSync());
        Assert.True(vm.CanPutUnderGit);
        Assert.False(vm.IsActive);
    });

    [Fact]
    public async Task Discard_is_offered_for_tracked_changes_only()
    {
        await UiThread.RunAsync(async () =>
        {
            var sync = new FakeSync();
            var git = new FakeGit { Current = Ready(Main, E("cave/a.th", GitFileState.Modified), E("cave/new.th", GitFileState.Untracked)) };
            var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true), sync);
            var items = vm.Groups.SelectMany(g => g.Items).ToList();
            var modified = items.Single(i => i.Name == "a.th");
            var untracked = items.Single(i => i.Name == "new.th");

            Assert.True(modified.CanDiscard);
            Assert.False(untracked.CanDiscard);
            await vm.DiscardCommand.ExecuteAsync(untracked);
            Assert.Empty(sync.Calls);
            await vm.DiscardCommand.ExecuteAsync(modified);
            Assert.Equal("cave/a.th", Assert.Single(sync.Discarded!).Path);
        });
    }

    [Fact]
    public async Task The_commands_go_to_the_sync_service()
    {
        await UiThread.RunAsync(async () =>
        {
            var sync = new FakeSync();
            var vm = new SourceControlViewModel(new FakeGit { Current = Ready(Main) }, null, _ => Task.FromResult(true), sync);
            await vm.SyncCommand.ExecuteAsync(null);
            await vm.CommitCommand.ExecuteAsync(null);
            await vm.FetchCommand.ExecuteAsync(null);
            await vm.PullCommand.ExecuteAsync(null);
            await vm.PushCommand.ExecuteAsync(null);
            await vm.PublishBranchCommand.ExecuteAsync(null);
            await vm.AbortMergeCommand.ExecuteAsync(null);
            await vm.CloneCommand.ExecuteAsync(null);
            await vm.PutUnderGitCommand.ExecuteAsync(null);
            await vm.AddRemoteCommand.ExecuteAsync(null);
            Assert.Equal(["sync", "commit", "fetch", "pull", "push", "publish", "abort", "clone", "init", "add-remote"], sync.Calls);
        });
    }

    // ---- history and branches ----------------------------------------------------------------

    [Fact]
    public void Revert_and_history_open_History_with_or_without_a_file() => UiThread.Run(() =>
    {
        var vm = new SourceControlViewModel(new FakeGit { Current = Ready(Main) }, null, _ => Task.FromResult(true), new FakeSync());
        var asked = new List<HistoryRequest>();
        vm.HistoryRequested += (_, r) => asked.Add(r);

        vm.RevertCommitCommand.Execute(null);
        vm.ShowHistoryCommand.Execute(null);
        vm.FileHistoryCommand.Execute(Path.Combine(Root, "a.th"));
        vm.FileHistoryCommand.Execute("");

        Assert.Equal([new HistoryRequest(null, ThIDE.Resources.Tr.Get("Git_History_RevertHint")), new HistoryRequest(null),
            new HistoryRequest(Path.Combine(Root, "a.th"))], asked);
    });

    private static BranchInfo Br(string name, bool remote = false, bool current = false, string? upstream = null) =>
        new(name, (remote ? "refs/remotes/" : "refs/heads/") + name, "0123456789abcdef", remote, current, upstream, DateTimeOffset.UnixEpoch, "s");

    [Fact]
    public Task The_branch_menu_leaves_out_remote_branches_already_followed() => UiThread.RunAsync(async () =>
    {
        var sync = new FakeSync
        {
            Branches = [Br("main", current: true, upstream: "origin/main"), Br("trip"), Br("origin/main", remote: true),
                Br("origin/trip", remote: true), Br("origin/survey-2", remote: true)],
        };
        var vm = new SourceControlViewModel(new FakeGit { Current = Ready(Main) }, null, _ => Task.FromResult(true), sync);

        var menu = await vm.BranchMenuAsync();

        Assert.Equal(["main", "trip", "origin/survey-2"], menu.Select(b => b.Name));
        await vm.SwitchBranchCommand.ExecuteAsync(menu[2]);
        Assert.Contains("switch:origin/survey-2", sync.Calls);
    });

    [Fact]
    public Task A_click_on_the_status_bar_branch_opens_the_branch_menu_in_a_repository() => UiThread.RunAsync(async () =>
    {
        var vm = new SourceControlViewModel(new FakeGit { Current = Ready(Main) }, null, _ => Task.FromResult(true), new FakeSync());
        int menus = 0, panels = 0;
        vm.BranchMenuRequested += (_, _) => menus++;
        vm.ShowPanelRequested += (_, _) => panels++;

        await vm.StatusBarClickCommand.ExecuteAsync(null);

        Assert.Equal((1, 0), (menus, panels));
    });
}
