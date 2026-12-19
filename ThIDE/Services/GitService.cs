// Git awareness for the open workspace (read-only): which repository the workspace root belongs to,
// and that repository's status, kept fresh. The status is refreshed when files under the root change,
// when git's own files change (HEAD, index, refs, FETCH_HEAD, MERGE_HEAD), and when the window
// regains focus; requests are debounced, and the runner folds overlapping ones into one run.
//
// No git process starts in a folder until the user has allowed git there (IGitPermission): until
// then the only check is a file lookup for a .git above the root, which decides whether there is
// anything to offer ("Allow git here").

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using Therion.Workspace;
using Therion.Workspace.Editing;

namespace ThIDE.Services;

public enum GitRepoState
{
    /// <summary>No workspace, or no repository at or above it: nothing git-related is shown.</summary>
    None,
    /// <summary>A repository is there, but git has not been allowed in this folder.</summary>
    NotAllowed,
    /// <summary>Git is allowed but the git program was not found.</summary>
    GitMissing,
    /// <summary>The git found is older than <see cref="GitVersion.Minimum"/>.</summary>
    GitTooOld,
    /// <summary>The status is known.</summary>
    Ready,
    /// <summary>Git ran and failed (its message is in <see cref="GitSnapshot.Message"/>).</summary>
    Error,
}

/// <summary>What ThIDE knows about the workspace's repository at one moment.</summary>
/// <param name="Root">The workspace root (the folder ThIDE opened).</param>
public sealed record GitSnapshot(
    GitRepoState State,
    string? Root,
    GitRepository? Repository,
    RepoStatus Status,
    GitStatusIndex Index,
    string? Message = null,
    string? GitVersionText = null)
{
    public static GitSnapshot Nothing { get; } = new(GitRepoState.None, null, null, RepoStatus.Empty, GitStatusIndex.Empty);

    /// <summary>The conflict marker size of each file in conflict whose <c>conflict-marker-size</c>
    /// attribute is not git's default, by repository path.</summary>
    public IReadOnlyDictionary<string, int> MarkerSizes { get; init; } = new Dictionary<string, int>();

    /// <summary>Length and write time of each file in conflict, by repository path (missing: length -1):
    /// editing out the markers leaves the status as it was, and this tells the two states apart.</summary>
    public IReadOnlyDictionary<string, (long Length, DateTime WriteTimeUtc)> ConflictStamps { get; init; } =
        new Dictionary<string, (long, DateTime)>();

    /// <summary>The conflict marker size git uses for the file at <paramref name="fullPath"/>, when it is in conflict.</summary>
    public int MarkerSizeOf(string? fullPath)
    {
        if (MarkerSizes.Count == 0 || string.IsNullOrEmpty(fullPath) || State != GitRepoState.Ready) return ConflictMarkerScanner.MarkerSize;
        var rel = Index.Relative(Path.GetFullPath(fullPath));
        return !string.IsNullOrEmpty(rel) && MarkerSizes.TryGetValue(rel, out var n) ? n : ConflictMarkerScanner.MarkerSize;
    }
}

/// <summary>A file as of the last commit, decoded the way the editor decodes it.</summary>
/// <param name="Found">False when the last commit has no such file (it is new, or there is no commit yet).</param>
/// <param name="Error">Set when git could not be asked (not allowed, failed to start, timed out).</param>
public sealed record HeadVersion(bool Found, string Text, string? Error = null);

public interface IGitService
{
    GitSnapshot Current { get; }

    /// <summary>Raised after <see cref="Current"/> changes, on any thread.</summary>
    event EventHandler? Changed;

    /// <summary>Asks for a status refresh soon (debounced). <paramref name="refreshIndex"/> lets git
    /// write back the index it refreshed (on window focus).</summary>
    void RequestRefresh(bool refreshIndex = false);

    /// <summary>Refreshes now and returns the new snapshot.</summary>
    Task<GitSnapshot> RefreshAsync(bool refreshIndex = false);

    /// <summary>Allows git in the workspace root (the user said yes) and refreshes.</summary>
    Task AllowGitHereAsync();

    /// <summary>The file at <paramref name="fullPath"/> as of the last commit (for a renamed file, its old path).</summary>
    Task<HeadVersion> ReadHeadVersionAsync(string fullPath, CancellationToken ct = default);

    /// <summary>
    /// The runner for git commands that change things (commit, fetch, clone …), with the askpass
    /// bridge; null when git is missing or too old. It still runs only where git is allowed.
    /// </summary>
    Task<GitRunner?> GetRunnerAsync() => Task.FromResult<GitRunner?>(null);

    /// <summary>
    /// The file at repository path <paramref name="repoPath"/> as of commit <paramref name="rev"/>,
    /// decoded the way the editor decodes <paramref name="decodeAs"/> (its name and the bytes decide).
    /// </summary>
    Task<HeadVersion> ReadRevisionAsync(string rev, string repoPath, string decodeAs, CancellationToken ct = default) =>
        Task.FromResult(new HeadVersion(false, ""));
}

public sealed class GitService : IGitService, IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(400);

    private readonly IGitPermission _permission;
    private readonly IExternalToolLocator _locator;
    private readonly IGitProcessStarter? _starter;
    private readonly IAskpassBridge? _askpass;
    private readonly GitCommandLog? _commandLog;
    private readonly ILogService? _log;
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly Timer _debounce;
    private readonly object _gate = new();

    private string? _root;
    private ToolInfo? _tool;
    private bool _toolLooked;
    private GitRunner? _runner;
    private GitRepository? _repo;
    private DebouncedFileWatcher? _gitDirWatcher;
    private bool _pendingIndexRefresh;
    private GitSnapshot _current = GitSnapshot.Nothing;

    public GitService(IGitPermission permission, IExternalToolLocator locator, IWorkspaceSession? session = null,
        ILogService? log = null, IExternalToolPathOverrides? overrides = null, IAskpassBridge? askpass = null,
        GitCommandLog? commandLog = null)
        : this(permission, locator, session, log, overrides, starter: null, askpass, commandLog) { }

    /// <param name="starter">Starts git processes (tests pass a spy; default: the real process runner).</param>
    /// <param name="commandLog">Where every git run is recorded (the Git log panel).</param>
    internal GitService(IGitPermission permission, IExternalToolLocator locator, IWorkspaceSession? session,
        ILogService? log, IExternalToolPathOverrides? overrides, IGitProcessStarter? starter, IAskpassBridge? askpass = null,
        GitCommandLog? commandLog = null)
    {
        _permission = permission;
        _locator = locator;
        _starter = starter;
        _askpass = askpass;
        _commandLog = commandLog;
        _log = log;
        if (askpass is not null) askpass.CredentialInfo = ReadCredentialInfoAsync;
        _debounce = new Timer(_ => OnDebounceElapsed(), null, Timeout.Infinite, Timeout.Infinite);

        _permission.GitPermissionChanged += (_, _) => RequestRefresh();
        if (overrides is not null) overrides.OverridesChanged += (_, _) => { lock (_gate) { _toolLooked = false; _runner = null; } RequestRefresh(); };
        if (session is not null)
        {
            session.RootChanged += (_, _) => SetRoot(session.RootPath);
            session.FileSystemChanged += (_, _) => RequestRefresh();
            if (session.RootPath is { } r) SetRoot(r);
        }
    }

    public GitSnapshot Current { get { lock (_gate) return _current; } }

    public event EventHandler? Changed;

    /// <summary>Points the service at a new workspace root (null: none) and refreshes.</summary>
    public void SetRoot(string? root)
    {
        string? full = null;
        if (!string.IsNullOrEmpty(root))
            try { full = Path.GetFullPath(root); } catch { full = null; }
        lock (_gate)
        {
            if (FilePaths.Comparer.Equals(full ?? "", _root ?? "")) return;
            _root = full;
            _repo = null;
            _toolLooked = false;
            _runner = null;
        }
        StopWatchingGitDir();
        _ = RefreshAsync();
    }

    public void RequestRefresh(bool refreshIndex = false)
    {
        lock (_gate)
        {
            if (_root is null) return;
            _pendingIndexRefresh |= refreshIndex;
        }
        _debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
    }

    private void OnDebounceElapsed()
    {
        bool refreshIndex;
        lock (_gate) { refreshIndex = _pendingIndexRefresh; _pendingIndexRefresh = false; }
        _ = RefreshAsync(refreshIndex);
    }

    public async Task AllowGitHereAsync()
    {
        string? root;
        lock (_gate) root = _root;
        if (root is null) return;
        _permission.AllowGit(root);   // raises GitPermissionChanged → a debounced refresh as well
        await RefreshAsync().ConfigureAwait(false);
    }

    public async Task<GitSnapshot> RefreshAsync(bool refreshIndex = false)
    {
        await _refreshing.WaitAsync().ConfigureAwait(false);
        try
        {
            var next = await EvaluateAsync(refreshIndex).ConfigureAwait(false);
            // Most refreshes (a file saved, a watcher burst, a focus change) find the repository as it
            // was: keep the old snapshot and raise nothing, so the explorer badges, the status bar and
            // the Git panels do not rebuild for no change.
            lock (_gate)
            {
                if (SameState(_current, next)) return _current;
                _current = next;
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return next;
        }
        finally { _refreshing.Release(); }
    }

    /// <summary>True when two snapshots describe the same repository state (content, not identity).</summary>
    internal static bool SameState(GitSnapshot a, GitSnapshot b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.State != b.State || a.Root != b.Root || a.Message != b.Message || a.GitVersionText != b.GitVersionText) return false;
        if (!Equals(a.Repository, b.Repository)) return false;
        if (a.Status.Branch != b.Status.Branch || a.Status.Operation != b.Status.Operation) return false;
        if (!a.Status.Entries.SequenceEqual(b.Status.Entries)) return false;
        return SameEntries(a.MarkerSizes, b.MarkerSizes) && SameEntries(a.ConflictStamps, b.ConflictStamps);
    }

    private static bool SameEntries<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var w) || !EqualityComparer<T>.Default.Equals(v, w)) return false;
        return true;
    }

    private async Task<GitSnapshot> EvaluateAsync(bool refreshIndex)
    {
        string? root;
        lock (_gate) root = _root;
        GitSnapshot Snap(GitRepoState state, string? message = null, string? version = null) =>
            new(state, root, null, RepoStatus.Empty, GitStatusIndex.Empty, message, version);

        if (root is null || GitRepository.FindMarker(root) is null) return Snap(GitRepoState.None);
        if (!_permission.IsGitAllowed(root)) return Snap(GitRepoState.NotAllowed);

        var tool = await LocateGitAsync().ConfigureAwait(false);
        if (tool is null) return Snap(GitRepoState.GitMissing);
        if (!GitVersion.IsSupported(tool.Version)) return Snap(GitRepoState.GitTooOld, version: tool.Version);

        var runner = RunnerFor(tool);
        GitRepository? repo;
        lock (_gate) repo = _repo;

        try
        {
            if (repo is null)
            {
                var (found, error) = await runner.DiscoverAsync(root).ConfigureAwait(false);
                if (found is null) return Snap(GitRepoState.Error, error, tool.Version);
                repo = found;
                lock (_gate) { if (FilePaths.Comparer.Equals(_root ?? "", root)) _repo = repo; }
                WatchGitDir(repo);
            }
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var status = await runner.StatusAsync(repo, includeIgnored: true, refreshIndex).ConfigureAwait(false);
            ThIDE.Services.Performance.PerfProbe.Record(new("Git.Status", started, System.Diagnostics.Stopwatch.GetTimestamp() - started, false));
            return new GitSnapshot(GitRepoState.Ready, root, repo, status, new GitStatusIndex(repo.TopLevel, status), null, tool.Version)
            {
                MarkerSizes = await MarkerSizesAsync(runner, repo, status).ConfigureAwait(false),
                ConflictStamps = ConflictStampsOf(repo, status),
            };
        }
        catch (GitNotAllowedException)
        {
            return Snap(GitRepoState.NotAllowed);
        }
        catch (GitCommandException ex)
        {
            _log?.Warning("git: " + ex.Message);
            lock (_gate) _repo = null;   // rediscover next time: the repository may have moved
            return Snap(GitRepoState.Error, ex.Message, tool.Version);
        }
    }

    /// <summary>The files in conflict whose conflict markers are not git's default size (asked only while files are in conflict).</summary>
    private static async Task<IReadOnlyDictionary<string, int>> MarkerSizesAsync(GitRunner runner, GitRepository repo, RepoStatus status)
    {
        var conflicted = status.Entries.Where(e => e.State == GitFileState.Conflicted).Select(e => e.Path).ToList();
        if (conflicted.Count == 0) return new Dictionary<string, int>();
        var sizes = await GitAttributes.ConflictMarkerSizesAsync(runner, repo, conflicted).ConfigureAwait(false);
        return sizes.Where(kv => kv.Value != ConflictMarkerScanner.MarkerSize).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, (long, DateTime)> ConflictStampsOf(GitRepository repo, RepoStatus status)
    {
        var stamps = new Dictionary<string, (long, DateTime)>(StringComparer.Ordinal);
        foreach (var e in status.Entries)
        {
            if (e.State != GitFileState.Conflicted) continue;
            try
            {
                var info = new FileInfo(GitChangeGroups.FullPath(repo.TopLevel, e.Path));
                stamps[e.Path] = info.Exists ? (info.Length, info.LastWriteTimeUtc) : (-1, default);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { stamps[e.Path] = (-1, default); }
        }
        return stamps;
    }

    /// <summary>The runner for <paramref name="tool"/>, made anew when the git program changed.</summary>
    private GitRunner RunnerFor(ToolInfo tool)
    {
        lock (_gate)
        {
            if (_runner is null || _runner.GitPath != tool.Path)
            {
                _runner = new GitRunner(tool.Path, _permission.IsGitAllowed, _starter) { Log = _commandLog };
                _repo = null;
            }
            return _runner;
        }
    }

    public async Task<GitRunner?> GetRunnerAsync()
    {
        var tool = await LocateGitAsync().ConfigureAwait(false);
        if (tool is null || !GitVersion.IsSupported(tool.Version)) return null;
        var runner = RunnerFor(tool);
        runner.Askpass ??= _askpass?.Setup;
        return runner;
    }

    /// <summary>The credential helpers that apply here (the open repository's settings included), for the sign-in window.</summary>
    private async Task<(CredentialSetup? Setup, bool HasRepository)> ReadCredentialInfoAsync(CancellationToken ct)
    {
        if (await GetRunnerAsync().ConfigureAwait(false) is not { } runner) return (null, false);
        var snap = Current;
        var repo = snap.State == GitRepoState.Ready ? snap.Repository : null;
        return (await GitCredentialHelpers.ReadAsync(runner, repo, ct).ConfigureAwait(false), repo is not null);
    }

    private async Task<ToolInfo?> LocateGitAsync()
    {
        lock (_gate) if (_toolLooked) return _tool;
        ToolInfo? found = null;
        try { found = await _locator.FindAsync(ExternalToolLocator.Git).ConfigureAwait(false); }
        catch { /* treated as not found */ }
        lock (_gate) { _tool = found; _toolLooked = true; }
        return found;
    }

    public async Task<HeadVersion> ReadHeadVersionAsync(string fullPath, CancellationToken ct = default)
    {
        GitRunner? runner;
        GitSnapshot snap;
        lock (_gate) { runner = _runner; snap = _current; }
        if (runner is null || snap.Repository is not { } repo || snap.State != GitRepoState.Ready)
            return new HeadVersion(false, "", snap.Message);

        var rel = snap.Index.Relative(Path.GetFullPath(fullPath));
        if (string.IsNullOrEmpty(rel)) return new HeadVersion(false, "");
        foreach (var e in snap.Status.Entries)
            if (e.OriginalPath is { } old && e.Path == rel) { rel = old; break; }

        GitResult result;
        try { result = await runner.ShowHeadAsync(repo, rel, ct).ConfigureAwait(false); }
        catch (GitNotAllowedException ex) { return new HeadVersion(false, "", ex.Message); }
        if (result.Refused) return new HeadVersion(false, "");
        if (!result.Succeeded) return new HeadVersion(false, "", result.Message);
        // The same encoding detection the editor uses: Therion files are often not UTF-8.
        return new HeadVersion(true, SourceFileIo.Read(fullPath, result.Output).Text);
    }

    public async Task<HeadVersion> ReadRevisionAsync(string rev, string repoPath, string decodeAs, CancellationToken ct = default)
    {
        GitSnapshot snap;
        lock (_gate) snap = _current;
        if (snap.Repository is not { } repo || snap.State != GitRepoState.Ready || await GetRunnerAsync().ConfigureAwait(false) is not { } runner)
            return new HeadVersion(false, "", snap.Message);
        GitResult result;
        try { result = await new GitLog(runner, repo).ShowAsync(rev, repoPath, ct).ConfigureAwait(false); }
        catch (GitNotAllowedException ex) { return new HeadVersion(false, "", ex.Message); }
        if (result.Refused) return new HeadVersion(false, "");
        if (!result.Succeeded) return new HeadVersion(false, "", result.Message);
        return new HeadVersion(true, SourceFileIo.Read(decodeAs, result.Output).Text);
    }

    // ---- watching git's own files -------------------------------------------------

    /// <summary>
    /// Watches the git folder when it is outside the workspace root (a repository above the opened
    /// folder, or a linked worktree); inside the root, the workspace watcher already sees it.
    /// </summary>
    private void WatchGitDir(GitRepository repo)
    {
        StopWatchingGitDir();
        if (IsInside(repo.GitDir, repo.Folder) && IsInside(repo.CommonDir, repo.Folder)) return;
        var watcher = new DebouncedFileWatcher(TimeSpan.FromMilliseconds(200)) { Filter = IsInterestingGitFile };
        watcher.FileChanged += _ => RequestRefresh();
        watcher.Watch(repo.GitDir);
        watcher.Watch(repo.CommonDir);
        var refs = Path.Combine(repo.CommonDir, "refs");
        if (Directory.Exists(refs)) watcher.Watch(refs, includeSubdirectories: true);
        lock (_gate) _gitDirWatcher = watcher;
    }

    private void StopWatchingGitDir()
    {
        DebouncedFileWatcher? old;
        lock (_gate) { old = _gitDirWatcher; _gitDirWatcher = null; }
        old?.Dispose();
    }

    /// <summary>HEAD, index, FETCH_HEAD, MERGE_HEAD, packed-refs and anything under refs/.</summary>
    internal static bool IsInterestingGitFile(string path)
    {
        var name = Path.GetFileName(path);
        if (name is "HEAD" or "index" or "FETCH_HEAD" or "MERGE_HEAD" or "packed-refs" or "ORIG_HEAD") return true;
        var sep = Path.DirectorySeparatorChar;
        return path.Contains(sep + "refs" + sep, StringComparison.Ordinal);
    }

    private static bool IsInside(string path, string folder)
    {
        var rel = GitStatusIndex.RelativePath(folder, path);
        return rel is not null;
    }

    public void Dispose()
    {
        _debounce.Dispose();
        StopWatchingGitDir();
    }
}
