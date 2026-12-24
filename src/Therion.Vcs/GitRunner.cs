// Runs git for ThIDE. Every run goes through here, so the rules hold for all of them:
//  - an argument array, never a shell, and the git found by the tool locator, by full path;
//  - `git -C <folder>`, and only in a folder the user has allowed git in: a repository's own
//    .git/config can name programs git then runs (fsmonitor, filters, sshCommand, hooks), so no git
//    process starts in a folder until git is allowed there;
//  - an environment that never waits on a terminal and refuses the ext:: and fd:: transports;
//  - background runs (status) take no optional locks, so they never fight the user's own git over
//    index.lock;
//  - one command per folder at a time, and status requests that arrive while one runs are folded
//    into a single next run;
//  - on Windows, `-c core.longpaths=true`: without it git skips files whose path is longer than 260
//    characters (status and add -A leave them out without failing, a clone's checkout fails);
//  - machine-readable output only; git's stderr is passed on to the user as it is, never parsed.

using System.Collections.Concurrent;
using System.Text;
using Therion.Build.Automation;

namespace Therion.Vcs;

/// <summary>The result of one git run.</summary>
public sealed record GitResult(int ExitCode, byte[] Output, string Error, bool TimedOut = false, bool Cancelled = false, string? StartError = null)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !Cancelled && StartError is null && !CheckoutIncomplete;

    /// <summary>The user cancelled a sign-in question (askpass) during this run.</summary>
    public bool SignInCancelled { get; init; }

    /// <summary>A run that may not ask (fetch on open) stopped where git or ssh wanted to ask.</summary>
    public bool SignInNeeded { get; init; }

    /// <summary>A clone that git reported as done left tracked files out of the working tree (on Windows,
    /// typically paths too long to write). The run counts as failed.</summary>
    public bool CheckoutIncomplete { get; init; }

    /// <summary>With <see cref="CheckoutIncomplete"/>: the tracked files the checkout left out (repository paths).</summary>
    public IReadOnlyList<string> MissingFiles { get; init; } = [];

    /// <summary>Git ran and said no (as opposed to not starting, timing out or being cancelled).</summary>
    public bool Refused => ExitCode != 0 && !TimedOut && !Cancelled && StartError is null;

    public string OutputText => Encoding.UTF8.GetString(Output);

    /// <summary>What to show the user when the run failed: git's own words, or why it did not run.</summary>
    public string Message => StartError
        ?? (TimedOut ? "git did not finish in time." : null)
        ?? (Cancelled ? "Cancelled." : null)
        ?? Error.Trim();
}

/// <summary>Starts one process; the seam a test replaces to see what would run.</summary>
public interface IGitProcessStarter
{
    Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct);

    /// <summary>As <see cref="StartAsync(ProcessSpec, CancellationToken)"/>, reporting each line git
    /// writes to standard error (its progress) as it comes.</summary>
    Task<GitResult> StartAsync(ProcessSpec spec, IProgress<string>? errorLines, CancellationToken ct) => StartAsync(spec, ct);
}

/// <summary>Starts git through <see cref="ProcessRunner"/>.</summary>
public sealed class ProcessRunnerGitStarter : IGitProcessStarter
{
    public static ProcessRunnerGitStarter Instance { get; } = new();

    public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct) => StartAsync(spec, null, ct);

    public async Task<GitResult> StartAsync(ProcessSpec spec, IProgress<string>? errorLines, CancellationToken ct)
    {
        using var stdout = new MemoryStream();
        var stderr = new StringBuilder();
        var outcome = await ProcessRunner.RunToStreamAsync(spec, stdout,
            new SyncProgress<ProcessLine>(l => { stderr.AppendLine(l.Text); errorLines?.Report(l.Text); }), ct).ConfigureAwait(false);
        return new GitResult(outcome.ExitCode, stdout.ToArray(), stderr.ToString(), outcome.TimedOut, outcome.Cancelled, outcome.StartError);
    }
}

/// <summary>Git was asked to run in a folder the user has not allowed it in. Nothing was started.</summary>
public sealed class GitNotAllowedException(string folder)
    : InvalidOperationException($"Git is not allowed in '{folder}'.")
{
    public string Folder { get; } = folder;
}

public sealed class GitRunner
{
    /// <summary>The limit for commands that work on the local repository only.</summary>
    public static readonly TimeSpan LocalTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Transports git may use. <c>ext::</c> (runs a command) and <c>fd::</c> are left out.</summary>
    public const string AllowedProtocols = "https:http:ssh:git:file";

    private readonly Func<string, bool> _isAllowed;
    private readonly IGitProcessStarter _starter;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(PathKeyComparer);
    private readonly object _statusGate = new();
    private readonly Dictionary<(string, bool), StatusSlot> _status = new();

    private static StringComparer PathKeyComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <param name="gitPath">The git program, by full path (from the tool locator).</param>
    /// <param name="isAllowed">Whether git may run in a folder (full path). Asked before every run.</param>
    /// <param name="starter">Starts the process (default: <see cref="ProcessRunner"/>).</param>
    public GitRunner(string gitPath, Func<string, bool> isAllowed, IGitProcessStarter? starter = null)
    {
        GitPath = gitPath;
        _isAllowed = isAllowed;
        _starter = starter ?? ProcessRunnerGitStarter.Instance;
    }

    public string GitPath { get; }

    /// <summary>
    /// Where git's and ssh's questions go (user name, token, passphrase, host key). Null: nowhere, so
    /// a run that needs to ask fails cleanly instead of waiting.
    /// </summary>
    public AskpassSetup? Askpass { get; set; }

    /// <summary>Where every run is recorded (the Git log panel); null: nowhere.</summary>
    public GitCommandLog? Log { get; set; }

    /// <summary>The arguments that let git work with paths longer than 260 characters on Windows.</summary>
    internal static readonly string[] LongPathArgs = ["-c", "core.longpaths=true"];

    /// <summary>Every run gets <see cref="LongPathArgs"/> (default: on Windows, where git needs them).</summary>
    public bool LongPaths { get; init; } = OperatingSystem.IsWindows();

    /// <summary>Variables added to every run (tests point git at an empty global configuration).</summary>
    public IReadOnlyDictionary<string, string>? ExtraEnvironment { get; init; }

    /// <summary>The environment every git run gets, on top of ThIDE's own.</summary>
    public static IReadOnlyDictionary<string, string> Environment(bool background)
    {
        var env = new Dictionary<string, string>
        {
            // Never wait for an answer on a terminal nobody sees.
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_ALLOW_PROTOCOL"] = AllowedProtocols,
        };
        if (background) env["GIT_OPTIONAL_LOCKS"] = "0";
        return env;
    }

    /// <summary>The environment of one run: <see cref="Environment(bool)"/>, the askpass bridge when the
    /// run may ask the user something, and <see cref="ExtraEnvironment"/>.</summary>
    internal Dictionary<string, string> EnvironmentFor(GitRunOptions options)
    {
        var env = new Dictionary<string, string>(Environment(options.Background));
        if (Askpass is { } askpass)
            foreach (var (k, v) in askpass.Server.Environment(askpass.HelperPath, options.Interactive)) env[k] = v;
        // Git Credential Manager: no browser or dialog for a run nobody asked for.
        if (!options.Interactive) env["GCM_INTERACTIVE"] = "never";
        if (ExtraEnvironment is { } extra)
            foreach (var (k, v) in extra) env[k] = v;
        return env;
    }

    /// <summary>The process a run starts: <c>git -C &lt;folder&gt; [--no-optional-locks] &lt;args&gt;</c>.</summary>
    public ProcessSpec BuildSpec(string folder, IReadOnlyList<string> args, bool background, TimeSpan? timeout = null) =>
        BuildSpec(folder, args, new GitRunOptions { Background = background, Timeout = timeout });

    internal ProcessSpec BuildSpec(string folder, IReadOnlyList<string> args, GitRunOptions options)
    {
        var all = new List<string>(args.Count + 5) { "-C", folder };
        if (LongPaths) all.AddRange(LongPathArgs);
        if (options.Background) all.Add("--no-optional-locks");
        all.AddRange(args);
        return new ProcessSpec(GitPath, all, WorkingDirectory: folder, Environment: EnvironmentFor(options),
            Timeout: options.Timeout ?? (options.Network ? null : LocalTimeout));
    }

    /// <summary>
    /// Runs git in <paramref name="folder"/>, after any other command there has finished.
    /// </summary>
    /// <exception cref="GitNotAllowedException">Git is not allowed in <paramref name="folder"/>; nothing was started.</exception>
    public Task<GitResult> RunAsync(string folder, IReadOnlyList<string> args, bool background = false, CancellationToken ct = default) =>
        RunAsync(folder, args, new GitRunOptions { Background = background }, ct);

    /// <inheritdoc cref="RunAsync(string, IReadOnlyList{string}, bool, CancellationToken)"/>
    public async Task<GitResult> RunAsync(string folder, IReadOnlyList<string> args, GitRunOptions options, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(folder);
        if (!_isAllowed(full)) throw new GitNotAllowedException(full);
        var gate = _locks.GetOrAdd(full, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Asked again: the answer may have been withdrawn while this run waited its turn.
            if (!_isAllowed(full)) throw new GitNotAllowedException(full);
            return await StartAsync(BuildSpec(full, args, options), options, ct).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Runs git outside any repository: for <c>clone</c>, <c>init</c> of a new folder and the user's
    /// global configuration. It starts in an empty folder of its own, and git is told not to look
    /// for a repository above it, so no repository's configuration is read.
    /// </summary>
    public Task<GitResult> RunOutsideRepositoryAsync(IReadOnlyList<string> args, GitRunOptions options, CancellationToken ct = default)
    {
        var neutral = NeutralDirectory();
        var spec = new ProcessSpec(GitPath, OutsideArgs(args), WorkingDirectory: neutral, Environment: OutsideEnvironment(options, neutral),
            Timeout: options.Timeout ?? (options.Network ? null : LocalTimeout));
        return StartAsync(spec, options, ct);
    }

    /// <summary>
    /// Runs a local git command that reads <paramref name="input"/> on its standard input (<c>git credential</c>),
    /// in <paramref name="folder"/> (git must be allowed there) or, when null, outside any repository.
    /// The input is never recorded in the log.
    /// </summary>
    public Task<GitResult> RunWithInputAsync(string? folder, IReadOnlyList<string> args, string input, CancellationToken ct = default) =>
        RunWithInputAsync(folder, args, input, new GitRunOptions { Interactive = false }, ct);

    /// <inheritdoc cref="RunWithInputAsync(string, IReadOnlyList{string}, string, CancellationToken)"/>
    public async Task<GitResult> RunWithInputAsync(string? folder, IReadOnlyList<string> args, string input, GitRunOptions options, CancellationToken ct = default)
    {
        if (folder is null)
        {
            var neutral = NeutralDirectory();
            var spec = new ProcessSpec(GitPath, OutsideArgs(args), WorkingDirectory: neutral, Environment: OutsideEnvironment(options, neutral),
                Timeout: options.Timeout ?? LocalTimeout) { StandardInput = input };
            return await StartAsync(spec, options, ct).ConfigureAwait(false);
        }
        var full = Path.GetFullPath(folder);
        if (!_isAllowed(full)) throw new GitNotAllowedException(full);
        var gate = _locks.GetOrAdd(full, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_isAllowed(full)) throw new GitNotAllowedException(full);
            return await StartAsync(BuildSpec(full, args, options) with { StandardInput = input }, options, ct).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private IReadOnlyList<string> OutsideArgs(IReadOnlyList<string> args) => LongPaths ? [.. LongPathArgs, .. args] : args;

    private Dictionary<string, string> OutsideEnvironment(GitRunOptions options, string neutral)
    {
        var env = EnvironmentFor(options);
        env["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(neutral) ?? neutral;
        return env;
    }

    private static string NeutralDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thide-git-neutral");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private async Task<GitResult> StartAsync(ProcessSpec spec, GitRunOptions options, CancellationToken ct)
    {
        var cancelsBefore = Askpass?.Server.CancelCount ?? 0;
        var quietBefore = Askpass?.Server.QuietCount ?? 0;
        IProgress<string>? lines = options.Progress is { } progress
            ? new SyncProgress<string>(line => { if (GitProgress.TryParse(line) is { } p) progress.Report(p); })
            : null;
        var session = options.Interactive ? Askpass?.Session : null;
        session?.RunStarting();
        var started = DateTimeOffset.Now;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        GitResult result;
        try { result = await _starter.StartAsync(spec, lines, ct).ConfigureAwait(false); }
        catch
        {
            session?.RunEnded(false);
            throw;
        }
        if (options.Network) result = result with { Error = GitProgress.StripProgress(result.Error) };
        if (Askpass is { } askpass && askpass.Server.CancelCount != cancelsBefore) result = result with { SignInCancelled = true };
        if (Askpass is { } quiet && quiet.Server.QuietCount != quietBefore) result = result with { SignInNeeded = true };
        Record(spec, result, started, clock.Elapsed, options.Background, session);
        session?.RunEnded(result.Succeeded);
        return result;
    }

    private void Record(ProcessSpec spec, GitResult result, DateTimeOffset started, TimeSpan elapsed, bool background, AskpassSession? session)
    {
        if (Log is not { } log) return;
        var args = spec.Args;
        var folder = spec.WorkingDirectory ?? "";
        if (args.Count >= 2 && args[0] == "-C") { folder = args[1]; args = args.Skip(2).ToList(); }
        // The long-path setting is on every run: the log shows the command as the user would type it.
        if (args.Count >= 2 && args[0] == LongPathArgs[0] && args[1] == LongPathArgs[1]) args = args.Skip(2).ToList();
        var secrets = new List<string>();
        if (Askpass is { } a) { secrets.Add(a.Server.Token); secrets.Add(a.Server.QuietToken); }
        if ((session ?? Askpass?.Session) is { } s) secrets.AddRange(s.KnownSecrets());
        try { log.Add(started, folder, args, result, elapsed, background, secrets); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* the log is never a reason for a run to fail */ }
    }

    /// <summary>Finds the repository <paramref name="folder"/> belongs to.</summary>
    /// <returns>The repository, or null with git's message when git found none or failed.</returns>
    public async Task<(GitRepository? Repository, string? Error)> DiscoverAsync(string folder, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(folder);
        var result = await RunAsync(full, GitRepository.RevParseArgs, background: true, ct).ConfigureAwait(false);
        if (!result.Succeeded) return (null, result.Message);
        var repo = GitRepository.Parse(result.Output, full);
        return repo is null ? (null, "git rev-parse gave no repository paths.") : (repo, null);
    }

    /// <summary>
    /// The repository's status. While a status runs for this repository, further requests wait for
    /// one more run that starts after it (never for the one already under way, which may predate
    /// their change); any number of them share that run.
    /// </summary>
    /// <param name="includeIgnored">Also list ignored files (a wholly ignored folder as one entry).</param>
    /// <param name="refreshIndex">Run once with git's optional locks, so git may write back the index it
    /// refreshed. Background runs never do, and after many files were touched without changing (a
    /// checkout, a copy that kept the content) each of them re-reads those files until one does. A
    /// request that asks for it makes the run it joins do it.</param>
    public Task<RepoStatus> StatusAsync(GitRepository repo, bool includeIgnored = true, bool refreshIndex = false, CancellationToken ct = default)
    {
        var key = (repo.Folder, includeIgnored);
        TaskCompletionSource<RepoStatus> tcs;
        lock (_statusGate)
        {
            if (!_status.TryGetValue(key, out var slot)) _status[key] = slot = new StatusSlot();
            if (slot.Running is null)
            {
                tcs = slot.Running = NewSource();
                slot.RunningRefresh = refreshIndex || slot.RefreshNext;
                slot.RefreshNext = false;
                _ = StatusLoopAsync(repo, includeIgnored, slot);
            }
            else
            {
                tcs = slot.Queued ??= NewSource();
                if (refreshIndex) slot.RefreshNext = true;
            }
        }
        return ct.CanBeCanceled ? tcs.Task.WaitAsync(ct) : tcs.Task;
    }

    /// <summary>A background status slower than this makes the next run refresh the index.</summary>
    public static readonly TimeSpan SlowStatus = TimeSpan.FromMilliseconds(300);

    private static TaskCompletionSource<RepoStatus> NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class StatusSlot
    {
        public TaskCompletionSource<RepoStatus>? Running;
        public bool RunningRefresh;
        public TaskCompletionSource<RepoStatus>? Queued;
        public bool RefreshNext;
    }

    private async Task StatusLoopAsync(GitRepository repo, bool includeIgnored, StatusSlot slot)
    {
        await Task.Yield();   // never run git under the caller's lock
        while (true)
        {
            TaskCompletionSource<RepoStatus> current;
            bool refresh;
            lock (_statusGate) { current = slot.Running!; refresh = slot.RunningRefresh; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { current.TrySetResult(await StatusOnceAsync(repo, includeIgnored, refresh).ConfigureAwait(false)); }
            catch (Exception ex) { current.TrySetException(ex); }
            lock (_statusGate)
            {
                if (!refresh && clock.Elapsed > SlowStatus) slot.RefreshNext = true;
                slot.Running = slot.Queued;
                slot.Queued = null;
                if (slot.Running is null) return;
                slot.RunningRefresh = slot.RefreshNext;
                slot.RefreshNext = false;
            }
        }
    }

    /// <summary>The arguments of one status run.</summary>
    internal static string[] StatusArgs(bool includeIgnored) => includeIgnored
        ? ["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all", "--ignored=matching"]
        : ["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all"];

    private async Task<RepoStatus> StatusOnceAsync(GitRepository repo, bool includeIgnored, bool refreshIndex)
    {
        var result = await RunAsync(repo.Folder, StatusArgs(includeIgnored), background: !refreshIndex).ConfigureAwait(false);
        if (!result.Succeeded) throw new GitCommandException(result);
        return GitStatusParser.Parse(result.Output) with { Operation = repo.DetectOperation() };
    }

    /// <summary>
    /// The bytes of <paramref name="gitPath"/> (repository-relative, <c>/</c>-separated) as of the last
    /// commit, as checkout would write them (line endings converted the way git converts them; see
    /// <see cref="GitCheckoutContent"/>), for comparing with the working tree. A
    /// <see cref="GitResult.Refused"/> result means the last commit has no such file (or there is no
    /// commit yet).
    /// </summary>
    public Task<GitResult> ShowHeadAsync(GitRepository repo, string gitPath, CancellationToken ct = default) =>
        GitCheckoutContent.ReadAsync((args, c) => RunAsync(repo.Folder, args, background: true, c),
            repo.TopLevel, "HEAD:" + gitPath, gitPath, ["show", "--no-textconv", "HEAD:" + gitPath], ct);
}

/// <summary>A git command failed; <see cref="Result"/> holds what git said.</summary>
public sealed class GitCommandException(GitResult result) : Exception(result.Message)
{
    public GitResult Result { get; } = result;
}
