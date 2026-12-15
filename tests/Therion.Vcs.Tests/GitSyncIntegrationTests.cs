// Sync with the real git, offline: a bare repository on local disk is the remote, and two clones
// of it are two cavers. Invented survey files only. Skipped when git is not installed.

using System.Diagnostics;
using System.Text;

namespace Therion.Vcs.Tests;

public sealed class GitSyncIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-sync-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;
    private readonly FakeUser _user = new() { CheckPublicRemotes = false };

    public GitSyncIntegrationTests()
    {
        Directory.CreateDirectory(_root);
        // Git reads this file instead of the user's own configuration, for every run below.
        _globalConfig = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_globalConfig,
            "[user]\n\tname = Test Caver\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n" +
            "[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n[merge]\n\tff = true\n[pull]\n\trebase = false\n");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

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

    /// <summary>A bare remote with one commit, and <paramref name="count"/> clones of it.</summary>
    private async Task<(string Bare, string[] Clones)> TeamAsync(int count = 2)
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        Write(seed, "index.th", "survey cave\n  input north.th\nendsurvey\n");
        Write(seed, "north.th", "survey north\n  centreline\n    data normal from to length compass clino\n    1 2 5.0 90 0\n  endcentreline\nendsurvey\n");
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

    private async Task<SyncEngine> EngineAsync(string folder, IGitOperations? ops = null)
    {
        var runner = Runner();
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        return new SyncEngine(ops ?? new GitOperations(runner, repo!), _user, new FakeProbe(false), new SyncScope(repo!.TopLevel, folder));
    }

    private async Task<GitOperations> OpsAsync(string folder)
    {
        var runner = Runner();
        var (repo, _) = await runner.DiscoverAsync(folder);
        return new GitOperations(runner, repo!);
    }

    [GitFact]
    public async Task Clone_from_a_folder_then_sync_brings_in_the_other_cavers_work()
    {
        var (_, c) = await TeamAsync();
        Write(c[0], "north.th", Read(c[0], "north.th").Replace("5.0", "5.5"));

        var first = await (await EngineAsync(c[0])).SyncAsync();
        Assert.Equal(SyncOutcome.Done, first.Outcome);
        Assert.True(first.Committed && first.Pushed);

        var second = await (await EngineAsync(c[1])).SyncAsync();
        Assert.Equal(SyncOutcome.Done, second.Outcome);
        Assert.True(second.Merged);
        Assert.Contains("5.5", Read(c[1], "north.th"));
        Assert.Equal([Path.GetFullPath(Path.Combine(c[1], "north.th"))], second.ChangedPaths);
    }

    /// <summary>Pushes from the second caver at the moment the first one pushes, once.</summary>
    private sealed class RacingOps(GitOperations inner, Action beforeFirstPush) : IGitOperations
    {
        private bool _raced;
        public int Pushes;
        public Task<RepoStatus> StatusAsync(CancellationToken ct) => inner.StatusAsync(ct);
        public Task<GitIdentity> ReadIdentityAsync(CancellationToken ct) => inner.ReadIdentityAsync(ct);
        public Task<GitOpResult> WriteIdentityAsync(GitIdentity i, bool l, CancellationToken ct) => inner.WriteIdentityAsync(i, l, ct);
        public Task<GitOpResult> CommitAsync(IReadOnlyList<GitFileEntry> f, string m, CancellationToken ct) => inner.CommitAsync(f, m, ct);
        public Task<GitOpResult> FetchAsync(IProgress<GitProgress>? p, bool i, CancellationToken ct) => inner.FetchAsync(p, i, ct);
        public Task<IReadOnlyList<string>> UpstreamChangedPathsAsync(CancellationToken ct) => inner.UpstreamChangedPathsAsync(ct);
        public Task<string?> HeadAsync(CancellationToken ct) => inner.HeadAsync(ct);
        public Task<GitOpResult> MergeUpstreamAsync(CancellationToken ct) => inner.MergeUpstreamAsync(ct);
        public Task<IReadOnlyList<string>> IncomingChangedPathsAsync(string r, CancellationToken ct) => inner.IncomingChangedPathsAsync(r, ct);
        public Task<GitOpResult> MergeAsync(string r, CancellationToken ct) => inner.MergeAsync(r, ct);
        public Task<GitOpResult> AbortMergeAsync(CancellationToken ct) => inner.AbortMergeAsync(ct);
        public Task<GitOpResult> AbortRevertAsync(CancellationToken ct) => inner.AbortRevertAsync(ct);
        public Task<IReadOnlyList<string>> ChangedPathsAsync(string f, string? t, CancellationToken ct) => inner.ChangedPathsAsync(f, t, ct);
        public Task<string> DiffAsync(string f, string t, IReadOnlyList<string> p, CancellationToken ct) => inner.DiffAsync(f, t, p, ct);
        public Task<GitUpstream?> UpstreamAsync(CancellationToken ct) => inner.UpstreamAsync(ct);
        public Task<IReadOnlyList<string>> RemotesAsync(CancellationToken ct) => inner.RemotesAsync(ct);
        public Task<string?> RemoteUrlAsync(string r, CancellationToken ct) => inner.RemoteUrlAsync(r, ct);
        public Task<PushResult> PublishAsync(string r, string b, IProgress<GitProgress>? p, CancellationToken ct) => inner.PublishAsync(r, b, p, ct);
        public Task<GitOpResult> DiscardAsync(IReadOnlyList<string> p, CancellationToken ct) => inner.DiscardAsync(p, ct);
        public Task<GitOpResult> AddRemoteAsync(string n, string u, CancellationToken ct) => inner.AddRemoteAsync(n, u, ct);

        public Task<PushResult> PushAsync(GitUpstream u, IProgress<GitProgress>? p, CancellationToken ct)
        {
            Pushes++;
            if (!_raced) { _raced = true; beforeFirstPush(); }
            return inner.PushAsync(u, p, ct);
        }
    }

    [GitFact]
    public async Task A_push_rejected_because_someone_pushed_meanwhile_is_merged_and_pushed_again()
    {
        var (bare, c) = await TeamAsync();
        Write(c[0], "south.th", "survey south\nendsurvey\n");
        var racing = new RacingOps(await OpsAsync(c[0]), () =>
        {
            Write(c[1], "east.th", "survey east\nendsurvey\n");
            Git(c[1], "add", "-A");
            Git(c[1], "commit", "-q", "-m", "East");
            Git(c[1], "push", "-q");
        });

        var result = await (await EngineAsync(c[0], racing)).SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Equal(2, racing.Pushes);
        Assert.True(File.Exists(Path.Combine(c[0], "east.th")));
        var log = Git(bare, "log", "--format=%s", "main");
        Assert.Contains("East", log);
        Assert.Contains("Add south.th", log);
    }

    [GitFact]
    public async Task A_merge_that_would_overwrite_an_uncommitted_file_is_refused_and_the_file_named()
    {
        var (_, c) = await TeamAsync();
        Write(c[0], "north.th", Read(c[0], "north.th").Replace("5.0", "6.0"));
        Assert.Equal(SyncOutcome.Done, (await (await EngineAsync(c[0])).SyncAsync()).Outcome);

        // The second caver changed the same file and leaves it unticked on the commit sheet.
        Write(c[1], "north.th", Read(c[1], "north.th").Replace("5.0", "7.0"));
        Write(c[1], "notes.th", "# notes\n");
        _user.Sheet = s => new CommitAnswer(s.Files.Where(f => f.Entry.Path == "notes.th").Select(f => f.Entry).ToList(), "Notes");

        var result = await (await EngineAsync(c[1])).SyncAsync();

        Assert.Equal(SyncOutcome.WouldOverwrite, result.Outcome);
        Assert.Equal(["north.th"], result.Files);
        Assert.Contains("7.0", Read(c[1], "north.th"));                    // untouched
        Assert.False(File.Exists(Path.Combine(c[1], ".git", "MERGE_HEAD")));
    }

    [GitFact]
    public async Task A_conflict_stops_the_merge_and_abort_brings_back_the_local_commit()
    {
        var (bare, c) = await TeamAsync();
        Write(c[0], "north.th", Read(c[0], "north.th").Replace("5.0", "6.0"));
        Assert.Equal(SyncOutcome.Done, (await (await EngineAsync(c[0])).SyncAsync()).Outcome);
        Write(c[1], "north.th", Read(c[1], "north.th").Replace("5.0", "7.0"));

        var engine = await EngineAsync(c[1]);
        var result = await engine.SyncAsync();

        Assert.Equal(SyncOutcome.Conflicts, result.Outcome);
        Assert.Equal(["north.th"], result.Files);
        Assert.True(result.Committed);
        Assert.Contains("<<<<<<<", Read(c[1], "north.th"));
        Assert.Contains(Path.GetFullPath(Path.Combine(c[1], "north.th")), result.ChangedPaths);

        // Sync is blocked until the merge is finished or aborted.
        Assert.Equal(SyncBlock.MergeInProgress, (await engine.SyncAsync()).Block);

        var abort = await engine.AbortMergeAsync();
        Assert.Equal(SyncOutcome.Done, abort.Outcome);
        Assert.Contains("7.0", Read(c[1], "north.th"));
        Assert.DoesNotContain("<<<<<<<", Read(c[1], "north.th"));
        Assert.False(File.Exists(Path.Combine(c[1], ".git", "MERGE_HEAD")));
        Assert.DoesNotContain("7.0", Git(bare, "show", "main:north.th"));   // nothing was pushed
    }

    [GitFact]
    public async Task A_pull_that_changes_the_project_hooks_reports_them_with_the_diff()
    {
        var (_, c) = await TeamAsync();
        Write(c[0], ".thide/hooks.json", "{ \"hooks\": [ { \"event\": \"BuildFinished\", \"command\": \"echo built\" } ] }\n");
        Write(c[0], ".thide/snippets.json", "{}\n");
        Assert.Equal(SyncOutcome.Done, (await (await EngineAsync(c[0])).SyncAsync()).Outcome);

        var result = await (await EngineAsync(c[1])).PullAsync();

        Assert.Equal([".thide/hooks.json"], result.Automation!.Paths);
        Assert.Contains("+{ \"hooks\"", result.Automation.Diff);
        Assert.Contains("echo built", result.Automation.Diff);
    }

    [GitFact]
    public async Task Commit_takes_exactly_the_ticked_files_and_leaves_other_staged_work_staged()
    {
        var (_, c) = await TeamAsync(1);
        var repo = c[0];
        Write(repo, "[draft] north.th", "survey odd\nendsurvey\n");   // wildcard characters, taken literally
        Write(repo, "a.th", "survey a\nendsurvey\n");
        Write(repo, "staged.th", "survey staged\nendsurvey\n");
        Git(repo, "add", "staged.th");                                     // staged by hand in a terminal
        File.Delete(Path.Combine(repo, "index.th"));
        _user.Sheet = s => new CommitAnswer(s.Files.Where(f => f.Entry.Path is "[draft] north.th" or "index.th").Select(f => f.Entry).ToList(), "Odd name");

        var result = await (await EngineAsync(repo)).CommitAsync();

        Assert.True(result.Committed);
        var committed = Git(repo, "show", "--name-status", "--format=", "HEAD").Replace("\r\n", "\n");
        Assert.Contains("A\t[draft] north.th", committed);
        Assert.Contains("D\tindex.th", committed);
        Assert.DoesNotContain("a.th", committed);
        Assert.DoesNotContain("staged.th", committed);
        Assert.Contains("A  staged.th", Git(repo, "status", "--porcelain"));
    }

    [GitFact]
    public async Task Put_under_git_then_add_a_remote_and_publish_the_branch()
    {
        var project = Path.Combine(_root, "new-cave");
        Write(project, "cave.thconfig", "source index.th\nexport model -o outputs/cave.lox\n");
        Write(project, "index.th", "survey cave\nendsurvey\n");
        Write(project, "outputs/cave.lox", "binary-ish");
        var bare = Path.Combine(_root, "club.git");
        Git(_root, "init", "-q", "--bare", bare);

        var runner = Runner();
        Assert.True((await GitRepositorySetup.InitAsync(runner, project)).Succeeded);
        File.WriteAllText(Path.Combine(project, ".gitignore"), IgnoreTemplate.GitIgnore(project, [Path.Combine(project, "outputs", "cave.lox")]));
        File.WriteAllText(Path.Combine(project, ".gitattributes"), IgnoreTemplate.GitAttributes());

        var engine = await EngineAsync(project);
        var commit = await engine.CommitAsync();
        Assert.True(commit.Committed);
        Assert.DoesNotContain(_user.LastSheet!.Files, f => f.Entry.Path.StartsWith("outputs/", StringComparison.Ordinal));

        var ops = await OpsAsync(project);
        Assert.True((await ops.AddRemoteAsync("origin", bare, default)).Succeeded);
        var publish = await engine.PublishBranchAsync();
        Assert.True(publish.Pushed, publish.Message);
        Assert.Equal("origin/main", (await ops.StatusAsync(default)).Branch.Upstream);
        Assert.Contains("index.th", Git(bare, "ls-tree", "--name-only", "main"));
        Assert.DoesNotContain("outputs", Git(bare, "ls-tree", "--name-only", "main"));
    }

    [GitFact]
    public async Task Discard_puts_a_tracked_file_back_and_leaves_new_files_alone()
    {
        var (_, c) = await TeamAsync(1);
        var original = Read(c[0], "north.th");
        Write(c[0], "north.th", "broken");
        Write(c[0], "new.th", "survey new\nendsurvey\n");
        var ops = await OpsAsync(c[0]);
        var status = await ops.StatusAsync(default);

        var result = await (await EngineAsync(c[0])).DiscardAsync(status.Changes.ToList());

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Equal(original, Read(c[0], "north.th"));
        Assert.True(File.Exists(Path.Combine(c[0], "new.th")));
    }

    [GitFact]
    public async Task The_identity_is_written_to_the_global_configuration_or_to_the_project()
    {
        var (_, c) = await TeamAsync(1);
        var ops = await OpsAsync(c[0]);

        Assert.True((await ops.WriteIdentityAsync(new GitIdentity("Ana Peșteră", "ana@club.invalid"), onlyThisRepository: false, default)).Succeeded);
        Assert.Contains("Ana Peșteră", File.ReadAllText(_globalConfig));
        Assert.Equal("Ana Peșteră", (await GitGlobalConfig.ReadIdentityAsync(Runner())).Name);

        Assert.True((await ops.WriteIdentityAsync(new GitIdentity("Local Name", "local@club.invalid"), onlyThisRepository: true, default)).Succeeded);
        Assert.Equal("Local Name", Git(c[0], "config", "--local", "user.name").Trim());
        Assert.Equal("Local Name", (await ops.ReadIdentityAsync(default)).Name);
    }

    [GitFact]
    public async Task An_ext_transport_is_refused_by_git_too()
    {
        var marker = Path.Combine(_root, "pwned");
        var result = await Runner().RunOutsideRepositoryAsync(
            ["clone", "ext::sh -c touch% " + marker, Path.Combine(_root, "x")], GitRunOptions.NetworkInteractive);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(marker));
    }

    [GitFact]
    public async Task A_fetch_from_a_remote_that_is_gone_fails_without_waiting()
    {
        var (bare, c) = await TeamAsync(1);
        Directory.Move(bare, bare + ".moved");

        var result = await (await EngineAsync(c[0])).FetchAsync(interactive: false);

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.True(result.RemoteUnreachable);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }
}
