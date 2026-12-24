// One version of a project's files, as the survey comparison reads them: the files of a commit (held
// in memory, read from git by the caller) or the working tree on disk. Paths are relative to a root
// folder and '/'-separated, as git writes them; the reader turns them into full paths under the root,
// so both versions of a comparison resolve `input` lines against the same folders.

using Therion.Syntax;
using Therion.Workspace.Editing;
using Therion.Workspace.Flatten;

namespace Therion.Workspace.History;

public sealed class ProjectFiles
{
    private readonly Func<string, byte[]?> _read;
    private readonly Dictionary<string, byte[]?> _cache;

    private ProjectFiles(string root, IEnumerable<string> paths, Func<string, byte[]?> read)
    {
        Root = Path.GetFullPath(root);
        _read = read;
        _cache = new Dictionary<string, byte[]?>(FilePaths.Comparer);
        Paths = paths.Select(Normalize).Distinct(FilePaths.Comparer).OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    /// <summary>The folder the relative paths are under (a repository's top level).</summary>
    public string Root { get; }

    /// <summary>The files this version has, relative to <see cref="Root"/>, '/'-separated, sorted.</summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>A version with no files (before the first commit, or a project not yet added).</summary>
    public static ProjectFiles Empty(string root) => new(root, [], _ => null);

    /// <summary>
    /// Files held in memory, keyed by relative path: the files of a commit, as
    /// <c>Therion.Vcs.GitRevisionFiles.ReadAsync</c> returns them.
    /// </summary>
    public static ProjectFiles FromMemory(string root, IReadOnlyDictionary<string, byte[]> files)
    {
        var byPath = new Dictionary<string, byte[]>(FilePaths.Comparer);
        foreach (var (path, bytes) in files) byPath[Normalize(path)] = bytes;
        return new ProjectFiles(root, byPath.Keys, p => byPath.GetValueOrDefault(p));
    }

    /// <summary>
    /// The working tree: <paramref name="relativePaths"/> when given (say, the tracked and untracked
    /// files git reports), else every survey file (<see cref="IsSurveyFile"/>) under
    /// <paramref name="root"/> outside hidden folders. Bytes are read when first asked for.
    /// </summary>
    public static ProjectFiles FromDisk(string root, IEnumerable<string>? relativePaths = null)
    {
        var full = Path.GetFullPath(root);
        var paths = relativePaths ?? Scan(full);
        return new ProjectFiles(full, paths, rel =>
        {
            try
            {
                var path = Path.Combine(full, rel.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        });
    }

    /// <summary>
    /// The working tree of a project in a folder of a larger repository: every survey file under
    /// <paramref name="folder"/> (outside hidden folders), relative to <paramref name="root"/> (the
    /// repository's top), so the paths match those of the repository's commits.
    /// </summary>
    public static ProjectFiles FromDiskUnder(string root, string folder)
    {
        var top = Path.GetFullPath(root);
        var under = Path.GetFullPath(folder);
        return FromDisk(top, Scan(under).Select(rel => Path.GetRelativePath(top, Path.Combine(under, rel))).ToList());
    }

    /// <summary>The files a survey comparison looks at: Therion sources, drawings and sketches.</summary>
    public static bool IsSurveyFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".th" or ".th2" or ".thconfig" or ".thc" or ".xvi") return true;
        // A configuration is often called just "thconfig".
        return ext.Length == 0 && Path.GetFileName(path).Equals("thconfig", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The bytes of <paramref name="relativePath"/>, or null when this version has no such file.</summary>
    public byte[]? Read(string relativePath)
    {
        var rel = Normalize(relativePath);
        if (_cache.TryGetValue(rel, out var known)) return known;
        byte[]? bytes;
        try { bytes = _read(rel); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { bytes = null; }
        return _cache[rel] = bytes;
    }

    /// <summary>The path relative to <see cref="Root"/>, '/'-separated; null when it is outside the root.</summary>
    public string? Relative(string fullPath)
    {
        var rel = Path.GetRelativePath(Root, Path.GetFullPath(fullPath));
        if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return null;
        return Normalize(rel);
    }

    /// <summary>The full path of <paramref name="relativePath"/> under <see cref="Root"/>.</summary>
    public string Full(string relativePath) =>
        Path.GetFullPath(Path.Combine(Root, Normalize(relativePath).Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>The reader's view of these files: text decoded as Therion does, existence by full path.</summary>
    internal FlattenFileSource AsFileSource(Action<string>? lossy = null) => new(
        full =>
        {
            if (Relative(full) is not { } rel || Read(rel) is not { } bytes) return null;
            var file = SourceFileIo.Read(full, bytes);
            if (file.Lossy) lossy?.Invoke(rel);
            return file.Text;
        },
        full => Relative(full) is { } rel && Read(rel) is not null);

    internal static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static IEnumerable<string> Scan(string root)
    {
        if (!Directory.Exists(root)) yield break;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
                if (IsSurveyFile(f)) yield return Path.GetRelativePath(root, f);
            foreach (var d in dirs)
                if (!Path.GetFileName(d).StartsWith('.')) pending.Push(d);
        }
    }
}
