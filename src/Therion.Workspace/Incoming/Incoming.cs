// The incoming folder: where survey exports land (from a phone sync, an e-mail, a colleague). When
// the project turns it on, new files there are offered for import once they have finished arriving.

namespace Therion.Workspace.Incoming;

public enum IncomingRoute { Ignore, LinkSurvey, SketchOnly, ImportSurvey, ImportGpx }

/// <summary>The project's incoming settings (project.json in its config folder).</summary>
public sealed class IncomingSettings
{
    public string Folder { get; set; } = "incoming";
    public bool Enabled { get; set; }
}

/// <summary>The project's git rules (project.json, shared with everyone who has the project).</summary>
public sealed class GitProjectSettings
{
    /// <summary>Never push fixed points with real coordinates, or the entrances they locate, to a remote anyone can read.</summary>
    public bool NeverPushCoordinatesPublicly { get; set; }

    /// <summary>In a git project, commit a received file as it arrived before an import edits the survey files (on unless turned off).</summary>
    public bool CommitRawImports { get; set; } = true;

    /// <summary>A file imported from outside the project is first copied into the incoming folder, so it can be
    /// committed as it arrived (off unless turned on: by default it is left where it is).</summary>
    public bool CopyOutsideImports { get; set; }
}

public sealed class ProjectSettingsFile
{
    public int Version { get; set; } = 1;
    public IncomingSettings Incoming { get; set; } = new();
    public GitProjectSettings Git { get; set; } = new();
}

public static class IncomingFiles
{
    /// <summary>What an arriving file is offered for, by extension.</summary>
    public static IncomingRoute Route(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".th" => IncomingRoute.LinkSurvey,
        ".th2" => IncomingRoute.SketchOnly,
        ".svx" or ".dat" => IncomingRoute.ImportSurvey,
        ".gpx" => IncomingRoute.ImportGpx,
        _ => IncomingRoute.Ignore,
    };

    /// <summary>Where the project's incoming folder is (full path), watched or not; null without a project.</summary>
    public static string? FolderPath(string? root, ProjectSettingsFile? settings) =>
        root is null ? null
        : Path.GetFullPath(Path.Combine(root, string.IsNullOrWhiteSpace(settings?.Incoming?.Folder) ? "incoming" : settings!.Incoming.Folder));

    /// <summary>The incoming folder of a project, or null when it is not turned on.</summary>
    public static string? FolderFor(string? root, ProjectSettingsFile? settings) =>
        root is null || settings?.Incoming is not { Enabled: true } incoming ? null
        : Path.GetFullPath(Path.Combine(root, string.IsNullOrWhiteSpace(incoming.Folder) ? "incoming" : incoming.Folder));
}

/// <summary>
/// Tells when a file has finished arriving: its size and modification time unchanged across two
/// looks at least <see cref="Interval"/> apart (a slow copy or a phone sync writes in bursts).
/// </summary>
public sealed class StableFileTracker(Func<string, (long Size, DateTime Modified)?> probe, Func<DateTime> clock)
{
    private readonly Dictionary<string, (long Size, DateTime Modified, DateTime SeenAt)> _seen = new(StringComparer.Ordinal);

    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>True once the file has stood still for the interval; false while it may still be growing.</summary>
    public bool IsStable(string path)
    {
        if (probe(path) is not { } now)
        {
            _seen.Remove(path);
            return false;
        }
        var t = clock();
        if (_seen.TryGetValue(path, out var before) && before.Size == now.Size && before.Modified == now.Modified)
            return t - before.SeenAt >= Interval;
        _seen[path] = (now.Size, now.Modified, t);
        return false;
    }

    public void Forget(string path) => _seen.Remove(path);

    public void Clear() => _seen.Clear();
}

/// <summary>The program that made a received survey file, for the raw import commit's message.</summary>
public static class RawImportTool
{
    /// <summary>
    /// "TopoDroid" for a .th whose first lines say TopoDroid wrote it, else by extension: Survex
    /// (.svx), Compass (.dat, .mak), GPX (.gpx), Therion (.th, .th2), a shot table (.csv, .tsv: null,
    /// as it names no program). <paramref name="head"/> is the start of the file, when read.
    /// </summary>
    public static string? Detect(string path, string? head)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".th" or ".th2" && head is not null && head.Contains("TopoDroid", StringComparison.OrdinalIgnoreCase)) return "TopoDroid";
        return ext switch
        {
            ".svx" => "Survex",
            ".dat" or ".mak" => "Compass",
            ".gpx" => "GPX",
            ".th" or ".th2" => "Therion",
            _ => null,
        };
    }

    /// <summary>The first <paramref name="bytes"/> of a file as text (enough to see who wrote it); null when unreadable.</summary>
    public static string? ReadHead(string path, int bytes = 2048)
    {
        try
        {
            using var f = File.OpenRead(path);
            var buffer = new byte[bytes];
            var n = f.Read(buffer, 0, buffer.Length);
            return System.Text.Encoding.UTF8.GetString(buffer, 0, n);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
