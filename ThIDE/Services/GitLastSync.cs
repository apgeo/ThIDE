// The "since last sync" range (what the last Sync, Pull or bundle import brought in), kept per project
// so New passages and What changed still have it after ThIDE restarts. It is this computer's own state,
// not the club's: the file sits in the project's config folder (.thide/ by default) but is kept out of
// git through the repository's own info/exclude, which is never committed. A range whose commits are
// gone (history rewritten on the server and pulled again, or the project cloned again) is forgotten.

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Therion.Vcs;
using Therion.Workspace;
using Therion.Workspace.Editing;

namespace ThIDE.Services;

internal static class GitLastSync
{
    public const string FileName = "git-last-sync.json";

    /// <summary>What is written: the two commits and where the range came from ("sync" or "bundle").</summary>
    internal sealed record Stored(string From, string To, string Source, DateTimeOffset At);

    public static string? PathFor(string? root, ProjectConfigLocation location) =>
        ProjectLocalConfig.PathFor(root, location, FileName);

    /// <summary>The stored range, or null (none, or a file that cannot be read).</summary>
    public static Stored? Read(string? root, ProjectConfigLocation location)
    {
        if (PathFor(root, location) is not { } path) return null;
        var stored = ProjectLocalConfig.TryReadJson<Stored>(path).Value;
        return stored is { From.Length: > 0, To.Length: > 0 } ? stored : null;
    }

    /// <summary>Writes the range, and keeps the file out of git. Null on success, else why not (nothing is thrown).</summary>
    public static string? Write(string? root, ProjectConfigLocation location, Stored range, GitRepository? repository)
    {
        if (PathFor(root, location) is not { } path) return "no project";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (repository is not null) KeepOutOfGit(repository, path);
            SourceFileIo.WriteOver(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(range, ProjectLocalConfig.JsonOptions)));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    public static void Forget(string? root, ProjectConfigLocation location)
    {
        try { if (PathFor(root, location) is { } path && File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* stale: checked again next time */ }
    }

    /// <summary>
    /// Adds the file to the repository's <c>info/exclude</c> (this clone only, never committed) when it is
    /// inside the working tree and not there yet.
    /// </summary>
    internal static void KeepOutOfGit(GitRepository repository, string fullPath)
    {
        if (GitStatusIndex.RelativePath(repository.TopLevel, Path.GetFullPath(fullPath)) is not { Length: > 0 } rel) return;
        var line = "/" + rel;
        var exclude = Path.Combine(repository.CommonDir, "info", "exclude");
        var existing = File.Exists(exclude) ? File.ReadAllText(exclude) : "";
        if (existing.Split('\n').Any(l => l.TrimEnd('\r') == line)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var prefix = existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : "";
        File.AppendAllText(exclude, prefix + "# ThIDE: this computer's last sync range\n" + line + "\n");
    }
}
