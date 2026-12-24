// vcs_status and vcs_diff against the real git, on throw-away repositories with an invented cave: the
// project folder sits inside a larger repository, so the tools must see only its files. Git starts only
// where it is allowed; neither tool writes anything, not even git's index. Skipped without git.

using System.Diagnostics;
using System.Security.Cryptography;
using Therion.Mcp.Tools;
using Therion.Processing.Abstractions;

namespace Therion.Mcp.Tests;

public sealed class GitFactAttribute : FactAttribute
{
    public GitFactAttribute()
    {
        if (VcsToolsTests.GitPath is null) Skip = "git was not found on PATH; the tests that run real git are skipped.";
    }
}

public sealed class VcsToolsTests : IDisposable
{
    internal static string? GitPath { get; } = FindGit();

    private static string? FindGit()
    {
        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathFullyQualified(dir)) continue;
            var full = Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    private readonly string _dir = WorkspacePaths.Canonicalize(Directory.CreateTempSubdirectory("thmcp-vcs-").FullName);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch { /* best effort */ }
    }

    private sealed class GitLocator(string? path) : IExternalToolLocator
    {
        public int Lookups;
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken cancellationToken = default)
        {
            Lookups++;
            return ValueTask.FromResult(path is null || toolId != Therion.Build.ExternalToolLocator.Git ? null : new ToolInfo(toolId, path, null, "test"));
        }
    }

    private sealed class Allow(params string[] folders) : IGitAccess
    {
        public bool IsGitAllowed(string folder) => folders.Contains(folder);
    }

    internal static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(GitPath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
                     "-c", "init.defaultBranch=main", "-c", "core.autocrlf=false",
                     // A commit otherwise starts `git maintenance` detached, which can still be writing in .git when the
                     // commit has returned: a test that checks that a tool wrote nothing there then sees its lock file.
                     "-c", "maintenance.auto=false", "-c", "gc.auto=0" }.Concat(args))
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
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
        File.WriteAllText(full, text.Replace("\r\n", "\n"));
    }

    // An invented cave: a fixed entrance and two shots.
    internal static readonly string Main = """
        survey main -title "Invented cave"
          centreline
            team "Ana Exemplu"
            date 2026.01.02
            cs UTM34N
            fix 1 412345.6 5123456.7 800
            data normal from to length compass clino
            1 2 10.0 90 0
            2 3 12.5 100 -5
          endcentreline
        endsurvey

        """.Replace("\r\n", "\n");   // the same on a checkout with CRLF line ends

    /// <summary>A repository whose folder "cave" is the project, with an unrelated folder beside it, committed once.</summary>
    internal static (string Repo, string Project, string Thconfig) InventedRepository(string under)
    {
        var repo = Path.Combine(under, "area");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        Write(repo, "cave/cave.thconfig", "source main.th\n");
        Write(repo, "cave/main.th", Main);
        Write(repo, "other/notes.txt", "unrelated\n");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "Start");
        var project = Path.Combine(repo, "cave");
        return (repo, project, Path.Combine(project, "cave.thconfig"));
    }

    /// <summary>One shot more and the entrance moved, a new survey file not yet in git, and a change outside the project.</summary>
    internal static void EditAfterCommit(string repo)
    {
        Write(repo, "cave/main.th", Main
            .Replace("fix 1 412345.6 5123456.7 800", "fix 1 412399.9 5123456.7 800")
            .Replace("2 3 12.5 100 -5\n", "2 3 12.5 100 -5\n    3 4 7.25 120 -10\n"));
        Write(repo, "cave/side.th", "survey side\n  centreline\n    data normal from to length compass clino\n    a b 4.0 10 0\n  endcentreline\nendsurvey\n");
        Write(repo, "other/notes.txt", "changed elsewhere\n");
    }

    private static Dictionary<string, string> Hashes(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(folder, p), p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));

    private static async Task<VcsTools> Tools(string thconfig, IGitAccess? access, string? git = null)
    {
        var host = new WorkspaceHost(thconfig);
        await host.GetAsync();
        return new VcsTools(host, new GitLocator(git ?? GitPath), access);
    }

    // ---- refusals ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_project_outside_git_is_not_a_repository()
    {
        using var fixture = FixtureWorkspace.Create();
        var locator = new GitLocator("/no/git/needed");
        var host = new WorkspaceHost(fixture.Thconfig);
        var tools = new VcsTools(host, locator, AllowGitAccess.Instance);

        Assert.Equal(ToolErrorCodes.NotARepository, (await tools.Status()).Error!.Code);
        Assert.Equal(ToolErrorCodes.NotARepository, (await tools.Diff()).Error!.Code);
        Assert.Equal(0, locator.Lookups);
    }

    [GitFact]
    public async Task Without_the_allowance_no_git_runs_and_the_refusal_says_how_to_allow_it()
    {
        var (repo, _, thconfig) = InventedRepository(_dir);
        var before = Hashes(Path.Combine(repo, ".git"));
        var locator = new GitLocator(GitPath);
        var host = new WorkspaceHost(thconfig);
        var headless = new VcsTools(host, locator, AllowGitAccess.ForHeadless(flag: false, Path.Combine(_dir, "no-trust.json")));

        var status = await headless.Status();
        var diff = await headless.Diff();

        Assert.Equal(ToolErrorCodes.GitNotAllowed, status.Error!.Code);
        Assert.Contains(AllowGitAccess.CommandLineFlag, status.Error.Message);
        Assert.Equal(ToolErrorCodes.GitNotAllowed, diff.Error!.Code);
        Assert.Equal(0, locator.Lookups);
        // A host that registers no access gets no git, and another folder allowed is not this one.
        Assert.Equal(ToolErrorCodes.GitNotAllowed, (await new VcsTools(host, locator).Status()).Error!.Code);
        Assert.Equal(ToolErrorCodes.GitNotAllowed, (await new VcsTools(host, locator, new Allow(repo)).Status()).Error!.Code);
        Assert.Equal(before, Hashes(Path.Combine(repo, ".git")));
    }

    [Fact]
    public async Task No_workspace_is_reported_as_such()
    {
        var tools = new VcsTools(new WorkspaceHost(), new GitLocator(GitPath), AllowGitAccess.Instance);
        Assert.Equal(ToolErrorCodes.WorkspaceNotLoaded, (await tools.Status()).Error!.Code);
    }

    [GitFact]
    public async Task A_missing_git_is_tool_not_found()
    {
        var (_, project, thconfig) = InventedRepository(_dir);
        var host = new WorkspaceHost(thconfig);
        var tools = new VcsTools(host, new GitLocator(null), new Allow(project));
        Assert.Equal(ToolErrorCodes.ToolNotFound, (await tools.Status()).Error!.Code);
    }

    // ---- vcs_status ---------------------------------------------------------------------------------

    [GitFact]
    public async Task Status_lists_the_project_files_only_with_their_state_and_the_branch()
    {
        var (repo, project, thconfig) = InventedRepository(_dir);
        EditAfterCommit(repo);
        // Touched but not changed: a status that may write would refresh the index for it.
        File.SetLastWriteTimeUtc(thconfig, DateTime.UtcNow.AddHours(-1));
        var before = Hashes(Path.Combine(repo, ".git"));
        var tools = await Tools(thconfig, new Allow(project));

        var result = await tools.Status();

        Assert.Equal(before, Hashes(Path.Combine(repo, ".git")));
        Assert.True(result.Ok, result.Error?.Message);
        var s = result.Data!;
        Assert.Equal("main", s.Branch);
        Assert.False(s.Detached);
        Assert.Null(s.Upstream);
        Assert.Equal("none", s.Operation);
        Assert.Equal(1, s.OutsideProjectCount);
        Assert.Equal(2, s.Total);
        Assert.Equal([("main.th", "modified", false, true), ("side.th", "untracked", false, true)],
            s.Files.Select(f => (f.Path, f.Status, f.Staged, f.Unstaged)));
        Assert.DoesNotContain(s.Files, f => f.Path.Contains("notes", StringComparison.Ordinal));

        var page = (await tools.Status(offset: 1, limit: 1)).Data!;
        Assert.Equal("side.th", Assert.Single(page.Files).Path);
        Assert.False(page.Truncated);
    }

    [GitFact]
    public async Task Status_reads_ahead_and_behind_from_the_tracking_branch()
    {
        var (repo, _, _) = InventedRepository(_dir);
        var bare = Path.Combine(_dir, "remote.git");
        Git(_dir, "clone", "-q", "--bare", repo, bare);
        var clone = Path.Combine(_dir, "clone");
        Git(_dir, "clone", "-q", bare, clone);
        Write(clone, "cave/main.th", Main + "# note\n");
        Git(clone, "commit", "-q", "-am", "Local");
        var project = Path.Combine(clone, "cave");
        var tools = await Tools(Path.Combine(project, "cave.thconfig"), new Allow(project));

        var s = (await tools.Status()).Data!;

        Assert.Equal("origin/main", s.Upstream);
        Assert.Equal(1, s.AheadCount);
        Assert.Equal(0, s.BehindCount);
        Assert.Empty(s.Files);
    }

    // ---- vcs_diff -----------------------------------------------------------------------------------

    [GitFact]
    public async Task Diff_of_the_working_tree_summarizes_the_survey_and_writes_nothing()
    {
        var (repo, project, thconfig) = InventedRepository(_dir);
        EditAfterCommit(repo);
        var before = Hashes(Path.Combine(repo, ".git"));
        var tools = await Tools(thconfig, new Allow(project));

        var result = await tools.Diff();

        Assert.True(result.Ok, result.Error?.Message);
        var d = result.Data!;
        Assert.Null(d.To);
        Assert.Equal([("main.th", "modified"), ("side.th", "untracked")], d.Files.Select(f => (f.Path, f.Status)));
        Assert.Contains("+    3 4 7.25 120 -10", d.Diff);
        Assert.DoesNotContain("notes.txt", d.Diff);
        Assert.False(d.Truncated);

        var survey = d.Survey!;
        Assert.Equal(1 + 1, survey.AddedShotCount);   // one in main, one in the new file
        var main = Assert.Single(survey.Surveys, x => x.Survey == "main");
        Assert.Equal("changed", main.Kind);
        Assert.Equal(7.25, main.LengthAdded, 3);
        var shot = Assert.Single(main.Shots);
        Assert.Equal(("3@main", "4@main", "added", "main.th"), (shot.From, shot.To, shot.Kind, shot.File));
        var fix = Assert.Single(survey.Fixes);
        Assert.Equal("changed", fix.Kind);
        Assert.Contains("412399.9", fix.Values);
        Assert.Contains("412345.6", fix.OldValues);
        Assert.Contains(survey.Surveys, x => x.Survey == "side" && x.Kind == "added");

        Assert.Equal(before, Hashes(Path.Combine(repo, ".git")));
    }

    [GitFact]
    public async Task Diff_between_two_commits_and_of_one_file()
    {
        var (repo, project, thconfig) = InventedRepository(_dir);
        var first = Git(repo, "rev-parse", "HEAD").Trim();
        EditAfterCommit(repo);
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "Second");
        var tools = await Tools(thconfig, new Allow(project));

        var all = (await tools.Diff(from: "HEAD~1", to: "main")).Data!;
        Assert.Equal(first, all.From);
        Assert.NotNull(all.To);
        Assert.Equal(["main.th", "side.th"], all.Files.Select(f => f.Path));
        Assert.Equal("added", all.Files[1].Status);

        var one = (await tools.Diff(path: "side.th", from: first, survey: false)).Data!;
        Assert.Equal("side.th", one.Path);
        Assert.Null(one.Survey);
        Assert.Equal(("side.th", "added"), (Assert.Single(one.Files).Path, one.Files[0].Status));
        Assert.Contains("+survey side", one.Diff);
        Assert.DoesNotContain("main.th", one.Diff);

        var unchanged = (await tools.Diff(path: "main.th")).Data!;   // the working tree is as committed
        Assert.Empty(unchanged.Files);
        Assert.Null(unchanged.Survey);
        Assert.Equal("", unchanged.Diff);
    }

    [GitFact]
    public async Task Diff_refuses_unknown_revisions_option_lookalikes_and_paths_outside()
    {
        var (repo, project, thconfig) = InventedRepository(_dir);
        var tools = await Tools(thconfig, new Allow(project));

        Assert.Equal(ToolErrorCodes.RevisionNotFound, (await tools.Diff(from: "no-such-branch")).Error!.Code);
        Assert.Equal(ToolErrorCodes.RevisionNotFound, (await tools.Diff(from: "--output=" + Path.Combine(_dir, "leak"))).Error!.Code);
        Assert.Equal(ToolErrorCodes.RevisionNotFound, (await tools.Diff(to: "HEAD:main.th")).Error!.Code);
        Assert.Equal(ToolErrorCodes.PathOutsideWorkspace, (await tools.Diff(path: "../other/notes.txt")).Error!.Code);
        Assert.False(File.Exists(Path.Combine(_dir, "leak")));
    }

    [GitFact]
    public async Task Diff_text_is_cut_to_the_byte_budget_at_a_line_end()
    {
        var (repo, project, thconfig) = InventedRepository(_dir);
        Write(repo, "cave/main.th", Main + string.Concat(Enumerable.Range(0, 5000).Select(i => $"# invented note line {i}\n")));
        var tools = await Tools(thconfig, new Allow(project));

        var d = (await tools.Diff(survey: false, maxBytes: 4000)).Data!;

        Assert.True(d.Truncated);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(d.Diff!) <= 4000);
        Assert.EndsWith("\n", d.Diff);
    }

    [GitFact]
    public async Task A_repository_without_a_commit_says_so()
    {
        var repo = Path.Combine(_dir, "fresh");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        Write(repo, "cave.thconfig", "source main.th\n");
        Write(repo, "main.th", Main);
        var tools = await Tools(Path.Combine(repo, "cave.thconfig"), new Allow(repo));

        Assert.Equal(ToolErrorCodes.RevisionNotFound, (await tools.Diff()).Error!.Code);
        var s = (await tools.Status()).Data!;
        Assert.Null(s.Head);
        Assert.Equal(2, s.Total);
    }
}
