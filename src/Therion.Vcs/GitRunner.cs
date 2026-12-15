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
//  - machine-readable output only; git's stderr is passed on to the user as it is, never parsed.

using System.Collections.Concurrent;
using System.Text;
using Therion.Build.Automation;

namespace Therion.Vcs;

/// <summary>The result of one git run.</summary>
public sealed record GitResult(int ExitCode, byte[] Output, string Error, bool TimedOut = false, bool Cancelled = false, string? StartError = null)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !Cancelled && StartError is null;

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
}

/// <summary>Starts git through <see cref="ProcessRunner"/>.</summary>
public sealed class ProcessRunnerGitStarter : IGitProcessStarter
{
    public static ProcessRunnerGitStarter Instance { get; } = new();

    public async Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct)
    {
        using var stdout = new MemoryStream();
        var stderr = new StringBuilder();
        var outcome = await ProcessRunner.RunToStreamAsync(spec, stdout,
            new SyncProgress<ProcessLine>(l => stderr.AppendLine(l.Text)), ct).ConfigureAwait(false);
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

    /// <summary>The process a run starts: <c>git -C &lt;folder&gt; [--no-optional-locks] &lt;args&gt;</c>.</summary>
    public ProcessSpec BuildSpec(string folder, IReadOnlyList<string> args, bool background, TimeSpan? timeout = null)
    {
        var all = new List<string>(args.Count + 3) { "-C", folder };
        if (background) all.Add("--no-optional-locks");
        all.AddRange(args);
        return new ProcessSpec(GitPath, all, WorkingDirectory: folder, Environment: Environment(background), Timeout: timeout ?? LocalTimeout);
    }

    /// <summary>
    /// Runs git in <paramref name="folder"/>, after any other command there has finished.
    /// </summary>
    /// <exception cref="GitNotAllowedException">Git is not allowed in <paramref name="folder"/>; nothing was started.</exception>
    public async Task<GitResult> RunAsync(string folder, IReadOnlyList<string> args, bool background = false, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(folder);
        if (!_isAllowed(full)) throw new GitNotAllowedException(full);
        var gate = _locks.GetOrAdd(full, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Asked again: the answer may have been withdrawn while this run waited its turn.
            if (!_isAllowed(full)) throw new GitNotAllowedException(full);
            return await _starter.StartAsync(BuildSpec(full, args, background), ct).ConfigureAwait(false);
        }
        finally { gate.Release(); }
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
    /// commit, without text conversion. A <see cref="GitResult.Refused"/> result means the last commit
    /// has no such file (or there is no commit yet).
    /// </summary>
    public Task<GitResult> ShowHeadAsync(GitRepository repo, string gitPath, CancellationToken ct = default) =>
        RunAsync(repo.Folder, ["show", "--no-textconv", "HEAD:" + gitPath], background: true, ct);
}

/// <summary>A git command failed; <see cref="Result"/> holds what git said.</summary>
public sealed class GitCommandException(GitResult result) : Exception(result.Message)
{
    public GitResult Result { get; } = result;
}
