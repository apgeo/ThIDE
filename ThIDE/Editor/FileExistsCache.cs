// Remembers File.Exists answers for a short while, so the editor's missing-file check does not probe
// the disk for every input/load/source line on every pass. An answer expires after a few seconds (a
// file created or deleted outside any watched folder is noticed on a later pass) and the whole cache
// is dropped when the workspace watcher reports a change or a document is saved.

using System;
using System.Collections.Concurrent;
using System.IO;

namespace ThIDE.Editor;

internal sealed class FileExistsCache
{
    /// <summary>The cache the editors share.</summary>
    public static FileExistsCache Shared { get; } = new(File.Exists, () => Environment.TickCount64, TimeSpan.FromSeconds(3));

    private readonly Func<string, bool> _probe;
    private readonly Func<long> _nowMs;
    private readonly long _ttlMs;
    private readonly ConcurrentDictionary<string, (bool Exists, long At)> _entries = new(StringComparer.Ordinal);

    public FileExistsCache(Func<string, bool> probe, Func<long> nowMs, TimeSpan timeToLive)
    {
        _probe = probe;
        _nowMs = nowMs;
        _ttlMs = (long)timeToLive.TotalMilliseconds;
    }

    /// <summary>Whether <paramref name="path"/> exists, from the cache while the answer is fresh. Thread-safe.</summary>
    public bool Exists(string path)
    {
        long now = _nowMs();
        if (_entries.TryGetValue(path, out var e) && now - e.At < _ttlMs) return e.Exists;
        bool exists;
        try { exists = _probe(path); }
        catch { exists = false; }
        _entries[path] = (exists, now);
        return exists;
    }

    /// <summary>Forgets every answer (the file system changed).</summary>
    public void Clear() => _entries.Clear();

    public int Count => _entries.Count;
}
