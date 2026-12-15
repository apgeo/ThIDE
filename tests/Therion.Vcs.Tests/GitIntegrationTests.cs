// The runner and parser against the real git, on throw-away repositories made here with invented
// content. A local bare repository stands in for the remote (reached by path, so nothing leaves the
// machine). Skipped when git is not installed.

using System.Diagnostics;
using System.Text;

namespace Therion.Vcs.Tests;

public sealed class GitIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-vcs-it-" + Guid.NewGuid().ToString("N"));

    public GitIntegrationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            // git makes its object files read-only, which Windows will not delete.
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

    /// <summary>Runs git for setting a scene up, with a fixed identity and no user configuration.</summary>
    private static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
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

    private string NewRepo(string name)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-q");
        return dir;
    }

    private static void Write(string dir, string rel, string text) => Write(dir, rel, Encoding.UTF8.GetBytes(text));

    private static void Write(string dir, string rel, byte[] bytes)
    {
        var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    private static GitRunner Runner(string allowed) => new(RealGit.Executable!, f => f == Path.GetFullPath(allowed));

    [GitFact]
    public async Task Finds_the_repository_above_the_opened_folder()
    {
        var repo = NewRepo("area");
        var caves = Path.Combine(repo, "caves", "south");
        Directory.CreateDirectory(caves);

        var (found, error) = await Runner(caves).DiscoverAsync(caves);

        Assert.Null(error);
        Assert.Equal(Path.GetFullPath(repo), found!.TopLevel);
        Assert.Equal(Path.GetFullPath(caves), found.Folder);
        Assert.Equal(GitOperation.None, found.DetectOperation());
    }

    [GitFact]
    public async Task Status_lists_changes_renames_new_and_ignored_files()
    {
        var repo = NewRepo("cave");
        Write(repo, ".gitignore", "outputs/\n");
        Write(repo, "index.th", "survey test\nendsurvey\n");
        Write(repo, "old name.th", "survey old\nendsurvey\n");
        Write(repo, "gone.th", "x\n");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "first");

        Write(repo, "index.th", "survey test\n  input more.th\nendsurvey\n");
        Git(repo, "mv", "old name.th", "new name.th");
        File.Delete(Path.Combine(repo, "gone.th"));
        Write(repo, "Peștera Urșilor/sală.th", "survey sala\nendsurvey\n");
        Write(repo, "outputs/plan.pdf", "%PDF-invented");

        var runner = Runner(repo);
        var (r, _) = await runner.DiscoverAsync(repo);
        var status = await runner.StatusAsync(r!);

        Assert.Equal("main", status.Branch.Head);
        Assert.Null(status.Branch.Upstream);
        GitFileState StateOf(string p) => status.Entries.Single(e => e.Path == p).State;
        Assert.Equal(GitFileState.Modified, StateOf("index.th"));
        Assert.Equal(GitFileState.Renamed, StateOf("new name.th"));
        Assert.Equal("old name.th", status.Entries.Single(e => e.Path == "new name.th").OriginalPath);
        Assert.Equal(GitFileState.Deleted, StateOf("gone.th"));
        Assert.Equal(GitFileState.Untracked, StateOf("Peștera Urșilor/sală.th"));
        Assert.Equal(GitFileState.Ignored, StateOf("outputs/"));

        var index = new GitStatusIndex(r!.TopLevel, status);
        Assert.Equal(GitFileState.Ignored, index.StateOf(Path.Combine(repo, "outputs", "plan.pdf")));
        Assert.Equal(GitFileState.Untracked, index.FolderStateOf(Path.Combine(repo, "Peștera Urșilor")));
    }

    [GitFact]
    public async Task Ahead_and_behind_against_a_local_bare_remote()
    {
        var bare = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "-q", "--bare");
        var a = Path.Combine(_root, "a");
        var b = Path.Combine(_root, "b");
        Git(_root, "clone", "-q", bare, a);
        Write(a, "cave.th", "survey c\nendsurvey\n");
        Git(a, "add", ".");
        Git(a, "commit", "-q", "-m", "first");
        Git(a, "push", "-q", "-u", "origin", "main");
        Git(_root, "clone", "-q", bare, b);

        Write(b, "cave.th", "survey c\n  # from b\nendsurvey\n");
        Git(b, "commit", "-q", "-am", "from b");
        Git(b, "push", "-q");
        Write(a, "second.th", "survey s\nendsurvey\n");
        Git(a, "add", ".");
        Git(a, "commit", "-q", "-m", "from a");
        Git(a, "fetch", "-q");

        var runner = Runner(a);
        var (r, _) = await runner.DiscoverAsync(a);
        var status = await runner.StatusAsync(r!);

        Assert.Equal("origin/main", status.Branch.Upstream);
        Assert.Equal(1, status.Branch.Ahead);
        Assert.Equal(1, status.Branch.Behind);
    }

    [GitFact]
    public async Task A_merge_conflict_shows_as_conflicted_with_a_merge_in_progress()
    {
        var repo = NewRepo("merge");
        Write(repo, "index.th", "input a.th\n");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "base");
        Git(repo, "checkout", "-q", "-b", "other");
        Write(repo, "index.th", "input b.th\n");
        Git(repo, "commit", "-q", "-am", "other");
        Git(repo, "checkout", "-q", "main");
        Write(repo, "index.th", "input c.th\n");
        Git(repo, "commit", "-q", "-am", "mine");
        Assert.Throws<InvalidOperationException>(() => Git(repo, "merge", "-q", "other"));

        var runner = Runner(repo);
        var (r, _) = await runner.DiscoverAsync(repo);
        var status = await runner.StatusAsync(r!);

        Assert.Equal(GitOperation.Merge, status.Operation);
        Assert.Equal(GitFileState.Conflicted, Assert.Single(status.Changes).State);
    }

    [GitFact]
    public async Task Show_head_returns_the_committed_bytes_unchanged()
    {
        var repo = NewRepo("bytes");
        // Latin-1: not valid UTF-8, as many older Therion files are.
        var latin1 = Encoding.Latin1.GetBytes("encoding iso8859-2\r\nsurvey peçtera -title \"Peçtera\"\r\nendsurvey\r\n");
        Write(repo, "cave.th", latin1);
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "first");
        Write(repo, "cave.th", "changed\n");
        Write(repo, "new.th", "new\n");

        var runner = Runner(repo);
        var (r, _) = await runner.DiscoverAsync(repo);
        var committed = await runner.ShowHeadAsync(r!, "cave.th");
        var missing = await runner.ShowHeadAsync(r!, "new.th");

        Assert.True(committed.Succeeded);
        Assert.Equal(latin1, committed.Output);
        Assert.True(missing.Refused);
        Assert.NotEmpty(missing.Message);
    }

    [GitFact]
    public async Task A_folder_with_no_repository_reports_gits_message()
    {
        var dir = Path.Combine(_root, "plain");
        Directory.CreateDirectory(dir);
        // Keep git from finding a repository that happens to sit above the temp folder.
        var (repo, error) = await new GitRunner(RealGit.Executable!, _ => true, new CeilingStarter(_root)).DiscoverAsync(dir);
        Assert.Null(repo);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    private sealed class CeilingStarter(string ceiling) : IGitProcessStarter
    {
        public Task<GitResult> StartAsync(Therion.Build.Automation.ProcessSpec spec, CancellationToken ct)
        {
            var env = new Dictionary<string, string>(spec.Environment!) { ["GIT_CEILING_DIRECTORIES"] = ceiling };
            return ProcessRunnerGitStarter.Instance.StartAsync(spec with { Environment = env }, ct);
        }
    }
}
