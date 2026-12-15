// The everyday git commands with the real git, offline: put work aside and bring it back (also with a
// conflict), undo and amend the last commit (refused once it is pushed), revert (also with a conflict),
// tags (push to a local bare remote, read-only copy), .gitignore with `rm --cached`, the quiet fetch
// that counts new commits, and the SSH key helper's ssh-keygen run. Invented survey files only; a bare
// repository on local disk is the remote. Skipped when git (or ssh-keygen) is not installed.

using System.Diagnostics;

namespace Therion.Vcs.Tests;

public sealed class EverydayGitIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-everyday-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;

    public EverydayGitIntegrationTests()
    {
        Directory.CreateDirectory(_root);
        _globalConfig = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_globalConfig,
            "[user]\n\tname = Test Caver\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n" +
            "[commit]\n\tgpgsign = false\n[tag]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n[merge]\n\tff = true\n[pull]\n\trebase = false\n");
    }

    public void Dispose()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                foreach (var d in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
                    File.SetUnixFileMode(d, File.GetUnixFileMode(d) | UnixFileMode.UserWrite | UnixFileMode.UserRead | UnixFileMode.UserExecute);
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

    // ---- set-up ---------------------------------------------------------------------------

    private Dictionary<string, string> Env => new()
    {
        ["GIT_CONFIG_GLOBAL"] = _globalConfig,
        ["GIT_CONFIG_NOSYSTEM"] = "1",
    };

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

    private static string Read(string dir, string rel) => File.ReadAllText(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)));

    private const string North = "survey north\n  centreline\n    data normal from to length compass clino\n    1 2 5.0 90 0\n  endcentreline\nendsurvey\n";

    /// <summary>A bare remote with one commit, and <paramref name="count"/> clones of it.</summary>
    private async Task<(string Bare, string[] Clones)> TeamAsync(int count = 1)
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        Write(seed, "index.th", "survey cave\n  input north.th\nendsurvey\n");
        Write(seed, "north.th", North);
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "Start");
        var bare = Path.Combine(_root, "remote.git");
        Git(_root, "clone", "-q", "--bare", seed, bare);
        var clones = new string[count];
        for (var i = 0; i < count; i++)
        {
            clones[i] = Path.Combine(_root, "caver" + i);
            var r = await GitRepositorySetup.CloneAsync(Runner(), bare, clones[i], null);
            Assert.True(r.Succeeded, r.Message);
        }
        return (bare, clones);
    }

    private async Task<(GitRunner Runner, GitRepository Repo)> RepoAsync(string folder)
    {
        var runner = Runner();
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        return (runner, repo!);
    }

    private async Task<GitStash> StashAsync(string folder) { var (r, repo) = await RepoAsync(folder); return new GitStash(r, repo); }
    private async Task<GitHistory> HistoryAsync(string folder) { var (r, repo) = await RepoAsync(folder); return new GitHistory(r, repo); }
    private async Task<GitTags> TagsAsync(string folder) { var (r, repo) = await RepoAsync(folder); return new GitTags(r, repo); }

    private async Task<RepoStatus> StatusAsync(string folder)
    {
        var (runner, repo) = await RepoAsync(folder);
        return await new GitOperations(runner, repo).StatusAsync(default);
    }

    private void Commit(string dir, string message, string rel, string text)
    {
        Write(dir, rel, text);
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", message);
    }

    private string Head(string dir) => Git(dir, "rev-parse", "HEAD").Trim();

    // ---- put work aside -----------------------------------------------------------------------

    [GitFact]
    public async Task Work_put_aside_with_new_files_comes_back_and_leaves_the_list()
    {
        var (_, c) = await TeamAsync();
        Write(c[0], "north.th", North.Replace("5.0", "5.5"));
        Write(c[0], "south.th", "survey south\nendsurvey\n");
        var stash = await StashAsync(c[0]);

        var saved = await stash.SaveAsync("Half-drawn south passage");

        Assert.Equal(StashOutcome.Done, saved.Outcome);
        Assert.Contains("5.0", Read(c[0], "north.th"));
        Assert.False(File.Exists(Path.Combine(c[0], "south.th")));
        Assert.Empty((await StatusAsync(c[0])).Changes);
        var entry = Assert.Single(await stash.ListAsync());
        Assert.Contains("Half-drawn south passage", entry.Message);
        Assert.Equal("stash@{0}", entry.Ref);

        var back = await stash.ApplyAsync(entry, removeAfter: true);

        Assert.Equal(StashOutcome.Done, back.Outcome);
        Assert.True(back.Dropped);
        Assert.Contains("5.5", Read(c[0], "north.th"));
        Assert.True(File.Exists(Path.Combine(c[0], "south.th")));
        Assert.Empty(await stash.ListAsync());
    }

    [GitFact]
    public async Task Nothing_changed_means_nothing_to_put_aside()
    {
        var (_, c) = await TeamAsync();
        var result = await (await StashAsync(c[0])).SaveAsync("nothing");
        Assert.Equal(StashOutcome.NothingToSave, result.Outcome);
        Assert.Empty(await (await StashAsync(c[0])).ListAsync());
    }

    [GitFact]
    public async Task Bringing_back_work_that_conflicts_keeps_the_entry_and_resolves_like_a_merge()
    {
        var (_, c) = await TeamAsync();
        var stash = await StashAsync(c[0]);
        Write(c[0], "north.th", North.Replace("5.0", "5.5"));
        Assert.Equal(StashOutcome.Done, (await stash.SaveAsync("mine")).Outcome);
        Commit(c[0], "Remeasured", "north.th", North.Replace("5.0", "6.0"));
        var entry = Assert.Single(await stash.ListAsync());

        var back = await stash.ApplyAsync(entry, removeAfter: true);

        Assert.Equal(StashOutcome.Conflicts, back.Outcome);
        Assert.Equal(["north.th"], back.Files);
        Assert.False(back.Dropped);
        Assert.Single(await stash.ListAsync());
        var status = await StatusAsync(c[0]);
        Assert.Equal(GitOperation.None, status.Operation);
        Assert.True(status.HasConflicts);

        // "Theirs" is the work put aside.
        var (runner, repo) = await RepoAsync(c[0]);
        var resolver = new ConflictResolver(new GitOperations(runner, repo), new SyncScope(repo.TopLevel, c[0]));
        var file = Assert.Single(await resolver.ListAsync());
        Assert.Equal(ConflictOutcome.Done, (await resolver.TakeSideAsync(file.Entry, ConflictSide.Theirs)).Outcome);
        Assert.Contains("5.5", Read(c[0], "north.th"));
        Assert.False((await StatusAsync(c[0])).HasConflicts);
        Assert.Equal(ConflictOutcome.NotMerging, (await resolver.FinishAsync()).Outcome);
    }

    [GitFact]
    public async Task An_entry_that_moved_in_the_list_is_not_touched()
    {
        var (_, c) = await TeamAsync();
        var stash = await StashAsync(c[0]);
        Write(c[0], "north.th", North.Replace("5.0", "5.5"));
        await stash.SaveAsync("first");
        var first = Assert.Single(await stash.ListAsync());
        Write(c[0], "north.th", North.Replace("5.0", "7.0"));
        await stash.SaveAsync("second");   // first is now stash@{1}

        Assert.Equal(StashOutcome.Gone, (await stash.DropAsync(first)).Outcome);
        Assert.Equal(StashOutcome.Gone, (await stash.ApplyAsync(first, removeAfter: false)).Outcome);
        Assert.Equal(2, (await stash.ListAsync()).Count);
    }

    // ---- undo and amend ----------------------------------------------------------------------

    [GitFact]
    public async Task Undo_takes_back_a_local_commit_and_keeps_its_changes()
    {
        var (_, c) = await TeamAsync();
        var start = Head(c[0]);
        Commit(c[0], "Wrong file", "north.th", North.Replace("5.0", "5.5"));
        var history = await HistoryAsync(c[0]);
        var (block, last) = await history.CheckLastCommitAsync();
        Assert.Equal(LastCommitBlock.None, block);
        Assert.Equal("Wrong file", last!.Subject);

        var undo = await history.UndoLastCommitAsync(last.Oid);

        Assert.True(undo.Succeeded, undo.Run.Message);
        Assert.Equal(start, Head(c[0]));
        Assert.Contains("5.5", Read(c[0], "north.th"));
        var entry = Assert.Single((await StatusAsync(c[0])).Changes);
        Assert.Equal('M', entry.IndexCode);   // staged, as before the commit
    }

    [GitFact]
    public async Task Undo_and_amend_refuse_once_the_commit_is_pushed()
    {
        var (_, c) = await TeamAsync();
        Commit(c[0], "Shared", "north.th", North.Replace("5.0", "5.5"));
        Git(c[0], "push", "-q", "origin", "main");
        var head = Head(c[0]);
        var history = await HistoryAsync(c[0]);

        Assert.Equal(LastCommitBlock.Pushed, (await history.CheckLastCommitAsync()).Block);
        Assert.Equal(LastCommitBlock.Pushed, (await history.UndoLastCommitAsync(head)).Block);
        Assert.Equal(LastCommitBlock.Pushed, (await history.AmendAsync([], "Rewritten")).Block);
        Assert.Equal(head, Head(c[0]));
        Assert.Equal("Shared", (await history.LastCommitAsync())!.Subject);
    }

    [GitFact]
    public async Task Undo_refuses_the_first_commit_and_a_commit_that_moved()
    {
        var solo = Path.Combine(_root, "solo");
        Directory.CreateDirectory(solo);
        Git(solo, "init", "-q");
        Commit(solo, "First", "index.th", "survey cave\nendsurvey\n");
        var history = await HistoryAsync(solo);
        Assert.Equal(LastCommitBlock.FirstCommit, (await history.CheckLastCommitAsync()).Block);

        var first = Head(solo);
        Commit(solo, "Second", "index.th", "survey cave\n  input a.th\nendsurvey\n");
        Assert.Equal(LastCommitBlock.Moved, (await history.UndoLastCommitAsync(first)).Block);
        Assert.Equal("Second", (await history.LastCommitAsync())!.Subject);
    }

    [GitFact]
    public async Task Amend_changes_the_message_and_adds_only_the_files_chosen()
    {
        var (_, c) = await TeamAsync();
        Commit(c[0], "Typo in mesage", "north.th", North.Replace("5.0", "5.5"));
        var history = await HistoryAsync(c[0]);
        var before = Head(c[0]);

        var message = await history.AmendAsync([], "Remeasured leg 1-2", before);
        Assert.True(message.Succeeded, message.Run.Message);
        Assert.Equal("Remeasured leg 1-2", (await history.LastCommitAsync())!.Subject);

        Write(c[0], "south.th", "survey south\nendsurvey\n");
        Write(c[0], "index.th", "survey cave\n  input north.th\n  input south.th\nendsurvey\n");
        var south = (await StatusAsync(c[0])).Changes.Single(e => e.Path == "south.th");
        var amended = await history.AmendAsync([south], "Remeasured leg 1-2, south started");

        Assert.True(amended.Succeeded, amended.Run.Message);
        var files = Git(c[0], "show", "--name-only", "--format=", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["north.th", "south.th"], files.OrderBy(f => f, StringComparer.Ordinal));
        Assert.Equal("index.th", Assert.Single((await StatusAsync(c[0])).Changes).Path);
        Assert.Single(Git(c[0], "rev-list", "origin/main..HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    // ---- revert --------------------------------------------------------------------------------

    [GitFact]
    public async Task Revert_makes_a_new_commit_that_undoes_an_old_one()
    {
        var (_, c) = await TeamAsync();
        Commit(c[0], "Bad leg", "north.th", North.Replace("5.0", "50.0"));
        var bad = Head(c[0]);
        Commit(c[0], "South", "south.th", "survey south\nendsurvey\n");
        var history = await HistoryAsync(c[0]);
        Assert.Equal(["South", "Bad leg", "Start"], (await history.RecentAsync()).Select(x => x.Subject));

        var revert = await history.RevertAsync(bad);

        Assert.Equal(RevertOutcome.Done, revert.Outcome);
        Assert.Contains("5.0 90", Read(c[0], "north.th"));
        Assert.True(File.Exists(Path.Combine(c[0], "south.th")));
        Assert.Contains(revert.ChangedPaths, p => p.EndsWith("north.th", StringComparison.Ordinal));
        Assert.Equal(4, (await history.RecentAsync()).Count);
    }

    [GitFact]
    public async Task Revert_refuses_with_changes_and_resolves_a_conflict_like_a_merge()
    {
        var (_, c) = await TeamAsync();
        Commit(c[0], "Leg 5.5", "north.th", North.Replace("5.0", "5.5"));
        var target = Head(c[0]);
        Commit(c[0], "Leg 6.0", "north.th", North.Replace("5.0", "6.0"));
        var history = await HistoryAsync(c[0]);

        Write(c[0], "index.th", "survey cave\nendsurvey\n");
        Assert.Equal(RevertOutcome.LocalChanges, (await history.RevertAsync(target)).Outcome);
        Git(c[0], "checkout", "--", "index.th");

        var revert = await history.RevertAsync(target);

        Assert.Equal(RevertOutcome.Conflicts, revert.Outcome);
        Assert.Equal(["north.th"], revert.Files);
        var status = await StatusAsync(c[0]);
        Assert.Equal(GitOperation.Revert, status.Operation);
        Assert.Equal(SyncBlock.RevertInProgress, SyncEngine.BlockOf(status));

        var (runner, repo) = await RepoAsync(c[0]);
        var resolver = new ConflictResolver(new GitOperations(runner, repo), new SyncScope(repo.TopLevel, c[0]));
        var file = Assert.Single(await resolver.ListAsync());
        await resolver.TakeSideAsync(file.Entry, ConflictSide.Theirs);
        Assert.Contains("5.0 90", Read(c[0], "north.th"));
        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
        Assert.Equal(GitOperation.None, (await StatusAsync(c[0])).Operation);
        Assert.StartsWith("Revert", (await history.LastCommitAsync())!.Subject, StringComparison.Ordinal);
    }

    [GitFact]
    public async Task A_revert_resolved_to_no_change_ends_without_an_empty_commit()
    {
        var (_, c) = await TeamAsync();
        Commit(c[0], "Leg 5.5", "north.th", North.Replace("5.0", "5.5"));
        var target = Head(c[0]);
        Commit(c[0], "Leg 6.0", "north.th", North.Replace("5.0", "6.0"));
        var head = Head(c[0]);
        Assert.Equal(RevertOutcome.Conflicts, (await (await HistoryAsync(c[0])).RevertAsync(target)).Outcome);
        var (runner, repo) = await RepoAsync(c[0]);
        var resolver = new ConflictResolver(new GitOperations(runner, repo), new SyncScope(repo.TopLevel, c[0]));
        await resolver.TakeSideAsync(Assert.Single(await resolver.ListAsync()).Entry, ConflictSide.Mine);

        var finish = await resolver.FinishAsync();

        Assert.Equal(ConflictOutcome.Done, finish.Outcome);
        Assert.True(finish.NothingToCommit);
        Assert.Equal(GitOperation.None, (await StatusAsync(c[0])).Operation);
        Assert.Equal(head, Head(c[0]));
    }

    [GitFact]
    public async Task A_conflicting_revert_can_be_aborted()
    {
        var (_, c) = await TeamAsync();
        Commit(c[0], "Leg 5.5", "north.th", North.Replace("5.0", "5.5"));
        var target = Head(c[0]);
        Commit(c[0], "Leg 6.0", "north.th", North.Replace("5.0", "6.0"));
        var head = Head(c[0]);
        Assert.Equal(RevertOutcome.Conflicts, (await (await HistoryAsync(c[0])).RevertAsync(target)).Outcome);

        var (runner, repo) = await RepoAsync(c[0]);
        var engine = new SyncEngine(new GitOperations(runner, repo), new FakeUser(), new FakeProbe(false), new SyncScope(repo.TopLevel, c[0]));
        var abort = await engine.AbortMergeAsync();

        Assert.Equal(SyncOutcome.Done, abort.Outcome);
        Assert.Equal(GitOperation.None, (await StatusAsync(c[0])).Operation);
        Assert.Equal(head, Head(c[0]));
        Assert.Contains("6.0", Read(c[0], "north.th"));
    }

    // ---- tags ----------------------------------------------------------------------------------

    [GitFact]
    public async Task Tags_are_created_listed_pushed_and_deleted_locally()
    {
        var (bare, c) = await TeamAsync();
        var tags = await TagsAsync(c[0]);
        Assert.Null(await tags.CheckNameAsync("map-2026"));
        Assert.Equal(TagNameProblem.Invalid, await tags.CheckNameAsync("map 2026"));
        Assert.Equal(TagNameProblem.Invalid, await tags.CheckNameAsync("-x"));

        Assert.True((await tags.CreateAsync("map-2026", "Map edition 2026")).Succeeded);
        Assert.Equal(TagNameProblem.Exists, await tags.CheckNameAsync("map-2026"));
        var tag = Assert.Single(await tags.ListAsync());
        Assert.Equal("map-2026", tag.Name);
        Assert.True(tag.Annotated);
        Assert.Equal("Map edition 2026", tag.Subject);
        Assert.Equal(Head(c[0]), tag.CommitOid);

        var push = await tags.PushAsync("origin", null, null);
        Assert.Equal(PushKind.Pushed, push.Kind);
        Assert.Contains("refs/tags/map-2026", Git(bare, "for-each-ref", "refs/tags/"));

        Assert.True((await tags.DeleteAsync("map-2026")).Succeeded);
        Assert.Empty(await tags.ListAsync());
        Assert.Contains("refs/tags/map-2026", Git(bare, "for-each-ref", "refs/tags/"));   // the remote keeps it
    }

    [GitFact]
    public async Task The_project_at_a_tag_is_a_read_only_copy_without_git()
    {
        var (_, c) = await TeamAsync();
        var tags = await TagsAsync(c[0]);
        await tags.CreateAsync("edition-1", "First edition");
        Commit(c[0], "After the edition", "north.th", North.Replace("5.0", "9.0"));
        var folder = ReadOnlySnapshot.NewFolder("cave", "edition-1");

        try
        {
            var r = await tags.ExportAsync("edition-1", folder);

            Assert.True(r.Succeeded, r.Message);
            Assert.True(ReadOnlySnapshot.IsSnapshot(folder));
            Assert.Contains("5.0", Read(folder, "north.th"));
            Assert.False(Directory.Exists(Path.Combine(folder, ".git")));
            Assert.False(File.Exists(Path.Combine(folder, ".thide-archive.tar")));
            var file = Path.Combine(folder, "north.th");
            if (OperatingSystem.IsWindows()) Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
            else Assert.False(File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserWrite));
        }
        finally
        {
            Assert.True(ReadOnlySnapshot.Remove(folder));
        }
        Assert.False(Directory.Exists(folder));
        Assert.False(ReadOnlySnapshot.Remove(c[0]));   // never outside the snapshots folder
    }

    // ---- .gitignore ----------------------------------------------------------------------------

    [GitFact]
    public async Task A_tracked_file_added_to_gitignore_leaves_the_repository_but_not_the_disk()
    {
        var (_, c) = await TeamAsync();
        Commit(c[0], "Outputs", "outputs/plan.pdf", "%PDF invented");
        var (runner, repo) = await RepoAsync(c[0]);

        var pattern = GitIgnoreEditor.PatternFor(IgnoreKind.Extension, "outputs/plan.pdf")!;
        Assert.Equal("*.pdf", pattern);
        File.WriteAllText(Path.Combine(c[0], ".gitignore"), GitIgnoreEditor.Append(null, pattern, out _));
        var tracked = await GitIgnoreEditor.TrackedAsync(runner, repo, GitIgnoreEditor.PathspecFor(IgnoreKind.Extension, "outputs/plan.pdf"));
        Assert.Equal(["outputs/plan.pdf"], tracked);

        Assert.True((await GitIgnoreEditor.UntrackAsync(runner, repo, tracked)).Succeeded);

        Assert.True(File.Exists(Path.Combine(c[0], "outputs", "plan.pdf")));
        var status = await StatusAsync(c[0]);
        Assert.Contains(status.Changes, e => e.Path == "outputs/plan.pdf" && e.IndexCode == 'D');
        Assert.Empty(await GitIgnoreEditor.TrackedAsync(runner, repo, GitIgnoreEditor.PathspecFor(IgnoreKind.Folder, "outputs")));
        Git(c[0], "add", ".gitignore");
        Git(c[0], "commit", "-q", "-m", "Ignore PDFs");
        Assert.DoesNotContain((await StatusAsync(c[0])).Changes, e => e.Path.StartsWith("outputs", StringComparison.Ordinal));
    }

    // ---- periodic fetch ------------------------------------------------------------------------

    [GitFact]
    public async Task A_quiet_fetch_counts_the_commits_that_came_in()
    {
        var (_, c) = await TeamAsync(2);
        Commit(c[1], "Teammate 1", "north.th", North.Replace("5.0", "5.1"));
        Commit(c[1], "Teammate 2", "south.th", "survey south\nendsurvey\n");
        Git(c[1], "push", "-q", "origin", "main");
        var (runner, repo) = await RepoAsync(c[0]);
        var history = new GitHistory(runner, repo);
        var ops = new GitOperations(runner, repo);

        var first = await history.FetchAndCountAsync(ops);
        Assert.True(first.Run.Succeeded, first.Run.Message);
        Assert.Equal(2, first.NewCommits);

        var again = await history.FetchAndCountAsync(ops);
        Assert.Equal(0, again.NewCommits);
    }

    // ---- the SSH key helper -------------------------------------------------------------------

    [SshKeygenFact]
    public async Task A_key_is_made_with_the_passphrase_and_never_overwritten()
    {
        var helper = HelperProgram.Path;
        Assert.True(helper is not null, "thide-askpass was not built (the test project references it, so it should be).");
        var dir = Path.Combine(ShortTemp.Directory(), "ssh");
        var key = Path.Combine(dir, "id_ed25519");
        var keygen = SshKeys.FindTool("ssh-keygen")!;

        var made = await SshKeys.CreateAsync(keygen, helper, key, "invented-passphrase-ț", "thide-test");

        Assert.Equal(SshKeyOutcome.Created, made.Outcome);
        Assert.StartsWith("ssh-ed25519 ", made.PublicKey, StringComparison.Ordinal);
        Assert.EndsWith("thide-test", made.PublicKey, StringComparison.Ordinal);
        Assert.True(SshKeys.IsEncrypted(File.ReadAllText(key)));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));

        var before = File.ReadAllText(key);
        var again = await SshKeys.CreateAsync(keygen, helper, key, "other", "thide-test");
        Assert.Equal(SshKeyOutcome.Exists, again.Outcome);
        Assert.Equal(before, File.ReadAllText(key));

        File.Delete(key);   // only the .pub left: still refused
        Assert.Equal(SshKeyOutcome.Exists, (await SshKeys.CreateAsync(keygen, helper, key, "other", "thide-test")).Outcome);
        Directory.Delete(Path.GetDirectoryName(dir)!, true);
    }

    [SshKeygenFact]
    public async Task A_key_without_a_passphrase_reads_as_not_encrypted()
    {
        var dir = Path.Combine(ShortTemp.Directory(), "ssh");
        var key = Path.Combine(dir, "id_test");
        var made = await SshKeys.CreateAsync(SshKeys.FindTool("ssh-keygen"), HelperProgram.Path ?? "unused", key, "", "thide-test");

        Assert.Equal(SshKeyOutcome.Created, made.Outcome);
        Assert.False(SshKeys.IsEncrypted(File.ReadAllText(key)));
        Directory.Delete(Path.GetDirectoryName(dir)!, true);
    }
}

/// <summary>Tests that run ssh-keygen: skipped without it.</summary>
public sealed class SshKeygenFactAttribute : FactAttribute
{
    public SshKeygenFactAttribute()
    {
        if (SshKeys.FindTool("ssh-keygen") is null) Skip = "ssh-keygen was not found; the SSH key helper tests are skipped.";
    }
}
