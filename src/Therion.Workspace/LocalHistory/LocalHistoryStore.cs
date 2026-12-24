// The local history of one project, in a folder of its own:
//   project.json           the project's folder
//   index.jsonl            one line per snapshot, oldest first, only ever added to (pruning rewrites it)
//   objects/ab/ab12….gz    each distinct content once, named by its SHA-256
//   lock                   held while the folder is changed, so two ThIDE windows take turns
// Reading takes no lock, so a busy writer never holds up the timeline: the index only grows or is replaced whole.
// A crash can cut the last index line short or leave a content no line names: the first is skipped when
// read, the second removed later. Content is checked against its name when read, so a damaged one is
// reported as missing, never handed out as the user's file.

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Therion.Workspace.Editing;

namespace Therion.Workspace.LocalHistory;

/// <summary>Another process kept the history busy for too long.</summary>
public sealed class LocalHistoryBusyException(string folder) : IOException(
    $"The local history in '{folder}' is in use by another program.", OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : 16);

public sealed class LocalHistoryStore
{
    private const string IndexName = "index.jsonl";
    private const string ObjectsName = "objects";
    private const string ProjectName = "project.json";
    private const string LockName = "lock";

    /// <summary>The history stops growing when the disk has less than this left: the space is the user's.</summary>
    internal const long DiskReserve = 200L * 1024 * 1024;

    private readonly Func<string, long?> _freeBytes;

    internal LocalHistoryStore(string folder, string projectRoot, Func<string, long?>? freeBytes = null)
    {
        Folder = folder;
        ProjectRoot = projectRoot;
        _freeBytes = freeBytes ?? FreeBytes;
    }

    /// <summary>Where this history is kept.</summary>
    public string Folder { get; }
    /// <summary>The project folder it belongs to.</summary>
    public string ProjectRoot { get; }

    internal TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(15);

    private string IndexPath => Path.Combine(Folder, IndexName);
    private string ObjectsPath => Path.Combine(Folder, ObjectsName);
    private string ObjectPath(string hash) => Path.Combine(ObjectsPath, hash[..2], hash + ".gz");

    // ---- reading -------------------------------------------------------------------------------

    /// <summary>Every entry, in the order recorded. Empty when there is no history.</summary>
    public IReadOnlyList<LocalHistoryEntry> Entries() => ReadIndex();

    /// <summary>The bytes of a content, or null when they are gone or damaged.</summary>
    public byte[]? Read(string hash)
    {
        try
        {
            using var file = new FileStream(ObjectPath(hash), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var content = new MemoryStream();
            gzip.CopyTo(content);
            var bytes = content.ToArray();
            return SourceFileIo.Digest(bytes) == hash ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    private List<LocalHistoryEntry> ReadIndex()
    {
        var entries = new List<LocalHistoryEntry>();
        ReadOnlySpan<byte> rest;
        try
        {
            using var index = new FileStream(IndexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var bytes = new MemoryStream();
            index.CopyTo(bytes);
            rest = bytes.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return entries; }
        while (!rest.IsEmpty)
        {
            var end = rest.IndexOf((byte)'\n');
            var line = end < 0 ? rest : rest[..end];
            rest = end < 0 ? default : rest[(end + 1)..];
            if (!line.IsEmpty && LocalHistoryEntry.FromLine(line) is { } entry) entries.Add(entry);
        }
        return entries;
    }

    // ---- recording -----------------------------------------------------------------------------

    /// <summary>
    /// Adds snapshots, in order. One equal to the file's latest is left out. The contents are on disk
    /// before the lines that name them.
    /// </summary>
    /// <exception cref="IOException">Nothing more could be written (full disk, lost drive, busy).</exception>
    public void Add(IReadOnlyList<LocalHistorySnapshot> snapshots)
    {
        if (snapshots.Count == 0) return;
        PrivateFolder(Folder);
        using var held = Lock();
        var latest = new Dictionary<string, string?>(FilePaths.Comparer);
        foreach (var e in ReadIndex()) latest[e.Path] = e.Hash;

        if (_freeBytes(Folder) is { } free && free - snapshots.Sum(s => s.Content?.LongLength ?? 0) < DiskReserve)
            throw new IOException("The disk is almost full.", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);

        WriteProjectFile();
        var lines = new StringBuilder();
        try
        {
            foreach (var s in snapshots)
            {
                var key = LocalHistoryRules.KeyFor(ProjectRoot, s.FullPath);
                var hash = s.Content is { } content ? SourceFileIo.Digest(content) : null;
                var known = latest.TryGetValue(key, out var last);
                if (known ? last == hash : hash is null)
                {
                    // The same again, or the deletion of a file never seen. The caller may rely on the content: damaged, it is written again.
                    if (hash is not null) WriteObject(hash, s.Content!);
                    continue;
                }
                var stored = hash is null ? 0 : WriteObject(hash, s.Content!);
                lines.Append(new LocalHistoryEntry(Guid.NewGuid().ToString("N")[..16], s.Time, key, hash,
                    s.Content?.LongLength ?? 0, stored, s.Cause, s.Before).ToLine()).Append('\n');
                latest[key] = hash;
            }
        }
        finally
        {
            // Also when a later content failed: the earlier ones are complete.
            if (lines.Length > 0) AppendIndex(Encoding.UTF8.GetBytes(lines.ToString()));
        }
    }

    private void AppendIndex(byte[] lines)
    {
        using var index = Open(IndexPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (index.Length > 0)
        {
            // A line a crash cut short: start on a new one.
            index.Seek(-1, SeekOrigin.End);
            var complete = index.ReadByte() == '\n';
            index.Seek(0, SeekOrigin.End);
            if (!complete) index.WriteByte((byte)'\n');
        }
        index.Write(lines);
        index.Flush(flushToDisk: true);
    }

    private long WriteObject(string hash, byte[] content)
    {
        var path = ObjectPath(hash);
        // One that is there but damaged is written again.
        if (File.Exists(path) && Read(hash) is not null) return new FileInfo(path).Length;
        PrivateFolder(Path.GetDirectoryName(path)!);
        WriteWhole(path, file =>
        {
            using var gzip = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
            gzip.Write(content);
        });
        return new FileInfo(path).Length;
    }

    private void WriteProjectFile()
    {
        var path = Path.Combine(Folder, ProjectName);
        if (RootIn(Folder) is { } known && known == ProjectRoot) return;
        WriteWhole(path, file => JsonSerializer.Serialize(file, new Dictionary<string, string> { ["root"] = ProjectRoot }));
    }

    /// <summary>The project folder a history folder was made for, or null when it does not say.</summary>
    internal static string? RootIn(string folder)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, ProjectName)));
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("root", out var root)
                && root.ValueKind == JsonValueKind.String ? root.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // ---- pruning and deleting ------------------------------------------------------------------

    /// <summary>
    /// Removes entries, then the contents no entry names any more. A content without an entry (a crash
    /// between the two writes) goes once it is older than <paramref name="orphansBefore"/>.
    /// </summary>
    internal void Remove(Func<IReadOnlyList<LocalHistoryEntry>, IReadOnlySet<string>> choose, DateTimeOffset orphansBefore)
    {
        if (!Directory.Exists(Folder)) return;
        using var held = Lock();
        var all = ReadIndex();
        var ids = choose(all);
        var gone = all.Where(e => ids.Contains(e.Id)).ToList();
        var left = all.Where(e => !ids.Contains(e.Id)).ToList();

        // The deletion of a file none of whose contents is left says nothing useful.
        var withContent = left.Where(e => !e.IsDeletion).Select(e => e.Path).ToHashSet(FilePaths.Comparer);
        var kept = left.Where(e => withContent.Contains(e.Path)).ToList();

        // The index first: a crash in between leaves contents without an entry, never the reverse.
        if (kept.Count != all.Count)
            WriteWhole(IndexPath, file => file.Write(Encoding.UTF8.GetBytes(string.Concat(kept.Select(e => e.ToLine() + "\n")))));

        var named = kept.Where(e => e.Hash is not null).Select(e => e.Hash!).ToHashSet(StringComparer.Ordinal);
        foreach (var hash in gone.Where(e => e.Hash is not null).Select(e => e.Hash!).Distinct())
            if (!named.Contains(hash)) TryDelete(ObjectPath(hash));

        if (!Directory.Exists(ObjectsPath)) return;
        foreach (var file in Directory.EnumerateFiles(ObjectsPath, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            var hash = name.EndsWith(".gz", StringComparison.Ordinal) ? name[..^3] : null;
            if ((hash is null || !named.Contains(hash)) && File.GetLastWriteTimeUtc(file) < orphansBefore.UtcDateTime) TryDelete(file);
        }
    }

    /// <summary>Removes the whole history of the project.</summary>
    /// <exception cref="IOException">Something could not be removed.</exception>
    public void Delete()
    {
        if (!Directory.Exists(Folder)) return;
        using (Lock())
        {
            File.Delete(IndexPath);
            if (Directory.Exists(ObjectsPath)) Directory.Delete(ObjectsPath, recursive: true);
            foreach (var file in Directory.EnumerateFiles(Folder))
                if (Path.GetFileName(file) != LockName) File.Delete(file);
        }
        // The empty lock file stays: another window may be waiting for it.
    }

    /// <summary>What the history takes on disk, in bytes.</summary>
    public long UsedBytes()
    {
        try
        {
            return !Directory.Exists(Folder) ? 0
                : new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }

        // A file another window removed meanwhile.
        static long Length(FileInfo f) { try { return f.Length; } catch (IOException) { return 0; } }
    }

    // ---- files ---------------------------------------------------------------------------------

    private FileStream Lock()
    {
        var deadline = Environment.TickCount64 + (long)LockTimeout.TotalMilliseconds;
        for (var pause = 5; ; pause = Math.Min(pause * 2, 100))
        {
            try { return Open(Path.Combine(Folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (ex is not (DirectoryNotFoundException or FileNotFoundException or PathTooLongException))
            {
                if (Environment.TickCount64 >= deadline) throw new LocalHistoryBusyException(Folder);
                Thread.Sleep(pause);
            }
        }
    }

    // Written beside and moved into place, so the name never stands for half a file.
    private static void WriteWhole(string path, Action<Stream> write)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var file = Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(file);
                file.Flush(flushToDisk: true);
            }
            for (var attempt = 1; ; attempt++)
                try { File.Move(temporary, path, overwrite: true); break; }
                catch (Exception ex) when (OperatingSystem.IsWindows() && attempt < 6 && ex is (IOException or UnauthorizedAccessException))
                {
                    // Windows refuses while a window reads the old one, which takes a moment.
                    Thread.Sleep(20 * attempt);
                }
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    // Survey data: readable by the user alone where the system has file modes (on Windows the user's
    // own data folder already is).
    private static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share)
    {
        var options = new FileStreamOptions { Mode = mode, Access = access, Share = share };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal static void PrivateFolder(string folder)
    {
        if (OperatingSystem.IsWindows()) { Directory.CreateDirectory(folder); return; }
        const UnixFileMode own = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder, own);
        else if (File.GetUnixFileMode(folder) != own) File.SetUnixFileMode(folder, own);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* removed at a later prune */ }
    }

    private static long? FreeBytes(string folder)
    {
        try { return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(folder))! : folder).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
