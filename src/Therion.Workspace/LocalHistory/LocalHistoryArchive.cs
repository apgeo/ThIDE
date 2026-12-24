// The local histories of all projects, each in its own folder, and the limits that hold for all of them
// together: an age, and a total size.

using System.Security.Cryptography;
using System.Text;
using Therion.Workspace.Editing;

namespace Therion.Workspace.LocalHistory;

/// <summary>A snapshot of a file and the history that holds it.</summary>
public sealed record LocalHistoryItem(LocalHistoryStore Store, LocalHistoryEntry Entry)
{
    public string FullPath => LocalHistoryRules.FullPathOf(Store.ProjectRoot, Entry.Path);
    /// <summary>The exact bytes, or null for a deletion and for content that is gone or damaged.</summary>
    public byte[]? Read() => Entry.Hash is { } hash ? Store.Read(hash) : null;
}

/// <summary>A file the history knows and the project no longer has.</summary>
/// <param name="Last">Its latest content.</param>
/// <param name="GoneSince">When ThIDE deleted it or git removed it; null when it went away some other way.</param>
/// <param name="NowAt">A project file with exactly that content: it was probably renamed or moved there.</param>
public sealed record MissingFile(string FullPath, LocalHistoryItem Last, DateTimeOffset? GoneSince, string? NowAt);

public sealed class LocalHistoryArchive(string root, Func<string, long?>? freeBytes = null)
{
    /// <summary>The folder all histories are in.</summary>
    public string Root { get; } = root;

    /// <summary>The history of the project at <paramref name="projectRoot"/> (nothing is created by asking).</summary>
    public LocalHistoryStore ForProject(string projectRoot)
    {
        var full = Path.TrimEndingDirectorySeparator(FilePaths.Full(projectRoot));
        var id = OperatingSystem.IsLinux() ? full : full.ToUpperInvariant();
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant()[..16];
        return new LocalHistoryStore(Path.Combine(Root, digest), full, freeBytes);
    }

    /// <summary>The histories there are.</summary>
    public IReadOnlyList<LocalHistoryStore> Projects()
    {
        if (!Directory.Exists(Root)) return [];
        var found = new List<LocalHistoryStore>();
        foreach (var folder in Directory.EnumerateDirectories(Root))
            if (LocalHistoryStore.RootIn(folder) is { } project) found.Add(new LocalHistoryStore(folder, project, freeBytes));
        return found;
    }

    /// <summary>What all histories take on disk, in bytes.</summary>
    public long UsedBytes() => Projects().Sum(p => p.UsedBytes());

    /// <summary>
    /// A file's snapshots, newest first, from every project it was edited in: the same file can be opened
    /// under its cave's folder one day and under the whole system's the next.
    /// </summary>
    public IReadOnlyList<LocalHistoryItem> HistoryOf(string path)
    {
        var full = FilePaths.Full(path);
        var items = new List<LocalHistoryItem>();
        foreach (var store in Projects())
        {
            var key = LocalHistoryRules.KeyFor(store.ProjectRoot, full);
            items.AddRange(store.Entries().Where(e => FilePaths.Comparer.Equals(e.Path, key)).Select(e => new LocalHistoryItem(store, e)));
        }
        // Stable: entries of one history keep their order even when the clock was set back.
        var ordered = items.Select(i => i.Store.Folder).Distinct().Count() <= 1 ? items : [.. items.OrderBy(i => i.Entry.Time)];
        // "Before …" repeats what the entry before it says when two histories are merged.
        var shown = new List<LocalHistoryItem>();
        foreach (var item in ordered)
            if (shown.Count == 0 || shown[^1].Entry.Hash != item.Entry.Hash) shown.Add(item);
        shown.Reverse();
        return shown;
    }

    /// <summary>The files under <paramref name="projectRoot"/> that have a history and are no longer there, the last to go first.</summary>
    public IReadOnlyList<MissingFile> MissingFiles(string projectRoot)
    {
        var folder = Path.TrimEndingDirectorySeparator(FilePaths.Full(projectRoot));
        var last = new Dictionary<string, (LocalHistoryItem Content, DateTimeOffset? Gone)>(FilePaths.Comparer);
        foreach (var store in Projects())
            foreach (var e in store.Entries())
            {
                var item = new LocalHistoryItem(store, e);
                var full = item.FullPath;
                if (Path.IsPathRooted(LocalHistoryRules.KeyFor(folder, full))) continue;
                var known = last.TryGetValue(full, out var had);
                if (e.IsDeletion) { if (known) last[full] = (had.Content, e.Time); }
                else if (!known || had.Content.Store == store || had.Content.Entry.Time <= e.Time) last[full] = (item, null);
            }

        var missing = last.Where(p => !File.Exists(p.Key)).ToList();
        if (missing.Count == 0) return [];
        var sizes = missing.Select(m => m.Value.Content.Entry.Size).Where(s => s > 0).ToHashSet();
        var present = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in LocalHistoryRules.Files(folder))
            try
            {
                if (sizes.Contains(new FileInfo(file).Length)) present.TryAdd(SourceFileIo.Digest(File.ReadAllBytes(file)), file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* not a candidate */ }

        return [.. missing
            .Select(m => new MissingFile(m.Key, m.Value.Content, m.Value.Gone, present.GetValueOrDefault(m.Value.Content.Entry.Hash!)))
            .OrderByDescending(m => m.GoneSince ?? m.Last.Entry.Time)];
    }

    // ---- limits --------------------------------------------------------------------------------

    /// <summary>
    /// Removes what is older than <paramref name="maxAge"/>, then the oldest snapshots until all
    /// histories together fit in <paramref name="maxBytes"/>. Within the age limit the newest snapshot of a
    /// file that still exists always stays, and the last content of a deleted file goes only after every
    /// older version of the others.
    /// </summary>
    public void Prune(TimeSpan maxAge, long maxBytes, DateTimeOffset now)
    {
        var oldest = now - maxAge;
        var stores = Projects();
        var sizes = new Dictionary<LocalHistoryStore, long>();
        foreach (var store in stores)
            try
            {
                store.Remove(all => all.Where(e => e.Time < oldest).Select(e => e.Id).ToHashSet(), oldest);
                sizes[store] = store.UsedBytes();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* busy or unreadable: next time */ }

        var used = sizes.Values.Sum();
        if (used <= maxBytes) return;

        // A little under the limit, so the next save does not prune again.
        var excess = used - maxBytes / 10 * 9;
        var chosen = new Dictionary<LocalHistoryStore, HashSet<string>>();
        var candidates = new List<(LocalHistoryStore Store, LocalHistoryEntry Entry, bool LastOfFile)>();
        var references = new Dictionary<(string Folder, string Hash), int>();
        foreach (var store in sizes.Keys)
        {
            IReadOnlyList<LocalHistoryEntry> entries;
            try { entries = store.Entries(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            // A project folder that is not there (an unplugged disk) says nothing about its files.
            var unknown = !Directory.Exists(store.ProjectRoot);
            foreach (var file in entries.Where(e => !e.IsDeletion).GroupBy(e => e.Path, FilePaths.Comparer))
            {
                var newest = file.Last();
                var exists = unknown || File.Exists(LocalHistoryRules.FullPathOf(store.ProjectRoot, file.Key));
                foreach (var e in file)
                {
                    var key = (store.Folder, e.Hash!);
                    references[key] = references.GetValueOrDefault(key) + 1;
                    if (e.Id != newest.Id || !exists) candidates.Add((store, e, e.Id == newest.Id));
                }
            }
        }
        foreach (var (store, entry, _) in candidates.OrderBy(c => c.LastOfFile).ThenBy(c => c.Entry.Time))
        {
            if (excess <= 0) break;
            if (!chosen.TryGetValue(store, out var ids)) chosen[store] = ids = [];
            ids.Add(entry.Id);
            if (--references[(store.Folder, entry.Hash!)] == 0) excess -= entry.Stored;
        }
        foreach (var (store, ids) in chosen)
            try { store.Remove(_ => ids, oldest); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next time */ }
    }

    /// <summary>Removes the histories of all projects.</summary>
    /// <exception cref="IOException">Something could not be removed; the rest is.</exception>
    public void DeleteAll()
    {
        Exception? failed = null;
        if (!Directory.Exists(Root)) return;
        // By folder, not by Projects(): one whose project.json is damaged goes too.
        foreach (var folder in Directory.EnumerateDirectories(Root))
            try { new LocalHistoryStore(folder, LocalHistoryStore.RootIn(folder) ?? "").Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed ??= ex; }
        if (failed is not null) throw new IOException(failed.Message, failed);
    }
}
