// Compares two versions of a project's survey data (see SurveyChangeSet). Shots are matched per survey
// by their two stations, in either direction (a shot written the other way round is the same shot);
// several shots between the same stations are matched one to one, equal ones first. Splays have no
// second station to match by, so they are counted, not listed: a splay is added when the new version
// has one from that station with readings the old one lacks.

using System.Collections.Immutable;
using Therion.Workspace.Editing;

namespace Therion.Workspace.History;

/// <param name="LengthTolerance">Metres; a shot whose length differs by less is unchanged.</param>
/// <param name="AngleTolerance">Degrees, for compass and clino.</param>
/// <param name="MovedTolerance">Metres; a station whose position differs by less has not moved.</param>
/// <param name="ComputeMovedStations">Work out moved stations (a traverse of both versions; cheap, approximate).</param>
/// <param name="Renames">Renames the caller knows of (from git), old and new relative paths; exact renames are found anyway.</param>
public sealed record SurveyDiffOptions(
    double LengthTolerance = 0.001,
    double AngleTolerance = 0.01,
    double MovedTolerance = 0.05,
    bool ComputeMovedStations = true,
    IReadOnlyList<(string OldPath, string NewPath)>? Renames = null);

public static class SurveyDiff
{
    /// <summary>Reads both versions from <paramref name="entry"/> (relative to their root) and compares them. Never throws.</summary>
    public static SurveyChangeSet Compare(ProjectFiles before, ProjectFiles after, string? entry, SurveyDiffOptions? options = null) =>
        Compare(SurveySnapshotReader.Read(before, entry), SurveySnapshotReader.Read(after, entry), options);

    public static SurveyChangeSet Compare(SurveySnapshot before, SurveySnapshot after, SurveyDiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var o = options ?? new SurveyDiffOptions();

        var files = CompareFiles(before.Source, after.Source, o);
        var changedFiles = new HashSet<string>(files.Where(f => f.Kind != FileChangeKind.Removed).Select(f => f.Path), FilePaths.Comparer);

        var moved = o.ComputeMovedStations
            ? StationGeometry.Moved(before, after, o.MovedTolerance)
            : new Dictionary<string, double>();
        var surveys = CompareSurveys(before, after, o, moved);
        var fixes = CompareFixes(before, after);
        var equates = CompareEquates(before, after);
        var includes = CompareIncludes(before, after);
        var problems = before.Problems.Select(p => new ChangeProblem(ChangeSide.Before, p, false))
            .Concat(after.Problems.Select(p => new ChangeProblem(ChangeSide.After, p, changedFiles.Contains(p.File))))
            .ToImmutableArray();

        var totals = new ChangeTotals(
            SurveysAdded: surveys.Count(s => s.Kind == ChangeKind.Added),
            SurveysRemoved: surveys.Count(s => s.Kind == ChangeKind.Removed),
            SurveysChanged: surveys.Count(s => s.Kind == ChangeKind.Changed),
            ShotsAdded: surveys.Sum(s => s.ShotsAdded),
            ShotsRemoved: surveys.Sum(s => s.ShotsRemoved),
            ShotsChanged: surveys.Sum(s => s.ShotsChanged),
            LengthAdded: surveys.Sum(s => s.LengthAdded),
            LengthRemoved: surveys.Sum(s => s.LengthRemoved),
            LengthChange: surveys.Sum(s => s.LengthChange),
            SplaysAdded: surveys.Sum(s => s.SplaysAdded),
            SplaysRemoved: surveys.Sum(s => s.SplaysRemoved),
            StationsAdded: surveys.Sum(s => s.StationsAdded.Length),
            StationsRemoved: surveys.Sum(s => s.StationsRemoved.Length),
            StationsMoved: surveys.Sum(s => s.StationsMoved.Length),
            FixesChanged: fixes.Length,
            EquatesChanged: equates.Length,
            FilesChanged: files.Length);
        return new SurveyChangeSet(surveys, fixes, equates, files, includes, problems, totals, o.ComputeMovedStations);
    }

    // ---- files ------------------------------------------------------------------------------------

    private static ImmutableArray<FileChange> CompareFiles(ProjectFiles before, ProjectFiles after, SurveyDiffOptions o)
    {
        var old = new HashSet<string>(before.Paths, FilePaths.Comparer);
        var now = new HashSet<string>(after.Paths, FilePaths.Comparer);
        var added = after.Paths.Where(p => !old.Contains(p)).ToList();
        var removed = before.Paths.Where(p => !now.Contains(p)).ToList();
        var changes = new List<FileChange>();

        foreach (var (from, to) in o.Renames ?? [])
        {
            var f = ProjectFiles.Normalize(from);
            var t = ProjectFiles.Normalize(to);
            if (removed.Remove(f) && added.Remove(t)) changes.Add(new FileChange(FileChangeKind.Renamed, t, f));
        }
        // Exact renames the caller did not know of (the working tree, or no git at all).
        foreach (var r in removed.ToList())
        {
            var bytes = before.Read(r);
            if (bytes is null) continue;
            var match = added.FirstOrDefault(a => after.Read(a) is { } b && SameContent(b, bytes));
            if (match is null) continue;
            removed.Remove(r);
            added.Remove(match);
            changes.Add(new FileChange(FileChangeKind.Renamed, match, r));
        }
        changes.AddRange(added.Select(p => new FileChange(FileChangeKind.Added, p)));
        changes.AddRange(removed.Select(p => new FileChange(FileChangeKind.Removed, p)));
        foreach (var p in after.Paths)
        {
            if (!old.Contains(p)) continue;
            var a = before.Read(p);
            var b = after.Read(p);
            if (a is null || b is null || !SameContent(a, b)) changes.Add(new FileChange(FileChangeKind.Modified, p));
        }
        return [.. changes.OrderBy(c => c.Path, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The same bytes, or the same once CRLF is read as LF: a file as committed (LF) and as checked out on
    /// Windows with core.autocrlf (CRLF) is not a change.
    /// </summary>
    internal static bool SameContent(byte[] a, byte[] b)
    {
        if (a.AsSpan().SequenceEqual(b)) return true;
        int i = 0, j = 0;
        while (true)
        {
            if (i < a.Length && a[i] == (byte)'\r' && i + 1 < a.Length && a[i + 1] == (byte)'\n') i++;
            if (j < b.Length && b[j] == (byte)'\r' && j + 1 < b.Length && b[j + 1] == (byte)'\n') j++;
            if (i == a.Length || j == b.Length) return i == a.Length && j == b.Length;
            if (a[i] != b[j]) return false;
            i++;
            j++;
        }
    }

    // ---- surveys ----------------------------------------------------------------------------------

    private static ImmutableArray<SurveyChange> CompareSurveys(SurveySnapshot before, SurveySnapshot after, SurveyDiffOptions o,
        IReadOnlyDictionary<string, double> moved)
    {
        var oldSurveys = before.Surveys.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var newSurveys = after.Surveys.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var oldShots = before.Shots.ToLookup(s => s.Survey, StringComparer.Ordinal);
        var newShots = after.Shots.ToLookup(s => s.Survey, StringComparer.Ordinal);
        var oldStations = StationsByNamespace(before);
        var newStations = StationsByNamespace(after);
        var oldCentrelines = before.Centrelines.ToLookup(c => c.Survey, StringComparer.Ordinal);
        var newCentrelines = after.Centrelines.ToLookup(c => c.Survey, StringComparer.Ordinal);
        var centrelineById = after.Centrelines.ToDictionary(c => c.Id);
        var oldCentrelineById = before.Centrelines.ToDictionary(c => c.Id);
        var movedBySurvey = moved.GroupBy(m => SurveySnapshot.SurveyOfStation(m.Key), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => new MovedStation(m.Key, m.Value)).ToImmutableArray(), StringComparer.Ordinal);

        var names = new SortedSet<string>(StringComparer.Ordinal);
        names.UnionWith(oldSurveys.Keys);
        names.UnionWith(newSurveys.Keys);
        names.UnionWith(oldStations.Keys);
        names.UnionWith(newStations.Keys);

        var result = ImmutableArray.CreateBuilder<SurveyChange>();
        foreach (var name in names)
        {
            bool inOld = oldSurveys.ContainsKey(name) || oldShots.Contains(name);
            bool inNew = newSurveys.ContainsKey(name) || newShots.Contains(name);
            var kind = inOld && inNew ? ChangeKind.Changed : inNew ? ChangeKind.Added : ChangeKind.Removed;

            var shots = MatchShots([.. oldShots[name]], [.. newShots[name]], o);
            var (splaysAdded, splaysRemoved) = CountSplays([.. oldShots[name]], [.. newShots[name]]);
            var stOld = oldStations.GetValueOrDefault(name) ?? [];
            var stNew = newStations.GetValueOrDefault(name) ?? [];
            var stationsAdded = stNew.Where(s => !stOld.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToImmutableArray();
            var stationsRemoved = stOld.Where(s => !stNew.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToImmutableArray();
            var stationsMoved = movedBySurvey.GetValueOrDefault(name, []);
            var header = CompareHeaders(oldSurveys.GetValueOrDefault(name), newSurveys.GetValueOrDefault(name),
                [.. oldCentrelines[name]], [.. newCentrelines[name]]);

            var added = shots.Where(s => s.Change.Kind == ChangeKind.Added).ToList();
            double lengthChange = newShots[name].Where(s => s.CountsForLength).Sum(s => s.Length)
                                - oldShots[name].Where(s => s.CountsForLength).Sum(s => s.Length);
            if (kind == ChangeKind.Changed && shots.Count == 0 && splaysAdded == 0 && splaysRemoved == 0 && stationsAdded.IsEmpty
                && stationsRemoved.IsEmpty && stationsMoved.IsEmpty && header.IsEmpty && Math.Abs(lengthChange) < 1e-9)
                continue;

            // Who and when: the centrelines the added shots are in; a removed survey keeps its old header.
            var sourceCentrelines = kind == ChangeKind.Removed
                ? [.. oldCentrelines[name]]
                : added.Count > 0
                    ? added.Select(a => a.Centreline).Distinct().Select(id => centrelineById.GetValueOrDefault(id)).OfType<SnapshotCentreline>().ToList()
                    : newCentrelines[name].ToList();
            var addedBy = added
                .SelectMany(a => (centrelineById.GetValueOrDefault(a.Centreline)?.Team ?? []).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(person => (Person: person, Shot: a.Shot)))
                .GroupBy(x => x.Person, StringComparer.OrdinalIgnoreCase)
                .Select(g => new TeamShare(g.First().Person, g.Count(), g.Where(x => x.Shot.CountsForLength).Sum(x => x.Shot.Length)))
                .OrderByDescending(t => t.Length).ThenBy(t => t.Name, StringComparer.Ordinal)
                .ToImmutableArray();

            var survey = newSurveys.GetValueOrDefault(name) ?? oldSurveys.GetValueOrDefault(name);
            result.Add(new SurveyChange(
                Survey: name,
                Title: survey?.Title,
                Kind: kind,
                Detached: newSurveys.GetValueOrDefault(name)?.Detached ?? false,
                ShotsAdded: added.Count,
                ShotsRemoved: shots.Count(s => s.Change.Kind == ChangeKind.Removed),
                ShotsChanged: shots.Count(s => s.Change.Kind == ChangeKind.Changed),
                LengthAdded: added.Where(a => a.Shot.CountsForLength).Sum(a => a.Shot.Length),
                LengthRemoved: shots.Where(s => s.Change.Kind == ChangeKind.Removed && s.Shot.CountsForLength).Sum(s => s.Shot.Length),
                LengthChange: lengthChange,
                SplaysAdded: splaysAdded,
                SplaysRemoved: splaysRemoved,
                Shots: [.. shots.Select(s => s.Change with
                {
                    Team = Distinct(((s.Change.Kind == ChangeKind.Removed ? oldCentrelineById : centrelineById).GetValueOrDefault(s.Centreline)?.Team) ?? []),
                })],
                StationsAdded: stationsAdded,
                StationsRemoved: stationsRemoved,
                StationsMoved: stationsMoved,
                Header: header,
                Team: Distinct(sourceCentrelines.SelectMany(c => c.Team)),
                Dates: Distinct(sourceCentrelines.SelectMany(c => c.Dates)),
                Instruments: Distinct(sourceCentrelines.SelectMany(c => c.Instruments)),
                AddedBy: addedBy));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<string> Distinct(IEnumerable<string> values) =>
        [.. values.Distinct(StringComparer.OrdinalIgnoreCase)];

    private static Dictionary<string, HashSet<string>> StationsByNamespace(SurveySnapshot s)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Add(string? station)
        {
            if (station is null) return;
            var survey = SurveySnapshot.SurveyOfStation(station);
            if (!map.TryGetValue(survey, out var set)) map[survey] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(station);
        }
        foreach (var shot in s.Shots) { Add(shot.From); Add(shot.To); }
        foreach (var fix in s.Fixes) Add(fix.Station);
        return map;
    }

    /// <summary>A matched shot: the change and the shot it describes (the new one, or the old one when removed).</summary>
    private sealed record Matched(ShotChange Change, SnapshotShot Shot)
    {
        public int Centreline => Shot.Centreline;
    }

    private static List<Matched> MatchShots(List<SnapshotShot> before, List<SnapshotShot> after, SurveyDiffOptions o)
    {
        static bool IsLeg(SnapshotShot s) => !s.IsSplay && s.From is not null && s.To is not null;
        static string Key(SnapshotShot s) =>
            string.CompareOrdinal(s.From, s.To) <= 0 ? s.From + "\0" + s.To : s.To + "\0" + s.From;

        var oldByKey = before.Where(IsLeg).GroupBy(Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var result = new List<Matched>();
        foreach (var group in after.Where(IsLeg).GroupBy(Key, StringComparer.Ordinal))
        {
            var news = group.ToList();
            var olds = oldByKey.GetValueOrDefault(group.Key) ?? [];
            oldByKey.Remove(group.Key);
            // Equal shots first, so an added repeat of a shot is "added", not "changed".
            foreach (var n in news.ToList())
            {
                var same = olds.FirstOrDefault(old => Differences(old, n, o) is null);
                if (same is null) continue;
                olds.Remove(same);
                news.Remove(n);
            }
            int pairs = Math.Min(olds.Count, news.Count);
            for (int i = 0; i < pairs; i++)
            {
                var d = Differences(olds[i], news[i], o)!.Value;
                result.Add(new Matched(new ShotChange(ChangeKind.Changed, news[i].From!, news[i].To!, double.IsFinite(news[i].Length) ? news[i].Length : 0,
                    d.Length, d.Bearing, d.Gradient, d.Flags, news[i].Flags, news[i].File, news[i].Line), news[i]));
            }
            foreach (var n in news.Skip(pairs)) result.Add(new Matched(Whole(ChangeKind.Added, n), n));
            foreach (var old in olds.Skip(pairs)) result.Add(new Matched(Whole(ChangeKind.Removed, old), old));
        }
        foreach (var old in oldByKey.Values.SelectMany(v => v)) result.Add(new Matched(Whole(ChangeKind.Removed, old), old));
        return result
            .OrderBy(m => m.Change.Kind)
            .ThenBy(m => m.Change.File, StringComparer.Ordinal)
            .ThenBy(m => m.Change.Line)
            .ToList();

        static ShotChange Whole(ChangeKind kind, SnapshotShot s) =>
            new(kind, s.From!, s.To!, double.IsFinite(s.Length) ? s.Length : 0, 0, 0, 0, false, s.Flags, s.File, s.Line);
    }

    /// <summary>Null when the two are the same shot within tolerance; otherwise new minus old, in the new shot's direction.</summary>
    /// <remarks>
    /// A reading that is missing or plumbed (up/down) on one side only is a change with a delta of 0: the
    /// deltas stay finite, so the change set serializes.
    /// </remarks>
    private static (double Length, double Bearing, double Gradient, bool Flags)? Differences(SnapshotShot old, SnapshotShot now, SurveyDiffOptions o)
    {
        double bearing = old.Bearing, gradient = old.Gradient;
        if (!string.Equals(old.From, now.From, StringComparison.Ordinal))
        {
            bearing = double.IsNaN(bearing) ? bearing : (bearing + 180.0) % 360.0;
            gradient = -gradient;
        }
        bool plumbed = double.IsInfinity(now.Gradient) && double.IsInfinity(gradient);
        var (dl, sameL) = Delta(now.Length, old.Length, o.LengthTolerance);
        var (db, sameB) = plumbed ? (0.0, true) : Delta(now.Bearing, bearing, o.AngleTolerance, wrap: true);
        var (dg, sameG) = Delta(now.Gradient, gradient, o.AngleTolerance);
        bool flags = now.Flags != old.Flags;
        if (sameL && sameB && sameG && !flags) return null;
        return (Math.Round(dl, 6), Math.Round(db, 6), Math.Round(dg, 6), flags);

        static (double Delta, bool Same) Delta(double a, double b, double tolerance, bool wrap = false)
        {
            if (a.Equals(b)) return (0, true);                      // equal, the same infinity, or both NaN
            if (!double.IsFinite(a) || !double.IsFinite(b)) return (0, false);
            double d = a - b;
            if (wrap)
            {
                d %= 360.0;
                if (d > 180.0) d -= 360.0;
                if (d <= -180.0) d += 360.0;
            }
            return (d, Math.Abs(d) <= tolerance);
        }
    }

    /// <summary>Splays added and removed: those from a station with readings the other version lacks.</summary>
    private static (int Added, int Removed) CountSplays(List<SnapshotShot> before, List<SnapshotShot> after)
    {
        static bool IsSplay(SnapshotShot s) => s.IsSplay || s.From is null || s.To is null;
        static string Sig(SnapshotShot s) => string.Join("\0",
            s.From ?? "-", s.To ?? "-",
            Round(s.Length, 3), Round(s.Bearing, 2), Round(s.Gradient, 2), ((int)s.Flags).ToString(System.Globalization.CultureInfo.InvariantCulture));
        static string Round(double v, int digits) =>
            double.IsNaN(v) || double.IsInfinity(v) ? v.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : Math.Round(v, digits).ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in before.Where(IsSplay)) counts[Sig(s)] = counts.GetValueOrDefault(Sig(s)) - 1;
        foreach (var s in after.Where(IsSplay)) counts[Sig(s)] = counts.GetValueOrDefault(Sig(s)) + 1;
        return (counts.Values.Where(c => c > 0).Sum(), -counts.Values.Where(c => c < 0).Sum());
    }

    private static ImmutableArray<HeaderChange> CompareHeaders(SnapshotSurvey? oldSurvey, SnapshotSurvey? newSurvey,
        List<SnapshotCentreline> before, List<SnapshotCentreline> after)
    {
        var changes = ImmutableArray.CreateBuilder<HeaderChange>();
        // Only a survey both versions have has a header that "changed"; a new one is new as a whole.
        if (oldSurvey is null && before.Count == 0) return [];
        if (newSurvey is null && after.Count == 0) return [];
        void Compare(HeaderField field, IEnumerable<string> oldValues, IEnumerable<string> newValues)
        {
            var o = oldValues.Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            var n = newValues.Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            var added = n.Where(v => !o.Contains(v)).ToImmutableArray();
            var removed = o.Where(v => !n.Contains(v)).ToImmutableArray();
            if (!added.IsEmpty || !removed.IsEmpty) changes.Add(new HeaderChange(field, added, removed));
        }
        Compare(HeaderField.Title, oldSurvey?.Title is { } ot ? [ot] : [], newSurvey?.Title is { } nt ? [nt] : []);
        Compare(HeaderField.Date, before.SelectMany(c => c.Dates), after.SelectMany(c => c.Dates));
        Compare(HeaderField.Team, before.SelectMany(c => c.Team), after.SelectMany(c => c.Team));
        Compare(HeaderField.Instruments, before.SelectMany(c => c.Instruments), after.SelectMany(c => c.Instruments));
        Compare(HeaderField.ExploDate, before.SelectMany(c => c.ExploDates), after.SelectMany(c => c.ExploDates));
        Compare(HeaderField.ExploTeam, before.SelectMany(c => c.ExploTeam), after.SelectMany(c => c.ExploTeam));
        return changes.ToImmutable();
    }

    // ---- fixed points, equates, inputs ------------------------------------------------------------

    private static ImmutableArray<FixChange> CompareFixes(SurveySnapshot before, SurveySnapshot after)
    {
        var old = new Dictionary<string, SnapshotFix>(StringComparer.Ordinal);
        foreach (var f in before.Fixes) old[f.Station] = f;
        var now = new Dictionary<string, SnapshotFix>(StringComparer.Ordinal);
        foreach (var f in after.Fixes) now[f.Station] = f;
        var changes = new List<FixChange>();
        foreach (var (station, f) in now)
        {
            if (!old.TryGetValue(station, out var o))
                changes.Add(new FixChange(ChangeKind.Added, station, f.Survey, f.Cs, f.Values, null, [], f.File, f.Line));
            else if (!string.Equals(o.Cs, f.Cs, StringComparison.OrdinalIgnoreCase) || !o.Values.SequenceEqual(f.Values, StringComparer.Ordinal))
                changes.Add(new FixChange(ChangeKind.Changed, station, f.Survey, f.Cs, f.Values, o.Cs, o.Values, f.File, f.Line));
        }
        foreach (var (station, o) in old)
            if (!now.ContainsKey(station))
                changes.Add(new FixChange(ChangeKind.Removed, station, o.Survey, o.Cs, o.Values, null, [], o.File, o.Line));
        return [.. changes.OrderBy(c => c.Station, StringComparer.Ordinal)];
    }

    private static ImmutableArray<EquateChange> CompareEquates(SurveySnapshot before, SurveySnapshot after)
    {
        static string Key(SnapshotEquate e) => string.Join("\0", e.Stations.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal));
        var old = before.Equates.GroupBy(Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var now = after.Equates.GroupBy(Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var changes = new List<EquateChange>();
        foreach (var (key, e) in now)
            if (!old.ContainsKey(key)) changes.Add(new EquateChange(ChangeKind.Added, e.Stations, e.File, e.Line));
        foreach (var (key, e) in old)
            if (!now.ContainsKey(key)) changes.Add(new EquateChange(ChangeKind.Removed, e.Stations, e.File, e.Line));
        return [.. changes];
    }

    private static ImmutableArray<IncludeChange> CompareIncludes(SurveySnapshot before, SurveySnapshot after)
    {
        var old = before.Includes.ToHashSet();
        var now = after.Includes.ToHashSet();
        return
        [
            .. after.Includes.Where(i => !old.Contains(i)).Select(i => new IncludeChange(ChangeKind.Added, i.From, i.To)),
            .. before.Includes.Where(i => !now.Contains(i)).Select(i => new IncludeChange(ChangeKind.Removed, i.From, i.To)),
        ];
    }
}
