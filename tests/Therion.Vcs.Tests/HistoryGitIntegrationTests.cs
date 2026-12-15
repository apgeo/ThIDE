// History, blame and branches with the real git, offline: a file's history across a rename, a folder's
// history, paging, the files of a commit, a file at a commit, blame with uncommitted lines, branch
// create / switch / refusal / delete, and switching to a remote-tracking branch. Invented survey files
// only; a bare repository on local disk is the remote. Skipped when git is not installed.

using System.Diagnostics;

namespace Therion.Vcs.Tests;

public sealed class HistoryGitIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-history-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;

    public HistoryGitIntegrationTests()
    {
        Directory.CreateDirectory(_root);
        _globalConfig = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_globalConfig,
            "[user]\n\tname = Ștefan Ică\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n" +
            "[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n\tquotepath = false\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private Dictionary<string, string> Env => new() { ["GIT_CONFIG_GLOBAL"] = _globalConfig, ["GIT_CONFIG_NOSYSTEM"] = "1" };

    private GitRunner Runner() => new(RealGit.Executable!, _ => true) { ExtraEnvironment = Env };

    private string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(dir);
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout.Result;
    }

    private static void Write(string dir, string rel, string text)
    {
        var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private void Commit(string dir, string message, string rel, string text)
    {
        Write(dir, rel, text);
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", message);
    }

    private async Task<(GitRunner Runner, GitRepository Repo)> RepoAsync(string folder)
    {
        var runner = Runner();
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        return (runner, repo!);
    }

    private const string North = "survey north\n  centreline\n    data normal from to length compass clino\n    1 2 5.0 90 0\n  endcentreline\nendsurvey\n";

    /// <summary>A project: index.th, then caves/north.th edited, renamed to caves/nord.th and edited again.</summary>
    private string Project()
    {
        var dir = Path.Combine(_root, "project");
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-q");
        Write(dir, "index.th", "survey cave\n  input caves/north.th\nendsurvey\n");
        Commit(dir, "Start", "caves/north.th", North);
        Commit(dir, "Longer shot", "caves/north.th", North.Replace("5.0", "5.5"));
        Commit(dir, "Unrelated", "notes.txt", "notes\n");
        Git(dir, "mv", "caves/north.th", "caves/nord.th");
        Write(dir, "index.th", "survey cave\n  input caves/nord.th\nendsurvey\n");
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", "Redenumește în nord");
        Commit(dir, "Add a shot", "caves/nord.th", North.Replace("5.0", "5.5").Replace("  endcentreline", "    2 3 3.0 180 -10\n  endcentreline"));
        return dir;
    }

    [GitFact]
    public async Task A_files_history_follows_its_rename()
    {
        var dir = Project();
        var (runner, repo) = await RepoAsync(dir);
        var log = new GitLog(runner, repo);
        var page = await log.ReadAsync(new HistoryScope("caves/nord.th", IsFile: true), 0, 50);
        Assert.Equal(["Add a shot", "Redenumește în nord", "Longer shot", "Start"], page.Entries.Select(e => e.Subject));
        Assert.Equal(["caves/nord.th", "caves/nord.th", "caves/north.th", "caves/north.th"], page.Entries.Select(e => e.Path));
        Assert.Equal("caves/north.th", page.Entries[1].OldPath);
        Assert.Equal('R', page.Entries[1].Status);
        Assert.False(page.HasMore);
        Assert.Equal("Ștefan Ică", page.Entries[0].Author);

        // The file's text at a commit before the rename, under its old path.
        var old = await log.ShowAsync(page.Entries[2].Oid, page.Entries[2].Path!);
        Assert.True(old.Succeeded);
        Assert.Contains("5.5", old.OutputText);
        Assert.True((await log.ShowAsync(page.Entries[2].Oid, "caves/nord.th")).Refused);
    }

    [GitFact]
    public async Task A_range_lists_the_commits_in_it_oldest_first_and_caps_them()
    {
        var dir = Project();
        var (runner, repo) = await RepoAsync(dir);
        var log = new GitLog(runner, repo);
        var all = (await log.ReadAsync(HistoryScope.Repository, 0, 50)).Entries;   // newest first
        var start = all[^1].Oid;

        var (commits, more) = await log.RangeAsync(start, "HEAD", 50);
        Assert.Equal(["Longer shot", "Unrelated", "Redenumește în nord", "Add a shot"], commits.Select(c => c.Subject));
        Assert.False(more);

        var (latest, capped) = await log.RangeAsync(start, "HEAD", 2);
        Assert.Equal(["Redenumește în nord", "Add a shot"], latest.Select(c => c.Subject));
        Assert.True(capped);
    }

    [GitFact]
    public async Task History_pages_and_folder_history()
    {
        var dir = Project();
        var (runner, repo) = await RepoAsync(dir);
        var log = new GitLog(runner, repo);
        var first = await log.ReadAsync(HistoryScope.Repository, 0, 2);
        Assert.Equal(2, first.Entries.Count);
        Assert.True(first.HasMore);
        var second = await log.ReadAsync(HistoryScope.Repository, 2, 2);
        Assert.Equal(["Unrelated", "Longer shot"], second.Entries.Select(e => e.Subject));
        var last = await log.ReadAsync(HistoryScope.Repository, 4, 2);
        Assert.Single(last.Entries);
        Assert.False(last.HasMore);
        Assert.Contains("HEAD -> main", first.Entries[0].Refs);

        var paged = await log.ReadAsync(new HistoryScope("caves/nord.th", true), 1, 2);
        Assert.Equal(["Redenumește în nord", "Longer shot"], paged.Entries.Select(e => e.Subject));
        Assert.True(paged.HasMore);

        var folder = await log.ReadAsync(new HistoryScope("caves", IsFile: false), 0, 50);
        Assert.DoesNotContain(folder.Entries, e => e.Subject == "Unrelated");
        Assert.Equal(4, folder.Entries.Count);
    }

    [GitFact]
    public async Task The_files_of_a_commit_with_a_rename_and_of_the_first_commit()
    {
        var dir = Project();
        var (runner, repo) = await RepoAsync(dir);
        var log = new GitLog(runner, repo);
        var all = (await log.ReadAsync(HistoryScope.Repository, 0, 50)).Entries;
        var rename = all.Single(e => e.Subject == "Redenumește în nord");
        var files = await log.FilesAsync(rename);
        Assert.Contains(new CommitFile('R', "caves/nord.th", "caves/north.th"), files);
        Assert.Contains(files, f => f.Status == 'M' && f.Path == "index.th");
        var start = all.Single(e => e.IsRoot);
        var added = await log.FilesAsync(start);
        Assert.Equal(["caves/north.th", "index.th"], added.Select(f => f.Path).OrderBy(p => p, StringComparer.Ordinal));
        Assert.All(added, f => Assert.Equal('A', f.Status));
        Assert.Equal(rename.Oid, (await log.FindAsync(rename.Oid))!.Oid);
        Assert.Null(await log.FindAsync("0123456789abcdef0123456789abcdef01234567"));
    }

    [GitFact]
    public async Task Blame_names_the_commit_of_each_line_across_a_rename_and_marks_uncommitted_lines()
    {
        var dir = Project();
        File.WriteAllText(Path.Combine(dir, "caves", "nord.th"),
            File.ReadAllText(Path.Combine(dir, "caves", "nord.th")).Replace("survey north", "survey nord"));
        var (runner, repo) = await RepoAsync(dir);
        var blame = await new GitBlame(runner, repo).BlameAsync("caves/nord.th");
        Assert.Equal(7, blame.Count);
        Assert.True(blame[0].Commit.IsUncommitted);
        Assert.Equal("Start", blame[1].Commit.Summary);
        Assert.Equal("caves/north.th", blame[1].Commit.Filename);
        Assert.Equal("Longer shot", blame[3].Commit.Summary);
        Assert.Equal("Add a shot", blame[4].Commit.Summary);
        Assert.Equal("Ștefan Ică", blame[4].Commit.Author);
    }

    [GitFact]
    public async Task Blame_of_a_file_in_a_subfolder_opened_as_the_project()
    {
        var dir = Project();
        var (runner, repo) = await RepoAsync(Path.Combine(dir, "caves"));
        var blame = await new GitBlame(runner, repo).BlameAsync("caves/nord.th");
        Assert.Equal(7, blame.Count);
    }

    [GitFact]
    public async Task Branches_create_switch_refuse_and_delete()
    {
        var dir = Project();
        var (runner, repo) = await RepoAsync(dir);
        var branches = new GitBranches(runner, repo);
        var log = new GitLog(runner, repo);
        var older = (await log.ReadAsync(HistoryScope.Repository, 0, 50)).Entries.Single(e => e.Subject == "Longer shot");

        Assert.Equal(BranchNameProblem.None, await branches.CheckNameAsync("expediție-2026"));
        Assert.Equal(BranchNameProblem.Exists, await branches.CheckNameAsync("main"));
        Assert.Equal(BranchNameProblem.Invalid, await branches.CheckNameAsync("bad name"));
        Assert.True((await branches.CreateAsync("expediție-2026", null)).Succeeded);
        Assert.True((await branches.CreateAsync("old-state", older.Oid)).Succeeded);

        var list = await branches.ListAsync();
        Assert.Equal(["expediție-2026", "main", "old-state"], list.Select(b => b.Name));
        Assert.True(list.Single(b => b.Name == "main").IsCurrent);
        Assert.True(list.Single(b => b.Name == "old-state").IsMerged);

        // Uncommitted changes to a tracked file: refused, nothing moves.
        File.AppendAllText(Path.Combine(dir, "index.th"), "# edit\n");
        var refused = await branches.SwitchAsync(list.Single(b => b.Name == "old-state"));
        Assert.Equal(SwitchOutcome.LocalChanges, refused.Outcome);
        Assert.Equal("main", Git(dir, "branch", "--show-current").Trim());
        Git(dir, "checkout", "--", "index.th");

        // An untracked file is no obstacle and stays.
        Write(dir, "scratch.txt", "x");
        var switched = await branches.SwitchAsync(list.Single(b => b.Name == "old-state"), new SyncScope(repo.TopLevel, dir));
        Assert.Equal(SwitchOutcome.Done, switched.Outcome);
        Assert.Equal("old-state", Git(dir, "branch", "--show-current").Trim());
        Assert.True(File.Exists(Path.Combine(dir, "caves", "north.th")));
        Assert.False(File.Exists(Path.Combine(dir, "caves", "nord.th")));
        Assert.True(File.Exists(Path.Combine(dir, "scratch.txt")));
        Assert.Contains(Path.Combine(dir, "caves", "nord.th"), switched.ChangedPaths);
        Assert.Null(switched.Automation);
        Assert.Equal(SwitchOutcome.AlreadyThere, (await branches.SwitchAsync((await branches.ListAsync()).Single(b => b.Name == "old-state"))).Outcome);

        // Back on main: old-state is merged into it and may go; the current branch may not.
        Assert.Equal(SwitchOutcome.Done, (await branches.SwitchAsync((await branches.ListAsync()).Single(b => b.Name == "main"))).Outcome);
        Commit(dir, "Only on a branch", "x.th", "x\n");
        Git(dir, "branch", "side");
        Git(dir, "reset", "-q", "--hard", "HEAD~1");
        list = await branches.ListAsync();
        Assert.Equal(DeleteBranchOutcome.Current, (await branches.DeleteAsync(list.Single(b => b.Name == "main"))).Outcome);
        Git(dir, "update-ref", GitBundles.SentRef("old-state"), "HEAD");
        Git(dir, "update-ref", GitBundles.ReceivedRef("old-state"), "HEAD");
        Git(dir, "update-ref", GitBundles.SentRef("main"), "HEAD");
        Assert.Equal(DeleteBranchOutcome.Done, (await branches.DeleteAsync(list.Single(b => b.Name == "old-state"))).Outcome);
        // Its bundle exchange refs went with it; another branch's stay.
        Assert.Equal("", Git(dir, "for-each-ref", "--format=%(refname)", "refs/thide/bundles/sent/old-state", "refs/thide/bundles/received/old-state").Trim());
        Assert.Contains(GitBundles.SentRef("main"), Git(dir, "for-each-ref", "--format=%(refname)", "refs/thide/bundles/"));
        var side = list.Single(b => b.Name == "side");
        Assert.False(side.IsMerged);
        Assert.Equal(DeleteBranchOutcome.NotMerged, (await branches.DeleteAsync(side)).Outcome);
        Assert.Contains("side", Git(dir, "branch", "--list", "side"));
    }

    [GitFact]
    public async Task Switching_to_a_remote_branch_makes_a_tracking_branch_and_reports_automation_changes()
    {
        var seed = Project();
        Git(seed, "switch", "-q", "-c", "topic");
        Commit(seed, "Hooks", ".thide/hooks.json", "{ \"hooks\": [] }\n");
        Git(seed, "switch", "-q", "main");
        var bare = Path.Combine(_root, "remote.git");
        Git(_root, "clone", "-q", "--bare", seed, bare);
        var clone = Path.Combine(_root, "clone");
        Git(_root, "clone", "-q", bare, clone);

        var (runner, repo) = await RepoAsync(clone);
        var branches = new GitBranches(runner, repo);
        var list = await branches.ListAsync();
        var remoteTopic = list.Single(b => b.Name == "origin/topic");
        Assert.True(remoteTopic.IsRemote);
        Assert.DoesNotContain(list, b => b.Name == "topic");

        var r = await branches.SwitchAsync(remoteTopic, new SyncScope(repo.TopLevel, clone));
        Assert.Equal(SwitchOutcome.Done, r.Outcome);
        Assert.Equal("topic", r.Branch);
        Assert.Equal("origin/topic", Git(clone, "rev-parse", "--abbrev-ref", "topic@{upstream}").Trim());
        Assert.NotNull(r.Automation);
        Assert.Equal([".thide/hooks.json"], r.Automation!.Paths);
        Assert.Contains("hooks", r.Automation.Diff);
    }
}
