// GitSyncService around a merge that stopped on conflicts, with real git on throw-away repositories
// (a local bare remote, two clones): resolve instead of aborting, keep mine, mark resolved (asked
// while markers remain), finish, the three versions decoded as the editor decodes them, and
// recovery when a project is opened mid-merge. Invented content only. Skipped without git.

using System.Text;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed partial class GitSyncServiceTests
{
    /// <summary>Caver A pushes a change to index.th; caver B changed the same line and syncs into a conflict,
    /// choosing to resolve it. Returns B's folder, its git service (refreshed after every operation) and the service.</summary>
    private async Task<(string B, FakeGitService Git, GitSyncService Service)> ConflictAsync(byte[]? mine = null, byte[]? theirs = null)
    {
        var (_, a, b) = Team();
        if (theirs is null) Write(a, "index.th", "survey cave\n# from a\nendsurvey\n");
        else File.WriteAllBytes(Path.Combine(a, "index.th"), theirs);
        Git(a, "commit", "-q", "-am", "A");
        Git(a, "push", "-q");
        if (mine is null) Write(b, "index.th", "survey cave\n# from b\nendsurvey\n");
        else File.WriteAllBytes(Path.Combine(b, "index.th"), mine);

        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        git.OnRefresh = async () => git.Current = await SnapshotAsync(runner, b);
        _dialogs.AbortOnConflict = false;   // "Resolve"
        var service = Service(git);
        await service.SyncAsync();

        Assert.Contains("conflicts:index.th", _dialogs.Shown);
        Assert.Equal(Tr.Get("Git_ConflictsLeft"), service.LastMessage);
        Assert.Equal(GitOperation.Merge, git.Current.Status.Operation);
        return (b, git, service);
    }

    private static GitFileEntry Conflicted(FakeGitService git) =>
        Assert.Single(git.Current.Status.Entries, e => e.State == GitFileState.Conflicted);

    [GitFactHere]
    public async Task Resolving_instead_of_aborting_then_keep_mine_and_finish_makes_the_merge_commit()
    {
        var (b, git, service) = await ConflictAsync();

        await service.TakeSideAsync(Conflicted(git), ConflictSide.Mine);

        Assert.Equal("survey cave\n# from b\nendsurvey\n", File.ReadAllText(Path.Combine(b, "index.th")));
        Assert.Equal(string.Format(Tr.Get("Git_Done_KeptMineFmt"), "index.th"), service.LastMessage);
        Assert.False(git.Current.Status.HasConflicts);

        await service.FinishMergeAsync();

        Assert.Equal(Tr.Get("Git_Done_MergeFinished"), service.LastMessage);
        Assert.Equal(GitOperation.None, git.Current.Status.Operation);
        Assert.Equal(2, Git(b, "log", "-1", "--format=%P").Trim().Split(' ').Length);
        Assert.Equal(2, git.Current.Status.Branch.Ahead);   // my commit and the merge: ready to Sync
    }

    [GitFactHere]
    public async Task Finishing_a_merge_without_a_name_and_email_asks_for_them_first()
    {
        var (_, git, service) = await ConflictAsync();
        await service.TakeSideAsync(Conflicted(git), ConflictSide.Theirs);
        // As for a merge started in a terminal by someone git knows no name for.
        File.WriteAllText(_globalConfig, "[init]\n\tdefaultBranch = main\n[commit]\n\tgpgsign = false\n");
        _dialogs.Shown.Clear();

        await service.FinishMergeAsync();   // the fake user cancels the question

        Assert.Contains("identity", _dialogs.Shown);
        Assert.Equal(GitOperation.Merge, git.Current.Status.Operation);
    }

    [GitFactHere]
    public async Task Mark_resolved_asks_while_markers_remain_and_does_nothing_when_declined()
    {
        var (b, git, service) = await ConflictAsync();
        _dialogs.Confirm = false;

        await service.MarkResolvedAsync(Conflicted(git));

        Assert.Contains(_dialogs.Shown, s => s.StartsWith("confirm:", StringComparison.Ordinal) && s.Contains("index.th"));
        Assert.True(git.Current.Status.HasConflicts);

        // Finish is refused, naming the file.
        await service.FinishMergeAsync();
        Assert.Contains(_dialogs.Shown, s => s.StartsWith("message:", StringComparison.Ordinal) && s.Contains("index.th"));
        Assert.Equal(GitOperation.Merge, git.Current.Status.Operation);

        // Edited by hand (both lines kept), then marked resolved: no question.
        Write(b, "index.th", "survey cave\n# from b\n# from a\nendsurvey\n");
        _dialogs.Shown.Clear();
        await service.MarkResolvedAsync(Conflicted(git));
        Assert.DoesNotContain(_dialogs.Shown, s => s.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.False(git.Current.Status.HasConflicts);
    }

    [GitFactHere]
    public async Task Marking_resolved_anyway_stages_the_file_with_its_markers()
    {
        var (_, git, service) = await ConflictAsync();
        _dialogs.Confirm = true;

        await service.MarkResolvedAsync(Conflicted(git));

        Assert.False(git.Current.Status.HasConflicts);
    }

    [GitFactHere]
    public async Task The_three_versions_are_decoded_with_the_editor_s_encoding_detection()
    {
        var latin1 = Encoding.Latin1;
        var (b, _, service) = await ConflictAsync(
            mine: latin1.GetBytes("encoding iso8859-1\nsurvey cave\n# Öster b\nendsurvey\n"),
            theirs: latin1.GetBytes("encoding iso8859-1\nsurvey cave\n# Öster a\nendsurvey\n"));

        var texts = await service.ReadConflictVersionsAsync(Path.Combine(b, "index.th"));

        Assert.NotNull(texts);
        Assert.Null(texts!.Error);
        Assert.Equal("survey cave\nendsurvey\n", texts.Ancestor);
        Assert.Contains("# Öster b", texts.Mine);
        Assert.Contains("# Öster a", texts.Theirs);
        Assert.Null(await service.ReadConflictVersionsAsync(Path.Combine(b, "nothing.th")));
    }

    [GitFactHere]
    public async Task A_project_opened_mid_merge_opens_the_conflicts_view_and_blocks_sync()
    {
        // Left mid-merge by an earlier session (or a terminal): the next start finds MERGE_HEAD.
        var (b, _, _) = await ConflictAsync();
        Assert.True(File.Exists(Path.Combine(b, ".git", "MERGE_HEAD")));
        var runner = RealRunner();
        var reopened = new FakeGitService(runner);

        await UiThread.RunAsync(async () =>
        {
            var sc = new SourceControlViewModel(reopened, null, _ => Task.FromResult(true), Service(reopened));
            var shown = 0;
            sc.Conflicts.ShowRequested += (_, _) => shown++;

            reopened.Current = await SnapshotAsync(runner, b);
            reopened.Raise();

            Assert.Equal(1, shown);
            Assert.Equal("index.th", Assert.Single(sc.Conflicts.Items).Name);
            Assert.False(sc.CanSync);
            Assert.Equal(Tr.Get("Git_Block_MergeInProgress"), sc.SyncTooltip);
        });
    }
}
