// GitSyncService's branches, and Revert / Tag at a commit chosen in History, with real git on throw-away
// repositories: a switch refused while work is in the way unless the user puts it aside, a switch
// that asks for trust again when the .thide automation differs, new branch at a commit (and switch to
// it), bad names, deleting a merged branch and refusing an unmerged one. Invented content only.
// Skipped without git.

using Therion.Build.Automation;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    private string Head(string dir, GitSyncServiceTests t) => t.Git(dir, "symbolic-ref", "--short", "HEAD").Trim();

    private async Task<BranchInfo> BranchAsync(GitSyncService service, string name) =>
        (await service.ListBranchesAsync()).Single(b => !b.IsRemote && b.Name == name);

    [GitFactHere]
    public async Task Switching_with_uncommitted_work_asks_and_stops_when_refused()
    {
        var (_, a, _) = Team();
        var main = Head(a, this);
        Git(a, "branch", "expedition");
        Write(a, "index.th", "survey cave\n# not committed\nendsurvey\n");
        var (git, _) = await GitFor(a);
        var service = Service(git);
        _dialogs.PutAsideBeforeSwitch = false;

        await service.SwitchBranchAsync(await BranchAsync(service, "expedition"));

        Assert.Contains("switch-blocked:expedition:index.th|", _dialogs.Shown);
        Assert.Equal(main, Head(a, this));
        Assert.Equal("survey cave\n# not committed\nendsurvey\n", File.ReadAllText(Path.Combine(a, "index.th")));
    }

    [GitFactHere]
    public async Task Putting_work_aside_lets_the_switch_happen_and_keeps_the_work()
    {
        var (_, a, _) = Team();
        Git(a, "branch", "expedition");
        Write(a, "index.th", "survey cave\n# not committed\nendsurvey\n");
        var (git, _) = await GitFor(a);
        var service = Service(git);
        _dialogs.PutAsideBeforeSwitch = true;
        _dialogs.Confirm = false;   // do not bring it back on the new branch

        await service.SwitchBranchAsync(await BranchAsync(service, "expedition"));

        Assert.Equal("expedition", Head(a, this));
        Assert.Equal("survey cave\nendsurvey\n", File.ReadAllText(Path.Combine(a, "index.th")));
        Assert.Contains("expedition", Git(a, "stash", "list"));
        Assert.Equal(Tr.Get("Git_Stash_KeptAside"), service.LastMessage);
    }

    [GitFactHere]
    public async Task A_clean_switch_says_so_and_a_second_one_is_already_there()
    {
        var (_, a, _) = Team();
        Git(a, "branch", "expedition");
        var (git, _) = await GitFor(a);
        var service = Service(git);

        await service.SwitchBranchAsync(await BranchAsync(service, "expedition"));
        Assert.Equal("expedition", Head(a, this));
        Assert.Equal(string.Format(Tr.Get("Git_Done_SwitchedFmt"), "expedition"), service.LastMessage);
        Assert.DoesNotContain(_dialogs.Shown, s => s.StartsWith("switch-blocked", StringComparison.Ordinal));

        git.Current = await SnapshotAsync(RealRunner(), a);
        await service.SwitchBranchAsync(await BranchAsync(service, "expedition"));
        Assert.Equal(string.Format(Tr.Get("Git_Branch_AlreadyFmt"), "expedition"), service.LastMessage);
    }

    [GitFactHere]
    public async Task Switching_to_a_branch_with_other_automation_asks_for_trust_again()
    {
        var (_, a, _) = Team();
        var main = Head(a, this);
        Git(a, "switch", "-q", "-c", "auto");
        Write(a, ".thide/tasks.json", "{ \"tasks\": [ { \"name\": \"hello\", \"command\": \"echo hi\" } ] }\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Tasks");
        Git(a, "switch", "-q", main);
        _trust.Trust(a);
        _dialogs.Retrust = false;
        var (git, _) = await GitFor(a);
        var service = Service(git);

        await service.SwitchBranchAsync(await BranchAsync(service, "auto"));

        Assert.Equal("auto", Head(a, this));
        Assert.Contains("retrust:.thide/tasks.json", _dialogs.Shown);
        Assert.Equal(TrustState.Untrusted, _trust.Get(a));
    }

    [GitFactHere]
    public async Task A_new_branch_starts_at_the_chosen_commit_and_can_be_switched_to()
    {
        var (_, a, _) = Team();
        var first = Git(a, "rev-parse", "HEAD").Trim();
        Write(a, "index.th", "survey cave\n# second\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "Second");
        var (git, _) = await GitFor(a);
        var service = Service(git);
        _dialogs.NewBranch = new NewBranchAnswer("trip-2", SwitchNow: true);

        await service.CreateBranchAsync(new CommitInfo(first, "Tester", DateTimeOffset.Now, "Start", 0));

        Assert.Contains(_dialogs.Shown, s => s.StartsWith("new-branch:" + first[..7], StringComparison.Ordinal));
        Assert.Equal("trip-2", Head(a, this));
        Assert.Equal(first, Git(a, "rev-parse", "HEAD").Trim());
        Assert.Equal(string.Format(Tr.Get("Git_Done_SwitchedFmt"), "trip-2"), service.LastMessage);
    }

    [GitFactHere]
    public async Task A_bad_or_taken_branch_name_is_explained_and_nothing_is_made()
    {
        var (_, a, _) = Team();
        Git(a, "branch", "taken");
        var (git, _) = await GitFor(a);
        var service = Service(git);

        _dialogs.NewBranch = new NewBranchAnswer("two words", SwitchNow: false);
        await service.CreateBranchAsync();
        Assert.Contains("message:" + Tr.Get("Git_Branch_NameInvalid"), _dialogs.Shown);

        _dialogs.NewBranch = new NewBranchAnswer("taken", SwitchNow: false);
        await service.CreateBranchAsync();
        Assert.Contains("message:" + Tr.Get("Git_Branch_NameExists"), _dialogs.Shown);
        Assert.DoesNotContain("two", Git(a, "branch"));
    }

    [GitFactHere]
    public async Task A_merged_branch_is_deleted_after_asking_and_an_unmerged_one_is_kept()
    {
        var (_, a, _) = Team();
        var main = Head(a, this);
        Git(a, "branch", "done");
        Git(a, "switch", "-q", "-c", "open");
        Write(a, "new.th", "survey new\nendsurvey\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Unmerged work");
        Git(a, "switch", "-q", main);
        var (git, _) = await GitFor(a);
        var service = Service(git);
        _dialogs.Confirm = true;

        await service.DeleteBranchAsync(await BranchAsync(service, "done"));
        Assert.Contains(_dialogs.Shown, s => s.StartsWith("confirm:", StringComparison.Ordinal));
        Assert.DoesNotContain("done", Git(a, "branch"));
        Assert.Equal(string.Format(Tr.Get("Git_Done_BranchDeletedFmt"), "done"), service.LastMessage);

        await service.DeleteBranchAsync(await BranchAsync(service, "open"));
        Assert.Contains("message:" + string.Format(Tr.Get("Git_Branch_NotMergedFmt"), "open"), _dialogs.Shown);
        Assert.Contains("open", Git(a, "branch"));
    }

    [GitFactHere]
    public async Task Revert_and_tag_work_on_the_commit_chosen_in_history()
    {
        var (_, a, _) = Team();
        Write(a, "index.th", "survey cave\n# wrong\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "Wrong line");
        var wrong = Git(a, "rev-parse", "HEAD").Trim();
        Write(a, "other.th", "survey other\nendsurvey\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Other");
        var (git, _) = await GitFor(a);
        var service = Service(git);
        var pick = new CommitInfo(wrong, "Tester", DateTimeOffset.Now, "Wrong line", 1);

        await service.RevertCommitAsync(pick);
        Assert.Equal("survey cave\nendsurvey\n", File.ReadAllText(Path.Combine(a, "index.th")));
        Assert.True(File.Exists(Path.Combine(a, "other.th")));
        Assert.Contains("Wrong line", Git(a, "log", "-1", "--format=%s"));

        git.Current = await SnapshotAsync(RealRunner(), a);
        _dialogs.NewTag = new TagAnswer("before-fix", "");
        await service.CreateTagAtAsync(pick);
        Assert.Equal(wrong, Git(a, "rev-list", "-n", "1", "before-fix").Trim());

        await service.RevertCommitAsync(pick with { ParentCount = 2 });
        Assert.Contains("message:" + Tr.Get("Git_Revert_Merge"), _dialogs.Shown);
    }
}
