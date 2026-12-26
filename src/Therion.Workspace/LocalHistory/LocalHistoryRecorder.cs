// Takes the snapshots: hears of every write through FileChanges, reads what the file holds before it is
// written over, and hands both to one background worker that writes them to the archive in order. The
// write itself never waits for the history and never sees a failure of it.
//
// What must be safe before something else goes on (a restore, a delete, git changing the folder) is
// recorded with KeepAsync, which answers when it is on disk.

using System.Threading.Channels;
using Therion.Workspace.Editing;

namespace Therion.Workspace.LocalHistory;

/// <param name="MaxFileBytes">Larger files are not kept.</param>
public sealed record LocalHistoryOptions(bool Enabled, TimeSpan MaxAge, long MaxBytes, long MaxFileBytes);

public sealed class LocalHistoryRecorder : IFileChangeObserver, IAsyncDisposable
{
    /// <summary>Contents waiting to be written may take this much memory; beyond it new ones are left out.</summary>
    internal const long MaxPendingBytes = 256L * 1024 * 1024;
    /// <summary>The project's sources held in memory while git changes the folder.</summary>
    private const long MaxWatchedBytes = 128L * 1024 * 1024;

    private sealed record Job(LocalHistoryStore? Store, LocalHistorySnapshot? Snapshot, TaskCompletionSource<bool>? Done, Action? Run);

    private readonly Func<string?> _projectRoot;
    private readonly Func<LocalHistoryOptions> _options;
    private readonly Func<string, bool> _excluded;
    private readonly Action<Exception>? _failed;
    private readonly TimeProvider _clock;
    private readonly Channel<Job> _jobs = Channel.CreateUnbounded<Job>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _worker;
    private readonly IDisposable _observing;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _touched = new(FilePaths.Comparer);
    private long _touch;
    private int _watching;
    private long _pendingBytes;
    private long _writtenSincePrune;

    /// <param name="projectRoot">The open project's folder, or null.</param>
    /// <param name="excluded">Files never kept, by full path (read-only copies of a project).</param>
    /// <param name="failed">Told, on the worker, why something could not be recorded.</param>
    public LocalHistoryRecorder(LocalHistoryArchive archive, Func<string?> projectRoot, Func<LocalHistoryOptions> options,
        Func<string, bool>? excluded = null, Action<Exception>? failed = null, TimeProvider? clock = null)
    {
        Archive = archive;
        _projectRoot = projectRoot;
        _options = options;
        _excluded = excluded ?? (_ => false);
        _failed = failed;
        _clock = clock ?? TimeProvider.System;
        _worker = Task.Run(WorkAsync);
        _observing = FileChanges.Observe(this);
    }

    public LocalHistoryArchive Archive { get; }

    /// <summary>Raised on the worker after something was recorded.</summary>
    public event Action? Recorded;

    // ---- what ThIDE writes ---------------------------------------------------------------------

    void IFileChangeObserver.Changing(string path, FileChangeCause cause)
    {
        if (Accept(path, cause) is not { } at) return;
        Touch(at.Path);
        if (ReadUpTo(at.Path, _options().MaxFileBytes) is { } content) Enqueue(at.Store, at.Path, content, cause, before: true);
    }

    void IFileChangeObserver.Changed(string path, byte[]? content, FileChangeCause cause)
    {
        if (Accept(path, cause) is not { } at) return;
        Touch(at.Path);
        if (cause == FileChangeCause.Export) return;   // generated; only what it replaced matters
        if (content is null || content.LongLength <= _options().MaxFileBytes) Enqueue(at.Store, at.Path, content, cause, before: false);
    }

    /// <summary>
    /// Another program wrote the file: records what it holds now. Not while git is changing the folder
    /// (<see cref="WatchFolderAsync"/> records that), and not an empty file, which is one being written.
    /// </summary>
    public void ChangedOutside(string path)
    {
        if (Volatile.Read(ref _watching) > 0 || Accept(path, FileChangeCause.Outside) is not { } at) return;
        if (ReadUpTo(at.Path, _options().MaxFileBytes) is not { Length: > 0 } content) return;
        Touch(at.Path);
        Enqueue(at.Store, at.Path, content, FileChangeCause.Outside, before: false);
    }

    private (LocalHistoryStore Store, string Path)? Accept(string path, FileChangeCause cause)
    {
        if (!_options().Enabled || _projectRoot() is not { Length: > 0 } root) return null;
        var full = Real(path);
        root = FilePaths.Full(root);
        return _excluded(full) || _excluded(root) || !LocalHistoryRules.IsRecordable(root, full, cause) ? null : (Archive.ForProject(root), full);
    }

    /// <summary>The file a path stands for: a link is written through, so its target is what changes.</summary>
    public static string Real(string path) => FilePaths.Full(SourceFileIo.LinkTargetOf(FilePaths.Full(path)));

    private void Touch(string path)
    {
        lock (_gate) _touched[path] = ++_touch;
    }

    private void Enqueue(LocalHistoryStore store, string path, byte[]? content, FileChangeCause cause, bool before)
    {
        var size = content?.LongLength ?? 0;
        if (Interlocked.Add(ref _pendingBytes, size) > MaxPendingBytes)
        {
            Interlocked.Add(ref _pendingBytes, -size);
            _failed?.Invoke(new IOException("The local history cannot keep up; a version was left out."));
            return;
        }
        _jobs.Writer.TryWrite(new Job(store, new LocalHistorySnapshot(path, content, cause, before, _clock.GetLocalNow()), null, null));
    }

    private static byte[]? ReadUpTo(string path, long limit)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > limit) return null;
            using var content = new MemoryStream((int)file.Length);
            file.CopyTo(content);
            return content.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- what must be kept before going on -------------------------------------------------------

    /// <summary>
    /// Records content and answers when it is safely on disk: true when it is (or already was). Works
    /// with the history turned off and for any size, for the caller that is about to replace it.
    /// </summary>
    /// <param name="projectRoot">The project to record it in when none is open.</param>
    public Task<bool> KeepAsync(string path, byte[] content, FileChangeCause cause, string? projectRoot = null)
    {
        if ((_projectRoot() ?? projectRoot) is not { Length: > 0 } root) return Task.FromResult(false);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Add(ref _pendingBytes, content.LongLength);
        var full = Real(path);
        Touch(full);
        var job = new Job(Archive.ForProject(root), new LocalHistorySnapshot(full, content, cause, true, _clock.GetLocalNow()), done, null);
        if (!_jobs.Writer.TryWrite(job)) done.SetResult(false);
        return done.Task;
    }

    /// <summary>
    /// Keeps files that another program is about to delete or replace: given by path, a folder standing
    /// for the files in it. Sources come first, then small files; what does not fit in half the
    /// history's size is left out. Answers with the files kept, once they are on disk.
    /// </summary>
    public async Task<IReadOnlyList<string>> KeepFilesAsync(IReadOnlyCollection<string> paths, FileChangeCause cause)
    {
        var options = _options();
        var kept = new List<string>();
        if (!options.Enabled || paths.Count == 0) return kept;
        var files = await Task.Run(() => paths.SelectMany(p => Directory.Exists(p) ? LocalHistoryRules.Files(p) : [p])
            .Where(f => Accept(f, cause) is not null)
            .Select(f => (Path: f, Size: SizeOf(f)))
            .Where(f => f.Size >= 0 && f.Size <= options.MaxFileBytes)
            .OrderByDescending(f => LocalHistoryRules.IsSource(f.Path)).ThenBy(f => f.Size).ToList()).ConfigureAwait(false);
        var room = options.MaxBytes / 2;
        // A few at a time: they are written together, and not all are in memory at once.
        foreach (var chunk in files.TakeWhile(f => (room -= f.Size) >= 0).ToList().Chunk(16))
        {
            var writing = new List<(string File, Task<bool> Done)>();
            foreach (var (file, _) in chunk)
                if (await Task.Run(() => ReadUpTo(file, options.MaxFileBytes)).ConfigureAwait(false) is { } content)
                    writing.Add((file, KeepAsync(file, content, cause)));
            foreach (var (file, done) in writing)
                if (await done.ConfigureAwait(false)) kept.Add(file);
        }
        return kept;
    }

    /// <summary>Records that kept files are gone.</summary>
    public void Deleted(IReadOnlyList<string> files)
    {
        foreach (var file in files)
            if (!File.Exists(file) && Accept(file, FileChangeCause.Delete) is { } at)
                Enqueue(at.Store, at.Path, null, FileChangeCause.Delete, before: false);
    }

    private static long SizeOf(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return -1; }
    }

    /// <summary>
    /// Before another program (git) changes files of the open project: keeps <paramref name="atRisk"/>
    /// (the files with changes git does not have) at once, and remembers the Therion sources. Disposing
    /// the result, when the program is done, records each source that changed as it was and as it is now.
    /// Untouched files are not recorded.
    /// </summary>
    public async Task<IAsyncDisposable> WatchFolderAsync(IReadOnlyCollection<string> atRisk, FileChangeCause cause)
    {
        if (!_options().Enabled || _projectRoot() is not { Length: > 0 } root || _excluded(FilePaths.Full(root))) return new FolderWatch(null);
        var max = _options().MaxFileBytes;
        Interlocked.Increment(ref _watching);
        try
        {
            await KeepFilesAsync(atRisk, cause).ConfigureAwait(false);

            long since;
            lock (_gate) since = _touch;
            var before = await Task.Run(() => Sources(root, max)).ConfigureAwait(false);
            return new FolderWatch(async () =>
            {
                try { await Task.Run(() => RecordChanges(root, before, since, cause)).ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref _watching); }
            });
        }
        catch
        {
            Interlocked.Decrement(ref _watching);
            throw;
        }
    }

    private static Dictionary<string, byte[]> Sources(string root, long maxFile)
    {
        var sources = new Dictionary<string, byte[]>(FilePaths.Comparer);
        var room = MaxWatchedBytes;
        foreach (var file in LocalHistoryRules.Files(FilePaths.Full(root)).Where(LocalHistoryRules.IsSource))
            if (ReadUpTo(file, Math.Min(maxFile, room)) is { } content)
            {
                sources[file] = content;
                room -= content.LongLength;
            }
        return sources;
    }

    private void RecordChanges(string root, Dictionary<string, byte[]> before, long since, FileChangeCause cause)
    {
        var after = Sources(root, _options().MaxFileBytes);
        foreach (var (file, old) in before)
        {
            var there = after.TryGetValue(file, out var now);
            if (there ? old.AsSpan().SequenceEqual(now) : File.Exists(file)) continue;
            if (Accept(file, cause) is not { } at) continue;
            // Saved by ThIDE meanwhile: that write recorded what it found, and this is older.
            bool written;
            lock (_gate) written = _touched.TryGetValue(at.Path, out var t) && t > since;
            if (!written) Enqueue(at.Store, at.Path, old, cause, before: true);
            Enqueue(at.Store, at.Path, now, cause, before: false);
        }
        foreach (var (file, now) in after)
            if (!before.ContainsKey(file) && Accept(file, cause) is { } at) Enqueue(at.Store, at.Path, now, cause, before: false);
    }

    private sealed class FolderWatch(Func<Task>? end) : IAsyncDisposable
    {
        private Func<Task>? _end = end;
        public async ValueTask DisposeAsync()
        {
            try { if (Interlocked.Exchange(ref _end, null) is { } record) await record().ConfigureAwait(false); }
            catch (Exception) { /* the history must not fail the operation it watched */ }
        }
    }

    // ---- the worker ------------------------------------------------------------------------------

    /// <summary>Completes when everything recorded so far is on disk (or could not be written).</summary>
    public Task FlushAsync() => RunAsync(() => { });

    /// <summary>Applies the limits now.</summary>
    public Task PruneAsync() => RunAsync(PruneNow);

    /// <summary>Removes the history of the project at <paramref name="projectRoot"/>.</summary>
    public Task DeleteProjectAsync(string projectRoot) => RunAsync(() => Archive.ForProject(projectRoot).Delete());

    /// <summary>Removes the histories of all projects.</summary>
    public Task DeleteAllAsync() => RunAsync(Archive.DeleteAll);

    private Task RunAsync(Action run)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _jobs.Writer.TryWrite(new Job(null, null, done, run)) ? done.Task : Task.CompletedTask;
    }

    private async Task WorkAsync()
    {
        var batch = new List<Job>();
        while (await _jobs.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (_jobs.Reader.TryRead(out var job))
            {
                // Snapshots that follow each other go in together; anything else ends the batch.
                if (batch.Count > 0 && (job.Store is null || job.Store.Folder != batch[0].Store!.Folder || batch.Count >= 200)) Write(batch);
                if (job.Run is not null) Run(job);
                else batch.Add(job);
            }
            Write(batch);
            if (Interlocked.Read(ref _writtenSincePrune) > Math.Max(1, _options().MaxBytes / 20))
                try { PruneNow(); }
                catch (Exception ex) { Report(ex); }
        }
    }

    private void PruneNow()
    {
        Interlocked.Exchange(ref _writtenSincePrune, 0);
        var o = _options();
        Archive.Prune(o.MaxAge, o.MaxBytes, _clock.GetUtcNow());
    }

    private static void Run(Job job)
    {
        try { job.Run!(); job.Done!.TrySetResult(true); }
        catch (Exception ex) { job.Done!.TrySetException(ex); }
    }

    private void Write(List<Job> batch)
    {
        if (batch.Count == 0) return;
        var size = batch.Sum(j => j.Snapshot!.Content?.LongLength ?? 0);
        var written = false;
        try
        {
            batch[0].Store!.Add([.. batch.Select(j => j.Snapshot!)]);
            Interlocked.Add(ref _writtenSincePrune, size);
            written = true;
        }
        catch (Exception ex) { Report(ex); }
        Interlocked.Add(ref _pendingBytes, -size);
        foreach (var job in batch) job.Done?.TrySetResult(written);
        batch.Clear();
        if (!written) return;
        try { Recorded?.Invoke(); }
        catch (Exception) { /* the worker goes on */ }
    }

    private void Report(Exception ex)
    {
        try { _failed?.Invoke(ex); }
        catch (Exception) { /* the worker goes on */ }
    }

    /// <summary>Stops listening and writes what is waiting.</summary>
    public async ValueTask DisposeAsync()
    {
        _observing.Dispose();
        _jobs.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }
}
