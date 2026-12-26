// Parsed files kept on disk between sessions, so that opening a project again parses only what changed.
//
// An entry is found by the content of the file, not by its size and time: its name is a hash of the
// file's bytes and path, the parser options and the build of the parser. An entry can therefore never be
// out of date - a changed file, another ThIDE version or other options simply look for another name -
// and two versions of a file (two branches, say) are both kept. Entries nobody asks for are removed by
// age and by total size.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Workspace;

/// <summary>
/// A folder of parsed Therion files. Pass one to <see cref="TherionWorkspace"/> to use it; without one a
/// workspace writes nothing. Safe to share between workspaces, threads and processes. Every operation is
/// best effort: a missing, damaged or unwritable entry only means the file is parsed.
/// </summary>
public sealed class ParsedTreeCache
{
    /// <summary>Default for the total size of the entries kept.</summary>
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    /// <summary>Entries not used for this long are removed.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(60);

    private const string Extension = ".tree";
    private const string UnfinishedExtension = ".tmp";
    private const uint Magic = 0x31545054;   // "TPT1"
    private const int HeaderBytes = 4 + 8 + 4 + 8;   // magic, hash of the rest, text length, text hash

    // Another build of the parser may give another tree for the same text, and another build of this
    // library may store it differently.
    private static readonly byte[] Build =
        [.. typeof(SourceSpan).Module.ModuleVersionId.ToByteArray(),
         .. typeof(TherionFile).Module.ModuleVersionId.ToByteArray(),
         .. typeof(ParsedTreeCache).Module.ModuleVersionId.ToByteArray()];

    private readonly long _maxBytes;
    private readonly object _gate = new();
    private readonly object _io = new();   // held for one write, a trim or a clear
    private readonly Queue<Pending> _queue = new();
    private Task _writing = Task.CompletedTask;

    /// <summary>A parse to keep under <paramref name="Name"/>.</summary>
    internal sealed record Pending(string Name, string Path, ParseResult<TherionFile> Parse, TextFingerprint Print);

    /// <param name="folder">Where the entries live; null for <see cref="DefaultFolder"/>. It is created when needed.</param>
    /// <param name="maxBytes">Total size kept; the entries used longest ago go first.</param>
    public ParsedTreeCache(string? folder = null, long maxBytes = DefaultMaxBytes)
    {
        Folder = folder ?? DefaultFolder;
        _maxBytes = maxBytes;
    }

    public string Folder { get; }

    /// <summary>While false nothing is read or written. What is already kept stays until <see cref="Clear"/>.</summary>
    public bool Enabled { get => _enabled; set => _enabled = value; }
    private volatile bool _enabled = true;

    /// <summary>The <c>parsed</c> folder in the user's ThIDE cache folder.</summary>
    public static string DefaultFolder => Path.Combine(CacheRoot, "parsed");

    private static string CacheRoot
    {
        get
        {
            if (UserFolders.CacheOverride is { } profileCache) return Path.Combine(profileCache, "thide");
            if (OperatingSystem.IsWindows())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThIDE", "cache");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsMacOS()) return Path.Combine(home, "Library", "Caches", "ThIDE");
            var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            return Path.Combine(string.IsNullOrEmpty(xdg) ? Path.Combine(home, ".cache") : xdg, "thide");
        }
    }

    /// <summary>The name of the entry for a file holding <paramref name="content"/>.</summary>
    internal static string NameFor(string path, byte[] content, ParserOptions? options)
    {
        options ??= ParserOptions.Default;
        var checks = options.EffectiveValidation;
        var described = string.Join('\n', path, options.Mode, options.Version, options.PreserveTrivia,
            checks.Enabled, (int)checks.Categories,
            string.Join('\t', (checks.DisabledSections ?? []).Order(StringComparer.Ordinal)));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Build);
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(described)));
        hash.AppendData(content);
        return Convert.ToHexString(hash.GetHashAndReset(), 0, 20);
    }

    internal bool TryGet(string name, string path, out ParseResult<TherionFile> parse, out TextFingerprint print)
    {
        parse = null!;
        print = default;
        var file = Path.Combine(Folder, name + Extension);
        try
        {
            if (!Enabled || !File.Exists(file)) return false;
            var data = File.ReadAllBytes(file);
            if (data.Length < HeaderBytes
                || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic
                || BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(4)) != TextFingerprint.HashOf(data.AsSpan(12)))
                return false;   // damaged; the parse that follows replaces it

            print = new TextFingerprint(
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12)),
                BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(16)));
            parse = ParsedTreeReader.Read(path, data, HeaderBytes);

            // The write time says when an entry was last useful; a day's precision is enough.
            var now = DateTime.UtcNow;
            if (now - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(1)) File.SetLastWriteTimeUtc(file, now);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return parse is not null;   // read, but its time could not be set
        }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            parse = null!;
            return false;
        }
    }

    /// <summary>Writes <paramref name="parses"/> in the background, one at a time, then removes what is too old or too much.</summary>
    internal void Keep(IEnumerable<Pending> parses)
    {
        lock (_gate)
        {
            if (!Enabled) return;
            bool idle = _queue.Count == 0 && _writing.IsCompleted;
            foreach (var parse in parses) _queue.Enqueue(parse);
            if (idle && _queue.Count > 0)
                _writing = Task.Factory.StartNew(WriteQueued, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    /// <summary>Completes when everything handed over so far is on disk.</summary>
    internal Task WhenWritten()
    {
        lock (_gate) return _writing;
    }

    /// <summary>Removes every entry, and drops those still to be written.</summary>
    public void Clear()
    {
        lock (_gate) _queue.Clear();
        lock (_io)
            foreach (var file in Entries()) Delete(file);
    }

    private void WriteQueued()
    {
        try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; }
        catch (Exception ex) when (ex is ThreadStateException or PlatformNotSupportedException) { }

        while (true)
        {
            // The lock on files is taken before the parse leaves the queue: Clear never misses one.
            lock (_io)
            {
                Pending? next;
                lock (_gate) _queue.TryDequeue(out next);
                try
                {
                    if (next is not null) Write(next);
                    else Trim();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lock (_gate) _queue.Clear();   // full or read-only: the rest would fail as well
                }
                catch (NotSupportedException) { }   // a node with no stored form: this file is parsed each time
                if (next is not null) continue;
            }
            lock (_gate)
            {
                if (_queue.Count > 0) continue;
                _writing = Task.CompletedTask;   // decided under the lock: a Keep from now on starts a new writer
                return;
            }
        }
    }

    private void Write(Pending parse)
    {
        var tree = ParsedTreeWriter.Write(parse.Path, parse.Parse);
        var data = new byte[HeaderBytes + tree.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), parse.Print.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16), parse.Print.Hash);
        tree.CopyTo(data, HeaderBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(4), TextFingerprint.HashOf(data.AsSpan(12)));

        // The entries hold survey data: only the user may read them.
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Folder);
        else Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // Another ThIDE may be reading or writing the same entry.
        var entry = Path.Combine(Folder, parse.Name + Extension);
        var unfinished = Path.Combine(Folder, $"{parse.Name}.{Guid.NewGuid():N}{UnfinishedExtension}");
        try
        {
            File.WriteAllBytes(unfinished, data);
            File.Move(unfinished, entry, overwrite: true);
        }
        catch (Exception ex)
        {
            Delete(new FileInfo(unfinished));
            // Windows does not replace a file that is open: another ThIDE is reading this very entry.
            if ((ex is IOException or UnauthorizedAccessException) && File.Exists(entry)) return;
            throw;
        }
    }

    private void Trim()
    {
        var now = DateTime.UtcNow;
        long total = 0;
        foreach (var file in Entries().OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var age = now - file.LastWriteTimeUtc;
            if (file.Extension == UnfinishedExtension)
            {
                if (age > TimeSpan.FromHours(1)) Delete(file);   // left by a ThIDE that was stopped
                continue;
            }
            total += file.Length;
            if (total > _maxBytes || age > MaxAge) Delete(file);
        }
    }

    // Only this cache's own files, whatever else is in the folder.
    private List<FileInfo> Entries()
    {
        try
        {
            return new DirectoryInfo(Folder).EnumerateFiles()
                .Where(f => f.Extension is Extension or UnfinishedExtension).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static void Delete(FileInfo file)
    {
        try { file.Delete(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
