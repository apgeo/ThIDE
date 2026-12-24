using Therion.Build.Automation;

namespace Therion.Build.Tests;

public class ProcessRunnerTests
{
    private sealed class Lines : IProgress<ProcessLine>
    {
        public readonly List<ProcessLine> Seen = [];
        public void Report(ProcessLine value) { lock (Seen) Seen.Add(value); }
    }

    private static ProcessSpec Shell(string unix, string windows, TimeSpan? timeout = null, Dictionary<string, string>? env = null) =>
        new(OperatingSystem.IsWindows() ? windows : unix, [], Timeout: timeout, Environment: env, UseShell: true);

    [Fact]
    public async Task Reports_exit_code_and_both_streams()
    {
        var lines = new Lines();

        // No space before cmd's '&': its echo prints everything up to the operator, so "echo out &"
        // writes "out " with the space.
        var outcome = await ProcessRunner.RunAsync(Shell("echo out; echo err 1>&2; exit 3", "echo out& echo err>&2& exit /b 3"), lines);

        Assert.Equal(3, outcome.ExitCode);
        Assert.False(outcome.Succeeded);
        Assert.Contains(new ProcessLine("out", false), lines.Seen);
        Assert.Contains(lines.Seen, l => l.IsError && l.Text.Trim() == "err");
    }

    [Fact]
    public async Task Passes_the_environment()
    {
        var lines = new Lines();

        var outcome = await ProcessRunner.RunAsync(Shell("echo \"$THIDE_EVENT\"", "echo %THIDE_EVENT%", env: new() { ["THIDE_EVENT"] = "FileSaved" }), lines);

        Assert.True(outcome.Succeeded);
        Assert.Equal("FileSaved", lines.Seen.Single().Text.Trim());
    }

    [Fact]
    public async Task Timeout_kills_the_process()
    {
        var outcome = await ProcessRunner.RunAsync(Shell("sleep 30", "ping -n 30 127.0.0.1 > nul", TimeSpan.FromMilliseconds(300)));

        Assert.True(outcome.TimedOut);
        Assert.False(outcome.Cancelled);
        Assert.True(outcome.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Cancellation_kills_the_process()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var outcome = await ProcessRunner.RunAsync(Shell("sleep 30", "ping -n 30 127.0.0.1 > nul"), ct: cts.Token);

        Assert.True(outcome.Cancelled);
        Assert.False(outcome.TimedOut);
    }

    [Fact]
    public async Task A_missing_program_is_a_start_error_not_an_exception()
    {
        var outcome = await ProcessRunner.RunAsync(new ProcessSpec("/no/such/program-thide", []));

        Assert.NotNull(outcome.StartError);
    }

    [Theory]
    [InlineData("plain", false, "'plain'")]
    [InlineData("it's", false, "'it'\\''s'")]
    [InlineData("a \"b\"", true, "\"a \"\"b\"\"\"")]
    public void Quotes_for_the_platform_shell(string value, bool windows, string expected) =>
        Assert.Equal(expected, ShellQuote.ForArgument(value, windows));

    [Fact]
    public async Task A_quoted_path_with_spaces_and_quotes_reaches_the_command_whole()
    {
        if (OperatingSystem.IsWindows()) return; // cmd's own parsing differs; covered by the quoting test
        var lines = new Lines();
        var value = "My Cave's \"plan\".th";

        await ProcessRunner.RunAsync(new ProcessSpec("printf '%s\\n' " + ShellQuote.ForArgument(value), [], UseShell: true), lines);

        Assert.Equal(value, lines.Seen.Single().Text);
    }

    [Fact]
    public void The_windows_shell_is_started_by_full_path_and_ignores_the_working_directory()
    {
        if (!OperatingSystem.IsWindows()) return; // CreateProcess and cmd's lookup order are Windows-only
        var psi = ProcessRunner.StartInfo(new ProcessSpec("python x.py", [], WorkingDirectory: Path.GetTempPath(), UseShell: true));

        Assert.True(Path.IsPathRooted(psi.FileName), $"cmd started by bare name '{psi.FileName}'");
        Assert.Equal("1", psi.Environment["NoDefaultCurrentDirectoryInExePath"]);
    }
}

public class ProcessRunnerStreamTests
{
    [Fact]
    public async Task Standard_output_can_be_taken_as_raw_bytes()
    {
        // A NUL and a byte that is not valid UTF-8: neither may be changed on the way.
        byte[] bytes = [97, 0, 233, 10, 13, 10];
        var file = Path.Combine(Path.GetTempPath(), "thide-raw-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, bytes);
        try
        {
            var spec = new ProcessSpec((OperatingSystem.IsWindows() ? "type " : "cat ") + ShellQuote.ForArgument(file), [], UseShell: true);
            using var stdout = new MemoryStream();

            var outcome = await ProcessRunner.RunToStreamAsync(spec, stdout);

            Assert.True(outcome.Succeeded);
            Assert.Equal(bytes, stdout.ToArray());
        }
        finally { File.Delete(file); }
    }

    /// <summary>Takes the first bytes only when told to.</summary>
    private sealed class SlowTaker : MemoryStream
    {
        public readonly TaskCompletionSource Go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Go.Task;
            Write(buffer.Span);
        }
    }

    [Fact]
    public async Task Output_still_on_its_way_when_the_process_ends_is_not_cut_off()
    {
        using var stdout = new SlowTaker();
        var run = ProcessRunner.RunToStreamAsync(new ProcessSpec("echo out", [], UseShell: true), stdout);

        // Longer than the wait for a pipe that somebody holds open. More time here changes nothing.
        await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(4)));
        Assert.False(run.IsCompleted, "the run ended without its output");
        stdout.Go.SetResult();

        Assert.True((await run).Succeeded);
        Assert.Equal("out", System.Text.Encoding.UTF8.GetString(stdout.ToArray()).Trim());
    }

    [Fact]
    public async Task A_child_left_running_with_the_pipe_open_does_not_hold_the_run()
    {
        using var stdout = new MemoryStream();
        var spec = new ProcessSpec(OperatingSystem.IsWindows() ? "echo out& start /b ping -n 60 127.0.0.1 2>nul >&2" : "echo out; sleep 60 &", [], UseShell: true);

        var outcome = await ProcessRunner.RunToStreamAsync(spec, stdout).WaitAsync(TimeSpan.FromSeconds(50));

        Assert.True(outcome.Succeeded);
        Assert.Equal("out", System.Text.Encoding.UTF8.GetString(stdout.ToArray()).Trim());
    }
}
