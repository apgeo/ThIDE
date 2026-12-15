// New passages for a viewer to highlight: the legs a range of commits added (and those it removed, to
// show ghosted), from the survey diff, with the survey and the team of each. Stations are Therion's full
// names (point@inner.outer); a viewer that names stations top-down (outer.inner.point: the 3D model, the
// plan preview) matches them through ModelName and SameStation. Splays are not legs and are left out;
// corrected shots are not new passage either.

using System.Collections.Immutable;

namespace Therion.Workspace.History;

/// <summary>A leg added or removed. <paramref name="From"/> and <paramref name="To"/> are full names (<c>1@a.b</c>).</summary>
/// <param name="Survey">Therion's full name of the survey (<c>inner.outer</c>); empty for the top level.</param>
/// <param name="Team">The team of its centreline.</param>
public sealed record HighlightLeg(string From, string To, ChangeKind Kind, string Survey, double Length, ImmutableArray<string> Team)
{
    public bool IsAdded => Kind == ChangeKind.Added;
}

public static class PassageHighlight
{
    /// <summary>The legs <paramref name="changes"/> added and removed, added first, in survey order.</summary>
    public static ImmutableArray<HighlightLeg> FromChanges(SurveyChangeSet changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return
        [
            .. changes.Surveys
                .SelectMany(s => s.Shots.Where(c => c.Kind is ChangeKind.Added or ChangeKind.Removed)
                    .Select(c => new HighlightLeg(c.From, c.To, c.Kind, s.Survey, c.Length, c.Team)))
                .OrderBy(l => l.Kind),
        ];
    }

    /// <summary>The legs of survey <paramref name="survey"/> (its full name; empty for the top level).</summary>
    public static IEnumerable<HighlightLeg> OfSurvey(IEnumerable<HighlightLeg> legs, string survey) =>
        legs.Where(l => string.Equals(l.Survey, survey, StringComparison.Ordinal));

    /// <summary>The legs in centrelines whose team names <paramref name="person"/> (case ignored).</summary>
    public static IEnumerable<HighlightLeg> OfTeamMember(IEnumerable<HighlightLeg> legs, string person) =>
        legs.Where(l => l.Team.Contains(person, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The survey path (outermost first) and the station of a full name: <c>3@sump.cave</c> → (<c>cave</c>,
    /// <c>sump</c>), <c>3</c>. A station name may itself hold dots; only <c>@</c> separates it.
    /// </summary>
    public static (ImmutableArray<string> Surveys, string Station) Parts(string fullName)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        int at = fullName.IndexOf('@');
        if (at < 0) return ([], fullName);
        var surveys = fullName[(at + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries);
        Array.Reverse(surveys);
        return ([.. surveys], fullName[..at]);
    }

    /// <summary>The top-down dotted name a model gives a station: <c>3@sump.cave</c> → <c>cave.sump.3</c>.</summary>
    public static string ModelName(string fullName)
    {
        var (surveys, station) = Parts(fullName);
        return surveys.IsEmpty ? station : string.Join('.', surveys) + "." + station;
    }

    /// <summary>
    /// Whether two top-down dotted names are the same station: equal, or one is the other with outer
    /// surveys before it (a model whose root survey sits above or below the project's).
    /// </summary>
    public static bool SameStation(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        var (longer, shorter) = a.Length > b.Length ? (a, b) : (b, a);
        return shorter.Length > 0 && longer.EndsWith(shorter, StringComparison.Ordinal) && longer[longer.Length - shorter.Length - 1] == '.';
    }

    /// <summary>
    /// The indices of the <paramref name="drawn"/> legs (top-down dotted station names, either way round)
    /// that are among <paramref name="legs"/>, each with the leg it matched.
    /// </summary>
    public static IReadOnlyList<(int Index, HighlightLeg Leg)> Match(IReadOnlyList<(string From, string To)> drawn, IEnumerable<HighlightLeg> legs)
    {
        ArgumentNullException.ThrowIfNull(drawn);
        // Exact names first, through a dictionary; a name that differs only by outer surveys is looked up by its station.
        var exact = new Dictionary<string, HighlightLeg>(StringComparer.Ordinal);
        var byStation = new Dictionary<string, List<(string A, string B, HighlightLeg Leg)>>(StringComparer.Ordinal);
        foreach (var leg in legs)
        {
            var a = ModelName(leg.From);
            var b = ModelName(leg.To);
            exact.TryAdd(Key(a, b), leg);
            foreach (var s in new[] { Parts(leg.From).Station, Parts(leg.To).Station }.Distinct(StringComparer.Ordinal))
            {
                if (!byStation.TryGetValue(s, out var list)) byStation[s] = list = new();
                list.Add((a, b, leg));
            }
        }
        var result = new List<(int, HighlightLeg)>();
        for (int i = 0; i < drawn.Count; i++)
        {
            var (from, to) = drawn[i];
            if (exact.TryGetValue(Key(from, to), out var hit))
            {
                result.Add((i, hit));
                continue;
            }
            // The station is the end of the name after some dot (a station name may hold dots itself).
            HighlightLeg? found = null;
            foreach (var station in Endings(from))
            {
                if (!byStation.TryGetValue(station, out var candidates)) continue;
                found = candidates.FirstOrDefault(c =>
                    (SameStation(c.A, from) && SameStation(c.B, to)) || (SameStation(c.A, to) && SameStation(c.B, from))).Leg;
                if (found is not null) break;
            }
            if (found is not null) result.Add((i, found));
        }
        return result;
    }

    /// <summary><c>a.b.c</c> → <c>c</c>, <c>b.c</c>, <c>a.b.c</c>.</summary>
    private static IEnumerable<string> Endings(string name)
    {
        for (int dot = name.LastIndexOf('.'); dot >= 0; dot = dot == 0 ? -1 : name.LastIndexOf('.', dot - 1))
            yield return name[(dot + 1)..];
        yield return name;
    }

    private static string Key(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a + "\0" + b : b + "\0" + a;
}
