// Combine both additions with the real git, offline: a bare repository on local disk is the remote, two
// clones of it are two cavers. Both add a survey to the `input` list and shots to the same centreline;
// the second one's Sync stops on conflicts, the automatic pass combines both sides, and Sync finishes
// the merge and sends it. An edit against an edit stays a conflict for the user. Invented survey files
// only. Skipped when git is not installed.

using System.Diagnostics;

namespace Therion.Vcs.Tests;

public sealed class SurveyMergeIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-combine-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;
    private readonly FakeUser _user = new() { CheckPublicRemotes = false };

    public SurveyMergeIntegrationTests()
    {
        Directory.CreateDirectory(_root);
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

    private Dictionary<string, string> Env => new() { ["GIT_CONFIG_GLOBAL"] = _globalConfig, ["GIT_CONFIG_NOSYSTEM"] = "1" };

    private GitRunner Runner() => new(RealGit.Executable!, _ => true) { ExtraEnvironment = Env };

    private string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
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

    private static string P(string dir, string rel) => Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
    private static void Write(string dir, string rel, string text) => File.WriteAllText(P(dir, rel), text);
    private static string Read(string dir, string rel) => File.ReadAllText(P(dir, rel));

    private static string Index(params string[] inputs) =>
        "survey cave\n" + string.Concat(inputs.Select(i => $"  input {i}\n")) + "endsurvey\n";

    private static string North(params string[] rows) =>
        "survey north\n  centreline\n    date 2026.02.14\n    data normal from to length compass clino\n" +
        string.Concat(rows.Select(r => $"    {r}\n")) + "  endcentreline\nendsurvey\n";

    private static string Small(string name) =>
        $"survey {name}\n  centreline\n    data normal from to length compass clino\n    1 2 3.0 10 0\n  endcentreline\nendsurvey\n";

    private async Task<string[]> TeamAsync()
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        Write(seed, "index.th", Index("north.th"));
        Write(seed, "north.th", North("1 2 5.0 90 0"));
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "Start");
        var bare = Path.Combine(_root, "remote.git");
        Git(_root, "clone", "-q", "--bare", seed, bare);
        var clones = new string[2];
        for (var i = 0; i < 2; i++)
        {
            clones[i] = Path.Combine(_root, "caver" + i);
            Assert.True((await GitRepositorySetup.CloneAsync(Runner(), bare, clones[i], null)).Succeeded);
        }
        return clones;
    }

    private async Task<(SyncEngine Engine, GitOperations Ops)> OpenAsync(string folder)
    {
        var runner = Runner();
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        var ops = new GitOperations(runner, repo!);
        return (new SyncEngine(ops, _user, new FakeProbe(false), new SyncScope(repo!.TopLevel, folder)), ops);
    }

    /// <summary>The automatic pass as the app runs it, with a check that refuses when <paramref name="accept"/> says so.</summary>
    private void CombineOnConflict(GitOperations ops, string folder, Func<bool>? accept = null) =>
        _user.Resolve = async _ =>
        {
            var pass = await new ConflictResolver(ops, new SyncScope(folder, folder)).CombineAllAsync((_, _, _) => accept?.Invoke() ?? true);
            return pass.Resolved;
        };

    [GitFact]
    public async Task Both_cavers_adding_a_survey_and_shots_are_combined_and_sync_completes()
    {
        var c = await TeamAsync();
        Write(c[0], "east.th", Small("east"));
        Write(c[0], "index.th", Index("north.th", "east.th"));
        Write(c[0], "north.th", North("1 2 5.0 90 0", "2 3 4.0 100 -5"));
        Assert.Equal(SyncOutcome.Done, (await (await OpenAsync(c[0])).Engine.SyncAsync()).Outcome);

        Write(c[1], "west.th", Small("west"));
        Write(c[1], "index.th", Index("north.th", "west.th"));
        Write(c[1], "north.th", North("1 2 5.0 90 0", "2 4 2.5 200 10", "4 5 1.5 210 0"));
        var (engine, ops) = await OpenAsync(c[1]);
        CombineOnConflict(ops, c[1]);

        var result = await engine.SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.True(result.Merged);
        Assert.True(result.Pushed);
        Assert.Equal(["index.th", "north.th"], result.AutoResolved.Order(StringComparer.Ordinal));
        Assert.Equal(Index("north.th", "west.th", "east.th"), Read(c[1], "index.th"));
        Assert.Equal(North("1 2 5.0 90 0", "2 4 2.5 200 10", "4 5 1.5 210 0", "2 3 4.0 100 -5"), Read(c[1], "north.th"));
        Assert.False(File.Exists(Path.Combine(c[1], ".git", "MERGE_HEAD")));
        Assert.Equal(2, Git(c[1], "log", "-1", "--format=%P").Trim().Split(' ').Length);   // a merge commit
        Assert.Equal(Git(c[1], "rev-parse", "HEAD"), Git(c[1], "rev-parse", "origin/main"));   // and it was sent
        Assert.Equal("", Git(c[1], "status", "--porcelain"));
    }

    [GitFact]
    public async Task An_edit_against_an_edit_stays_a_conflict()
    {
        var c = await TeamAsync();
        Write(c[0], "north.th", North("1 2 6.0 90 0"));
        Assert.Equal(SyncOutcome.Done, (await (await OpenAsync(c[0])).Engine.SyncAsync()).Outcome);

        Write(c[1], "north.th", North("1 2 7.0 90 0"));
        var (engine, ops) = await OpenAsync(c[1]);
        CombineOnConflict(ops, c[1]);

        var result = await engine.SyncAsync();

        Assert.Equal(SyncOutcome.Conflicts, result.Outcome);
        Assert.Empty(result.AutoResolved);
        Assert.Equal(["north.th"], result.Files);
        Assert.Contains("<<<<<<<", Read(c[1], "north.th"));
        var resolver = new ConflictResolver(ops, new SyncScope(c[1], c[1]));
        var file = Assert.Single(await resolver.ListAsync());
        var combined = await resolver.CombineAdditionsAsync(file.Entry);
        Assert.Equal(ConflictOutcome.NotCombined, combined.Outcome);
        Assert.Equal(CombineRefusal.NotOnlyAdditions, combined.Refusal);
    }

    [GitFact]
    public async Task A_combination_the_check_refuses_stays_a_conflict()
    {
        var c = await TeamAsync();
        Write(c[0], "index.th", Index("north.th", "east.th"));
        Assert.Equal(SyncOutcome.Done, (await (await OpenAsync(c[0])).Engine.SyncAsync()).Outcome);

        Write(c[1], "index.th", Index("north.th", "west.th"));
        var (engine, ops) = await OpenAsync(c[1]);
        CombineOnConflict(ops, c[1], accept: () => false);

        var result = await engine.SyncAsync();

        Assert.Equal(SyncOutcome.Conflicts, result.Outcome);
        Assert.Empty(result.AutoResolved);
        Assert.Contains("<<<<<<<", Read(c[1], "index.th"));
        Assert.Contains("UU index.th", Git(c[1], "status", "--porcelain"));
    }

    [GitFact]
    public async Task Both_cavers_adding_a_source_to_the_thconfig_are_combined()
    {
        var c = await TeamAsync();
        static string Config(params string[] sources) => "encoding utf-8\n" + string.Concat(sources.Select(f => $"source {f}\n")) + "\nexport model -o cave.lox\n";
        Write(c[0], "thconfig", Config("index.th"));
        Git(c[0], "add", "thconfig");
        Git(c[0], "commit", "-q", "-m", "Config");
        Git(c[0], "push", "-q");
        Git(c[1], "pull", "-q");

        Write(c[0], "east.th", Small("east"));
        Write(c[0], "thconfig", Config("index.th", "east.th"));
        Assert.Equal(SyncOutcome.Done, (await (await OpenAsync(c[0])).Engine.SyncAsync()).Outcome);

        Write(c[1], "west.th", Small("west"));
        Write(c[1], "thconfig", Config("index.th", "west.th"));
        var (engine, ops) = await OpenAsync(c[1]);
        CombineOnConflict(ops, c[1]);

        var result = await engine.SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.Equal(["thconfig"], result.AutoResolved);
        Assert.Equal(Config("index.th", "west.th", "east.th"), Read(c[1], "thconfig"));
    }
}
