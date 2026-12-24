// The Merge Conflicts panel over the real GitService: editing the conflict markers out of a file by
// hand leaves git's status as it was (still in conflict, nothing staged), and the panel must still
// see that no markers are left. Invented content. Skipped without git.

using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    [GitFactHere]
    public Task The_conflicts_panel_follows_markers_edited_out_by_hand() => UiThread.RunAsync(async () =>
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "a.th", "survey a\n  # start\nendsurvey\n");
        Commit(root, "Start");
        Git(root, "checkout", "-q", "-b", "other");
        Write(root, "a.th", "survey a\n  # theirs\nendsurvey\n");
        Commit(root, "Theirs");
        Git(root, "checkout", "-q", "main");
        Write(root, "a.th", "survey a\n  # mine\nendsurvey\n");
        Commit(root, "Mine");
        Assert.Throws<InvalidOperationException>(() => Git(root, "merge", "-q", "other"));
        await git.RefreshAsync();

        var vm = new ConflictsViewModel(git, sync: null, documents: null);
        var item = Assert.Single(vm.Items);
        Assert.Equal(Tr.Plural("Git_Conflict_BlocksLeft", 1), item.DetailText);

        // Resolved in the editor and saved: the status is the same, the file is not.
        Write(root, "a.th", "survey a\n  # mine\n  # theirs\nendsurvey\n");
        await git.RefreshAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        item = Assert.Single(vm.Items);
        Assert.Equal(GitFileState.Conflicted, item.State);
        Assert.Equal(Tr.Get("Git_Conflict_NoMarkersLeft"), item.DetailText);
    });
}
