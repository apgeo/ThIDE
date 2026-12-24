// The workflow files of "compile the maps on the server" in a repository: which of ThIDE's are there,
// what writing a new one would do (write it, replace ThIDE's file for another host, or stop because a
// file ThIDE did not write is in the way), and removing them. Written files are ordinary changes the
// user commits; nothing here runs git.

using System.Text;

namespace Therion.Workspace.ServerMaps;

/// <summary>A workflow path of one host in the repository.</summary>
/// <param name="Path">Repository path.</param>
/// <param name="IsOurs">The file is there and ThIDE wrote it.</param>
/// <param name="Options">The choices it was written with (when ThIDE's).</param>
public sealed record ServerMapFileState(CiHost Host, string Path, bool Exists, bool IsOurs, ServerMapOptions? Options);

/// <summary>What writing <see cref="Write"/> does.</summary>
/// <param name="IsNew">No file is at its path yet (else ThIDE's own is replaced).</param>
/// <param name="Remove">ThIDE's files for other hosts, removed with it (repository paths).</param>
/// <param name="BlockedBy">A file ThIDE did not write at the path: nothing is written.</param>
public sealed record ServerMapPlan(GeneratedFile Write, bool IsNew, IReadOnlyList<string> Remove, string? BlockedBy)
{
    public bool CanWrite => BlockedBy is null;
}

public static class ServerMapFiles
{
    private static string Full(string topLevel, string repoPath) => Path.Combine(topLevel, repoPath.Replace('/', Path.DirectorySeparatorChar));

    private static string? ReadOrNull(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Each host's workflow path in the repository at <paramref name="topLevel"/>.</summary>
    public static IReadOnlyList<ServerMapFileState> Find(string topLevel) =>
        ServerMapWorkflow.Hosts.Select(h =>
        {
            var path = ServerMapWorkflow.PathFor(h);
            var text = ReadOrNull(Full(topLevel, path));
            var ours = text is not null && ServerMapWorkflow.IsOurs(text);
            return new ServerMapFileState(h, path, text is not null, ours, ours ? ServerMapWorkflow.ReadSettings(text!) : null);
        }).ToList();

    /// <summary>The choices of ThIDE's workflow file in the repository; null when it has none (the compile is off).</summary>
    public static ServerMapOptions? Current(string topLevel) =>
        Find(topLevel).FirstOrDefault(f => f.IsOurs) is { } f ? f.Options ?? new ServerMapOptions(f.Host, TherionInstall.Package) : null;

    /// <summary>What writing <paramref name="file"/> into the repository at <paramref name="topLevel"/> would do.</summary>
    public static ServerMapPlan Plan(string topLevel, GeneratedFile file)
    {
        var states = Find(topLevel);
        var target = states.FirstOrDefault(s => s.Path == file.Path);
        var blocked = target is { Exists: true, IsOurs: false } ? file.Path : null;
        var remove = states.Where(s => s.IsOurs && s.Path != file.Path).Select(s => s.Path).ToList();
        return new ServerMapPlan(file, target is null || !target.Exists, remove, blocked);
    }

    /// <summary>Writes the plan's file (LF line endings, UTF-8 without BOM) and removes the files it lists.</summary>
    /// <exception cref="InvalidOperationException">A file ThIDE did not write is in the way.</exception>
    public static void Apply(string topLevel, ServerMapPlan plan)
    {
        if (!plan.CanWrite) throw new InvalidOperationException($"{plan.BlockedBy} was not written by ThIDE.");
        var full = Full(topLevel, plan.Write.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using (Editing.FileChanges.Track(full))
            File.WriteAllText(full, plan.Write.Content.Replace("\r\n", "\n"), new UTF8Encoding(false));
        foreach (var path in plan.Remove) Delete(topLevel, path);
    }

    /// <summary>Removes ThIDE's workflow files (only those) and the folders that are left empty. Returns their repository paths.</summary>
    public static IReadOnlyList<string> Remove(string topLevel)
    {
        var removed = new List<string>();
        foreach (var s in Find(topLevel).Where(s => s.IsOurs))
        {
            Delete(topLevel, s.Path);
            removed.Add(s.Path);
        }
        return removed;
    }

    private static void Delete(string topLevel, string repoPath)
    {
        var full = Full(topLevel, repoPath);
        if (ReadOrNull(full) is not { } text || !ServerMapWorkflow.IsOurs(text)) return;
        using (Editing.FileChanges.Track(full)) File.Delete(full);
        // .forgejo/workflows and .forgejo when nothing else is in them.
        var dir = Path.GetDirectoryName(full);
        var top = Path.GetFullPath(topLevel).TrimEnd(Path.DirectorySeparatorChar);
        while (dir is not null && Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) != top
               && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir);
        }
    }
}
