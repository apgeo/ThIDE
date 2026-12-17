// GitRunner with a spy in place of the process: what would start, and above all what never starts.

using Therion.Build.Automation;

namespace Therion.Vcs.Tests;

public class GitRunnerTests
{
    private static readonly string Folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-vcs-spy", "project"));
    private const string Git = "/opt/test/git";

    /// <summary>Records every process the runner would start; answers with <see cref="Answer"/>.</summary>
    private sealed class Spy : IGitProcessStarter
    {
        public readonly List<ProcessSpec> Started = [];
        public Func<ProcessSpec, Task<GitResult>> Answer = _ => Task.FromResult(Ok(""));

        public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            lock (Started) Started.Add(spec);
            return Answer(spec);
        }
    }

    private static GitResult Ok(string output) => new(0, System.Text.Encoding.UTF8.GetBytes(output), "");

    private static GitRepository Repo() =>
        new(Folder, Folder, Path.Combine(Folder, ".git"), Path.Combine(Folder, ".git"),
            "MH", "RM", "RA", "CP", "RV");

    [Fact]
    public async Task No_git_process_starts_in_a_folder_where_git_is_not_allowed()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => false, spy);

        await Assert.ThrowsAsync<GitNotAllowedException>(() => runner.RunAsync(Folder, ["status"]));
        await Assert.ThrowsAsync<GitNotAllowedException>(() => runner.DiscoverAsync(Folder));
        await Assert.ThrowsAsync<GitNotAllowedException>(() => runner.StatusAsync(Repo()));
        await Assert.ThrowsAsync<GitNotAllowedException>(() => runner.ShowHeadAsync(Repo(), "a.th"));

        Assert.Empty(spy.Started);
    }

    [Fact]
    public async Task Git_is_allowed_per_folder()
    {
        var spy = new Spy();
        var other = Path.GetFullPath(Path.Combine(Folder, "..", "other"));
        var runner = new GitRunner(Git, f => f == Folder, spy);

        await runner.RunAsync(Folder, ["status"]);
        await Assert.ThrowsAsync<GitNotAllowedException>(() => runner.RunAsync(other, ["status"]));

        Assert.Single(spy.Started);
    }

    [Fact]
    public async Task A_run_waiting_its_turn_is_refused_when_the_answer_is_withdrawn()
    {
        var spy = new Spy();
        var release = new TaskCompletionSource<GitResult>();
        spy.Answer = _ => release.Task;
        bool allowed = true;
        var runner = new GitRunner(Git, _ => allowed, spy);

        var first = runner.RunAsync(Folder, ["status"]);
        var second = runner.RunAsync(Folder, ["log"]);
        allowed = false;
        release.SetResult(Ok(""));

        await first;
        await Assert.ThrowsAsync<GitNotAllowedException>(() => second);
        Assert.Single(spy.Started);
    }

    [Fact]
    public async Task Runs_the_located_git_with_an_argument_array_in_the_folder()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => true, spy) { LongPaths = false };

        await runner.RunAsync(Folder, ["show", "HEAD:a b.th"]);

        var spec = Assert.Single(spy.Started);
        Assert.Equal(Git, spec.FileName);
        Assert.False(spec.UseShell);
        Assert.Equal(["-C", Folder, "show", "HEAD:a b.th"], spec.Args);
        Assert.Equal(Folder, spec.WorkingDirectory);
        Assert.Equal(GitRunner.LocalTimeout, spec.Timeout);
    }

    [Fact]
    public async Task On_Windows_every_run_lets_git_handle_long_paths()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => true, spy);

        await runner.RunAsync(Folder, ["status"], background: true);
        await runner.RunOutsideRepositoryAsync(["clone", "--", "https://example.invalid/c.git", Folder], GitRunOptions.NetworkInteractive);
        await runner.RunWithInputAsync(null, ["credential", "reject"], "protocol=https\nhost=example.invalid\n\n");
        await runner.RunWithInputAsync(Folder, ["credential", "reject"], "protocol=https\nhost=example.invalid\n\n");

        Assert.Equal(OperatingSystem.IsWindows(), runner.LongPaths);
        Assert.Equal(4, spy.Started.Count);
        foreach (var spec in spy.Started)
        {
            var at = spec.Args.ToList().IndexOf("core.longpaths=true");
            if (!OperatingSystem.IsWindows()) { Assert.Equal(-1, at); continue; }
            Assert.True(at > 0 && spec.Args[at - 1] == "-c", string.Join(' ', spec.Args));
            // Before the command: git reads -c only there.
            Assert.True(at < spec.Args.ToList().FindIndex(a => a is "status" or "clone" or "credential"));
        }
    }

    [Fact]
    public async Task The_long_path_setting_goes_before_the_command_and_stays_out_of_the_log()
    {
        var spy = new Spy();
        var log = new GitCommandLog();
        var runner = new GitRunner(Git, _ => true, spy) { LongPaths = true, Log = log };

        await runner.RunAsync(Folder, ["status"], background: true);
        await runner.RunOutsideRepositoryAsync(["--exec-path"], GitRunOptions.Local);

        Assert.Equal(["-C", Folder, "-c", "core.longpaths=true", "--no-optional-locks", "status"], spy.Started[0].Args);
        Assert.Equal(["-c", "core.longpaths=true", "--exec-path"], spy.Started[1].Args);
        var records = log.Snapshot();
        Assert.Equal(2, records.Count);
        Assert.All(records, e => Assert.DoesNotContain("longpaths", e.CommandLine, StringComparison.Ordinal));
    }

    [Fact]
    public void The_environment_never_prompts_and_refuses_command_transports()
    {
        var env = GitRunner.Environment(background: false);
        Assert.Equal("0", env["GIT_TERMINAL_PROMPT"]);
        var protocols = env["GIT_ALLOW_PROTOCOL"].Split(':');
        Assert.Contains("file", protocols);   // clones from a local path or USB stick
        Assert.Contains("ssh", protocols);
        Assert.DoesNotContain("ext", protocols);
        Assert.DoesNotContain("fd", protocols);
        Assert.False(env.ContainsKey("GIT_OPTIONAL_LOCKS"));
        Assert.Equal("0", GitRunner.Environment(background: true)["GIT_OPTIONAL_LOCKS"]);
    }

    [Fact]
    public async Task Background_status_takes_no_optional_locks()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => true, spy) { LongPaths = false };

        await runner.StatusAsync(Repo());

        var spec = Assert.Single(spy.Started);
        Assert.Equal(["-C", Folder, "--no-optional-locks", "status", "--porcelain=v2", "-z", "--branch",
            "--untracked-files=all", "--ignored=matching"], spec.Args);
    }

    [Fact]
    public async Task Status_requests_during_a_run_share_one_later_run()
    {
        var spy = new Spy();
        var gates = new List<TaskCompletionSource<GitResult>>();
        spy.Answer = _ => { var t = new TaskCompletionSource<GitResult>(); lock (gates) gates.Add(t); return t.Task; };
        var runner = new GitRunner(Git, _ => true, spy);

        var first = runner.StatusAsync(Repo());
        await WaitUntil(() => { lock (gates) return gates.Count == 1; });
        var later = new[] { runner.StatusAsync(Repo()), runner.StatusAsync(Repo()), runner.StatusAsync(Repo()) };

        gates[0].SetResult(Ok("# branch.head one\0"));
        Assert.Equal("one", (await first).Branch.Head);
        await WaitUntil(() => { lock (gates) return gates.Count == 2; });
        gates[1].SetResult(Ok("# branch.head two\0"));

        foreach (var t in later) Assert.Equal("two", (await t).Branch.Head);
        Assert.Equal(2, spy.Started.Count);
    }

    [Fact]
    public async Task A_status_that_asks_to_refresh_the_index_runs_with_locks()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => true, spy);

        await runner.StatusAsync(Repo(), refreshIndex: true);
        await runner.StatusAsync(Repo());

        Assert.DoesNotContain("--no-optional-locks", spy.Started[0].Args);
        Assert.Contains("--no-optional-locks", spy.Started[1].Args);
    }

    [Fact]
    public async Task A_slow_background_status_makes_the_next_one_refresh_the_index()
    {
        var spy = new Spy();
        int runs = 0;
        spy.Answer = async _ => { if (Interlocked.Increment(ref runs) == 1) await Task.Delay(GitRunner.SlowStatus + TimeSpan.FromMilliseconds(150)); return Ok(""); };
        var runner = new GitRunner(Git, _ => true, spy);

        await runner.StatusAsync(Repo());
        await runner.StatusAsync(Repo());
        await runner.StatusAsync(Repo());

        Assert.Contains("--no-optional-locks", spy.Started[0].Args);
        Assert.DoesNotContain("--no-optional-locks", spy.Started[1].Args);
        Assert.Contains("--no-optional-locks", spy.Started[2].Args);
    }

    [Fact]
    public async Task A_failed_status_reports_gits_message()
    {
        var spy = new Spy { Answer = _ => Task.FromResult(new GitResult(128, [], "fatal: something\n")) };
        var runner = new GitRunner(Git, _ => true, spy);

        var ex = await Assert.ThrowsAsync<GitCommandException>(() => runner.StatusAsync(Repo()));
        Assert.Equal("fatal: something", ex.Message);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
