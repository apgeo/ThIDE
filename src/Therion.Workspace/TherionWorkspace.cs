// Implementation Plan �6 � in-memory project / session.
// Loads a .thconfig (or any entry-point), BFS-walks `source` directives,
// parses each file (cache-backed), and re-parses on file changes. An edit that changes a file's
// `source`/`input` lines re-walks the graph, so the loaded set follows the files on disk.

using System.Collections.Immutable;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.Editing;

namespace Therion.Workspace;

public sealed class TherionWorkspace : IWorkspace
{
    private readonly IParseCache _cache;
    private readonly WorkspaceOptions _options;
    private readonly DebouncedFileWatcher _watcher;
    private readonly object _gate = new();
    // Serializes file-change handling (the watcher's timer callbacks can overlap) so two re-walks of
    // the include graph never interleave.
    private readonly object _reloadGate = new();
    private readonly Dictionary<string, ParseResult<TherionFile>> _files
        = new(FilePaths.Comparer);
    // Per loaded file (under _gate): where its snapshot came from, and a fingerprint of the text it
    // was parsed from (absent when unknown, e.g. a parse-cache hit). Together they tell a write of
    // text the workspace already parsed (our own save) from a real change.
    private readonly Dictionary<string, SnapshotOrigin> _origins = new(FilePaths.Comparer);
    private readonly Dictionary<string, TextFingerprint> _prints = new(FilePaths.Comparer);
    private long _version;

    // Parsed .xvi files by path, with the length and write time they were read at (under _xviGate).
    private readonly object _xviGate = new();
    private readonly Dictionary<string, XviCacheEntry> _xviCache = new(FilePaths.Comparer);

    private enum SnapshotOrigin
    {
        /// <summary>Parsed from the file on disk.</summary>
        Disk,
        /// <summary>An unsaved buffer overlaid by <see cref="OverlayBuffers"/> or <see cref="UpdateFileFromText"/>.</summary>
        Buffer,
        /// <summary>A buffer no longer overlaid whose text is what the file now holds (it was saved).</summary>
        SavedBuffer,
    }

    private sealed record XviCacheEntry(long Length, DateTime WriteTimeUtc, XviFile? File);

    public string? EntryPointPath { get; private set; }
    public ImmutableArray<string> LoadedFiles
    {
        get { lock (_gate) return _files.Keys.ToImmutableArray(); }
    }

    /// <summary>
    /// Changes whenever any file's snapshot changes (loaded, re-parsed, overlaid, dropped), and when an
    /// .xvi beside a loaded .th2 is written or deleted. Two equal values mean
    /// <see cref="BuildSemanticModel"/> would see the same parsed files.
    /// </summary>
    public long Version
    {
        get { lock (_gate) return _version; }
    }

    /// <summary>The options every file of this workspace is parsed with.</summary>
    public ParserOptions ParserOptions => _options.ParserOptions ?? ParserOptions.Default;

    public event EventHandler? WorkspaceChanged;

    public TherionWorkspace(IParseCache? cache = null, WorkspaceOptions? options = null, IDiskParseCache? diskCache = null)
    {
        _options = options ?? new WorkspaceOptions();
        if (cache is not null)
        {
            _cache = cache;
        }
        else if (_options.DisableDiskCache)
        {
            _cache = new InMemoryParseCache();
        }
        else
        {
            var disk = diskCache ?? new JsonDiskParseCache();
            _cache = new TieredParseCache(new InMemoryParseCache(), disk);
        }
        _watcher = new DebouncedFileWatcher();
        _watcher.FileChanged += OnFileChanged;
    }

    public async ValueTask LoadAsync(string entryPointPath, CancellationToken cancellationToken = default)
    {
        var full = Path.GetFullPath(entryPointPath);
        EntryPointPath = full;

        // Breadth-first, one level at a time: the files of a level are parsed in parallel, then
        // published in queue order. A plain FIFO walk visits the levels in this same order, so the
        // loaded set and its order are those of a serial walk; only the parsing overlaps.
        var visited = new HashSet<string>(FilePaths.Comparer);
        var level = new List<string> { full };
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Environment.ProcessorCount,
            CancellationToken = cancellationToken,
        };

        while (level.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var paths = new List<string>(level.Count);
            foreach (var path in level)
                if (visited.Add(path) && File.Exists(path)) paths.Add(path);

            // Watching a folder costs as much as parsing a small file, one folder at a time; it runs
            // alongside the parse instead of after it.
            var folders = paths.Select(p => Path.GetDirectoryName(p)!).Distinct(FilePaths.Comparer).ToList();
            var watching = Task.Run(() => { foreach (var folder in folders) _watcher.Watch(folder); }, CancellationToken.None);

            var parsed = new (ParseResult<TherionFile> Result, TextFingerprint? Print)[paths.Count];
            var dependencies = new List<string>[paths.Count];
            try
            {
                await Parallel.ForEachAsync(Enumerable.Range(0, paths.Count), parallel, (i, _) =>
                {
                    parsed[i] = ParseFile(paths[i]);
                    dependencies[i] = ExtractDependencies(paths[i], parsed[i].Result.Value).ToList();
                    return ValueTask.CompletedTask;
                }).ConfigureAwait(false);
            }
            finally
            {
                await watching.ConfigureAwait(false);
            }

            var next = new List<string>();
            for (int i = 0; i < paths.Count; i++)
            {
                lock (_gate) SetSnapshot(paths[i], parsed[i].Result, parsed[i].Print, SnapshotOrigin.Disk);
                next.AddRange(dependencies[i]);
            }
            level = next;
        }

        RaiseChanged();
    }

    public void InvalidateAll()
    {
        _cache.InvalidateAll();
        lock (_gate)
        {
            _files.Clear();
            _origins.Clear();
            _prints.Clear();
            _version++;
        }
        lock (_xviGate) _xviCache.Clear();
        RaiseChanged();
    }

    /// <summary>
    /// The snapshot of <paramref name="path"/> when it was parsed from exactly <paramref name="text"/>
    /// with <paramref name="options"/> (null = default) — what a parse of that text would give, so an
    /// editor opening the file can take it instead of parsing again. Null when the text, the options
    /// or the file differ, when the snapshot was parsed under another spelling of the path, or when
    /// the text it came from is not known.
    /// </summary>
    public ParseResult<TherionFile>? TryGetParse(string path, string text, ParserOptions? options)
    {
        if (!Equals(options ?? ParserOptions.Default, ParserOptions)) return null;
        var full = Path.GetFullPath(path);
        var print = TextFingerprint.Of(text);
        lock (_gate)
            return _prints.TryGetValue(full, out var known) && known == print && _files.TryGetValue(full, out var r)
                   && (r.Value is null || string.Equals(r.Value.Path, path, StringComparison.Ordinal))   // spans name this path
                ? r : null;
    }

    /// <summary>True while <paramref name="path"/> holds an unsaved buffer instead of the file on disk.</summary>
    public bool IsOverlaid(string path)
    {
        var full = Path.GetFullPath(path);
        lock (_gate) return _origins.TryGetValue(full, out var o) && o == SnapshotOrigin.Buffer;
    }

    /// <summary>True when any file holds an unsaved buffer (<see cref="IsOverlaid"/>).</summary>
    public bool HasOverlays
    {
        get { lock (_gate) return _origins.ContainsValue(SnapshotOrigin.Buffer); }
    }

    // Callers hold _gate.
    private void SetSnapshot(string path, ParseResult<TherionFile> result, TextFingerprint? print, SnapshotOrigin origin)
    {
        _files[path] = result;
        _origins[path] = origin;
        if (print is { } p) _prints[path] = p;
        else _prints.Remove(path);
        _version++;
    }

    // Callers hold _gate.
    private void RemoveSnapshot(string path)
    {
        if (!_files.Remove(path)) return;
        _origins.Remove(path);
        _prints.Remove(path);
        _version++;
    }

    /// <summary>Returns the latest parsed snapshot for <paramref name="path"/>, or <c>null</c>.</summary>
    public ParseResult<TherionFile>? TryGetFile(string path)
    {
        lock (_gate)
            return _files.TryGetValue(Path.GetFullPath(path), out var r) ? r : null;
    }

    /// <summary>
    /// Build a workspace-wide semantic snapshot (Plan �5, �5.1) � aggregates
    /// per-file <see cref="SemanticModel"/> + cross-file <see cref="XviIndex"/>
    /// and FileGraph edges. Parsed `.xvi` files in the workspace are picked
    /// up automatically by extension; pass <paramref name="extraXvi"/> to
    /// inject additional parsed XVI files known outside the loaded set.
    /// </summary>
    public WorkspaceSemanticModel BuildSemanticModel(IEnumerable<XviFile>? extraXvi = null)
    {
        Dictionary<string, ParseResult<TherionFile>> snapshot;
        lock (_gate) snapshot = new(_files, FilePaths.Comparer);

        var xviList = new List<XviFile>();
        if (extraXvi is not null) xviList.AddRange(extraXvi);
        // Auto-discover .xvi siblings of any loaded .th2 file (best-effort).
        xviList.AddRange(SiblingXviFiles(snapshot.Keys));

        return WorkspaceSemanticModel.Build(snapshot, xviList, fileExists: null, FilePaths.Comparer);
    }

    /// <summary>
    /// The parsed .xvi files in the folders holding a .th2 of <paramref name="paths"/>. Each folder is
    /// listed once, and a file is read and parsed again only when its length or write time changed
    /// since the last build; files no longer found are forgotten.
    /// </summary>
    private List<XviFile> SiblingXviFiles(IEnumerable<string> paths)
    {
        var folders = new HashSet<string>(FilePaths.Comparer);
        var found = new List<XviFile>();
        lock (_xviGate)
        {
            var seen = new HashSet<string>(FilePaths.Comparer);
            foreach (var path in paths)
            {
                if (!path.EndsWith(".th2", StringComparison.OrdinalIgnoreCase)) continue;
                var dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir) || !folders.Add(dir) || !Directory.Exists(dir)) continue;

                IEnumerable<FileInfo> files;
                try { files = new DirectoryInfo(dir).EnumerateFiles("*.xvi").ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

                foreach (var info in files)
                {
                    var xviPath = info.FullName;
                    seen.Add(xviPath);
                    if (_xviCache.TryGetValue(xviPath, out var entry)
                        && entry.Length == info.Length && entry.WriteTimeUtc == info.LastWriteTimeUtc)
                    {
                        if (entry.File is not null) found.Add(entry.File);
                        continue;
                    }
                    try
                    {
                        var parsed = new XviParser().Parse(xviPath, File.ReadAllText(xviPath));
                        _xviCache[xviPath] = new XviCacheEntry(info.Length, info.LastWriteTimeUtc, parsed.Value);
                        if (parsed.Value is not null) found.Add(parsed.Value);
                    }
                    catch
                    {
                        _xviCache.Remove(xviPath);   // skip unreadable; try again next build
                    }
                }
            }
            foreach (var stale in _xviCache.Keys.Where(k => !seen.Contains(k)).ToList())
                _xviCache.Remove(stale);
        }
        return found;
    }

    // Parses a loaded file from disk. The fingerprint is of the text parsed (null on a cache hit).
    private (ParseResult<TherionFile> Result, TextFingerprint? Print) ParseFile(string path)
    {
        var info = new FileInfo(path);
        var version = TherionSyntaxVersion.Default;
        var key = new ParseCacheKey(path, info.Length, info.LastWriteTimeUtc, version);

        // Cache entries are not keyed by parser mode, so a strict workspace neither reads nor fills them.
        bool cacheable = (_options.ParserOptions?.Mode ?? ParserMode.Lenient) == ParserMode.Lenient;
        if (cacheable && !_options.DisableDiskCache && _cache.TryGet(key, out var cached))
            return (cached, null);

        // EncodingResolver, not File.ReadAllText: a .th may declare `encoding iso-8859-1`, and reading
        // it as UTF-8 turns every accented survey name into a replacement character — which then
        // reaches the semantic model, the rename index, and anything that writes the file back out.
        var text = EncodingResolver.ReadAllText(path);
        var result = ParseText(path, text, _options.ParserOptions);
        if (cacheable) _cache.Set(key, result);
        return (result, TextFingerprint.Of(text));
    }

    // Parses text just read from the file at path (the cache is filled, not read: the text is known).
    private ParseResult<TherionFile> ParseDiskText(string path, string text)
    {
        var result = ParseText(path, text, _options.ParserOptions);
        if ((_options.ParserOptions?.Mode ?? ParserMode.Lenient) == ParserMode.Lenient)
        {
            try
            {
                var info = new FileInfo(path);
                _cache.Set(new ParseCacheKey(path, info.Length, info.LastWriteTimeUtc, TherionSyntaxVersion.Default), result);
            }
            catch (IOException) { /* the cache is an optimisation */ }
        }
        return result;
    }

    /// <summary>Parses <paramref name="text"/> as the file <paramref name="path"/> (by extension), without touching disk or the cache.</summary>
    /// <remarks>
    /// Public so callers that must work from the file's *current* text — rather than the snapshot the
    /// workspace parsed at load time — get the very dispatch the loader uses. Anything that re-emits a
    /// file (formatting) has to do this, or it rewrites the file from a stale tree.
    /// </remarks>
    public static ParseResult<TherionFile> ParseText(string path, string text)
        => ParseText(path, text, options: null);

    /// <summary>Like <see cref="ParseText(string, string)"/> with explicit parser options (null = default).</summary>
    public static ParseResult<TherionFile> ParseText(string path, string text, ParserOptions? options)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".th2"      => new Th2Parser().Parse(path, text, options),
            ".thconfig" => new ThconfigParser().Parse(path, text, options),
            ".thc"      => new ThconfigParser().Parse(path, text, options),
            ".th"       => new ThParser().Parse(path, text, options),
            _           => ProbeAndParse(path, text, options),
        };
    }

    /// <summary>
    /// Overlays an in-memory buffer for an already-loaded file (live "validate on type"): the file's
    /// parsed snapshot is replaced with the parse of <paramref name="text"/>, bypassing disk and the
    /// cache, so the next <see cref="BuildSemanticModel"/> reflects the unsaved edits. Call
    /// <see cref="ReloadFileFromDisk"/> to drop the overlay again.
    /// </summary>
    public void UpdateFileFromText(string path, string text)
    {
        var full = Path.GetFullPath(path);
        var result = ParseText(full, text, _options.ParserOptions);
        lock (_gate) SetSnapshot(full, result, TextFingerprint.Of(text), SnapshotOrigin.Buffer);
    }

    /// <summary>
    /// As <see cref="UpdateFileFromText"/>, with a parse the caller already made of <paramref name="text"/>
    /// (the editor's): that very <see cref="ParseResult{T}"/> becomes the snapshot, so a bind already made
    /// of it is reused by the next <see cref="BuildSemanticModel"/>. It is parsed again here only when
    /// <paramref name="parsedWith"/> (null = default) differs from <see cref="ParserOptions"/>, or when
    /// <paramref name="path"/> is not the full path the parse was made for.
    /// </summary>
    public void UpdateFileFromParse(string path, string text, ParseResult<TherionFile> parse, ParserOptions? parsedWith)
    {
        var full = Path.GetFullPath(path);
        bool usable = Equals(parsedWith ?? ParserOptions.Default, ParserOptions)
                      && string.Equals(full, path, StringComparison.Ordinal);
        var result = usable ? parse : ParseText(full, text, _options.ParserOptions);
        lock (_gate) SetSnapshot(full, result, TextFingerprint.Of(text), SnapshotOrigin.Buffer);
    }

    /// <summary>
    /// Brings the overlays in line with <paramref name="buffers"/>, the unsaved buffers as they are now:
    /// a buffer whose text was already overlaid is left alone, a new or changed one is overlaid (using
    /// its <see cref="BufferOverlay.Parse"/> when it has one), and a file overlaid before but no longer
    /// supplied (saved, reverted, closed) goes back to the file on disk. Only files already loaded are
    /// overlaid. Returns true when any snapshot changed (<see cref="Version"/> moved).
    /// </summary>
    public bool OverlayBuffers(IReadOnlyCollection<BufferOverlay> buffers)
    {
        lock (_reloadGate)
        {
            long before = Version;
            var supplied = new HashSet<string>(FilePaths.Comparer);
            var pending = new List<(string Full, BufferOverlay Buffer, TextFingerprint Print)>();
            foreach (var buffer in buffers)
            {
                string full;
                try { full = Path.GetFullPath(buffer.Path); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                supplied.Add(full);
                var print = TextFingerprint.Of(buffer.Text);
                lock (_gate)
                {
                    if (!_files.ContainsKey(full)) continue;
                    if (_origins.TryGetValue(full, out var origin) && origin == SnapshotOrigin.Buffer
                        && _prints.TryGetValue(full, out var known) && known == print)
                        continue;   // this very text is overlaid already
                }
                pending.Add((full, buffer, print));
            }

            // Drop overlays no longer supplied (the buffer was saved or its tab closed).
            List<string> dropped;
            lock (_gate)
                dropped = _origins.Where(kv => kv.Value == SnapshotOrigin.Buffer && !supplied.Contains(kv.Key))
                    .Select(kv => kv.Key).ToList();
            foreach (var path in dropped) ReloadFileFromDisk(path);

            foreach (var (full, buffer, print) in pending)
            {
                var result = buffer.Parse is { } parse
                             && Equals(buffer.ParsedWith ?? ParserOptions.Default, ParserOptions)
                             && string.Equals(full, buffer.Path, StringComparison.Ordinal)
                    ? parse
                    : ParseText(full, buffer.Text, _options.ParserOptions);
                lock (_gate) SetSnapshot(full, result, print, SnapshotOrigin.Buffer);
            }
            return Version != before;
        }
    }

    /// <summary>Re-parses <paramref name="path"/> from disk (cache-backed), undoing any buffer overlay.</summary>
    /// <remarks>
    /// A file the workspace no longer loads (an edit dropped its <c>input</c>) is left out. An overlay
    /// whose text is what the file now holds (the buffer was saved) is kept as the snapshot, unparsed.
    /// </remarks>
    public void ReloadFileFromDisk(string path)
    {
        var full = Path.GetFullPath(path);
        lock (_reloadGate)
        {
            lock (_gate) if (!_files.ContainsKey(full)) return;
            if (!File.Exists(full))
            {
                lock (_gate) if (_origins.TryGetValue(full, out var o) && o == SnapshotOrigin.Buffer) _origins[full] = SnapshotOrigin.SavedBuffer;
                return;
            }

            string text;
            try { text = EncodingResolver.ReadAllText(full); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;   // unreadable for now (a save in flight): the overlay stays, to be dropped next time
            }
            var print = TextFingerprint.Of(text);
            lock (_gate)
            {
                if (_prints.TryGetValue(full, out var known) && known == print && _origins.TryGetValue(full, out var origin))
                {
                    if (origin == SnapshotOrigin.Buffer) _origins[full] = SnapshotOrigin.SavedBuffer;
                    return;
                }
            }
            var result = ParseDiskText(full, text);
            lock (_gate) SetSnapshot(full, result, print, SnapshotOrigin.Disk);
        }
    }

    private static ParseResult<TherionFile> ProbeAndParse(string path, string text, ParserOptions? options)
    {
        // No extension (e.g., `thconfig`): assume thconfig.
        return new ThconfigParser().Parse(path, text, options);
    }

    /// <summary>
    /// Files pulled in by <paramref name="file"/> via <c>source</c>/<c>input</c>/<c>load</c>,
    /// recursing into nested survey/centreline blocks (see <see cref="SourceGraph"/>).
    /// </summary>
    private static IEnumerable<string> ExtractDependencies(string parentPath, TherionFile? file)
        => file is null
            ? System.Linq.Enumerable.Empty<string>()
            : SourceGraph.Dependencies(file, parentPath, File.Exists);

    private void OnFileChanged(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.EndsWith(".xvi", StringComparison.OrdinalIgnoreCase))
        {
            OnXviChanged(full);
            return;
        }
        lock (_reloadGate)
        {
            ParseResult<TherionFile>? previous;
            lock (_gate) if (!_files.TryGetValue(full, out previous)) return;

            _cache.Invalidate(full);
            if (!File.Exists(full))
            {
                // A deletion drops only the file: it is often transient (a VCS checkout, a
                // delete-and-rewrite save), and unloading everything it reaches would empty the model.
                lock (_gate) RemoveSnapshot(full);
            }
            else
            {
                var text = EncodingResolver.ReadAllText(full);
                var print = TextFingerprint.Of(text);
                bool savedBuffer = false;
                lock (_gate)
                {
                    if (_prints.TryGetValue(full, out var known) && known == print && _origins.TryGetValue(full, out var origin))
                    {
                        // The file holds the very text its snapshot was parsed from, so there is nothing to
                        // parse. A touch or a chmod changes nothing at all; a buffer that was saved now *is*
                        // the file, which is announced once (the snapshot itself is unchanged).
                        _origins[full] = SnapshotOrigin.Disk;
                        if (origin == SnapshotOrigin.Disk) return;
                        previous = null;
                        savedBuffer = true;
                    }
                }

                // An overlay does not walk the include graph, so an `input` the buffer added or removed is
                // followed now that it is saved (only files not loaded yet are parsed).
                if (savedBuffer) FollowIncludeGraph();

                if (previous is not null)
                {
                    var result = ParseDiskText(full, text);
                    lock (_gate) SetSnapshot(full, result, print, SnapshotOrigin.Disk);

                    // An added or removed `input`/`source` changes the include graph, not only this file.
                    var before = new HashSet<string>(ExtractDependencies(full, previous.Value), FilePaths.Comparer);
                    if (!before.SetEquals(ExtractDependencies(full, result.Value)))
                        FollowIncludeGraph();
                }
            }
        }
        RaiseChanged();
    }

    // The model reads the .xvi files beside each .th2 (sketch references and their diagnostics), but they
    // are not loaded files: a write or a delete of one is a change of the model all the same.
    private void OnXviChanged(string full)
    {
        var dir = Path.GetDirectoryName(full);
        lock (_gate)
        {
            if (!_files.Keys.Any(k => k.EndsWith(".th2", StringComparison.OrdinalIgnoreCase)
                                      && FilePaths.Comparer.Equals(Path.GetDirectoryName(k) ?? "", dir ?? "")))
                return;
            _version++;
        }
        RaiseChanged();
    }

    /// <summary>
    /// Re-walks the include graph from <see cref="EntryPointPath"/>: loads (and watches) the files it
    /// now reaches and drops the loaded files it no longer does. Already-loaded files keep their
    /// snapshot (and any buffer overlay); only new ones are parsed.
    /// </summary>
    private void FollowIncludeGraph()
    {
        if (EntryPointPath is not { } entry) return;

        var reached = new HashSet<string>(FilePaths.Comparer);
        var queue = new Queue<string>();
        queue.Enqueue(entry);
        while (queue.Count > 0)
        {
            var path = queue.Dequeue();
            if (!reached.Add(path)) continue;

            ParseResult<TherionFile>? result;
            lock (_gate) _files.TryGetValue(path, out result);
            if (result is null)
            {
                if (!File.Exists(path)) continue;
                var parsed = ParseFile(path);
                result = parsed.Result;
                lock (_gate) SetSnapshot(path, result, parsed.Print, SnapshotOrigin.Disk);
                _watcher.Watch(Path.GetDirectoryName(path)!);
            }

            foreach (var dep in ExtractDependencies(path, result.Value))
                queue.Enqueue(dep);
        }

        lock (_gate)
            foreach (var path in _files.Keys.ToList())
                if (!reached.Contains(path)) RemoveSnapshot(path);
    }

    private void RaiseChanged()
    {
        try { WorkspaceChanged?.Invoke(this, EventArgs.Empty); }
        catch { /* swallow */ }
    }

    public ValueTask DisposeAsync()
    {
        _watcher.Dispose();
        return ValueTask.CompletedTask;
    }
}
