// Single-root workspace session (re-org #1–#9). Owns the one workspace root
// directory, the one active thconfig, the single shared object graph
// (WorkspaceSemanticModel) built from that thconfig, and a recursive filesystem
// watcher that keeps the file-explorer + object graph in sync with disk.
//
// This pulls workspace/session concerns out of DocumentService (SRP): DocumentService
// now delegates all "what project are we in?" questions here. The service is UI-agnostic
// it exposes immutable snapshots + events; view-models marshal to the UI thread.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Workspace;
using Therion.Workspace.Editing;

namespace ThIDE.Services;

/// <summary>One detected/known thconfig file, with a display string for the dropdown (#3).</summary>
public sealed record ThconfigCandidate(string FullPath, string DisplayPath, bool IsExternal)
{
    /// <summary>
    /// The display path: what the switcher's accessible value and its entries' names fall back to
    /// (the record's own ToString() put "ThconfigCandidate { FullPath = … }" in screen readers).
    /// </summary>
    public override string ToString() => DisplayPath;
}

/// <summary>An on-disk change to a tracked file (drives editor + workspace banners, #5b/#6).</summary>
public sealed record ExternalFileChange(string Path, DateTime TimeUtc, bool Deleted);

public interface IWorkspaceSession : IAsyncDisposable
{
    string? RootPath { get; }
    IReadOnlyList<ThconfigCandidate> Candidates { get; }
    ThconfigCandidate? ActiveThconfig { get; }
    WorkspaceSemanticModel? Model { get; }
    /// <summary>Every file the active workspace has loaded (all extensions), or null when none is open.
    /// Unlike <see cref="WorkspaceSemanticModel.PerFile"/> (.th only) this includes the .thconfig and .th2.</summary>
    IReadOnlyList<string>? LoadedFiles { get; }

    /// <summary>true while the object graph is being (re)built on a background thread.</summary>
    bool IsIndexing { get; }
    /// <summary>raised when <see cref="IsIndexing"/> changes (drives the status-bar indicator).</summary>
    event EventHandler? IndexingChanged;

    /// <summary>the current persistent symbol-index snapshot — warm-loaded on root change
    /// before the graph is (re)built, then refreshed after each build. Null when none is available.</summary>
    WorkspaceSymbolIndex? SymbolIndex { get; }

    /// <summary>Raised after the object graph (<see cref="Model"/>) is rebuilt.</summary>
    event EventHandler? Changed;
    /// <summary>Raised after <see cref="RevalidateBuffersAsync"/> rebuilds the graph from unsaved buffers
    /// (a lighter signal than <see cref="Changed"/>: it drives diagnostics/squiggles without the heavier
    /// full-UI refresh such as rebuilding the workspace tree).</summary>
    event EventHandler? BuffersRevalidated;
    /// <summary>Raised when <see cref="RootPath"/> changes.</summary>
    event EventHandler? RootChanged;
    /// <summary>Raised when the thconfig candidate list changes.</summary>
    event EventHandler? CandidatesChanged;
    /// <summary>Raised when a tracked file changes on disk (excluding our own saves).</summary>
    event EventHandler<ExternalFileChange>? ExternalFileChanged;
    /// <summary>Raised on any filesystem change under the root (drives file-explorer refresh).</summary>
    event EventHandler? FileSystemChanged;

    /// <summary>Sets the workspace root, scans for thconfigs, and activates the first one.</summary>
    Task SetRootAsync(string rootDir, CancellationToken ct = default);
    /// <summary>
    /// Makes <paramref name="thconfigPath"/> the active reference and rebuilds the graph.
    /// Returns false when the file is missing or fails to load (so callers can warn the user
    /// instead of failing silently, #8).
    /// </summary>
    Task<bool> SetActiveThconfigAsync(string thconfigPath, CancellationToken ct = default);
    /// <summary>Establishes a workspace for a directly-opened file when none exists yet.</summary>
    Task EnsureCoversAsync(string filePath, CancellationToken ct = default);
    /// <summary>
    /// Live "validate on type": rebuilds the object graph with the given unsaved editor buffers overlaid
    /// on the on-disk files (only files already in the graph are overlaid). Files previously overlaid but
    /// no longer supplied here (saved / closed) are restored from disk. Only buffers whose text changed
    /// since the last call are overlaid again, and when nothing changed the graph in place is kept.
    /// Raises <see cref="BuffersRevalidated"/> rather than <see cref="Changed"/>, after a rebuild only.
    /// </summary>
    Task RevalidateBuffersAsync(IReadOnlyList<BufferOverlay> buffers, CancellationToken ct = default);
    /// <summary>True while the active graph holds an unsaved buffer in place of a file on disk
    /// (set by <see cref="RevalidateBuffersAsync"/>, undone by the next call without that buffer).</summary>
    bool HasOverlays { get; }
    /// <summary>
    /// Re-parses <paramref name="paths"/> from disk and rebuilds the graph now, without waiting for the
    /// file watcher — for a writer (the in-app MCP host) that must read back what it just wrote. A file
    /// overlaid with an unsaved buffer keeps the buffer. Raises <see cref="Changed"/>.
    /// </summary>
    Task ReloadFilesFromDiskAsync(IReadOnlyCollection<string> paths, CancellationToken ct = default);
    /// <summary>
    /// The active workspace's parse of <paramref name="filePath"/> when it was made from exactly
    /// <paramref name="text"/> with <paramref name="options"/>, for an editor opening that text; else null.
    /// </summary>
    Therion.Syntax.ParseResult<Therion.Syntax.TherionFile>? TryGetParse(string filePath, string text, Therion.Syntax.ParserOptions options);
    /// <summary>Adds an open thconfig located outside the root to the candidate list (#3).</summary>
    void RegisterExternalThconfig(string thconfigPath);
    /// <summary>True when <paramref name="filePath"/> participates in the active object graph (#4).</summary>
    bool Covers(string filePath);
    /// <summary>
    /// Marks a path we are about to write ourselves, so it isn't flagged as external (#6). Do not call it
    /// alone: until <see cref="SelfWriteDone"/> every change of the file is taken for ours. Writers use
    /// <see cref="WorkspaceSessionExtensions.WriteOwn"/>, which does both.
    /// </summary>
    void SuppressSelfWrite(string filePath);
    /// <summary>
    /// The write announced by <see cref="SuppressSelfWrite"/> is over. What the file is now is
    /// ours, however late the watcher reports it; anything it becomes afterwards is somebody else's.
    /// </summary>
    /// <param name="written">False when the write failed.</param>
    void SelfWriteDone(string filePath, bool written);

    /// <summary>Raised by <see cref="SuppressSelfWrite"/>: ThIDE is about to write this file (an editor
    /// that also has it open can reload it once the write is done).</summary>
    event EventHandler<string>? SelfWriteAnnounced;

    /// <summary>
    /// Asked before ThIDE writes files another editor may hold unsaved edits for (Mapiah). Null: write.
    /// Writers go through <see cref="WorkspaceSessionExtensions.ConfirmSelfWriteAsync"/>.
    /// </summary>
    ISelfWriteGuard? WriteGuard { get; set; }
}

/// <summary>Decides whether ThIDE may overwrite files that are open with unsaved edits elsewhere.</summary>
public interface ISelfWriteGuard
{
    /// <summary>True to go ahead with writing <paramref name="paths"/>; false leaves them untouched.</summary>
    Task<bool> ConfirmWriteAsync(IReadOnlyCollection<string> paths);
}

public static class WorkspaceSessionExtensions
{
    /// <summary>True when ThIDE may write <paramref name="paths"/> (no guard, or the guard agrees).</summary>
    public static Task<bool> ConfirmSelfWriteAsync(this IWorkspaceSession? session, IReadOnlyCollection<string> paths) =>
        session?.WriteGuard is { } guard && paths.Count > 0 ? guard.ConfirmWriteAsync(paths) : Task.FromResult(true);

    /// <summary>Runs <paramref name="write"/> (which writes or deletes <paramref name="path"/>) as ThIDE's own
    /// change of that file, not to be reported as an outside edit.</summary>
    public static void WriteOwn(this IWorkspaceSession? session, string path, Action write)
    {
        session?.SuppressSelfWrite(path);
        bool written = false;
        try { write(); written = true; }
        finally { session?.SelfWriteDone(path, written); }
    }
}

public sealed class WorkspaceSessionService : IWorkspaceSession
{
    private readonly IThconfigSniffer _sniffer;
    private readonly IAppSettingsService? _settings;
    private readonly ParsedTreeCache? _parsedTrees;
    private readonly IWorkspaceSymbolIndexStore? _symbolIndexStore;
    private readonly object _gate = new();
    // Serializes the buffer-overlay revalidation. Its mutation of the workspace's overlays runs
    // on a threadpool thread; with two callers now (the editor's live validation AND the in-app MCP
    // host) it must not run concurrently, or the plain HashSet/workspace tears (code review, 2026-07-11).
    private readonly SemaphoreSlim _revalidateGate = new(1, 1);

    private TherionWorkspace? _workspace;
    private DebouncedFileWatcher? _rootWatcher;
    private readonly Dictionary<string, SelfWriteMark> _selfWrites = new(FilePaths.Comparer);   // under _selfWriteGate
    // Its own lock: the file's state is read while it is held, and _gate must not wait for a slow disk.
    private readonly object _selfWriteGate = new();
    // A hash of each loaded file's bytes as last seen (see IsUnchangedOnDisk); null when unreadable.
    private readonly Dictionary<string, byte[]?> _seen = new(FilePaths.Comparer);
    private readonly HashSet<string> _externalConfigs = new(FilePaths.Comparer);

    public string? RootPath { get; private set; }
    public IReadOnlyList<ThconfigCandidate> Candidates { get; private set; } = Array.Empty<ThconfigCandidate>();
    public ThconfigCandidate? ActiveThconfig { get; private set; }
    public WorkspaceSemanticModel? Model { get; private set; }
    public IReadOnlyList<string>? LoadedFiles => _workspace?.LoadedFiles;

    // A count, not a flag: activations and rebuilds overlap, and the first one to finish must not
    // switch the indicator off while another is still building.
    private int _indexingCount;
    public bool IsIndexing => Volatile.Read(ref _indexingCount) > 0;
    public event EventHandler? IndexingChanged;

    public WorkspaceSymbolIndex? SymbolIndex { get; private set; }

    // The workspace Version the published Model was built from (-1: unknown). Equal to the workspace's
    // current Version, a rebuild would see the same files, so it is skipped. Under _gate.
    private long _modelVersion = -1;

    private void BeginIndexing()
    {
        if (Interlocked.Increment(ref _indexingCount) == 1) IndexingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EndIndexing()
    {
        if (Interlocked.Decrement(ref _indexingCount) == 0) IndexingChanged?.Invoke(this, EventArgs.Empty);
    }

    // Bumped by every activation and every root change. An activation publishes its workspace only
    // while it is still the latest request, so overlapping activations end with the one asked for
    // last rather than the one that happened to finish last.
    private int _activationGeneration;
    private bool IsLatestActivation(int generation) => Volatile.Read(ref _activationGeneration) == generation;

    public event EventHandler? Changed;
    public event EventHandler? BuffersRevalidated;
    public event EventHandler? RootChanged;
    public event EventHandler? CandidatesChanged;
    public event EventHandler<ExternalFileChange>? ExternalFileChanged;
    public event EventHandler? FileSystemChanged;

    private readonly ILogService? _log;

    public WorkspaceSessionService(IThconfigSniffer sniffer, IAppSettingsService? settings = null,
        ILogService? log = null, IWorkspaceSymbolIndexStore? symbolIndexStore = null, ParsedTreeCache? parsedTrees = null)
    {
        _sniffer = sniffer;
        _settings = settings;
        _log = log;
        _symbolIndexStore = symbolIndexStore;
        _parsedTrees = parsedTrees;
        if (parsedTrees is not null && settings is not null)
        {
            parsedTrees.Enabled = settings.Current.KeepParsedFiles;
            settings.Changed += OnSettingsChanged;
        }
    }

    // Turning "keep parsed files" off also deletes them: they hold the project's data.
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_parsedTrees is not { } trees || _settings is null) return;
        bool keep = _settings.Current.KeepParsedFiles;
        if (trees.Enabled == keep) return;
        trees.Enabled = keep;
        if (!keep) _ = Task.Run(trees.Clear);
    }

    public async Task SetRootAsync(string rootDir, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return;
        Interlocked.Increment(ref _activationGeneration);   // a pending activation must not re-root us afterwards
        await AdoptRootAsync(rootDir).ConfigureAwait(false);

        // Pick the thconfig to activate as the reference graph (task 1).
        var chosen = ChooseInitialThconfig(RootPath!);
        if (chosen is not null)
            await SetActiveThconfigAsync(chosen, ct).ConfigureAwait(false);
        else
            Raise(); // empty root with no thconfig: notify so the UI clears the old graph
    }

    /// <summary>
    /// Re-roots the session at <paramref name="rootDir"/> — reset, watch, rescan — but leaves the
    /// active thconfig unset. <see cref="SetRootAsync"/> is this plus the auto-pick;
    /// <see cref="SetActiveThconfigAsync"/> uses it to follow a config into its own directory.
    /// </summary>
    private async Task AdoptRootAsync(string rootDir)
    {
        var full = Path.GetFullPath(rootDir);

        // Switching to a *different* root must not carry the previous directory's state: drop
        // the externally-registered thconfigs and unload the old active config + graph so the
        // dropdown and object tree reflect only the new directory (#2). Without this, old
        // thconfigs linger in the selector and the previous project stays loaded.
        if (!FilePaths.Comparer.Equals(full, RootPath))
            await ResetForNewRootAsync().ConfigureAwait(false);

        var previousRoot = RootPath;
        RootPath = full;
        if (previousRoot is not null && !FilePaths.Comparer.Equals(previousRoot, full))
            _rootWatcher?.Unwatch(previousRoot);   // the old root must stop raising FileSystemChanged
        RootChanged?.Invoke(this, EventArgs.Empty);
        RecordRecentDirectory(full);
        _log?.Info($"Workspace root set: {full}");

        // warm symbol search from the persisted index immediately, before the (background)
        // graph build replaces it — so "Go to Symbol in Workspace" works the instant a project opens.
        if (_symbolIndexStore is not null)
        {
            FlushSymbolIndex();   // re-opening the same root: the index waiting to be saved is newer than the file
            try { SymbolIndex = _symbolIndexStore.Load(full); } catch { /* best-effort */ }
        }

        WatchRoot(full);
        RescanCandidates();
    }

    /// <summary>
    /// Clears all carried-over state before adopting a new root: forgets externally-opened
    /// thconfigs, unloads the active workspace/graph, and resets the active selection so a
    /// fresh <see cref="RescanCandidates"/> reflects only the incoming directory (#2).
    /// </summary>
    private async Task ResetForNewRootAsync()
    {
        TherionWorkspace? old;
        lock (_gate)
        {
            _externalConfigs.Clear();
            old = _workspace;
            if (old is not null) old.WorkspaceChanged -= OnWorkspaceChanged;
            _workspace = null;
            Model = null;
            _modelVersion = -1;
        }
        ActiveThconfig = null;
        FlushSymbolIndex();   // the pending index is the old root's
        if (old is not null) { try { await old.DisposeAsync().ConfigureAwait(false); } catch { /* best-effort */ } }
    }

    /// <summary>
    /// Chooses which detected thconfig to open for a freshly-set root (task 1):
    /// the one remembered for this directory if still present, otherwise the one highest
    /// in the directory tree (fewest path segments below the root) and, among ties, the
    /// most recently modified.
    /// </summary>
    private string? ChooseInitialThconfig(string root)
    {
        var internalCandidates = Candidates.Where(c => !c.IsExternal).Select(c => c.FullPath).ToList();
        if (internalCandidates.Count == 0) return null;

        // 1. Remembered choice for this root, if it still exists and is a candidate.
        if (_settings?.Current.LastThconfigByRoot is { } map &&
            map.TryGetValue(NormalizeDir(root), out var remembered) &&
            File.Exists(remembered) &&
            internalCandidates.Any(p => FilePaths.Comparer.Equals(p, remembered)))
            return remembered;

        // 2. Highest in the tree (shallowest), then newest modified.
        return internalCandidates
            .OrderBy(p => DepthBelowRoot(root, p))
            .ThenByDescending(LastWriteUtc)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    private static int DepthBelowRoot(string root, string path)
    {
        try
        {
            var rel = Path.GetRelativePath(root, path);
            return rel.Count(c => c is '/' or '\\');
        }
        catch { return int.MaxValue; }
    }

    private static DateTime LastWriteUtc(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch { return DateTime.MinValue; }
    }

    private static string NormalizeDir(string dir)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)); }
        catch { return dir; }
    }

    private const int MaxRecentDirectories = 16;

    // Promotes a just-opened working directory to the front of the persisted recent list, so it
    // appears in File ▸ Recent Directories. De-duplicated (path-normalized) and capped.
    private void RecordRecentDirectory(string fullDir)
    {
        if (_settings is null) return;
        var key = NormalizeDir(fullDir);
        try
        {
            _settings.Update(current =>
            {
                var list = new List<string>(current.RecentDirectories.Count + 1) { fullDir };
                foreach (var p in current.RecentDirectories)
                    if (!FilePaths.Comparer.Equals(NormalizeDir(p), key)) list.Add(p);
                if (list.Count > MaxRecentDirectories) list.RemoveRange(MaxRecentDirectories, list.Count - MaxRecentDirectories);
                return current with { RecentDirectories = list };
            });
        }
        catch { /* best-effort */ }
    }

    // Persists the active thconfig for the current root so reopening the directory
    // restores the same choice (task 1).
    private void RememberActiveForRoot()
    {
        if (_settings is null || RootPath is not { } root || ActiveThconfig is not { } active) return;
        if (!IsUnderRoot(active.FullPath)) return; // only remember configs that live under the root

        var key = NormalizeDir(root);
        if (_settings.Current.LastThconfigByRoot.TryGetValue(key, out var prev) &&
            FilePaths.Comparer.Equals(prev, active.FullPath))
            return; // already recorded

        // Runs off the UI thread: the change is applied to the settings as they are when it is written,
        // so a concurrent change made on the UI thread is kept.
        _settings.Update(cur =>
        {
            var map = new Dictionary<string, string>(FilePaths.Comparer);
            foreach (var kv in cur.LastThconfigByRoot) map[kv.Key] = kv.Value;
            map[key] = active.FullPath;
            return cur with { LastThconfigByRoot = map };
        });
    }

    public async Task<bool> SetActiveThconfigAsync(string thconfigPath, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(thconfigPath)) return false;
        var full = Path.GetFullPath(thconfigPath);
        if (!File.Exists(full)) return false; // missing file → let the caller warn (#8)
        int generation = Interlocked.Increment(ref _activationGeneration);

        var ws = new TherionWorkspace(options: new WorkspaceOptions { ParserOptions = Therion.Syntax.ParserOptionsHost.Current }, _parsedTrees);
        try { await ws.LoadAsync(full, ct).ConfigureAwait(false); }
        catch (Exception ex) { _log?.Error($"Failed to load thconfig '{full}': {ex.Message}"); await ws.DisposeAsync().ConfigureAwait(false); return false; }

        // build the (potentially heavy) cross-file semantic model on a background thread
        // with a "ready" indicator, so a large project never blocks the UI while it indexes.
        WorkspaceSemanticModel model;
        long version;
        BeginIndexing();
        try
        {
            if (ActivationLoadedForTests is { } hold) await hold(full).ConfigureAwait(false);
            version = ws.Version;
            model = await Task.Run(() => ws.BuildSemanticModel(), ct).ConfigureAwait(false);
        }
        catch { await ws.DisposeAsync().ConfigureAwait(false); throw; }
        finally { EndIndexing(); }

        // A newer activation (or a root change) was requested while this one loaded: it wins, so this
        // result is dropped. Not a load failure — callers must not warn about it.
        if (!IsLatestActivation(generation)) { await ws.DisposeAsync().ConfigureAwait(false); return true; }

        // The active thconfig *is* the project, so the workspace root follows it: activating one
        // from outside the current root (dropdown, scaffold, Open thconfig) re-roots the session at
        // its directory rather than leaving the explorer pointed at an unrelated tree. Done after the
        // graph is built — a failed load leaves the session where it was — and before the graph is
        // published, so RootChanged still precedes Changed as everywhere else.
        if (RootPath is null || !IsUnderRoot(full))
            if (Path.GetDirectoryName(full) is { Length: > 0 } dir)
            {
                try { await AdoptRootAsync(dir).ConfigureAwait(false); }
                catch { await ws.DisposeAsync().ConfigureAwait(false); throw; }
            }

        if (!TrySwapWorkspace(ws, model, version, full, generation, out var old))
        {
            await ws.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        UpdateSymbolIndex(ws, model);
        if (old is not null) await old.DisposeAsync().ConfigureAwait(false);

        EnsureCandidate(full);
        RememberActiveForRoot();
        _log?.Info($"Active thconfig: {full} ({model.PerFile.Count} .th file(s) loaded)");
        Raise();
        return true;
    }

    public async Task RevalidateBuffersAsync(IReadOnlyList<BufferOverlay> buffers, CancellationToken ct = default)
    {
        TherionWorkspace? ws;
        lock (_gate) ws = _workspace;
        if (ws is null) return;

        // Serialize with the app's own live validation: both this and the in-app MCP host drive this
        // method, and its body mutates `ws` on a threadpool thread. Running two of them at once would
        // build from a half-applied set of overlays (code review, 2026-07-11).
        await _revalidateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (buffers.Count == 0 && !ws.HasOverlays) return;   // nothing dirty and no overlay to undo

            BeginIndexing();
            try
            {
                WorkspaceSemanticModel? model;
                long version;
                try
                {
                    (model, version) = await Task.Run(() =>
                    {
                        // Only buffers whose text changed are parsed (or take the editor's parse); the
                        // overlays of buffers no longer supplied go back to disk.
                        ws.OverlayBuffers(buffers);
                        long v = ws.Version;
                        return (IsModelCurrent(ws, v) ? null : ws.BuildSemanticModel(), v);
                    }, ct).ConfigureAwait(false);
                }
                catch { return; }
                if (model is null) return;   // the graph in place was built from these very files

                if (!TryPublishModel(ws, model, version)) return;
                UpdateSymbolIndex(ws, model);
                BuffersRevalidated?.Invoke(this, EventArgs.Empty);
            }
            finally { EndIndexing(); }
        }
        finally { _revalidateGate.Release(); }
    }

    public bool HasOverlays
    {
        get
        {
            TherionWorkspace? ws;
            lock (_gate) ws = _workspace;
            return ws?.HasOverlays == true;
        }
    }

    public Therion.Syntax.ParseResult<Therion.Syntax.TherionFile>? TryGetParse(string filePath, string text, Therion.Syntax.ParserOptions options)
    {
        TherionWorkspace? ws;
        lock (_gate) ws = _workspace;
        if (ws is null || string.IsNullOrEmpty(filePath)) return null;
        try { return ws.TryGetParse(filePath, text, options); }
        catch (ArgumentException) { return null; }
    }

    // True when the published model is `ws`'s and was built from its snapshot at `version`.
    private bool IsModelCurrent(TherionWorkspace ws, long version)
    {
        lock (_gate) return ReferenceEquals(_workspace, ws) && Model is not null && _modelVersion == version;
    }

    // Publishes a model built from `ws` at `version`, unless another workspace has replaced it meanwhile.
    private bool TryPublishModel(TherionWorkspace ws, WorkspaceSemanticModel model, long version)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_workspace, ws)) return false;
            Model = model;
            _modelVersion = version;
            return true;
        }
    }

    public async Task ReloadFilesFromDiskAsync(IReadOnlyCollection<string> paths, CancellationToken ct = default)
    {
        TherionWorkspace? ws;
        lock (_gate) ws = _workspace;
        if (ws is null || paths.Count == 0) return;

        // Same gate as the buffer overlay: both re-parse files in `ws` and read its overlays.
        await _revalidateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BeginIndexing();
            try
            {
                WorkspaceSemanticModel? model;
                long version;
                try
                {
                    (model, version) = await Task.Run(() =>
                    {
                        var loaded = new HashSet<string>(ws.LoadedFiles, FilePaths.Comparer);
                        foreach (var path in paths)
                        {
                            var full = TryFull(path);
                            if (loaded.Contains(full) && !ws.IsOverlaid(full)) ws.ReloadFileFromDisk(full);
                        }
                        long v = ws.Version;
                        return (IsModelCurrent(ws, v) ? null : ws.BuildSemanticModel(), v);
                    }, ct).ConfigureAwait(false);
                }
                catch { return; }

                // Unchanged files (a write of what was already there) leave the graph as it is.
                if (model is not null)
                {
                    if (!TryPublishModel(ws, model, version)) return;
                    UpdateSymbolIndex(ws, model);
                }
                Raise();
            }
            finally { EndIndexing(); }
        }
        finally { _revalidateGate.Release(); }
    }

    public async Task EnsureCoversAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        var full = Path.GetFullPath(filePath);
        if (Covers(full)) return;

        // A thconfig opened from outside the root just joins the dropdown (#3).
        if (IsThconfig(full) && RootPath is not null && !IsUnderRoot(full))
        {
            RegisterExternalThconfig(full);
            return;
        }

        // No workspace yet → derive the project entry from the file and root there.
        if (_workspace is null || RootPath is null)
        {
            string entry;
            try { entry = await Task.Run(() => ProjectEntryDiscovery.FindEntryPoint(full), ct).ConfigureAwait(false); }
            catch { entry = full; }
            await SetActiveThconfigAsync(entry, ct).ConfigureAwait(false);
        }
        // Otherwise the file is simply an orphan inside the existing root (gets a banner).
    }

    public void RegisterExternalThconfig(string thconfigPath)
    {
        if (string.IsNullOrEmpty(thconfigPath)) return;
        var full = Path.GetFullPath(thconfigPath);
        lock (_gate) { if (!_externalConfigs.Add(full)) return; }
        RescanCandidates();
    }

    public bool Covers(string filePath)
    {
        var model = Model;
        if (model is null || string.IsNullOrEmpty(filePath)) return false;
        var full = TryFull(filePath);
        if (model.PerFile.ContainsKey(full)) return true;
        foreach (var (from, to, _) in model.FileGraphEdges)
            if (FilePaths.Comparer.Equals(from, full) ||
                FilePaths.Comparer.Equals(to, full)) return true;
        // The active thconfig itself is part of the graph even when it sources nothing.
        return ActiveThconfig is { } a && FilePaths.Comparer.Equals(a.FullPath, full);
    }

    public void SuppressSelfWrite(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        var full = TryFull(filePath);
        lock (_selfWriteGate)
        {
            if (!_selfWrites.TryGetValue(full, out var mark)) _selfWrites[full] = mark = new SelfWriteMark();
            if (mark.Writing++ == 0) mark.Before = StampOf(full);
            mark.Seen = false;
        }
        try { SelfWriteAnnounced?.Invoke(this, full); }
        catch (Exception) { /* a listener must never stop a save */ }
    }

    public void SelfWriteDone(string filePath, bool written)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        var full = TryFull(filePath);
        lock (_selfWriteGate)
        {
            if (!_selfWrites.TryGetValue(full, out var mark) || mark.Writing == 0) return;
            mark.Writing--;
            var now = StampOf(full);
            // A write that failed part-way still left its own bytes there.
            if (written || now != mark.Before) (mark.Own, mark.OwnHash) = (now, ContentHash(full));
            else if (mark.Own is null && mark.Writing == 0) _selfWrites.Remove(full);
        }
    }

    public event EventHandler<string>? SelfWriteAnnounced;

    public ISelfWriteGuard? WriteGuard { get; set; }

    // Test seam (InternalsVisibleTo ThIDE.Tests): true while a self-write mark still waits for the
    // watcher event of the write it covers. A test waits for this rather than guessing the watcher's
    // latency, which under load can exceed any fixed sleep.
    internal bool IsSelfWriteUnseen(string filePath)
    {
        lock (_selfWriteGate) return _selfWrites.TryGetValue(TryFull(filePath), out var mark) && !mark.Seen;
    }

    // Test seam: what the root watcher calls for a changed file, so a test can say when its event comes.
    internal void FileEventForTests(string filePath) => OnRootFileChanged(filePath);

    // Test seam: awaited by each activation once its thconfig has loaded, before its graph is built (it
    // counts as indexing by then), so a test can let overlapping activations finish in any order.
    internal Func<string, Task>? ActivationLoadedForTests { get; set; }

    // Test seam: true while a requested graph rebuild is still waiting or running.
    internal bool IsRebuildPending
    {
        get { lock (_gate) return _rebuildPumpRunning; }
    }

    // ---- internals ---------------------------------------------------------

    // Swaps in an activation's workspace unless a newer activation was requested meanwhile (checked
    // under the gate, so two activations cannot both pass the check and publish in the wrong order).
    private bool TrySwapWorkspace(TherionWorkspace ws, WorkspaceSemanticModel model, long modelVersion, string activePath,
        int generation, out TherionWorkspace? replaced)
    {
        TherionWorkspace? old;
        replaced = null;
        lock (_gate)
        {
            if (!IsLatestActivation(generation)) return false;
            old = _workspace;
            if (old is not null) old.WorkspaceChanged -= OnWorkspaceChanged;
            _workspace = ws;
            ws.WorkspaceChanged += OnWorkspaceChanged;
            Model = model;
            _modelVersion = modelVersion;
            ActiveThconfig = new ThconfigCandidate(activePath, DisplayFor(activePath), !IsUnderRoot(activePath));
        }
        replaced = ReferenceEquals(old, ws) ? null : old;
        return true;
    }

    // The TherionWorkspace re-parses a changed tracked file and raises this; rebuild the
    // shared object graph from the new snapshot (gated by the user setting, #5b).
    private void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        if (_settings is { Current.AutoReloadGraphOnExternalChange: false }) return;
        if (sender is not TherionWorkspace) return;
        RequestRebuild();
    }

    // Coalesces the per-file WorkspaceChanged events into one rebuild pump: a change that touches many
    // files at once (checkout, sync, Format all) raises one event per file, but is built and published
    // once. Rebuilds run one at a time, so the model left in place is always built from a snapshot
    // taken after the last re-parse, never an earlier partial one that happened to finish last.
    // Settable for tests only: a burst written by a loaded test machine can spread wider than 200 ms.
    internal TimeSpan RebuildQuietPeriod { get; set; } = TimeSpan.FromMilliseconds(200);
    private bool _rebuildRequested;
    private bool _rebuildPumpRunning;

    private void RequestRebuild()
    {
        lock (_gate)
        {
            _rebuildRequested = true;
            if (_rebuildPumpRunning) return;
            _rebuildPumpRunning = true;
        }
        _ = RunRebuildPumpAsync();   // rebuild off the watcher thread, with the indicator
    }

    private async Task RunRebuildPumpAsync()
    {
        while (true)
        {
            // Trailing quiet period: keep waiting while the burst is still arriving.
            do
            {
                lock (_gate) _rebuildRequested = false;
                await Task.Delay(RebuildQuietPeriod).ConfigureAwait(false);
            }
            while (Volatile.Read(ref _rebuildRequested));

            TherionWorkspace? ws;
            lock (_gate) ws = _workspace;
            // A throw here (a Changed subscriber, the symbol index) must not end the pump with the
            // running flag still set: every later change would then be ignored for the session.
            if (ws is not null)
            {
                try { await RebuildGraphAsync(ws).ConfigureAwait(false); }
                catch (Exception ex) { _log?.Error($"Workspace rebuild failed: {ex.Message}"); }
            }

            lock (_gate)
            {
                if (!_rebuildRequested) { _rebuildPumpRunning = false; return; }
            }
        }
    }

    private async Task RebuildGraphAsync(TherionWorkspace ws)
    {
        BeginIndexing();
        // Serialized with the buffer revalidation, which mutates the same workspace.
        await _revalidateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            WorkspaceSemanticModel? model;
            long version;
            try
            {
                (model, version) = await Task.Run(() =>
                {
                    long v = ws.Version;
                    return (IsModelCurrent(ws, v) ? null : ws.BuildSemanticModel(), v);
                }).ConfigureAwait(false);
            }
            catch { return; }
            // A change that left every file as it was parsed (our own save of an overlaid buffer) is
            // still announced, without building the same graph again.
            if (model is not null)
            {
                if (!TryPublishModel(ws, model, version)) return;
                UpdateSymbolIndex(ws, model);
            }
            else if (!IsModelCurrent(ws, version)) return;
            Raise();
        }
        finally { _revalidateGate.Release(); EndIndexing(); }
    }

    /// <summary>
    /// Rebuilds the symbol index from the new model at once, and persists it: the first index of a session
    /// straight away, later ones at most once per <see cref="SymbolIndexSaveInterval"/> (a re-check after
    /// every typing pause would otherwise rewrite the file each time), and the last one on
    /// <see cref="FlushSymbolIndex"/> — root change, dispose, app exit.
    /// </summary>
    private void UpdateSymbolIndex(TherionWorkspace ws, WorkspaceSemanticModel model)
    {
        if (_symbolIndexStore is null) return;
        // The root is read together with the check that `ws` is still the active workspace: a model of
        // the project open before a root change must not become the new root's index.
        string? root;
        lock (_gate)
        {
            if (!ReferenceEquals(_workspace, ws)) return;
            root = RootPath;
        }
        WorkspaceSymbolIndex index;
        try { index = _symbolIndexStore.Build(root, model); }
        catch { return; /* best-effort — symbol search still works from the live model */ }
        lock (_gate)
            if (!ReferenceEquals(_workspace, ws)) return;
        SymbolIndex = index;

        lock (_indexSaveGate)
        {
            if (_indexSaveDisposed) return;
            _pendingIndex = index;
            if (_indexSaveScheduled) return;   // the save already due takes this newer index
            _indexSaveScheduled = true;
            var wait = _lastIndexSaveUtc + SymbolIndexSaveInterval - DateTime.UtcNow;
            _indexSaveTimer ??= new Timer(_ => SavePendingIndex());
            _indexSaveTimer.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    // Settable for tests only.
    internal TimeSpan SymbolIndexSaveInterval { get; set; } = TimeSpan.FromSeconds(45);
    private readonly object _indexSaveGate = new();
    private readonly object _indexSaveIo = new();   // one writer at a time
    private WorkspaceSymbolIndex? _pendingIndex;
    private bool _indexSaveScheduled;
    private DateTime _lastIndexSaveUtc = DateTime.MinValue;
    private Timer? _indexSaveTimer;
    private bool _indexSaveDisposed;

    // Writes the index waiting to be saved, if any (on a timer thread, or the caller's for a flush).
    private void SavePendingIndex()
    {
        lock (_indexSaveIo)
        {
            WorkspaceSymbolIndex? index;
            lock (_indexSaveGate)
            {
                index = _pendingIndex;
                _pendingIndex = null;
                _indexSaveScheduled = false;
                if (index is null) return;
                _lastIndexSaveUtc = DateTime.UtcNow;
            }
            try { _symbolIndexStore?.Save(index); }
            catch { /* best-effort */ }
        }
    }

    /// <summary>Writes the symbol index now if a newer one is waiting to be saved (app exit, root change).</summary>
    public void FlushSymbolIndex()
    {
        lock (_indexSaveGate) _indexSaveTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        SavePendingIndex();
    }

    private void WatchRoot(string? root)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        _rootWatcher ??= CreateRootWatcher();
        _rootWatcher.Watch(root, includeSubdirectories: true);
    }

    private DebouncedFileWatcher CreateRootWatcher()
    {
        var w = new DebouncedFileWatcher();
        w.FileChanged += OnRootFileChanged;
        return w;
    }

    private void OnRootFileChanged(string path)
    {
        var full = TryFull(path);
        // Git writes objects, the index and lock files inside .git on every status, commit and fetch;
        // none of it is a project file, and the Git service watches what it needs there itself.
        if (IsInsideGitDir(full)) return;

        // File-explorer + candidate list reflect every add/delete/rename/move (#5b).
        FileSystemChanged?.Invoke(this, EventArgs.Empty);
        if (IsThconfig(full)) RescanCandidates();

        bool tracked = Covers(full);
        bool unchanged = tracked && IsUnchangedOnDisk(full);   // hashed even for our own save, to keep it current
        if (IsSelfWrite(full)) return; // our own Save — not an external edit
        if (!tracked || unchanged) return;
        ExternalFileChanged?.Invoke(this, new ExternalFileChange(full, DateTime.UtcNow, !File.Exists(full)));
    }

    internal static bool IsInsideGitDir(string full)
    {
        foreach (var part in full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            if (part.Equals(".git", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // ThIDE's own writes of one file. The watcher's event says only that the file changed, and it can come
    // seconds later on a busy machine, before the write (for an earlier change) or more than once; so an
    // event is judged by what the file is, never by when the event came.
    private sealed class SelfWriteMark
    {
        /// <summary>Writes announced and not over yet.</summary>
        public int Writing;
        /// <summary>The file's size and write time when the first of them was announced.</summary>
        public (long Length, DateTime WriteUtc) Before;
        /// <summary>The same after our last finished write; null before the first one.</summary>
        public (long Length, DateTime WriteUtc)? Own;
        /// <summary>What the file held then; null when it could not be read. Two writes within one tick of the
        /// file system's clock, of the same length, differ only in this.</summary>
        public byte[]? OwnHash;
        /// <summary>An event of our write has come.</summary>
        public bool Seen;
    }

    private bool IsSelfWrite(string full)
    {
        lock (_selfWriteGate)
        {
            if (!_selfWrites.TryGetValue(full, out var mark)) return false;
            var now = StampOf(full);   // read under the lock, so it is never older than a finished write's
            if (mark.Own == now && (mark.OwnHash is not { } own || ContentHash(full) is not { } held || held.AsSpan().SequenceEqual(own)))
            {
                mark.Seen = true;
                return true;
            }
            if (mark.Writing > 0)
            {
                // Not touched since the write was announced: a late event of somebody's earlier change.
                if (now == mark.Before) return false;
                mark.Seen = true;
                return true;
            }
            // Changed since our write: a genuine external write (a save hook, an agent) that must be reported.
            _selfWrites.Remove(full);
            return false;
        }
    }

    // The watcher reports a chmod or chown as a change too (inotify's attribute event), and every
    // report raised "modified outside the editor". A file whose bytes are what they were when it was
    // loaded, or at its last event, has not been edited. Records what it holds now.
    private bool IsUnchangedOnDisk(string full)
    {
        var hash = ContentHash(full);
        lock (_gate)
        {
            bool same = hash is not null && _seen.TryGetValue(full, out var last) && last is not null
                && hash.AsSpan().SequenceEqual(last);
            _seen[full] = hash;
            return same;
        }
    }

    // Remembers the loaded files not seen yet, so their first event can be told apart from a chmod. A
    // file already remembered keeps its hash: only its own watcher event moves it on, so a rebuild that
    // runs between an external write and that write's event cannot hide the write.
    private void RememberLoadedFiles()
    {
        if (_workspace?.LoadedFiles is not { } files) return;
        foreach (var file in files)
        {
            var full = TryFull(file);
            bool known;
            lock (_gate) known = _seen.ContainsKey(full);
            if (known) continue;
            var hash = ContentHash(full);
            lock (_gate) _seen.TryAdd(full, hash);
        }
    }

    private static byte[]? ContentHash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return System.Security.Cryptography.SHA256.HashData(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static (long Length, DateTime WriteUtc) StampOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : (-1, DateTime.MinValue);
        }
        catch { return (-1, DateTime.MinValue); }
    }

    private void RescanCandidates()
    {
        var list = new List<ThconfigCandidate>();
        var seen = new HashSet<string>(FilePaths.Comparer);

        if (RootPath is { } root)
            foreach (var p in ThconfigDiscovery.Scan(root, _sniffer))
                if (seen.Add(p)) list.Add(new ThconfigCandidate(p, DisplayFor(p), false));

        // Configs open from outside the root (and the active config, wherever it lives).
        lock (_gate)
        {
            foreach (var p in _externalConfigs)
                if (seen.Add(p)) list.Add(new ThconfigCandidate(p, DisplayFor(p), !IsUnderRoot(p)));
        }
        if (ActiveThconfig is { } a && seen.Add(a.FullPath))
            list.Add(a with { DisplayPath = DisplayFor(a.FullPath) });

        Candidates = list;
        CandidatesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EnsureCandidate(string full)
    {
        if (Candidates.Any(c => FilePaths.Comparer.Equals(c.FullPath, full))) return;
        if (!IsUnderRoot(full)) lock (_gate) _externalConfigs.Add(full);
        RescanCandidates();
    }

    private string DisplayFor(string path) => WorkspacePathFormatter.Display(RootPath, path);

    private bool IsUnderRoot(string path)
    {
        if (RootPath is null) return false;
        try
        {
            var rel = Path.GetRelativePath(RootPath, Path.GetFullPath(path));
            return !rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
        }
        catch { return false; }
    }

    private static bool IsThconfig(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Length == 0
            ? string.Equals(Path.GetFileName(path), "thconfig", StringComparison.OrdinalIgnoreCase)
            : ext.Equals(".thconfig", StringComparison.OrdinalIgnoreCase)
              || ext.Equals(".thc", StringComparison.OrdinalIgnoreCase);
    }

    private static string TryFull(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    private void Raise()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        RememberLoadedFiles();
    }

    public async ValueTask DisposeAsync()
    {
        if (_settings is not null) _settings.Changed -= OnSettingsChanged;
        FlushSymbolIndex();
        lock (_indexSaveGate) { _indexSaveDisposed = true; _indexSaveTimer?.Dispose(); _indexSaveTimer = null; }
        _rootWatcher?.Dispose();
        TherionWorkspace? ws;
        lock (_gate) { ws = _workspace; _workspace = null; }
        if (ws is not null) { try { await ws.DisposeAsync().ConfigureAwait(false); } catch { } }
    }
}
