// The read-only diff questions: which revision names are taken, the name-status parser, and against
// the real git on a throw-away repository with invented files, a project folder inside a larger
// repository sees only its own changes, with its own paths, and nothing is written (not even the index).

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Therion.Build.Automation;

namespace Therion.Vcs.Tests;

public sealed class GitDiffQueryParsingTests
{
    [Theory]
    [InlineData("HEAD", true)]
    [InlineData("HEAD~2", true)]
    [InlineData("main", true)]
    [InlineData("v1.0^", true)]
    [InlineData("origin/feature-x", true)]
    [InlineData("0123abcd", true)]
    [InlineData("", false)]
    [InlineData("-c", false)]
    [InlineData("--output=/tmp/x", false)]
    [InlineData("HEAD:cave.th", false)]
    [InlineData("a..b", false)]
    [InlineData("a b", false)]
    [InlineData("a\nb", false)]
    public void Only_plain_revision_names_are_taken(string revision, bool plain) =>
        Assert.Equal(plain, GitDiffQuery.IsPlainRevision(revision));

    [Fact]
    public void Reads_name_status_with_renames_and_copies()
    {
        var output = Encoding.UTF8.GetBytes("M\0cave.th\0R090\0old.th\0new/old.th\0A\0side é.th\0C100\0a.th\0b.th\0D\0gone.th\0");

        Assert.Equal(
            [new GitNameStatus('M', "cave.th"), new GitNameStatus('R', "new/old.th", "old.th"), new GitNameStatus('A', "side é.th"),
             new GitNameStatus('C', "b.th", "a.th"), new GitNameStatus('D', "gone.th")],
            GitDiffQuery.ParseNameStatus(output));
        Assert.Empty(GitDiffQuery.ParseNameStatus([]));
    }
}

public sealed class GitDiffQueryResolveTests
{
    private sealed class Answers(GitResult result) : IGitProcessStarter
    {
        public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct) => Task.FromResult(result);
    }

    private static Task<string?> Resolve(GitResult result)
    {
        var folder = Path.GetTempPath();
        var runner = new GitRunner("git", _ => true, new Answers(result));
        return new GitDiffQuery(runner, new GitRepository(folder, folder, folder, folder, "MH", "RM", "RA", "CP", "RV")).ResolveCommitAsync("HEAD");
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public async Task A_commit_is_named_or_is_not()
    {
        Assert.Equal("0123abcd", await Resolve(new GitResult(0, Bytes("0123abcd\n"), "")));
        Assert.Null(await Resolve(new GitResult(1, [], "")));
        Assert.Null(await Resolve(new GitResult(1, [], "error: expected commit type")));
        Assert.Null(await Resolve(new GitResult(128, [], "")));
    }

    public static TheoryData<GitResult, string> Troubles() => new()
    {
        { new GitResult(-1, [], "", TimedOut: true), "in time" },
        { new GitResult(-1, [], "", Cancelled: true), "Cancelled" },
        { new GitResult(-1, [], "", StartError: "no such program"), "no such program" },
        { new GitResult(128, [], "fatal: detected dubious ownership"), "dubious ownership" },
        { new GitResult(unchecked((int)0xC0000142), [], ""), "exit code" },
        { new GitResult(0, [], ""), "no commit id" },   // it said yes, and not what
    };

    [Theory]
    [MemberData(nameof(Troubles))]
    public async Task A_git_that_could_not_answer_is_not_a_missing_commit(GitResult result, string said)
    {
        var e = await Assert.ThrowsAsync<GitCommandException>(() => Resolve(result));
        Assert.Contains(said, e.Message);
    }
}

public sealed class GitDiffQueryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-vcs-query-" + Guid.NewGuid().ToString("N"));

    public GitDiffQueryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

    private static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
                     "-c", "init.defaultBranch=main", "-c", "core.autocrlf=false" }.Concat(args))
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
        File.WriteAllText(full, text);
    }

    /// <summary>A repository with an unrelated folder beside the project folder "cave".</summary>
    private (string Repo, string Project, string First) Repository()
    {
        var repo = Path.Combine(_root, "area");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        Write(repo, "cave/index.th", "survey cave\nendsurvey\n");
        Write(repo, "cave/old.th", "survey old\nendsurvey\n");
        Write(repo, "other/notes.txt", "unrelated\n");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "Start");
        return (repo, Path.Combine(repo, "cave"), Git(repo, "rev-parse", "HEAD").Trim());
    }

    private static async Task<GitDiffQuery> Open(string folder)
    {
        var runner = new GitRunner(RealGit.Executable!, _ => true);
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        return new GitDiffQuery(runner, repo!);
    }

    [GitFact]
    public async Task The_project_folder_sees_its_own_changes_with_its_own_paths_and_nothing_is_written()
    {
        var (repo, project, first) = Repository();
        Write(repo, "cave/index.th", "survey cave\n  # a new line\nendsurvey\n");
        Git(repo, "mv", "cave/old.th", "cave/renamed.th");
        Write(repo, "other/notes.txt", "changed elsewhere\n");
        var index = Path.Combine(repo, ".git", "index");
        var indexBefore = SHA256.HashData(File.ReadAllBytes(index));
        var query = await Open(project);

        var head = await query.ResolveCommitAsync("HEAD");
        var changed = await query.NameStatusAsync(head!, null, []);
        var text = await query.TextAsync(head!, null, [GitDiffQuery.Literal("index.th")]);

        Assert.Equal(first, head);
        Assert.Equal([new GitNameStatus('M', "index.th"), new GitNameStatus('R', "renamed.th", "old.th")], changed.OrderBy(c => c.Path));
        Assert.Contains("+  # a new line", text);
        Assert.Contains("a/index.th", text);
        Assert.DoesNotContain("notes.txt", text);
        Assert.Equal(indexBefore, SHA256.HashData(File.ReadAllBytes(index)));
    }

    [GitFact]
    public async Task Two_commits_compare_and_a_name_that_is_no_commit_is_refused()
    {
        var (repo, project, first) = Repository();
        Write(repo, "cave/index.th", "survey cave\n  # second\nendsurvey\n");
        Git(repo, "commit", "-q", "-am", "Second");
        var query = await Open(project);

        var second = await query.ResolveCommitAsync("main");
        var changed = await query.NameStatusAsync(first, second, []);

        Assert.Equal([new GitNameStatus('M', "index.th")], changed);
        Assert.Null(await query.ResolveCommitAsync("no-such-branch"));
        Assert.Null(await query.ResolveCommitAsync("--output=" + Path.Combine(_root, "x")));
        Assert.False(File.Exists(Path.Combine(_root, "x")));
    }
}
