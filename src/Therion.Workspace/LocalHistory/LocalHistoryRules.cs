// Which files the local history keeps: the project's own files, not what a compile writes, not git's
// folder, not temporary files.

using Therion.Workspace.Editing;

namespace Therion.Workspace.LocalHistory;

public static class LocalHistoryRules
{
    // What Therion and the viewers write. Images and .xvi are not here: sketches are drawn over them.
    private static readonly HashSet<string> Generated = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lox", ".3d", ".3dmf", ".plt", ".pos", ".err", ".log", ".tlx", ".pdf", ".svg", ".html", ".xhtml",
        ".kml", ".dxf", ".shp", ".shx", ".dbf", ".prj", ".sql", ".wrl", ".glb", ".blend",
    };

    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".th", ".th2", ".thconfig", ".thc" };

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
        { ".git", ".hg", ".svn", "node_modules" };

    /// <summary>A Therion source file, by its name.</summary>
    public static bool IsSource(string path) =>
        SourceExtensions.Contains(Path.GetExtension(path))
        || Path.GetFileName(path).StartsWith("thconfig", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the file is kept in the history of the project at <paramref name="root"/>. A file saved in
    /// the editor is not a compile's output whatever its extension; a file outside the project is kept only
    /// when it is a Therion source (an input shared by several projects).
    /// </summary>
    public static bool IsRecordable(string root, string path, FileChangeCause cause)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0 || name.EndsWith('~') || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
        if (cause is not (FileChangeCause.Save or FileChangeCause.Unsaved or FileChangeCause.Restore) && Generated.Contains(Path.GetExtension(name)))
            return false;
        var key = KeyFor(root, path);
        if (Path.IsPathRooted(key) && !IsSource(path)) return false;
        return !key.Split('/', '\\').SkipLast(1).Any(SkippedFolders.Contains);
    }

    /// <summary>How the history names a file: relative to the project with '/', or its full path outside it.</summary>
    public static string KeyFor(string root, string path)
    {
        var full = FilePaths.Full(path);
        var relative = Path.GetRelativePath(root, full);
        return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? full
            : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>The full path of a file the history names <paramref name="key"/>.</summary>
    public static string FullPathOf(string root, string key) =>
        Path.IsPathRooted(key) ? key : Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// The files under <paramref name="folder"/>, without following links to other folders and without
    /// git's folder. Unreadable folders are left out.
    /// </summary>
    public static IEnumerable<string> Files(string folder)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var pending = new Stack<string>([folder]);
        while (pending.TryPop(out var dir))
        {
            foreach (var file in List(() => Directory.EnumerateFiles(dir, "*", options))) yield return file;
            foreach (var sub in List(() => Directory.EnumerateDirectories(dir, "*", options)))
                if (!SkippedFolders.Contains(Path.GetFileName(sub)) && !IsLink(sub)) pending.Push(sub);
        }

        static List<string> List(Func<IEnumerable<string>> list)
        {
            try { return [.. list()]; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }

        static bool IsLink(string dir)
        {
            try { return new DirectoryInfo(dir).LinkTarget is not null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
    }
}
