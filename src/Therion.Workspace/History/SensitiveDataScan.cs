// What a commit or push would publish about where a cave is: fixed points in a real coordinate system
// (a `cs` other than local) and stations flagged as entrances. An entrance on its own gives no position;
// it is marked georeferenced when a real-coordinate fixed point holds the piece of survey it is in, so
// its position follows from the data. A pure function of the parsed data.

using System.Collections.Immutable;
using Therion.Workspace.Editing;

namespace Therion.Workspace.History;

public enum SensitiveKind
{
    /// <summary>A <c>fix</c> in a real coordinate system: a position on the earth.</summary>
    FixedPoint,
    /// <summary>A station flagged as an entrance.</summary>
    Entrance,
}

/// <param name="Cs">The fixed point's coordinate system (a fixed point only).</param>
/// <param name="Values">The fixed point's coordinates as written (a fixed point only).</param>
/// <param name="Georeferenced">The position can be worked out from the data: always for a fixed point; for an entrance,
/// when a real-coordinate fixed point holds its piece of the survey.</param>
public sealed record SensitiveItem(
    SensitiveKind Kind,
    string Station,
    string Survey,
    string File,
    int Line,
    string? Cs,
    ImmutableArray<string> Values,
    bool Georeferenced);

public sealed record SensitiveScan(ImmutableArray<SensitiveItem> Items)
{
    /// <summary>A real-coordinate fixed point is among the items.</summary>
    public bool HasCoordinates => Items.Any(i => i.Kind == SensitiveKind.FixedPoint);

    /// <summary>An entrance whose position the data gives.</summary>
    public bool HasLocatedEntrances => Items.Any(i => i.Kind == SensitiveKind.Entrance && i.Georeferenced);

    public bool IsEmpty => Items.IsEmpty;

    /// <summary>
    /// What a warning before publishing names: the real-coordinate fixed points and the entrances whose
    /// position they give. Entrances without a position are left to <see cref="Unlocated"/>.
    /// </summary>
    public ImmutableArray<SensitiveItem> Located => [.. Items.Where(i => i.Georeferenced)];

    /// <summary>Entrances whose position the data does not give (no real-coordinate fixed point holds their survey).</summary>
    public ImmutableArray<SensitiveItem> Unlocated => [.. Items.Where(i => !i.Georeferenced)];

    /// <summary>Publishing this shows where a cave is: a real-coordinate fixed point, or an entrance one locates.</summary>
    public bool RevealsLocation => Items.Any(i => i.Georeferenced);
}

public static class SensitiveDataScan
{
    /// <summary>
    /// True for a coordinate system that places points on the earth: any <c>cs</c> except none and <c>local</c>.
    /// </summary>
    public static bool IsRealCoordinateSystem(string? cs) =>
        !string.IsNullOrWhiteSpace(cs) && !cs.Trim().Equals("local", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The sensitive items in <paramref name="snapshot"/>, restricted to those written in
    /// <paramref name="files"/> (relative paths) when given — the files a commit or push carries.
    /// </summary>
    public static SensitiveScan Scan(SurveySnapshot snapshot, IEnumerable<string>? files = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        HashSet<string>? only = files is null ? null : new HashSet<string>(files.Select(ProjectFiles.Normalize), FilePaths.Comparer);
        bool Included(string file) => only is null || only.Contains(file);

        var items = new List<SensitiveItem>();
        var real = snapshot.Fixes.Where(f => IsRealCoordinateSystem(f.Cs)).ToList();
        foreach (var f in real)
            if (Included(f.File))
                items.Add(new SensitiveItem(SensitiveKind.FixedPoint, f.Station, f.Survey, f.File, f.Line, f.Cs, f.Values, true));

        var located = Reachable(snapshot, real.Select(f => f.Station));
        var seenEntrances = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in snapshot.Entrances)
            if (Included(e.File) && seenEntrances.Add(e.Station))
                items.Add(new SensitiveItem(SensitiveKind.Entrance, e.Station, e.Survey, e.File, e.Line, null, [], located.Contains(e.Station)));
        return new SensitiveScan([.. items.OrderBy(i => i.Kind).ThenBy(i => i.Station, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// The items of <paramref name="after"/> that <paramref name="before"/> did not already publish in the
    /// same form: what pushing the new version adds to what the remote already shows.
    /// </summary>
    public static SensitiveScan ScanNew(SurveySnapshot before, SurveySnapshot after)
    {
        var old = Scan(before).Items.Select(Key).ToHashSet(StringComparer.Ordinal);
        return new SensitiveScan([.. Scan(after).Items.Where(i => !old.Contains(Key(i)))]);

        static string Key(SensitiveItem i) =>
            string.Join("\0", i.Kind.ToString(), i.Station, i.Cs ?? "", string.Join(" ", i.Values), i.Georeferenced ? "1" : "0");
    }

    private static HashSet<string> Reachable(SurveySnapshot s, IEnumerable<string> starts)
    {
        var links = StationGeometry.Links(s);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var st in starts)
            if (seen.Add(st)) queue.Enqueue(st);
        while (queue.Count > 0)
            foreach (var next in links.GetValueOrDefault(queue.Dequeue()) ?? [])
                if (seen.Add(next)) queue.Enqueue(next);
        return seen;
    }
}
