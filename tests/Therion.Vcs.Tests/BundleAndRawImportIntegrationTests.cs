// Expedition sync with bundle files and raw import commits, with the real git, offline: two laptops
// that share no remote exchange their new commits through files (round trip, the last exchange
// remembered, nothing new refused, missing prerequisites refused, a conflict stops the merge), and a
// received survey file committed exactly as it arrived (alone; skipped with other staged changes, when
// ignored, outside the repository or unchanged). Invented survey files only. Skipped without git.

using System.Diagnostics;

namespace Therion.Vcs.Tests;

public sealed class BundleAndRawImportIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-bundle-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;
    private readonly FakeUser _user = new();

    public BundleAndRawImportIntegrationTests()
    {
        Directory.CreateDirectory(_root);
        _globalConfig = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_globalConfig,
            "[user]\n\tname = Test Caver\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n" +
            "[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n[merge]\n\tff = true\n");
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
        var psi = new ProcessStartInfo(RealGit.Executable!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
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

    /// <summary>Two laptops with the same first commit and no remote between them (the clone's origin is removed).</summary>
    private (string A, string B) Laptops()
    {
        var a = Path.Combine(_root, "laptop-a");
        Directory.CreateDirectory(a);
        Git(a, "init", "-q");
        Write(a, "index.th", "survey cave\n  input north.th\nendsurvey\n");
        Write(a, "north.th", North);
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Start");
        var b = Path.Combine(_root, "laptop-b");
        Git(_root, "clone", "-q", a, b);
        Git(b, "remote", "remove", "origin");
        return (a, b);
    }

    private async Task<(GitBundles Bundles, SyncEngine Engine, GitRepository Repo)> OpenAsync(string folder)
    {
        var runner = Runner();
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        var engine = new SyncEngine(new GitOperations(runner, repo!), _user, new FakeProbe(false), new SyncScope(repo!.TopLevel, folder));
        return (new GitBundles(runner, repo), engine, repo);
    }

    private void Commit(string dir, string rel, string text, string message)
    {
        Write(dir, rel, text);
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", message);
    }

    /// <summary>Exports <paramref name="from"/>'s main into a file and brings it into <paramref name="to"/>.</summary>
    private async Task<SyncResult> CarryAsync(string from, string to, BundleBasis basis, string name, string? revision = null)
    {
        var file = Path.Combine(_root, name);
        var (outBundles, _, _) = await OpenAsync(from);
        var export = await outBundles.ExportAsync("main", basis, revision, file);
        Assert.Equal(BundleExportOutcome.Written, export.Outcome);
        var (inBundles, engine, _) = await OpenAsync(to);
        var check = await inBundles.CheckAsync(file, "main");
        Assert.Equal(BundleCheckOutcome.Ok, check.Outcome);
        Assert.True((await inBundles.FetchAsync(file, check.Head!, "main")).Succeeded);
        return await engine.MergeRevisionAsync(GitBundles.ReceivedRef("main"));
    }

    // ---- bundles ----------------------------------------------------------------------------

    [Fact]
    public void The_header_of_a_bundle_names_what_it_builds_on_and_what_it_carries()
    {
        var oid1 = new string('a', 40);
        var oid2 = new string('b', 40);
        var text = $"# v2 git bundle\n-{oid1} Start\n{oid2} refs/heads/main\n\nPACK";
        var header = BundleHeader.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)))!;
        Assert.Equal(2, header.Version);
        Assert.Equal([new BundlePrerequisite(oid1, "Start")], header.Prerequisites);
        Assert.Equal("main", Assert.Single(header.Refs).ShortName);

        var v3 = $"# v3 git bundle\n@object-format=sha1\n{oid2} refs/heads/main\n\n";
        Assert.Equal(3, BundleHeader.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(v3)))!.Version);
        Assert.Null(BundleHeader.Read(new MemoryStream("survey cave\nendsurvey\n"u8.ToArray())));
        Assert.Null(BundleHeader.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"# v2 git bundle\n{oid2} refs/heads/main\n"))));
    }

    [Fact]
    public void A_bundle_file_is_named_after_the_project_the_branch_and_the_date()
    {
        var when = new DateTime(2026, 2, 14, 9, 5, 0);
        Assert.Equal("Pestera-Mare-main-2026-02-14-0905.bundle", GitBundles.SuggestedFileName("Pestera Mare", "main", when));
        Assert.Equal("cave-feature-north-2026-02-14-0905.bundle", GitBundles.SuggestedFileName("cave", "feature/north", when));
        Assert.Equal("project-branch-2026-02-14-0905.bundle", GitBundles.SuggestedFileName("///", "", when));
    }

    [GitFact]
    public async Task New_work_travels_both_ways_in_files_between_two_laptops_without_a_remote()
    {
        var (a, b) = Laptops();
        Commit(a, "north.th", North.Replace("5.0", "5.5"), "Fix north");
        Commit(a, "south.th", "survey south\nendsurvey\n", "Add south");

        var there = await CarryAsync(a, b, BundleBasis.Revision, "a-to-b.bundle", revision: "HEAD~2");
        Assert.Equal(SyncOutcome.Done, there.Outcome);
        Assert.True(there.Merged);
        Assert.Contains("5.5", Read(b, "north.th"));
        Assert.True(File.Exists(Path.Combine(b, "south.th")));
        Assert.Contains(Path.GetFullPath(Path.Combine(b, "south.th")), there.ChangedPaths);
        Assert.Equal(Git(a, "rev-parse", "HEAD"), Git(b, "rev-parse", "HEAD"));   // a fast-forward

        // Back: only what b made since the file it received.
        Commit(b, "east.th", "survey east\nendsurvey\n", "Add east");
        var back = await CarryAsync(b, a, BundleBasis.LastExchange, "b-to-a.bundle");
        Assert.Equal(SyncOutcome.Done, back.Outcome);
        Assert.True(File.Exists(Path.Combine(a, "east.th")));
        var header = BundleHeader.ReadFile(Path.Combine(_root, "b-to-a.bundle"))!;
        Assert.Equal(Git(a, "rev-parse", "HEAD~1").Trim(), Assert.Single(header.Prerequisites).Oid);

        // The other side's work, merged with local work (a real merge commit, no network).
        Commit(a, "west.th", "survey west\nendsurvey\n", "Add west");
        Commit(b, "deep.th", "survey deep\nendsurvey\n", "Add deep");
        var merged = await CarryAsync(a, b, BundleBasis.LastExchange, "a-to-b-2.bundle");
        Assert.Equal(SyncOutcome.Done, merged.Outcome);
        Assert.True(File.Exists(Path.Combine(b, "west.th")) && File.Exists(Path.Combine(b, "deep.th")));
        Assert.Equal("1", Git(b, "rev-list", "--count", "--merges", "HEAD").Trim());
        Assert.Empty(Git(b, "remote").Trim());
    }

    [GitFact]
    public async Task A_file_with_nothing_the_other_side_lacks_is_not_written()
    {
        var (a, _) = Laptops();
        var (bundles, _, _) = await OpenAsync(a);
        var file = Path.Combine(_root, "empty.bundle");
        Assert.Equal(BundleExportOutcome.NoExchange, (await bundles.ExportAsync("main", BundleBasis.LastExchange, null, file)).Outcome);
        Assert.Equal(BundleExportOutcome.NoUpstream, (await bundles.ExportAsync("main", BundleBasis.Upstream, null, file)).Outcome);
        Assert.Equal(BundleExportOutcome.BadRevision, (await bundles.ExportAsync("main", BundleBasis.Revision, "no-such-tag", file)).Outcome);
        Assert.Equal(BundleExportOutcome.NothingNew, (await bundles.ExportAsync("main", BundleBasis.Revision, "HEAD", file)).Outcome);
        Assert.False(File.Exists(file));

        var whole = await bundles.ExportAsync("main", BundleBasis.Everything, null, file);
        Assert.Equal(BundleExportOutcome.Written, whole.Outcome);
        Assert.Equal(1, whole.Commits);
        Assert.Equal(BundleExportOutcome.NothingNew, (await bundles.ExportAsync("main", BundleBasis.LastExchange, null, file + "2")).Outcome);
    }

    [GitFact]
    public async Task A_file_that_builds_on_commits_this_laptop_lacks_is_refused_and_changes_nothing()
    {
        var (a, b) = Laptops();
        Commit(a, "south.th", "survey south\nendsurvey\n", "Add south");
        Commit(a, "east.th", "survey east\nendsurvey\n", "Add east");
        var (bundles, _, _) = await OpenAsync(a);
        var file = Path.Combine(_root, "gap.bundle");
        Assert.Equal(BundleExportOutcome.Written, (await bundles.ExportAsync("main", BundleBasis.Revision, "HEAD~1", file)).Outcome);
        var before = Git(b, "for-each-ref").Trim();

        var (inBundles, _, _) = await OpenAsync(b);
        var check = await inBundles.CheckAsync(file, "main");

        Assert.Equal(BundleCheckOutcome.MissingPrerequisites, check.Outcome);
        Assert.Equal(Git(a, "rev-parse", "HEAD~1").Trim(), Assert.Single(check.Missing!).Oid);
        Assert.Equal("Add south", check.Missing![0].Comment);
        Assert.Equal(before, Git(b, "for-each-ref").Trim());
        Assert.False(File.Exists(Path.Combine(b, "east.th")));
    }

    [GitFact]
    public async Task Not_a_bundle_and_a_file_already_brought_in_are_told_apart()
    {
        var (a, b) = Laptops();
        var notBundle = Path.Combine(_root, "north.th");
        File.WriteAllText(notBundle, North);
        var (inBundles, _, _) = await OpenAsync(b);
        Assert.Equal(BundleCheckOutcome.NotABundle, (await inBundles.CheckAsync(notBundle, "main")).Outcome);

        Commit(a, "south.th", "survey south\nendsurvey\n", "Add south");
        var file = Path.Combine(_root, "once.bundle");
        var (bundles, _, _) = await OpenAsync(a);
        await bundles.ExportAsync("main", BundleBasis.Revision, "HEAD~1", file);
        var check = await inBundles.CheckAsync(file, "main");
        Assert.Equal(BundleCheckOutcome.Ok, check.Outcome);
        Assert.True((await inBundles.FetchAsync(file, check.Head!, "main")).Succeeded);
        var (_, engine, _) = await OpenAsync(b);
        Assert.Equal(SyncOutcome.Done, (await engine.MergeRevisionAsync(GitBundles.ReceivedRef("main"))).Outcome);

        Assert.Equal(BundleCheckOutcome.AlreadyHave, (await inBundles.CheckAsync(file, "main")).Outcome);
    }

    [GitFact]
    public async Task A_conflict_in_the_file_stops_the_merge_with_the_files_named()
    {
        var (a, b) = Laptops();
        Commit(a, "north.th", North.Replace("5.0", "5.5"), "North from a");
        Commit(b, "north.th", North.Replace("5.0", "6.0"), "North from b");
        var file = Path.Combine(_root, "clash.bundle");
        var (bundles, _, _) = await OpenAsync(a);
        await bundles.ExportAsync("main", BundleBasis.Revision, "HEAD~1", file);
        var (inBundles, engine, repo) = await OpenAsync(b);
        var check = await inBundles.CheckAsync(file, "main");
        await inBundles.FetchAsync(file, check.Head!, "main");

        var result = await engine.MergeRevisionAsync(GitBundles.ReceivedRef("main"));

        Assert.Equal(SyncOutcome.Conflicts, result.Outcome);
        Assert.Equal(["north.th"], result.Files);
        Assert.Equal(GitOperation.Merge, repo.DetectOperation());
    }

    [GitFact]
    public async Task Uncommitted_changes_the_merge_would_overwrite_stop_it_before_it_starts()
    {
        var (a, b) = Laptops();
        Commit(a, "north.th", North.Replace("5.0", "5.5"), "North from a");
        var file = Path.Combine(_root, "dirty.bundle");
        var (bundles, _, _) = await OpenAsync(a);
        await bundles.ExportAsync("main", BundleBasis.Revision, "HEAD~1", file);
        Write(b, "north.th", North.Replace("5.0", "7.0"));
        var (inBundles, engine, _) = await OpenAsync(b);
        await inBundles.FetchAsync(file, (await inBundles.CheckAsync(file, "main")).Head!, "main");

        var result = await engine.MergeRevisionAsync(GitBundles.ReceivedRef("main"));

        Assert.Equal(SyncOutcome.WouldOverwrite, result.Outcome);
        Assert.Equal(["north.th"], result.Files);
        Assert.Contains("7.0", Read(b, "north.th"));
    }

    // ---- raw imports --------------------------------------------------------------------------

    private async Task<GitRawImport> RawAsync(string folder)
    {
        var runner = Runner();
        var (repo, _) = await runner.DiscoverAsync(folder);
        return new GitRawImport(runner, repo!);
    }

    [GitFact]
    public async Task A_received_file_is_committed_alone_and_as_it_arrived()
    {
        var (a, _) = Laptops();
        Write(a, "north.th", North.Replace("5.0", "5.2"));   // the user's own edit, not staged
        Write(a, "incoming/day1.svx", "*begin day1\n1 2 4.0 10 -5\n*end day1\n");

        var result = await (await RawAsync(a)).CommitAsync([Path.Combine(a, "incoming", "day1.svx")], "Raw import: day1.svx (Survex)");

        Assert.Equal(RawImportOutcome.Committed, result.Outcome);
        Assert.Equal("incoming/day1.svx", Git(a, "show", "--name-only", "--format=", "HEAD").Trim());
        Assert.Equal("Raw import: day1.svx (Survex)", Git(a, "log", "-1", "--format=%s").Trim());
        Assert.Equal("*begin day1\n1 2 4.0 10 -5\n*end day1\n", Git(a, "show", "HEAD:incoming/day1.svx"));
        Assert.Contains(" M north.th", Git(a, "status", "--porcelain"));
        Assert.Equal(result.Commit, Git(a, "rev-parse", "HEAD").Trim());

        var again = await (await RawAsync(a)).CommitAsync([Path.Combine(a, "incoming", "day1.svx")], "Raw import: day1.svx (Survex)");
        Assert.Equal(RawImportOutcome.Unchanged, again.Outcome);
    }

    [GitFact]
    public async Task Other_staged_changes_stop_the_raw_commit_and_stay_staged()
    {
        var (a, _) = Laptops();
        Write(a, "north.th", North.Replace("5.0", "5.2"));
        Git(a, "add", "north.th");
        Write(a, "incoming/day1.svx", "*begin day1\n*end day1\n");
        var head = Git(a, "rev-parse", "HEAD");

        var result = await (await RawAsync(a)).CommitAsync([Path.Combine(a, "incoming", "day1.svx")], "Raw import: day1.svx");

        Assert.Equal(RawImportOutcome.StagedChanges, result.Outcome);
        Assert.Equal(["north.th"], result.Files);
        Assert.Equal(head, Git(a, "rev-parse", "HEAD"));
        Assert.Contains("M  north.th", Git(a, "status", "--porcelain"));
        Assert.Contains("?? incoming/", Git(a, "status", "--porcelain"));
    }

    [GitFact]
    public async Task Ignored_files_files_outside_the_repository_and_a_merge_in_progress_are_not_committed()
    {
        var (a, b) = Laptops();
        Write(a, ".gitignore", "incoming/\n");
        Git(a, "add", ".gitignore");
        Git(a, "commit", "-q", "-m", "Ignore incoming");
        Write(a, "incoming/day1.svx", "*begin day1\n*end day1\n");
        var raw = await RawAsync(a);

        var ignored = await raw.CommitAsync([Path.Combine(a, "incoming", "day1.svx")], "Raw import");
        Assert.Equal(RawImportOutcome.Ignored, ignored.Outcome);
        Assert.Equal(["incoming/day1.svx"], ignored.Files);

        var outside = Path.Combine(_root, "elsewhere.svx");
        File.WriteAllText(outside, "*begin x\n*end x\n");
        Assert.Equal(RawImportOutcome.NotInRepository, (await raw.CommitAsync([outside], "Raw import")).Outcome);

        Commit(b, "north.th", North.Replace("5.0", "6.0"), "b");
        Commit(a, "north.th", North.Replace("5.0", "5.5"), "a");
        Git(a, "fetch", "-q", b, "main");
        try { Git(a, "merge", "FETCH_HEAD"); } catch (InvalidOperationException) { /* the conflict */ }
        Write(a, "kept.svx", "*begin k\n*end k\n");
        Assert.Equal(RawImportOutcome.Blocked, (await raw.CommitAsync([Path.Combine(a, "kept.svx")], "Raw import")).Outcome);
    }
}
