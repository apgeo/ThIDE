// The last commit and the conflict stages are read the way checkout writes them, so a comparison with
// the working tree under core.autocrlf=true (the Git for Windows default: LF in the commit, CRLF on disk)
// shows only the lines that changed; a path with a filter driver is read as committed, without running
// the filter. And a clone whose checkout could not write a file is reported as failed. Real git, offline,
// invented files only.

using System.Diagnostics;
using System.Text;

namespace Therion.Vcs.Tests;

public sealed class CheckoutConversionIntegrationTests : IDisposable
{
    private readonly string _root = ShortTemp.Directory();
    private readonly string _globalConfig;

    public CheckoutConversionIntegrationTests()
    {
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
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(dir);
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout.Result;
    }

    private const string North = "survey north\n  centreline\n    data normal from to length compass clino\n    1 2 5.0 90 0\n    2 3 4.0 80 -5\n  endcentreline\nendsurvey\n";

    /// <summary>A repository whose north.th was committed with LF and is checked out with core.autocrlf=true (CRLF on disk).</summary>
    private async Task<(GitRunner Runner, GitRepository Repo, string Work)> AutocrlfRepoAsync()
    {
        var work = Path.Combine(_root, "cave");
        Directory.CreateDirectory(work);
        Git(work, "init", "-q");
        File.WriteAllBytes(Path.Combine(work, "north.th"), Encoding.UTF8.GetBytes(North));
        Git(work, "add", "-A");
        Git(work, "commit", "-q", "-m", "Start");
        Git(work, "config", "core.autocrlf", "true");
        File.Delete(Path.Combine(work, "north.th"));
        Git(work, "checkout", "--", "north.th");
        Assert.Contains("\r\n", File.ReadAllText(Path.Combine(work, "north.th")));   // the set-up did what Windows does
        var runner = Runner();
        var (repo, error) = await runner.DiscoverAsync(work);
        Assert.Null(error);
        return (runner, repo!, work);
    }

    private static string ChangeOneLine(string work)
    {
        var path = Path.Combine(work, "north.th");
        var text = File.ReadAllText(path).Replace("2 3 4.0 80 -5", "2 3 4.2 80 -5");
        File.WriteAllText(path, text);
        return text;
    }

    [GitFact]
    public async Task Compare_with_the_last_commit_sees_the_changed_line_and_no_line_ending_difference()
    {
        var (runner, repo, work) = await AutocrlfRepoAsync();
        var disk = ChangeOneLine(work);

        var head = await runner.ShowHeadAsync(repo, "north.th");

        Assert.True(head.Succeeded, head.Message);
        var diff = TextDiff.Compare(Encoding.UTF8.GetString(head.Output), disk);
        Assert.False(diff.LineEndingsDiffer);
        Assert.Single(diff.Blocks);
        // What the bytes as committed would have said: the reason for reading them as checked out.
        var raw = await runner.RunAsync(repo.Folder, ["show", "--no-textconv", "HEAD:north.th"], background: true);
        Assert.True(TextDiff.Compare(raw.OutputText, disk).LineEndingsDiffer);
    }

    [GitFact]
    public async Task Change_markers_show_only_the_changed_line()
    {
        var (runner, repo, work) = await AutocrlfRepoAsync();
        var unchanged = File.ReadAllText(Path.Combine(work, "north.th"));

        var head = Encoding.UTF8.GetString((await runner.ShowHeadAsync(repo, "north.th")).Output);

        Assert.Empty(LineChanges.Compute(head, unchanged));
        var change = Assert.Single(LineChanges.Compute(head, ChangeOneLine(work)));
        Assert.Equal((LineChangeKind.Modified, 4, 1), (change.Kind, change.Line, change.Count));
    }

    [GitFact]
    public async Task A_file_missing_from_the_last_commit_is_still_refused()
    {
        var (runner, repo, _) = await AutocrlfRepoAsync();

        var r = await runner.ShowHeadAsync(repo, "south.th");

        Assert.True(r.Refused);
    }

    [GitFact]
    public async Task A_path_with_a_filter_driver_is_read_as_committed_without_running_the_filter()
    {
        var (runner, repo, work) = await AutocrlfRepoAsync();
        var marker = Path.Combine(_root, "filter-ran").Replace('\\', '/');
        File.WriteAllText(Path.Combine(work, ".gitattributes"), "*.th filter=probe\n");
        Git(work, "config", "filter.probe.smudge", $"echo ran > '{marker}'; cat");
        Git(work, "config", "filter.probe.clean", "cat");

        var head = await runner.ShowHeadAsync(repo, "north.th");

        Assert.True(head.Succeeded, head.Message);
        Assert.Equal(North, head.OutputText);   // as committed, LF
        Assert.False(File.Exists(marker), "the smudge filter ran");
    }

    [GitFact]
    public async Task Conflict_stages_come_with_the_working_trees_line_endings()
    {
        var (runner, repo, work) = await AutocrlfRepoAsync();
        Git(work, "checkout", "-q", "-b", "theirs");
        File.WriteAllText(Path.Combine(work, "north.th"), File.ReadAllText(Path.Combine(work, "north.th")).Replace("4.0 80", "4.5 80"));
        Git(work, "commit", "-q", "-am", "Theirs");
        Git(work, "checkout", "-q", "main");
        File.WriteAllText(Path.Combine(work, "north.th"), File.ReadAllText(Path.Combine(work, "north.th")).Replace("4.0 80", "4.1 80"));
        Git(work, "commit", "-q", "-am", "Mine");
        Assert.Throws<InvalidOperationException>(() => Git(work, "merge", "theirs"));

        var ops = new GitOperations(runner, repo);
        var mine = await ops.ShowStageAsync("north.th", 2, CancellationToken.None);
        var theirs = await ops.ShowStageAsync("north.th", 3, CancellationToken.None);

        Assert.NotNull(mine);
        Assert.NotNull(theirs);
        Assert.Contains("4.1 80 -5\r\n", Encoding.UTF8.GetString(mine));
        Assert.Contains("4.5 80 -5\r\n", Encoding.UTF8.GetString(theirs));
        Assert.DoesNotContain("\n", Encoding.UTF8.GetString(mine).Replace("\r\n", ""));
        Assert.Null(await ops.ShowStageAsync("south.th", 2, CancellationToken.None));
    }

    [GitFact]
    public async Task A_clone_whose_checkout_could_not_write_a_file_is_a_failure()
    {
        // A file name no file system takes (over 255 characters in one part): on Windows the same happens
        // to a path over 260 characters when git is not told it may use long paths.
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        File.WriteAllText(Path.Combine(seed, "north.th"), North);
        Git(seed, "add", "-A");
        var blob = Git(seed, "hash-object", "-w", "north.th").Trim();
        var tooLong = new string('a', 300) + ".th";
        Git(seed, "update-index", "--add", "--cacheinfo", "100644," + blob + "," + tooLong);
        Git(seed, "commit", "-q", "-m", "Start");
        var dest = Path.Combine(_root, "cloned");

        var r = await GitRepositorySetup.CloneAsync(Runner(), seed, dest, null);

        Assert.False(r.Succeeded);
        Assert.True(r.CheckoutIncomplete, r.Message);
        Assert.Contains(tooLong, r.MissingFiles);   // git may give up on the files after it as well
    }

    [GitFact]
    public async Task A_complete_clone_succeeds()
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        File.WriteAllText(Path.Combine(seed, "north.th"), North);
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "Start");

        var r = await GitRepositorySetup.CloneAsync(Runner(), seed, Path.Combine(_root, "cloned"), null);

        Assert.True(r.Succeeded, r.Message);
        Assert.False(r.CheckoutIncomplete);
    }
}
