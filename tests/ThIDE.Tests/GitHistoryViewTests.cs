// History, the gutter markers, blame and reading a file at a commit, with the real GitService over
// throw-away repositories: a file's history across a rename and its diff in one commit, a Latin-1 file
// read at a commit, markers that follow the editor's text, and blame that marks unsaved lines.
// Invented content only. Skipped without git.

using System.Text;
using Therion.Build.Automation;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    private sealed class GitTool : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ToolInfo?>(toolId == "git" ? new ToolInfo("git", GitBin.Executable!, "2.40.0", "test") : null);
    }

    /// <summary>A repository with git allowed, and the app's git service open on it.</summary>
    private async Task<(string Root, GitService Git)> RepoAsync()
    {
        var root = Path.Combine(_dir, "cave");
        Directory.CreateDirectory(root);
        Git(root, "init", "-q");
        _trust.AllowGit(root);
        var git = new GitService(_trust, new GitTool());
        git.SetRoot(root);
        await git.RefreshAsync(refreshIndex: true);
        return (root, git);
    }

    private void Commit(string root, string message)
    {
        Git(root, "add", "-A");
        Git(root, "commit", "-q", "-m", message);
    }

    [GitFactHere]
    public async Task A_file_read_at_a_commit_is_decoded_as_the_editor_would()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        File.WriteAllBytes(Path.Combine(root, "grotte.th"), Encoding.Latin1.GetBytes("encoding iso8859-1\nsurvey grotte -title \"Grotte de l'été\"\nendsurvey\n"));
        Commit(root, "Latin-1");
        await git.RefreshAsync();

        var v = await git.ReadRevisionAsync("HEAD", "grotte.th", "grotte.th");

        Assert.True(v.Found);
        Assert.Contains("Grotte de l'été", v.Text);
        Assert.False((await git.ReadRevisionAsync("HEAD", "missing.th", "missing.th")).Found);
    }

    [GitFactHere]
    public async Task History_of_a_renamed_file_lists_its_commits_and_shows_one_commits_diff()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "a.th", "survey a\nendsurvey\n");
        Write(root, "other.th", "survey other\nendsurvey\n");
        Commit(root, "Start");
        Write(root, "a.th", "survey a\n  # first trip\nendsurvey\n");
        Commit(root, "First trip");
        Git(root, "mv", "a.th", "b.th");
        Commit(root, "Rename");
        Write(root, "b.th", "survey a\n  # first trip\n  # second trip\nendsurvey\n");
        Write(root, "other.th", "survey other\n  # unrelated\nendsurvey\n");
        Commit(root, "Second trip");
        await git.RefreshAsync();
        var sync = new SourceControlViewModelTests.FakeSync();
        string? copied = null;
        var vm = new HistoryViewModel(git, sync, s => copied = s);
        var shown = 0;
        vm.ShowRequested += (_, _) => shown++;

        await vm.ShowPathAsync(Path.Combine(root, "b.th"));

        Assert.Equal(1, shown);
        Assert.True(vm.IsFiltered);
        Assert.Equal(string.Format(Tr.Get("Git_History_FileFmt"), "b.th"), vm.ScopeText);
        Assert.Equal(["Second trip", "Rename", "First trip", "Start"], vm.Commits.Select(c => c.Subject));
        var renamed = vm.Commits.Single(c => c.Subject == "Rename");
        Assert.Contains(string.Format(Tr.Get("Git_History_RenamedFromFmt"), "a.th"), renamed.Detail);

        var newest = vm.Commits[0];
        var diff = await vm.BuildDiffAsync(newest.Entry, new CommitFile('M', "b.th", null));
        Assert.NotNull(diff);
        Assert.Equal("survey a\n  # first trip\nendsurvey\n", diff!.LeftText);
        Assert.Equal("survey a\n  # first trip\n  # second trip\nendsurvey\n", diff.RightText);
        Assert.Null(diff.WorkingFile);

        var first = vm.Commits.Single(c => c.Subject == "First trip");
        diff = await vm.BuildDiffAsync(first.Entry, new CommitFile('M', "a.th", null));
        Assert.Equal("survey a\nendsurvey\n", diff!.LeftText);

        var start = vm.Commits.Single(c => c.Subject == "Start");
        diff = await vm.BuildDiffAsync(start.Entry, new CommitFile('A', "a.th", null));
        Assert.Equal("", diff!.LeftText);
        Assert.Equal(Tr.Get("Git_History_NoFileBefore"), diff.LeftLabel);

        vm.SelectedCommit = newest;
        Assert.True(vm.CanRevert);
        await vm.RevertCommand.ExecuteAsync(null);
        await vm.CreateTagCommand.ExecuteAsync(null);
        await vm.CreateBranchCommand.ExecuteAsync(null);
        vm.CopyHashCommand.Execute(null);
        Assert.Equal(["revert:" + newest.Oid, "tag-at:" + newest.Oid, "new-branch:" + newest.Oid], sync.Calls);
        Assert.Equal(newest.Oid, copied);

        await vm.ShowRepositoryAsync(Tr.Get("Git_History_RevertHint"));
        Assert.False(vm.IsFiltered);
        Assert.Equal(4, vm.Commits.Count);
        Assert.Equal(Tr.Get("Git_History_RevertHint"), vm.Message);
    }

    [GitFactHere]
    public async Task History_from_blame_selects_an_older_commit_and_pages_on_demand()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        for (int i = 0; i < HistoryViewModel.PageSize + 5; i++)
        {
            Write(root, "log.th", $"survey log\n  # trip {i}\nendsurvey\n");
            Commit(root, "Trip " + i);
        }
        await git.RefreshAsync();
        var oldest = Git(root, "rev-list", "--max-parents=0", "HEAD").Trim();
        var vm = new HistoryViewModel(git, null, _ => { });
        HistoryCommitItem? scrolledTo = null;
        vm.ScrollToRequested += (_, c) => scrolledTo = c;

        await vm.ShowCommitAsync(Path.Combine(root, "log.th"), oldest[..10]);

        Assert.Equal(oldest, vm.SelectedCommit?.Oid);
        Assert.Same(vm.SelectedCommit, scrolledTo);
        Assert.Equal(HistoryViewModel.PageSize + 5, vm.Commits.Count);
        Assert.False(vm.HasMore);
        Assert.False(vm.CanRevert);   // no sync service: nothing can be changed from here

        await vm.ShowRepositoryAsync();
        Assert.Equal(HistoryViewModel.PageSize, vm.Commits.Count);
        Assert.True(vm.HasMore);
        await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(HistoryViewModel.PageSize + 5, vm.Commits.Count);
        Assert.False(vm.HasMore);
    }

    [GitFactHere]
    public Task Gutter_markers_follow_the_text_and_blame_marks_unsaved_lines() => UiThread.RunAsync(async () =>
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "cave.th", "survey cave\n  # one\n  # two\nendsurvey\n");
        Commit(root, "Start");
        Write(root, "cave.th", "survey cave\n  # one\n  # two\n  # three\nendsurvey\n");
        Commit(root, "Three");
        await git.RefreshAsync(refreshIndex: true);
        var path = Path.Combine(root, "cave.th");
        var docs = new NullDocumentService();
        var doc = new FileDocumentViewModel(path, File.ReadAllText(path), new MeasurementsViewModel());
        docs.Documents.Add(doc);
        using var lines = new GitLineService(git, docs, post: a => a(), debounce: TimeSpan.FromMilliseconds(5));

        await lines.UpdateAsync(doc);
        Assert.Empty(doc.GitLineChanges!);

        doc.DocumentText = "survey cave\n  # ONE\n  # two\n  # three\n  # four\nendsurvey\n";
        await lines.UpdateAsync(doc);
        Assert.Equal([(LineChangeKind.Modified, 1, 1), (LineChangeKind.Added, 4, 1)],
            doc.GitLineChanges!.Select(c => (c.Kind, c.Line, c.Count)));
        Assert.Equal(["  # one"], doc.GitLineChanges![0].OldLines);

        string? failed = null;
        lines.BlameFailed += (_, m) => failed = m;
        await lines.ToggleBlameAsync(doc);
        Assert.Null(failed);
        Assert.True(doc.IsBlameShown);
        var blame = doc.BlameLines!;
        Assert.Equal(7, blame.Count);   // as the editor counts: the empty line after the last line ending too
        Assert.Null(blame[1]);   // edited, not saved
        Assert.Null(blame[4]);   // new, not saved
        Assert.Equal("Start", blame[0]!.Summary);
        Assert.Equal("Three", blame[3]!.Summary);
        Assert.Equal("Test Caver", blame[0]!.Author);

        await lines.ToggleBlameAsync(doc);
        Assert.False(doc.IsBlameShown);
        Assert.Null(doc.BlameLines);
    });

    [GitFactHere]
    public Task Blame_of_a_file_git_does_not_know_says_why_and_turns_off() => UiThread.RunAsync(async () =>
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "cave.th", "survey cave\nendsurvey\n");
        Commit(root, "Start");
        Write(root, "new.th", "survey new\nendsurvey\n");
        await git.RefreshAsync(refreshIndex: true);
        var docs = new NullDocumentService();
        var doc = new FileDocumentViewModel(Path.Combine(root, "new.th"), "survey new\nendsurvey\n", new MeasurementsViewModel());
        docs.Documents.Add(doc);
        using var lines = new GitLineService(git, docs, post: a => a(), debounce: TimeSpan.FromMilliseconds(5));
        string? failed = null;
        lines.BlameFailed += (_, m) => failed = m;

        await lines.UpdateAsync(doc);
        Assert.Null(doc.GitLineChanges);   // the last commit has no such file: no markers

        await lines.ToggleBlameAsync(doc);
        Assert.NotNull(failed);
        Assert.False(doc.IsBlameShown);
    });
}
