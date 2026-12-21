// Stations the survey data moved, and the station points of a sketch that draw them. A scrap is morphed
// onto its stations, so a station whose computed position moved means the drawing around it will be
// stretched. The positions are those of the "what changed" report (StationGeometry: dead reckoning, no
// loop closure), so the distances agree with it. A version that does not read cleanly (syntax errors, a
// file that could not be read) gives no moved stations: its traversal would be partial and the result noise.

using System.Collections.Immutable;
using Therion.Semantics;
using Therion.Semantics.Sketches;

namespace Therion.Workspace.History;

/// <summary>A station point of a sketch whose station moved.</summary>
/// <param name="Lines">The point's lines in the sketch.</param>
/// <param name="Name">The point's <c>-name</c>, as written.</param>
/// <param name="Station">The station's full name (<c>point@inner.outer</c>).</param>
/// <param name="Distance">How far it moved, metres.</param>
public sealed record MovedStationPoint(LineRange Lines, string Name, string Station, double Distance);

public static class SketchStationMoves
{
    private static readonly IReadOnlyDictionary<string, double> None = new Dictionary<string, double>(StringComparer.Ordinal);

    /// <summary>
    /// The stations whose computed position differs between the versions by more than
    /// <paramref name="tolerance"/> metres: full name → metres. Empty when either version does not read
    /// cleanly. Never throws, except when cancelled.
    /// </summary>
    public static IReadOnlyDictionary<string, double> Compute(ProjectFiles before, ProjectFiles after, string? entry, double tolerance,
        CancellationToken ct = default)
    {
        var old = SurveySnapshotReader.Read(before, entry);
        ct.ThrowIfCancellationRequested();
        var now = SurveySnapshotReader.Read(after, entry);
        ct.ThrowIfCancellationRequested();
        return Compute(old, now, tolerance);
    }

    /// <inheritdoc cref="Compute(ProjectFiles, ProjectFiles, string?, double, CancellationToken)"/>
    public static IReadOnlyDictionary<string, double> Compute(SurveySnapshot before, SurveySnapshot after, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (!ReadsCleanly(before) || !ReadsCleanly(after)) return None;
        return StationGeometry.Moved(before, after, Math.Max(0, tolerance));
    }

    /// <summary>No syntax errors and no file that could not be read.</summary>
    public static bool ReadsCleanly(SurveySnapshot snapshot) =>
        !snapshot.Problems.Any(p => p.Kind is SnapshotProblemKind.ParseError or SnapshotProblemKind.ReadFailed);

    /// <summary>
    /// The station points of the sketch at <paramref name="sketchPath"/> whose <c>-name</c> resolves (as the
    /// station checks resolve it) to a station of <paramref name="moved"/>, in file order.
    /// </summary>
    /// <remarks>
    /// The workspace names a file's stations from the file's own top survey (<c>sub.1</c> for a file
    /// another one inputs inside <c>survey cave</c>), while the comparison follows <c>input</c> as Therion
    /// does (<c>1@sub.cave</c>). So a station matches the moved stations with its point name whose surveys
    /// start, innermost first, with the workspace's; a name several of them match is left out rather than guessed.
    /// </remarks>
    public static ImmutableArray<MovedStationPoint> Points(WorkspaceSemanticModel workspace, string sketchPath,
        ImmutableArray<SketchObject> objects, IReadOnlyDictionary<string, double> moved)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(moved);
        if (moved.Count == 0) return [];
        var byPoint = new Dictionary<string, List<(string[] Surveys, string Full)>>(StringComparer.Ordinal);
        foreach (var full in moved.Keys)
        {
            int at = full.IndexOf('@');
            var point = at < 0 ? full : full[..at];
            var surveys = at < 0 ? [] : full[(at + 1)..].Split('.');
            if (!byPoint.TryGetValue(point, out var list)) byPoint[point] = list = new();
            list.Add((surveys, full));
        }

        var b = ImmutableArray.CreateBuilder<MovedStationPoint>();
        foreach (var o in objects)
        {
            if (o.StationName is not { Length: > 0 } name) continue;
            if (workspace.ResolveSketchStation(name, sketchPath) is not { } station) continue;
            if (Match(station.Name, byPoint) is { } full) b.Add(new MovedStationPoint(o.Lines, name, full, moved[full]));
        }
        return b.ToImmutable();
    }

    /// <summary>The one moved station <paramref name="station"/> (as the workspace names it) can be, or null.</summary>
    private static string? Match(QualifiedName station, Dictionary<string, List<(string[] Surveys, string Full)>> byPoint)
    {
        var parts = station.Parts;
        if (!byPoint.TryGetValue(parts[^1], out var candidates)) return null;
        string? found = null;
        foreach (var (surveys, full) in candidates)
        {
            // The workspace's surveys, innermost first, are the first ones of the full name.
            int n = parts.Length - 1;
            if (n > surveys.Length) continue;
            bool prefix = true;
            for (int i = 0; i < n && prefix; i++) prefix = string.Equals(surveys[i], parts[n - 1 - i], StringComparison.Ordinal);
            if (!prefix) continue;
            if (found is not null) return null;
            found = full;
        }
        return found;
    }
}
