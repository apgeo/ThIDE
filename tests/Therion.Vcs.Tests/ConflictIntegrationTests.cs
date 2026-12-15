// Resolving conflicts with the real git, offline: a bare repository on local disk is the remote, two
// clones of it are two cavers, and the second one's Sync stops on a conflict. Then keep mine, take
// theirs, keep both by hand, a deleted file on one side, a binary scan, finish and abort. Invented
// survey files only. Skipped when git is not installed.

using System.Diagnostics;
using Therion.Core;

namespace Therion.Vcs.Tests;

public sealed class ConflictIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-conflict-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;
    private readonly FakeUser _user = new() { CheckPublicRemotes = false };

    // The file name has glob characters: every command must take it literally.
    private const string Survey = "north [1].th";

    public ConflictIntegrationTests()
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

    private static string Centreline(string length) =>
        $"survey north\n  centreline\n    data normal from to length compass clino\n    1 2 {length} 90 0\n  endcentreline\nendsurvey\n";

    /// <summary>A bare remote with one commit (a survey and a scan) and two clones of it.</summary>
    private async Task<(string Bare, string[] Clones)> TeamAsync()
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        Write(seed, Survey, Centreline("5.0"));
        Write(seed, "index.th", "survey cave\n  input north.th\nendsurvey\n");
        File.WriteAllBytes(P(seed, "scan.png"), Png(1));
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
        return (bare, clones);
    }

    /// <summary>Bytes git takes for binary: a NUL early on.</summary>
    private static byte[] Png(byte variant) => [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0, variant, 0, 1, 2, 3];

    private async Task<(SyncEngine Engine, GitOperations Ops, string Folder)> OpenAsync(string folder)
    {
        var runner = Runner();
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        var ops = new GitOperations(runner, repo!);
        return (new SyncEngine(ops, _user, new FakeProbe(false), new SyncScope(repo!.TopLevel, folder)), ops, folder);
    }

    private static ConflictResolver Resolver(GitOperations ops, string folder) => new(ops, new SyncScope(folder, folder));

    /// <summary>The first caver syncs <paramref name="theirs"/>; the second makes <paramref name="mine"/>
    /// and syncs into a conflict.</summary>
    private async Task<(string Bare, string Mine, GitOperations Ops)> ConflictAsync(Action<string> theirs, Action<string> mine)
    {
        var (bare, c) = await TeamAsync();
        theirs(c[0]);
        Assert.Equal(SyncOutcome.Done, (await (await OpenAsync(c[0])).Engine.SyncAsync()).Outcome);
        mine(c[1]);
        var (engine, ops, _) = await OpenAsync(c[1]);
        Assert.Equal(SyncOutcome.Conflicts, (await engine.SyncAsync()).Outcome);
        return (bare, c[1], ops);
    }

    private Task<(string Bare, string Mine, GitOperations Ops)> LengthConflictAsync() => ConflictAsync(
        a => Write(a, Survey, Centreline("6.0")),
        b => Write(b, Survey, Centreline("7.0")));

    private static async Task<ConflictFile> OnlyConflictAsync(ConflictResolver resolver) => Assert.Single(await resolver.ListAsync());

    [GitFact]
    public async Task Keep_mine_then_finish_commits_the_merge_and_sync_sends_it()
    {
        var (bare, mine, ops) = await LengthConflictAsync();
        var resolver = Resolver(ops, mine);
        var file = await OnlyConflictAsync(resolver);
        Assert.Equal(Survey, file.Path);
        Assert.Equal(ConflictKind.BothModified, file.Kind);
        Assert.Equal(1, file.MarkerBlocks);
        Assert.False(file.IsBinary);

        var kept = await resolver.TakeSideAsync(file.Entry, ConflictSide.Mine);
        Assert.Equal(ConflictOutcome.Done, kept.Outcome);
        Assert.Equal([P(mine, Survey)], kept.ChangedPaths);
        Assert.Equal(Centreline("7.0"), Read(mine, Survey));
        Assert.Empty(await resolver.ListAsync());

        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
        Assert.False(File.Exists(Path.Combine(mine, ".git", "MERGE_HEAD")));
        Assert.Equal(2, Git(mine, "log", "-1", "--format=%P").Trim().Split(' ').Length);   // a merge commit

        var sync = await (await OpenAsync(mine)).Engine.SyncAsync();
        Assert.Equal(SyncOutcome.Done, sync.Outcome);
        Assert.True(sync.Pushed);
        Assert.Contains("7.0", Git(bare, "show", "main:" + Survey));
    }

    [GitFact]
    public async Task Take_theirs_puts_the_incoming_version_in_place()
    {
        var (_, mine, ops) = await LengthConflictAsync();
        var resolver = Resolver(ops, mine);

        Assert.Equal(ConflictOutcome.Done, (await resolver.TakeSideAsync((await OnlyConflictAsync(resolver)).Entry, ConflictSide.Theirs)).Outcome);

        Assert.Equal(Centreline("6.0"), Read(mine, Survey));
        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
        // My own version stays in history.
        Assert.Contains("7.0", Git(mine, "show", "HEAD^1:" + Survey));
    }

    [GitFact]
    public async Task Keep_both_by_hand_is_refused_until_the_markers_are_gone()
    {
        var (_, mine, ops) = await LengthConflictAsync();
        var resolver = Resolver(ops, mine);
        var file = await OnlyConflictAsync(resolver);

        var refused = await resolver.MarkResolvedAsync(file.Entry);
        Assert.Equal(ConflictOutcome.MarkersRemain, refused.Outcome);
        Assert.Equal(1, refused.MarkerBlocks);
        Assert.Single(await resolver.ListAsync());

        // Finish is refused while the file is in conflict.
        var early = await resolver.FinishAsync();
        Assert.Equal(ConflictOutcome.ConflictsRemain, early.Outcome);
        Assert.Equal([Survey], early.Files);

        // What the editor's Keep Both does, then save.
        var text = Read(mine, Survey);
        var block = Assert.Single(ConflictMarkerScanner.Scan(text).Blocks);
        Write(mine, Survey, ConflictMarkerScanner.Apply(text, ConflictMarkerScanner.Resolve(text, block, ConflictChoice.Both)));

        Assert.Equal(ConflictOutcome.Done, (await resolver.MarkResolvedAsync(file.Entry)).Outcome);
        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
        var merged = Git(mine, "show", "HEAD:" + Survey);
        Assert.Contains("1 2 7.0 90 0\n    1 2 6.0 90 0", merged);
        Assert.DoesNotContain("<<<<<<<", merged);
    }

    [GitFact]
    public async Task Marking_resolved_with_markers_left_is_possible_when_the_user_says_so()
    {
        var (_, mine, ops) = await LengthConflictAsync();
        var resolver = Resolver(ops, mine);

        Assert.Equal(ConflictOutcome.Done, (await resolver.MarkResolvedAsync((await OnlyConflictAsync(resolver)).Entry, evenWithMarkers: true)).Outcome);
        Assert.Empty(await resolver.ListAsync());
    }

    [GitFact]
    public async Task Deleted_by_them_offers_keep_the_file_or_accept_the_deletion()
    {
        var (_, mine, ops) = await ConflictAsync(
            a => File.Delete(P(a, Survey)),
            b => Write(b, Survey, Centreline("7.0")));
        var resolver = Resolver(ops, mine);
        var file = await OnlyConflictAsync(resolver);
        Assert.Equal(ConflictKind.DeletedByThem, file.Kind);
        Assert.True(file.MineExists);
        Assert.False(file.TheirsExists);
        Assert.True(file.IsDeletion);

        // Accept the deletion: the file goes, the merge can finish.
        Assert.Equal(ConflictOutcome.Done, (await resolver.TakeSideAsync(file.Entry, ConflictSide.Theirs)).Outcome);
        Assert.False(File.Exists(P(mine, Survey)));
        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
        Assert.DoesNotContain(Survey, Git(mine, "ls-tree", "--name-only", "HEAD"));
    }

    [GitFact]
    public async Task Deleted_by_them_and_kept_stays_with_my_changes()
    {
        var (_, mine, ops) = await ConflictAsync(
            a => File.Delete(P(a, Survey)),
            b => Write(b, Survey, Centreline("7.0")));
        var resolver = Resolver(ops, mine);

        Assert.Equal(ConflictOutcome.Done, (await resolver.TakeSideAsync((await OnlyConflictAsync(resolver)).Entry, ConflictSide.Mine)).Outcome);
        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
        Assert.Contains("7.0", Git(mine, "show", "HEAD:" + Survey));
    }

    [GitFact]
    public async Task Deleted_by_me_can_be_restored_from_their_changed_version()
    {
        var (_, mine, ops) = await ConflictAsync(
            a => Write(a, Survey, Centreline("6.0")),
            b => File.Delete(P(b, Survey)));
        var resolver = Resolver(ops, mine);
        var file = await OnlyConflictAsync(resolver);
        Assert.Equal(ConflictKind.DeletedByUs, file.Kind);
        Assert.False(file.MineExists);

        Assert.Equal(ConflictOutcome.Done, (await resolver.TakeSideAsync(file.Entry, ConflictSide.Theirs)).Outcome);
        Assert.Equal(Centreline("6.0"), Read(mine, Survey));
        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
    }

    [GitFact]
    public async Task A_binary_scan_is_taken_whole_from_one_side()
    {
        var (_, mine, ops) = await ConflictAsync(
            a => File.WriteAllBytes(P(a, "scan.png"), Png(2)),
            b => File.WriteAllBytes(P(b, "scan.png"), Png(3)));
        var resolver = Resolver(ops, mine);
        var file = await OnlyConflictAsync(resolver);
        Assert.Equal("scan.png", file.Path);
        Assert.True(file.IsBinary);
        Assert.False(file.CanEdit);
        Assert.False(file.HasMarkers);

        Assert.Equal(ConflictOutcome.Done, (await resolver.TakeSideAsync(file.Entry, ConflictSide.Theirs)).Outcome);
        Assert.Equal(Png(2), File.ReadAllBytes(P(mine, "scan.png")));
        Assert.Equal(ConflictOutcome.Done, (await resolver.FinishAsync()).Outcome);
    }

    [GitFact]
    public async Task Abort_after_resolving_one_file_puts_everything_back()
    {
        var (_, mine, ops) = await ConflictAsync(
            a => { Write(a, Survey, Centreline("6.0")); Write(a, "index.th", "survey cave\n  input a.th\nendsurvey\n"); },
            b => { Write(b, Survey, Centreline("7.0")); Write(b, "index.th", "survey cave\n  input b.th\nendsurvey\n"); });
        var resolver = Resolver(ops, mine);
        var files = await resolver.ListAsync();
        Assert.Equal(["index.th", Survey], files.Select(f => f.Path));
        Assert.Equal(ConflictOutcome.Done, (await resolver.TakeSideAsync(files[1].Entry, ConflictSide.Theirs)).Outcome);

        var abort = await (await OpenAsync(mine)).Engine.AbortMergeAsync();

        Assert.Equal(SyncOutcome.Done, abort.Outcome);
        Assert.Equal(Centreline("7.0"), Read(mine, Survey));
        Assert.Contains("input b.th", Read(mine, "index.th"));
        Assert.False(File.Exists(Path.Combine(mine, ".git", "MERGE_HEAD")));
        Assert.Equal(ConflictOutcome.NotMerging, (await resolver.FinishAsync()).Outcome);
    }

    [GitFact]
    public async Task The_three_versions_are_read_from_the_index_and_diff3_markers_are_understood()
    {
        var (_, c) = await TeamAsync();
        Write(c[0], Survey, Centreline("6.0"));
        Assert.Equal(SyncOutcome.Done, (await (await OpenAsync(c[0])).Engine.SyncAsync()).Outcome);
        Git(c[1], "config", "merge.conflictStyle", "diff3");
        Write(c[1], Survey, Centreline("7.0"));
        var (engine, ops, _) = await OpenAsync(c[1]);
        Assert.Equal(SyncOutcome.Conflicts, (await engine.SyncAsync()).Outcome);

        var versions = await Resolver(ops, c[1]).ReadVersionsAsync(Survey);
        Assert.Contains("5.0", System.Text.Encoding.UTF8.GetString(versions.Ancestor!));
        Assert.Contains("7.0", System.Text.Encoding.UTF8.GetString(versions.Mine!));
        Assert.Contains("6.0", System.Text.Encoding.UTF8.GetString(versions.Theirs!));

        var text = Read(c[1], Survey);
        var block = Assert.Single(ConflictMarkerScanner.Scan(text).Blocks);
        Assert.True(block.HasAncestor);
        Assert.Contains("5.0", text.Substring(block.Ancestor!.Value.Start, block.Ancestor.Value.Length));
    }

    [GitFact]
    public async Task A_side_that_deleted_the_file_has_no_version_to_read()
    {
        var (_, mine, ops) = await ConflictAsync(
            a => File.Delete(P(a, Survey)),
            b => Write(b, Survey, Centreline("7.0")));

        var versions = await Resolver(ops, mine).ReadVersionsAsync(Survey);
        Assert.NotNull(versions.Ancestor);
        Assert.NotNull(versions.Mine);
        Assert.Null(versions.Theirs);
    }

    [GitFact]
    public async Task A_conflict_marker_size_attribute_is_honoured()
    {
        var (_, mine, ops) = await ConflictAsync(
            a => { Write(a, ".gitattributes", "*.th conflict-marker-size=12\n"); Write(a, Survey, Centreline("6.0")); },
            b => { Write(b, ".gitattributes", "*.th conflict-marker-size=12\n"); Write(b, Survey, Centreline("7.0")); });
        var text = Read(mine, Survey);
        Assert.Contains(new string('<', 12) + " ", text);   // git wrote markers of that size

        var sizes = await ops.ConflictMarkerSizesAsync([Survey, "scan.png"], CancellationToken.None);
        Assert.Equal(12, sizes[Survey]);
        Assert.Equal(ConflictMarkerScanner.MarkerSize, sizes["scan.png"]);

        var resolver = Resolver(ops, mine);
        var file = await OnlyConflictAsync(resolver);
        Assert.Equal(1, file.MarkerBlocks);
        Assert.Equal(ConflictOutcome.MarkersRemain, (await resolver.MarkResolvedAsync(file.Entry)).Outcome);

        var block = Assert.Single(ConflictMarkerScanner.Scan(text, 12).Blocks);
        Write(mine, Survey, ConflictMarkerScanner.Apply(text, ConflictMarkerScanner.Resolve(text, block, ConflictChoice.Mine)));
        Assert.Equal(ConflictOutcome.Done, (await resolver.MarkResolvedAsync(file.Entry)).Outcome);
    }
}

