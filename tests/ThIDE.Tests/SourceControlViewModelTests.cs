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

    private sealed class FakeGit : IGitService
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
        Assert.Equal(["conflicts", "project", "other"], vm.Groups.Select(g => g.Id));
        Assert.Equal(["b.th", "new name.th"], vm.Groups[1].Items.Select(i => i.Name));
        Assert.Contains("old name.th", vm.Groups[1].Items[1].Folder);
        Assert.Equal("x.th", Assert.Single(vm.Groups[2].Items).Name);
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
    public void A_merge_in_progress_is_named_and_left_to_the_terminal() => UiThread.Run(() =>
    {
        var git = new FakeGit { Current = Ready(Main) };
        git.Current = git.Current with { Status = git.Current.Status with { Operation = GitOperation.Merge } };
        var vm = new SourceControlViewModel(git, null, _ => Task.FromResult(true));

        Assert.True(vm.HasOperation);
        Assert.Contains(ThIDE.Resources.Tr.Get("Git_Op_Merge"), vm.OperationText);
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
}
