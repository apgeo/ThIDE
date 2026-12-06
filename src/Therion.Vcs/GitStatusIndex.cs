// Looks up a file's or folder's git state by its full path, for the Explorer badges and the editor
// tab colours. Built once per status snapshot; lookups are dictionary reads.

namespace Therion.Vcs;

public sealed class GitStatusIndex
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private readonly string _topLevel;
    private readonly Dictionary<string, GitFileState> _files = new(PathComparer);
    private readonly Dictionary<string, GitFileState> _folders = new(PathComparer);
    // Folders git listed as a whole ("out/" ignored, or untracked without -uall), without the slash.
    private readonly Dictionary<string, GitFileState> _wholeFolders = new(PathComparer);

    public static GitStatusIndex Empty { get; } = new("", RepoStatus.Empty);

    /// <param name="topLevel">The repository's top-level folder (full path).</param>
    public GitStatusIndex(string topLevel, RepoStatus status)
    {
        _topLevel = topLevel;
        Status = status;
        foreach (var e in status.Entries)
        {
            if (e.IsDirectory)
            {
                var dir = e.Path.TrimEnd('/');
                _wholeFolders[dir] = e.State;
                if (e.State != GitFileState.Ignored) RollUp(dir, e.State, includeSelf: true);
                continue;
            }
            _files[e.Path] = e.State;
            if (e.State != GitFileState.Ignored) RollUp(e.Path, e.State, includeSelf: false);
        }
    }

    public RepoStatus Status { get; }

    /// <summary>The state of the file at <paramref name="fullPath"/>; Unchanged outside the repository.</summary>
    public GitFileState StateOf(string fullPath)
    {
        if (Relative(fullPath) is not { } rel) return GitFileState.Unchanged;
        if (_files.TryGetValue(rel, out var s)) return s;
        return WholeFolderState(rel);
    }

    /// <summary>
    /// A folder's state: Ignored when the folder itself is ignored, else the most urgent state among the
    /// files under it (conflicted, then modified or deleted, then new), else Unchanged.
    /// </summary>
    public GitFileState FolderStateOf(string fullPath)
    {
        if (Relative(fullPath) is not { } rel) return GitFileState.Unchanged;
        if (rel.Length > 0)
        {
            var whole = WholeFolderState(rel);
            if (whole != GitFileState.Unchanged) return whole;
        }
        return _folders.TryGetValue(rel, out var s) ? s : GitFileState.Unchanged;
    }

    /// <summary>The repository-relative path (with <c>/</c>) of <paramref name="fullPath"/>, or null
    /// when it is outside the repository.</summary>
    public string? Relative(string fullPath) => RelativePath(_topLevel, fullPath);

    public static string? RelativePath(string topLevel, string fullPath)
    {
        if (string.IsNullOrEmpty(topLevel) || string.IsNullOrEmpty(fullPath)) return null;
        string rel;
        try { rel = Path.GetRelativePath(topLevel, fullPath); }
        catch (ArgumentException) { return null; }
        if (rel == ".") return "";
        if (Path.IsPathRooted(rel) || rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || rel.StartsWith("../", StringComparison.Ordinal))
            return null;
        return rel.Replace('\\', '/');
    }

    /// <summary>The state of the nearest folder above (or at) <paramref name="rel"/> that git listed whole.</summary>
    private GitFileState WholeFolderState(string rel)
    {
        if (_wholeFolders.Count == 0) return GitFileState.Unchanged;
        for (var p = rel; p.Length > 0; p = Parent(p))
            if (_wholeFolders.TryGetValue(p, out var s)) return s;
        return GitFileState.Unchanged;
    }

    private void RollUp(string rel, GitFileState state, bool includeSelf)
    {
        var p = includeSelf ? rel : Parent(rel);
        while (true)
        {
            if (!_folders.TryGetValue(p, out var current) || Urgency(state) > Urgency(current))
                _folders[p] = FolderShade(state);
            if (p.Length == 0) break;
            p = Parent(p);
        }
    }

    private static string Parent(string rel)
    {
        int slash = rel.LastIndexOf('/');
        return slash < 0 ? "" : rel[..slash];
    }

    /// <summary>What a folder shows for a child in this state: deleted children colour it as modified.</summary>
    private static GitFileState FolderShade(GitFileState s) => s == GitFileState.Deleted ? GitFileState.Modified : s;

    /// <summary>Conflicted &gt; modified (and deleted) &gt; new (added, renamed, untracked).</summary>
    public static int Urgency(GitFileState s) => s switch
    {
        GitFileState.Conflicted => 4,
        GitFileState.Modified or GitFileState.Deleted => 3,
        GitFileState.Added or GitFileState.Renamed => 2,
        GitFileState.Untracked => 1,
        _ => 0,
    };
}
