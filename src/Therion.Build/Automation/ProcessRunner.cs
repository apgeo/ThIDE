// Runs one command for hooks, tasks and the batch build: output streamed line by line, a timeout,
// cancellation that kills the whole process tree, and stdin closed so nothing can sit waiting for a
// key press. Modelled on TherionCompiler's handling of the same problems.

using System.Diagnostics;

namespace Therion.Build.Automation;

/// <param name="UseShell">Run <paramref name="FileName"/> as a shell command line (<c>sh -c</c> /
/// <c>cmd /c</c>); <paramref name="Args"/> are then ignored.</param>
public sealed record ProcessSpec(
    string FileName,
    IReadOnlyList<string> Args,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null,
    TimeSpan? Timeout = null,
    bool UseShell = false,
    string? StandardInput = null)
{
    /// <summary>Text written to the process's standard input (UTF-8, then closed); null closes it at once.
    /// Kept out of <see cref="ToString"/>, as it may be a secret (git credential approve).</summary>
    public string? StandardInput { get; init; } = StandardInput;

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("FileName = ").Append(FileName).Append(", Args = [").Append(string.Join(' ', Args)).Append(']');
        return true;
    }
}

public sealed record ProcessOutcome(int ExitCode, bool TimedOut, bool Cancelled, TimeSpan Elapsed, string? StartError = null)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !Cancelled && StartError is null;
}

public readonly record struct ProcessLine(string Text, bool IsError);

/// <summary>
/// An <see cref="IProgress{T}"/> that calls back on the reporting thread, in order. (The BCL
/// Progress posts each report to the thread pool when there is no synchronisation context, which
/// reorders lines and can deliver them after the run is over.)
/// </summary>
public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    private readonly object _gate = new();
    public void Report(T value) { lock (_gate) report(value); }
}

public static class ProcessRunner
{
    /// <summary>
    /// Starts the process and waits for it. Never throws for the process's own failures: a command
    /// that cannot start comes back with <see cref="ProcessOutcome.StartError"/>.
    /// </summary>
    public static Task<ProcessOutcome> RunAsync(ProcessSpec spec, IProgress<ProcessLine>? lines = null, CancellationToken ct = default) =>
        RunCoreAsync(spec, (proc, state, token) => Pump(proc.StandardOutput, false, lines, state, token), lines, ct);

    /// <summary>
    /// As <see cref="RunAsync"/>, but standard output is copied byte for byte into
    /// <paramref name="stdout"/>, for output that is not lines of text (NUL-separated records, a file's
    /// bytes in an encoding only the caller can tell). Standard error is still reported line by line.
    /// </summary>
    public static Task<ProcessOutcome> RunToStreamAsync(ProcessSpec spec, Stream stdout, IProgress<ProcessLine>? errorLines = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        return RunCoreAsync(spec, (proc, state, token) => Copy(proc.StandardOutput.BaseStream, stdout, state, token), errorLines, ct);
    }

    private static async Task<ProcessOutcome> RunCoreAsync(ProcessSpec spec, Func<Process, PumpState, CancellationToken, Task> pumpOut,
        IProgress<ProcessLine>? errorLines, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var proc = new Process();
        try
        {
            proc.StartInfo = StartInfo(spec);
            if (!proc.Start()) return new ProcessOutcome(-1, false, false, clock.Elapsed, "the process did not start");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new ProcessOutcome(-1, false, false, clock.Elapsed, ex.Message);
        }
        if (spec.StandardInput is { } input)
        {
            try
            {
                var bytes = new System.Text.UTF8Encoding(false).GetBytes(input);
                await proc.StandardInput.BaseStream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await proc.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { /* it stopped reading */ }
        }
        try { proc.StandardInput.Close(); } catch { /* already gone */ }

        using var timeout = spec.Timeout is { } t ? new CancellationTokenSource(t) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var pumps = new PumpState();
        var outTask = pumpOut(proc, pumps, linked.Token);
        var errTask = Pump(proc.StandardError, true, errorLines, pumps, linked.Token);

        bool stopped = false;
        try
        {
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            stopped = true;
            try { proc.Kill(entireProcessTree: true); } catch { /* exited meanwhile */ }
            try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }

        await DrainAsync(Task.WhenAll(outTask, errTask), pumps).ConfigureAwait(false);

        bool timedOut = stopped && timeout.IsCancellationRequested && !ct.IsCancellationRequested;
        bool cancelled = stopped && ct.IsCancellationRequested;
        int code = proc.HasExited ? proc.ExitCode : -1;
        return new ProcessOutcome(stopped ? -1 : code, timedOut, cancelled, clock.Elapsed);
    }

    /// <summary>What the two pumps have done so far, to tell a pipe with nothing in it from a pump that
    /// has not had its turn yet.</summary>
    private sealed class PumpState
    {
        private long _reads;
        private int _delivering;
        public long Reads => Interlocked.Read(ref _reads);
        public bool Delivering => Volatile.Read(ref _delivering) > 0;
        public void Begin() { Interlocked.Increment(ref _delivering); Interlocked.Increment(ref _reads); }
        public void End() => Interlocked.Decrement(ref _delivering);
    }

    /// <summary>
    /// Waits for the output that is still in the pipes of a process that has ended. A child that inherited
    /// them may hold them open for good, so after a while the wait ends once nothing more comes. It never
    /// ends just because time passed: on a busy machine the pumps can wait seconds for a thread, and the
    /// output would be cut short, or empty, for a command that succeeded.
    /// </summary>
    private static async Task DrainAsync(Task pumps, PumpState state)
    {
        try { await pumps.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); return; }
        catch (TimeoutException) { }
        while (!pumps.IsCompleted)
        {
            long reads = state.Reads;
            // Through the pool's own queue, behind whatever the pumps have waiting there.
            for (int i = 0; i < 2; i++)
            {
                await Task.Factory.StartNew(static () => { }, CancellationToken.None, TaskCreationOptions.PreferFairness, TaskScheduler.Default).ConfigureAwait(false);
                await Task.WhenAny(pumps, Task.Delay(100)).ConfigureAwait(false);
            }
            if (!state.Delivering && state.Reads == reads) return;
        }
    }

    /// <summary>The start info for a spec (exposed for tests and for callers that need to adjust it).</summary>
    /// <exception cref="FileNotFoundException">On Windows, a program spec whose program is not found by
    /// <see cref="ExecutableSearch.Resolve"/>: it is refused rather than looked up in the current directory.</exception>
    public static ProcessStartInfo StartInfo(ProcessSpec spec)
    {
        var psi = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (spec.UseShell && OperatingSystem.IsWindows())
        {
            // cmd does not undo the \" escaping ArgumentList would apply to the quotes inside the
            // line, so the line goes in raw; /s makes cmd strip only the outer pair of quotes.
            // By full path: Windows looks for a bare "cmd.exe" in ThIDE's own working directory first.
            psi.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            psi.Arguments = "/d /s /c \"" + spec.FileName + "\"";
        }
        else if (spec.UseShell)
        {
            psi.FileName = "/bin/sh";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(spec.FileName);
        }
        else
        {
            // Windows would look a bare name up in ThIDE's own folder and current directory first, so a
            // project could ship the "python.exe" a task names: start it by the full path found in the
            // system folders and PATH, or not at all.
            psi.FileName = ExecutableSearch.Resolve(spec.FileName, spec.WorkingDirectory)
                ?? throw new FileNotFoundException(
                    $"'{spec.FileName}' was not found in the system folders or on PATH. Give its full path.", spec.FileName);
            foreach (var a in spec.Args) psi.ArgumentList.Add(a);
        }
        if (spec.WorkingDirectory is { Length: > 0 } wd) psi.WorkingDirectory = wd;
        if (spec.Environment is { } env)
            foreach (var (k, v) in env) psi.Environment[k] = v;
        // cmd looks a bare program name up in its working directory before PATH, and that directory is
        // usually inside the project: `python x.py` in the user's own hook would run a python.cmd the
        // project ships. This variable turns the lookup off (for cmd and for what it starts).
        if (spec.UseShell && OperatingSystem.IsWindows())
            psi.Environment["NoDefaultCurrentDirectoryInExePath"] = "1";
        return psi;
    }

    private static async Task Copy(Stream from, Stream to, PumpState state, CancellationToken ct)
    {
        try
        {
            var buffer = new byte[81920];
            int n;
            while ((n = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                state.Begin();
                try { await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false); }
                finally { state.End(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* pipe closed */ }
        catch (ObjectDisposedException) { }
    }

    private static async Task Pump(StreamReader reader, bool isError, IProgress<ProcessLine>? lines, PumpState state, CancellationToken ct)
    {
        try
        {
            string? text;
            while ((text = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                state.Begin();
                try { lines?.Report(new ProcessLine(text, isError)); }
                finally { state.End(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* pipe closed */ }
    }
}

/// <summary>Quoting a value for the shell <see cref="ProcessRunner"/> uses on this platform.</summary>
public static class ShellQuote
{
    /// <summary>
    /// One shell word that expands to exactly <paramref name="value"/>: single quotes for sh (an
    /// embedded quote closed, escaped and reopened), double quotes for cmd (embedded quotes doubled).
    /// </summary>
    public static string ForArgument(string value, bool windows)
    {
        if (windows) return "\"" + value.Replace("\"", "\"\"") + "\"";
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    public static string ForArgument(string value) => ForArgument(value, OperatingSystem.IsWindows());
}
