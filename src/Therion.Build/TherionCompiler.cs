// Implementation Plan �9bis.2 � Therion process runner.
// Decision #27: one compile at a time per workspace (gate at workspace level,
// not here). This class is reentrant-safe but does not enforce concurrency.

using System.Collections.Immutable;
using System.Diagnostics;
using System.Threading.Channels;
using Therion.Core;
using Therion.Processing.Abstractions;

namespace Therion.Build;

/// <summary>
/// How <see cref="TherionCompiler"/> runs Therion. The defaults reproduce a plain
/// <c>therion &lt;entry&gt;</c> started in the entry file's directory.
/// </summary>
public sealed record TherionCompileOptions
{
    public static TherionCompileOptions Default { get; } = new();

    /// <summary>
    /// Passed as <c>-l &lt;path&gt;</c> so the log goes to a known file. A relative path is resolved
    /// against the entry file's directory (the working directory). Null leaves Therion's default,
    /// <c>therion.log</c> in the working directory.
    /// </summary>
    public string? LogFile { get; init; }

    /// <summary>Passes <c>-q</c>: Therion prints less to stdout (its TeX/MetaPost children are not silenced).</summary>
    public bool Quiet { get; init; }

    /// <summary>
    /// A last say over the process before it starts: receives the fully built start info (Therion's
    /// path as <c>FileName</c>, its arguments in <c>ArgumentList</c>, the working directory, the
    /// stream redirections) and returns the one to start — for example a sandbox launcher as
    /// <c>FileName</c> with Therion's command after its own arguments, limits applied by a wrapper
    /// command, or <c>TMPDIR</c> pointed into the project. Keep the redirections: output is read
    /// from stdout/stderr and stdin is closed at once. Artefacts are still collected from the entry
    /// file's directory on this side.
    /// </summary>
    public Func<ProcessStartInfo, ProcessStartInfo>? ConfigureProcess { get; init; }
}

public sealed class TherionCompiler : ITherionCompiler
{
    /// <summary>The log file Therion writes in its working directory when no <c>-l</c> is given.</summary>
    public const string DefaultLogFileName = "therion.log";

    private readonly IExternalToolLocator _locator;
    private readonly ITherionOutputParser _outputParser;
    private readonly IOutputArtifactCollector _artifacts;
    private readonly TherionCompileOptions _defaults;

    public TherionCompiler(
        IExternalToolLocator locator,
        ITherionOutputParser? outputParser = null,
        IOutputArtifactCollector? artifacts = null,
        TherionCompileOptions? defaults = null)
    {
        _locator = locator;
        _outputParser = outputParser ?? new HeuristicTherionOutputParser();
        _artifacts = artifacts ?? new OutputArtifactCollector();
        _defaults = defaults ?? TherionCompileOptions.Default;
    }

    /// <summary>Compiles with the options given to the constructor (or the defaults).</summary>
    public ValueTask<CompileResult> CompileAsync(
        string entryPointPath,
        IProgress<CompilerOutputLine>? progress = null,
        CancellationToken cancellationToken = default)
        => CompileAsync(entryPointPath, _defaults, progress, cancellationToken);

    /// <summary>
    /// Compiles <paramref name="entryPointPath"/> (resolved to a full path; Therion runs in its
    /// directory) with <paramref name="options"/>. Cancelling kills the process tree and throws.
    /// The result's <see cref="CompileResult.LogPath"/> names the log when one was written.
    /// </summary>
    public async ValueTask<CompileResult> CompileAsync(
        string entryPointPath,
        TherionCompileOptions options,
        IProgress<CompilerOutputLine>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var diags = ImmutableArray.CreateBuilder<Diagnostic>();
        var tool = await _locator.FindAsync(ExternalToolLocator.Therion, cancellationToken).ConfigureAwait(false);
        if (tool is null)
        {
            diags.Add(Diagnostic.Create(
                "TH_BUILD_001",
                DiagnosticSeverity.Error,
                "Therion executable not found. Configure ExternalTools.TherionPath or install Therion.",
                SourceSpan.None));
            return new CompileResult(-1, diags.ToImmutable(), ImmutableArray<OutputArtifact>.Empty);
        }

        // A relative entry would be resolved twice — once here for the working directory and again
        // by Therion inside it — so Therion gets the full path.
        var entryFull = Path.GetFullPath(entryPointPath);
        var workDir = Path.GetDirectoryName(entryFull)!;
        var logPath = Path.GetFullPath(Path.Combine(workDir, options.LogFile ?? DefaultLogFileName));
        var startedAt = DateTimeOffset.UtcNow;
        var logBefore = LogState.Of(logPath);

        var psi = new ProcessStartInfo
        {
            FileName = tool.Path,
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // We own stdin so we can close it: Therion (notably the Windows build) ends an errored
            // run with a "Press ENTER to exit!" prompt and blocks on a stdin read. With no console
            // attached that read would never return, so therion.exe never exits and WaitForExitAsync
            // would hang forever, leaving the app stuck "Compiling…". Closing stdin makes that read
            // hit EOF immediately so the process terminates and we detect it (#3).
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (options.Quiet) psi.ArgumentList.Add("-q");
        if (options.LogFile is not null) { psi.ArgumentList.Add("-l"); psi.ArgumentList.Add(logPath); }
        psi.ArgumentList.Add(entryFull);
        if (options.ConfigureProcess is { } configure)
            psi = configure(psi) ?? throw new InvalidOperationException("ConfigureProcess returned no start info.");

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var diagLock = new object();
        var notes = new RunNotes();

        try
        {
            if (!proc.Start())
            {
                diags.Add(Diagnostic.Create(
                    "TH_BUILD_002",
                    DiagnosticSeverity.Error,
                    "Failed to start Therion process.",
                    SourceSpan.None));
                return new CompileResult(-1, diags.ToImmutable(), ImmutableArray<OutputArtifact>.Empty);
            }

            // Signal EOF on stdin right away so any interactive pause ("Press ENTER to exit!")
            // returns instead of blocking. Therion reads its input from files, never stdin.
            try { proc.StandardInput.Close(); } catch { /* stdin already gone — fine */ }

            // Drain stdout/stderr on tasks we own. Process.WaitForExitAsync would otherwise wait
            // for the redirected pipes to reach EOF as well — but Therion shells out to child
            // processes (metapost / tex) that inherit those pipes and can keep them open AFTER
            // therion.exe itself has exited. That EOF may never arrive, so the build would appear
            // to run forever (button kept flashing, spinner stuck). Owning the readers lets us
            // bound how long we wait for them once the process is gone (#3).
            var outTask = PumpAsync(proc.StandardOutput, isStderr: false, progress, diags, diagLock, notes, workDir, cancellationToken);
            var errTask = PumpAsync(proc.StandardError, isStderr: true, progress, diags, diagLock, notes, workDir, cancellationToken);

            using (cancellationToken.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } }))
            {
                await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }

            // therion.exe has exited — flush whatever the readers have buffered, but never block on
            // a leaked child-held pipe handle: cap the post-exit drain so the build always finishes.
            try
            {
                await Task.WhenAll(outTask, errTask)
                    .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) { /* a child still holds the pipe; proceed with what we have */ }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            diags.Add(Diagnostic.Create(
                "TH_BUILD_003",
                DiagnosticSeverity.Error,
                $"Therion compile failed: {ex.Message}",
                SourceSpan.None));
        }

        var exitCode = SafeExitCode(proc);
        if (exitCode != 0 && OlderThanTarget(tool.Version) is { } installed)
            diags.Add(OlderTherionDiagnostic(installed));
        if (notes.RemovedInitCommand is { } removed)
            diags.Add(Diagnostic.Create(
                RemovedInitCommandCode,
                DiagnosticSeverity.Warning,
                $"Therion 6.4.1 no longer knows the initialization command '{removed}': it reads images itself " +
                "now, without ImageMagick's convert and identify. Delete that line from therion.ini.",
                SourceSpan.None));

        var artifacts = _artifacts.Collect(workDir, since: startedAt);
        return new CompileResult(exitCode, diags.ToImmutable(), artifacts)
        {
            LogPath = LogState.Of(logPath).WrittenOver(logBefore) ? logPath : null,
        };
    }

    /// <summary>Reads a redirected stream line-by-line until EOF, forwarding each line.</summary>
    private async Task PumpAsync(
        StreamReader reader, bool isStderr,
        IProgress<CompilerOutputLine>? progress,
        ImmutableArray<Diagnostic>.Builder diags, object diagLock, RunNotes notes,
        string workDir, CancellationToken cancellationToken)
    {
        try
        {
            string? text;
            while ((text = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
            {
                Forward(text, isStderr, progress, diags, diagLock, workDir);
                if (RemovedInitCommandRx.Match(text) is { Success: true } m)
                    notes.RemovedInitCommand = m.Groups["cmd"].Value;
            }
        }
        catch (OperationCanceledException) { /* build cancelled — stop reading */ }
        catch (Exception) { /* pipe closed / process gone — stop reading */ }
    }

    /// <summary>Code of the note added to a failed build run by a Therion older than the one ThIDE targets.</summary>
    public const string OlderTherionCode = "TH_BUILD_004";

    /// <summary>
    /// The installed Therion's version when it is older than <see cref="TherionSyntaxVersion.Default"/>
    /// (the release whose syntax ThIDE accepts), else null — also when the version is unknown.
    /// </summary>
    public static Version? OlderThanTarget(string? installedVersion)
    {
        if (ParseVersion(installedVersion) is not { } installed) return null;
        var t = TherionSyntaxVersion.Default;
        return installed < new Version(t.Major, t.Minor, t.Patch) ? installed : null;
    }

    /// <summary>The release in Therion's own version text, or null: "6.4.0", "6.4.0-12-gabc",
    /// "6.4.0 (2026-05-07)" are all 6.4.0.</summary>
    internal static Version? ParseVersion(string? text)
    {
        if (text is null) return null;
        var m = System.Text.RegularExpressions.Regex.Match(text, @"^\s*v?(\d+)\.(\d+)(?:\.(\d+))?");
        return m.Success
            ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0)
            : null;
    }

    // A failed run by an older Therion may have stopped on syntax that only the targeted release
    // knows (6.4.1: "flags artificial"). Projects written for the older release still compile with
    // the newer one, so the advice is to upgrade, never to hold ThIDE back.
    private static Diagnostic OlderTherionDiagnostic(Version installed)
    {
        var t = TherionSyntaxVersion.Default;
        var target = $"{t.Major}.{t.Minor}.{t.Patch}";
        return Diagnostic.Create(
            OlderTherionCode,
            DiagnosticSeverity.Warning,
            $"The installed Therion is {installed}, older than {target}, the release ThIDE follows. " +
            $"If an error names a command, option or flag Therion does not know (for example " +
            $"'flags artificial', new in 6.4.1), install Therion {target} or newer from https://therion.speleo.sk.",
            SourceSpan.None);
    }

    /// <summary>Code of the note added when therion.ini still names an initialization command Therion dropped.</summary>
    public const string RemovedInitCommandCode = "TH_BUILD_005";

    // Therion 6.4.1 dropped convert-path / identify-path (ImageMagick is now a library), and an
    // initialization file that still sets one stops every run: "therion.ini [3] -- invalid
    // initialization command -- convert-path".
    private static readonly System.Text.RegularExpressions.Regex RemovedInitCommandRx = new(
        @"invalid initialization command -- (?<cmd>convert-path|identify-path)\b",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private sealed class RunNotes
    {
        public volatile string? RemovedInitCommand;
    }

    /// <summary>ExitCode is only valid once the process has exited; fall back to -1 if not.</summary>
    private static int SafeExitCode(Process proc)
    {
        try { return proc.HasExited ? proc.ExitCode : -1; }
        catch { return -1; }
    }

    private void Forward(
        string? text, bool isStderr,
        IProgress<CompilerOutputLine>? progress,
        ImmutableArray<Diagnostic>.Builder diags, object diagLock, string workDir)
    {
        if (text is null) return;
        var line = _outputParser.Classify(text, isStderr);
        progress?.Report(line);
        if (line.Severity >= DiagnosticSeverity.Warning && line.Span is { } span)
        {
            // Therion echoes the path as written in the config, relative to its working directory.
            if (span.FilePath.Length > 0 && !Path.IsPathRooted(span.FilePath))
                span = span with { FilePath = Path.GetFullPath(Path.Combine(workDir, span.FilePath)) };
            lock (diagLock)
                diags.Add(Diagnostic.Create(
                    "TH_BUILD_OUT",
                    line.Severity,
                    line.Text,
                    span));
        }
    }

    // Whether the run wrote the log is told by comparing the file with what was there before the
    // start, not by comparing its time with the start time: on a file system with coarse
    // timestamps (one or two seconds) a fresh log can carry a time before the start, and a
    // leftover log from a run a moment earlier can carry one after it.
    private readonly record struct LogState(bool Exists, long Length, DateTime WrittenUtc)
    {
        public static LogState Of(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? new LogState(true, info.Length, info.LastWriteTimeUtc) : default;
            }
            catch { return default; }
        }

        public bool WrittenOver(LogState before) =>
            Exists && (!before.Exists || Length != before.Length || WrittenUtc != before.WrittenUtc);
    }
}
