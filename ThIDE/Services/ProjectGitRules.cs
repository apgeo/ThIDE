// The project's git rules, kept in its project.json (in .thide/ by default, so everyone who has the
// project shares them): "never push coordinates publicly" (off unless set) and "commit received files
// as they arrived before an import" (on unless turned off).

using System;
using System.IO;
using System.Text.Json;
using Therion.Workspace;
using Therion.Workspace.Incoming;

namespace ThIDE.Services;

public static class ProjectGitRules
{
    private static string? PathFor(string? root, ProjectConfigLocation location) => ProjectLocalConfig.PathFor(root, location, "project.json");

    /// <summary>The project forbids pushing fixed points in real coordinates, and the entrances they locate, to a public remote.</summary>
    public static bool NeverPushCoordinatesPublicly(string? root, ProjectConfigLocation location) =>
        PathFor(root, location) is { } path && ProjectLocalConfig.TryReadJson<ProjectSettingsFile>(path).Value?.Git?.NeverPushCoordinatesPublicly == true;

    /// <summary>Turns the rule on or off (other settings in the file stay). Null on success, else why not.</summary>
    public static string? SetNeverPushCoordinatesPublicly(string? root, ProjectConfigLocation location, bool on) =>
        SetGitBool(root, location, "neverPushCoordinatesPublicly", on);

    /// <summary>A received survey file is committed as it arrived before an import edits the survey files (on unless the project turned it off).</summary>
    public static bool CommitRawImports(string? root, ProjectConfigLocation location) =>
        PathFor(root, location) is not { } path || ProjectLocalConfig.TryReadJson<ProjectSettingsFile>(path).Value?.Git?.CommitRawImports != false;

    /// <summary>Turns raw import commits on or off (other settings in the file stay). Null on success, else why not.</summary>
    public static string? SetCommitRawImports(string? root, ProjectConfigLocation location, bool on) =>
        SetGitBool(root, location, "commitRawImports", on);

    private static string? SetGitBool(string? root, ProjectConfigLocation location, string key, bool on)
    {
        if (PathFor(root, location) is not { } path) return Resources.Tr.Get("Incoming_NoProject");
        try
        {
            var existing = File.Exists(path) ? File.ReadAllBytes(path) : null;
            var bytes = ProjectSettingsJson.SetBool(existing, "git", key, on);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Therion.Workspace.Editing.SourceFileIo.WriteOver(path, bytes);
            return null;
        }
        catch (JsonException ex) { return string.Format(Resources.Tr.Get("Incoming_FileInvalid"), path, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }
}
