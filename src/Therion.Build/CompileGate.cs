// Implementation Plan Decision #27 — one compile at a time per workspace.

namespace Therion.Build;

/// <summary>
/// Gates concurrent compile requests. Additional requests while a compile is
/// in progress are rejected; the caller can Cancel + retry.
/// </summary>
public interface ICompileGate
{
    bool IsBusy { get; }
    /// <summary>Returns <c>null</c> if a compile is already in progress.</summary>
    IDisposable? TryAcquire();
}

/// <summary>A file a build would read that still holds merge conflict markers, and the first marker's line (1-based).</summary>
public sealed record UnresolvedConflict(string Path, int Line);

public sealed class CompileGate : ICompileGate
{
    /// <summary>
    /// The files among <paramref name="files"/> that still hold merge conflict markers. A build must
    /// not start while there are any: Therion would stop at the first marker with a message that does
    /// not say what is wrong. Unreadable files are skipped (Therion reports those itself).
    /// </summary>
    /// <param name="readBytes">Reads a file (default: from disk); null when it cannot be read.</param>
    public static IReadOnlyList<UnresolvedConflict> FindUnresolvedConflicts(IEnumerable<string> files, Func<string, byte[]?>? readBytes = null)
    {
        readBytes ??= ReadOrNull;
        var found = new List<UnresolvedConflict>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (string.IsNullOrEmpty(file) || !seen.Add(file)) continue;
            if (readBytes(file) is not { } bytes) continue;
            var scan = Therion.Core.ConflictMarkerScanner.Scan(bytes);
            if (scan.HasMarkers) found.Add(new UnresolvedConflict(file, scan.MarkerLines.Min() + 1));
        }
        return found;
    }

    /// <summary>The English refusal for <paramref name="found"/> (the app shows its own, translated).</summary>
    public static string RefusalMessage(IReadOnlyList<UnresolvedConflict> found) =>
        "Not compiled: unresolved merge conflict markers in " +
        string.Join(", ", found.Select(f => $"{System.IO.Path.GetFileName(f.Path)} (line {f.Line})")) +
        ". Resolve the conflicts first.";

    private static byte[]? ReadOrNull(string path)
    {
        try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private int _busy;
    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    public IDisposable? TryAcquire()
        => Interlocked.CompareExchange(ref _busy, 1, 0) == 0 ? new Releaser(this) : null;

    private sealed class Releaser : IDisposable
    {
        private readonly CompileGate _gate;
        public Releaser(CompileGate g) { _gate = g; }
        public void Dispose() => Interlocked.Exchange(ref _gate._busy, 0);
    }
}
