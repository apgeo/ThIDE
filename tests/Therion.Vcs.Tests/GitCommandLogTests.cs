// The Git log: every run recorded with its operation, credentials kept out, a fixed-size buffer.

using System.Text;
using Therion.Build.Automation;

namespace Therion.Vcs.Tests;

public sealed class GitCommandLogTests
{
    private static GitResult Ok(string output = "", string error = "") => new(0, Encoding.UTF8.GetBytes(output), error);

    [Theory]
    [InlineData("https://ana:s3cret@example.invalid/cave.git", "https://ana:***@example.invalid/cave.git")]
    [InlineData("http://caver:pw@127.0.0.1:3300/caver/cave-private.git", "http://caver:***@127.0.0.1:3300/caver/cave-private.git")]
    [InlineData("https://ana@example.invalid/cave.git", "https://ana@example.invalid/cave.git")]
    [InlineData("https://0123456789abcdef0123456789abcdef01234567@example.invalid/x.git", "https://***@example.invalid/x.git")]
    [InlineData("ssh://git@example.invalid/club/cave.git", "ssh://git@example.invalid/club/cave.git")]
    [InlineData("token ghp_ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 used", "token *** used")]
    [InlineData("glpat-abcdefghijklmnopqrstu", "***")]
    [InlineData("http.extraHeader=Authorization: Basic YW5hOnMzY3JldA==", "http.extraHeader=Authorization: Basic ***")]
    [InlineData("fatal: Authentication failed for 'https://ana:pw@h.invalid/'", "fatal: Authentication failed for 'https://ana:***@h.invalid/'")]
    public void Credentials_are_masked(string text, string expected) => Assert.Equal(expected, GitRedaction.Redact(text));

    [Fact]
    public void Known_secrets_are_masked_wherever_they_appear()
    {
        Assert.Equal("pass *** and ***", GitRedaction.Redact("pass hunter2-x and abcdef0123", ["hunter2-x", "abcdef0123"]));
    }

    [Fact]
    public void The_buffer_keeps_the_newest_records_only()
    {
        var log = new GitCommandLog(capacity: 3);
        for (int i = 0; i < 5; i++) log.Add(DateTimeOffset.Now, "/r", ["status", i.ToString(System.Globalization.CultureInfo.InvariantCulture)], Ok(), TimeSpan.Zero, true);
        var records = log.Snapshot();
        Assert.Equal(3, records.Count);
        Assert.Equal(["2", "3", "4"], records.Select(r => r.Arguments[1]));
        Assert.Equal([3L, 4L, 5L], records.Select(r => r.Id));
        log.Clear();
        Assert.Empty(log.Snapshot());
    }

    [Fact]
    public void Long_and_binary_output_is_cut()
    {
        var log = new GitCommandLog();
        var big = log.Add(DateTimeOffset.Now, "/r", ["log"], Ok(new string('a', 20_000)), TimeSpan.Zero, false);
        Assert.True(big.OutputTruncated);
        Assert.True(big.Output.Length <= GitCommandLog.MaxOutputChars + 2);
        var binary = log.Add(DateTimeOffset.Now, "/r", ["show"], new GitResult(0, [1, 2, 3, 4, 5, 0, 7, 8], ""), TimeSpan.Zero, false);
        Assert.Equal("<8 bytes>", binary.Output);
    }

    [Fact]
    public void Records_name_the_operation_they_ran_in()
    {
        var log = new GitCommandLog();
        GitCommandRecord inside, outside;
        using (GitCommandLog.BeginOperation("Sync"))
            inside = log.Add(DateTimeOffset.Now, "/r", ["fetch"], Ok(), TimeSpan.Zero, false);
        outside = log.Add(DateTimeOffset.Now, "/r", ["status"], Ok(), TimeSpan.Zero, true);
        Assert.Equal("Sync", inside.Operation);
        Assert.Null(outside.Operation);
    }

    [Fact]
    public async Task The_runner_records_each_run_without_credentials_or_the_bridge_tokens()
    {
        var starter = new Recorder(r => new GitResult(128, [], "fatal: could not read from 'https://ana:pw@h.invalid/x.git'"));
        await using var server = AskpassServer.Start((_, _) => Task.FromResult<string?>(null), ShortTemp.Directory());
        var log = new GitCommandLog();
        var runner = new GitRunner("/usr/bin/git", _ => true, starter)
        {
            Log = log,
            Askpass = new AskpassSetup(server, "/x/thide-askpass"),
        };
        using (GitCommandLog.BeginOperation("Push"))
            await runner.RunAsync(Path.GetTempPath(), ["push", "https://ana:pw@h.invalid/x.git", "-c", "x=" + server.Token], GitRunOptions.NetworkInteractive);

        var r = Assert.Single(log.Snapshot());
        Assert.Equal("Push", r.Operation);
        Assert.Equal(128, r.ExitCode);
        Assert.True(r.Failed);
        Assert.Equal("push", r.Arguments[0]);   // "-C <folder>" goes to Folder
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()), r.Folder);
        var all = string.Join(' ', r.Arguments) + r.Error + GitCommandLog.Format([r]);
        Assert.DoesNotContain(":pw@", all);
        Assert.DoesNotContain(server.Token, all);
        Assert.Contains("git push https://ana:***@h.invalid/x.git", r.CommandLine);
    }

    [Fact]
    public async Task Standard_input_never_reaches_the_log()
    {
        var starter = new Recorder(_ => new GitResult(0, [], ""));
        var log = new GitCommandLog();
        var runner = new GitRunner("/usr/bin/git", _ => true, starter) { Log = log };
        await runner.RunWithInputAsync(null, ["credential", "approve"], "protocol=https\nhost=h\nusername=a\npassword=topsecret\n\n");
        Assert.Equal("protocol=https\nhost=h\nusername=a\npassword=topsecret\n\n", starter.Last!.StandardInput);
        Assert.DoesNotContain("topsecret", GitCommandLog.Format(log.Snapshot()));
        Assert.DoesNotContain("topsecret", starter.Last.ToString());
    }

    [Fact]
    public void Format_gives_a_readable_block_per_command()
    {
        var log = new GitCommandLog();
        using (GitCommandLog.BeginOperation("Fetch"))
            log.Add(DateTimeOffset.Now, "/r", ["fetch", "--progress"], new GitResult(1, [], "fatal: no network"), TimeSpan.FromMilliseconds(42), false);
        var text = GitCommandLog.Format(log.Snapshot());
        Assert.Contains("Fetch  exit 1  42 ms", text);
        Assert.Contains("  git fetch --progress\n", text);
        Assert.Contains("    fatal: no network", text);
    }

    private sealed class Recorder(Func<ProcessSpec, GitResult> answer) : IGitProcessStarter
    {
        public ProcessSpec? Last;
        public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Last = spec;
            return Task.FromResult(answer(spec));
        }
    }

    [Theory]
    [InlineData("status|--porcelain=v2", "status")]
    [InlineData("-c|core.quotepath=false|config|--get|user.name", "config")]
    [InlineData("-C|/work/cave|show|HEAD:a.th", "show")]
    [InlineData("--no-optional-locks|status", "status")]
    [InlineData("--version", "git")]
    public void A_record_knows_git_s_command(string args, string subcommand) =>
        Assert.Equal(subcommand, new GitCommandRecord(1, DateTimeOffset.Now, null, "/work", args.Split('|'), 0, TimeSpan.Zero, "", "", false).Subcommand);
}

