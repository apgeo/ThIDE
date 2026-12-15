// Station positions by dead reckoning, only to tell which stations a change moved: each connected piece
// of the new version is traversed from one station both versions have (a fixed point when there is one,
// one in local coordinates placed at its coordinates), and so is the same piece of the old version,
// from the same station. A station both traversals reach and place apart has moved.
// No loop closure and no declination: neighbours are visited in name order, so a piece whose shots did
// not change is traversed the same way in both versions and nothing in it moves; a changed shot moves
// what lies beyond it. Good enough for "these stations moved", not for coordinates.

using System.Globalization;

namespace Therion.Workspace.History;

internal static class StationGeometry
{
    private readonly record struct Edge(string To, double X, double Y, double Z);

    /// <summary>The traversable network: measured shots (not splays) and equates, both directions.</summary>
    internal static Dictionary<string, List<string>> Links(SurveySnapshot s) =>
        Graph(s).ToDictionary(kv => kv.Key, kv => kv.Value.Select(e => e.To).ToList(), StringComparer.Ordinal);

    private static Dictionary<string, List<Edge>> Graph(SurveySnapshot s)
    {
        var g = new Dictionary<string, List<Edge>>(StringComparer.Ordinal);
        void Add(string a, string b, double x, double y, double z)
        {
            if (!g.TryGetValue(a, out var list)) g[a] = list = new List<Edge>();
            list.Add(new Edge(b, x, y, z));
        }
        foreach (var shot in s.Shots)
        {
            if (shot.IsSplay || shot.From is not { } from || shot.To is not { } to || double.IsNaN(shot.Length)) continue;
            var (x, y, z) = shot.Vector();
            Add(from, to, x, y, z);
            Add(to, from, -x, -y, -z);
        }
        foreach (var eq in s.Equates)
            for (int i = 1; i < eq.Stations.Length; i++)
            {
                Add(eq.Stations[0], eq.Stations[i], 0, 0, 0);
                Add(eq.Stations[i], eq.Stations[0], 0, 0, 0);
            }
        foreach (var list in g.Values) list.Sort((p, q) => string.CompareOrdinal(p.To, q.To));
        return g;
    }

    /// <summary>Stations both versions place, and how far apart (metres), for those beyond <paramref name="tolerance"/>.</summary>
    public static Dictionary<string, double> Moved(SurveySnapshot before, SurveySnapshot after, double tolerance)
    {
        var moved = new Dictionary<string, double>(StringComparer.Ordinal);
        var gb = Graph(before);
        var ga = Graph(after);
        var fixedBefore = LocalFixes(before);
        var fixedAfter = LocalFixes(after);
        var realBefore = before.Fixes.Where(f => SensitiveDataScan.IsRealCoordinateSystem(f.Cs)).Select(f => f.Station).ToHashSet(StringComparer.Ordinal);
        var realAfter = after.Fixes.Where(f => SensitiveDataScan.IsRealCoordinateSystem(f.Cs)).Select(f => f.Station).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var start in ga.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (seen.Contains(start)) continue;
            var piece = Traverse(ga, start, (0, 0, 0)).Keys.ToList();
            seen.UnionWith(piece);
            var common = piece.Where(gb.ContainsKey).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (common.Count == 0) continue;
            // From a fixed point both versions have: in local coordinates at its coordinates (so moving
            // it moves the piece), in a real system at the origin of both; else from the first name.
            var anchor = common.FirstOrDefault(k => fixedBefore.ContainsKey(k) && fixedAfter.ContainsKey(k))
                         ?? common.FirstOrDefault(k => realBefore.Contains(k) && realAfter.Contains(k))
                         ?? common[0];
            var posA = Traverse(ga, anchor, fixedAfter.GetValueOrDefault(anchor));
            var posB = Traverse(gb, anchor, fixedBefore.GetValueOrDefault(anchor));
            foreach (var station in common)
            {
                if (!posB.TryGetValue(station, out var b) || !posA.TryGetValue(station, out var a)) continue;
                double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
                double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d > tolerance) moved[station] = Math.Round(d, 3);
            }
        }
        return moved;
    }

    private static Dictionary<string, (double X, double Y, double Z)> Traverse(
        Dictionary<string, List<Edge>> g, string start, (double X, double Y, double Z) at)
    {
        var pos = new Dictionary<string, (double X, double Y, double Z)>(StringComparer.Ordinal) { [start] = at };
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var s = queue.Dequeue();
            var p = pos[s];
            if (!g.TryGetValue(s, out var edges)) continue;
            foreach (var e in edges)
            {
                if (pos.ContainsKey(e.To)) continue;
                pos[e.To] = (p.X + e.X, p.Y + e.Y, p.Z + e.Z);
                queue.Enqueue(e.To);
            }
        }
        return pos;
    }

    /// <summary>Fixed points in local coordinates (no <c>cs</c>, or <c>cs local</c>): metres a traversal can start from.</summary>
    private static Dictionary<string, (double X, double Y, double Z)> LocalFixes(SurveySnapshot s)
    {
        var map = new Dictionary<string, (double, double, double)>(StringComparer.Ordinal);
        foreach (var f in s.Fixes)
        {
            if (SensitiveDataScan.IsRealCoordinateSystem(f.Cs) || f.Values.Length < 3) continue;
            if (Num(f.Values[0]) is { } x && Num(f.Values[1]) is { } y && Num(f.Values[2]) is { } z) map[f.Station] = (x, y, z);
        }
        return map;

        static double? Num(string v) =>
            double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }
}
