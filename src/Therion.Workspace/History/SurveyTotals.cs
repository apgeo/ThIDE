// The size of one version of a project, counted from its survey data: what ThIDE computes, to put beside
// the same numbers of another version or beside what Therion reports. The rules are the ones the survey
// comparison uses, so the difference of two totals is the sum of its rows.


namespace Therion.Workspace.History;

/// <param name="Length">Metres: every measured shot but splays, duplicate, surface and artificial ones.</param>
/// <param name="Surveys">Surveys with data or a name of their own.</param>
/// <param name="Shots">Shots between two stations (duplicate and surface ones too, splays not).</param>
/// <param name="Stations">Stations those shots join; stations an <c>equate</c> makes one count once.</param>
public sealed record SurveyTotals(double Length, int Surveys, int Shots, int Splays, int Stations, int Entrances)
{
    public static SurveyTotals Of(SurveySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        double length = 0;
        int shots = 0, splays = 0;
        var parent = new Dictionary<string, string>(StringComparer.Ordinal);
        string Find(string name)
        {
            while (parent.TryGetValue(name, out var up) && up != name) name = up;
            return name;
        }
        var stations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in snapshot.Shots)
        {
            if (s.IsSplay) { splays++; continue; }
            shots++;
            if (s.CountsForLength) length += s.Length;
            if (s.From is { } from) stations.Add(from);
            if (s.To is { } to) stations.Add(to);
        }
        foreach (var e in snapshot.Equates)
            for (int i = 1; i < e.Stations.Length; i++)
            {
                var (a, b) = (Find(e.Stations[0]), Find(e.Stations[i]));
                if (a != b) parent[a] = b;
            }
        return new SurveyTotals(length, snapshot.Surveys.Length, shots, splays,
            stations.Select(Find).Distinct(StringComparer.Ordinal).Count(),
            snapshot.Entrances.Select(e => e.Station).Distinct(StringComparer.Ordinal).Count());
    }
}
