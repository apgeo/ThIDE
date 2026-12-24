// One version of a project read for comparison: every survey, shot, fixed point, equate, entrance and
// `input` line, with station names resolved to Therion's full names (point@inner.outer). Built on the
// single-file export's reader, so shots are reduced exactly as Therion reduces them (units,
// calibration, backsights, every data style → metres and degrees) and names follow `input` and
// `-namespace` as Therion does. Never throws: what cannot be read comes back as a problem.

using System.Collections.Immutable;
using Therion.Core;
using Therion.Semantics;
using Therion.Workspace.Editing;
using Therion.Workspace.Flatten;

namespace Therion.Workspace.History;

public enum SnapshotProblemKind
{
    /// <summary>The file has syntax errors; what could be read of it is still counted.</summary>
    ParseError,
    /// <summary>An <c>input</c> (or <c>source</c>) names a file this version does not have.</summary>
    MissingFile,
    /// <summary>Some bytes are not valid in the encoding the file declares; they were read as U+FFFD.</summary>
    NotDecodable,
    /// <summary>Reading failed altogether; nothing of the file is counted.</summary>
    ReadFailed,
}

/// <param name="File">The file, relative to the project root ('/'-separated); a full path when it is outside the root.</param>
/// <param name="Count">How many errors (for <see cref="SnapshotProblemKind.ParseError"/>), else 1.</param>
/// <param name="Message">The first error, in English, or the file that names a missing one.</param>
public sealed record SnapshotProblem(SnapshotProblemKind Kind, string File, int Count, string Message);

/// <param name="Name">Therion's full name of the survey, innermost first (<c>sump.cave</c>); empty for the top level.</param>
/// <param name="Detached">Read from a file no <c>input</c> of the project reaches, so named as if it were at the top level.</param>
public sealed record SnapshotSurvey(string Name, string? Title, bool Detached);

/// <summary>One <c>centreline</c> block and its header.</summary>
public sealed record SnapshotCentreline(
    int Id,
    string Survey,
    string File,
    int Line,
    ImmutableArray<string> Dates,
    ImmutableArray<string> Team,
    ImmutableArray<string> Instruments,
    ImmutableArray<string> ExploDates,
    ImmutableArray<string> ExploTeam);

/// <summary>A shot reduced to metres and degrees (no declination applied).</summary>
/// <param name="From">Full station name; null for the unnamed end of a splay.</param>
/// <param name="Length">Metres along the shot; NaN for a <c>nosurvey</c> shot.</param>
/// <param name="Bearing">Degrees from north as read; NaN for a plumbed shot.</param>
/// <param name="Gradient">Degrees; +∞ / −∞ for a shot read as <c>up</c> / <c>down</c>.</param>
/// <param name="Centreline">The <see cref="SnapshotCentreline.Id"/> it was written in.</param>
public sealed record SnapshotShot(
    string Survey,
    string? From,
    string? To,
    double Length,
    double Bearing,
    double Gradient,
    ShotFlags Flags,
    bool IsSplay,
    int Centreline,
    string File,
    int Line)
{
    /// <summary>Counts towards the cave's length: a measured shot, not a splay, duplicate, surface or artificial shot (as Therion counts it).</summary>
    public bool CountsForLength => !IsSplay && !double.IsNaN(Length) && (Flags & (ShotFlags.Duplicate | ShotFlags.Surface | ShotFlags.Artificial)) == 0;

    /// <summary>East / north / up metres from <see cref="From"/> to <see cref="To"/>, without declination.</summary>
    public (double X, double Y, double Z) Vector()
    {
        if (double.IsNaN(Length)) return (0, 0, 0);
        double g = double.IsPositiveInfinity(Gradient) ? 90 : double.IsNegativeInfinity(Gradient) ? -90 : Gradient;
        double b = double.IsNaN(Bearing) ? 0 : Bearing;
        double h = Length * Math.Cos(g * Math.PI / 180.0);
        return (h * Math.Sin(b * Math.PI / 180.0), h * Math.Cos(b * Math.PI / 180.0), Length * Math.Sin(g * Math.PI / 180.0));
    }
}

/// <param name="Cs">The coordinate system in force (<c>cs</c>); null when none was given (local coordinates).</param>
/// <param name="Values">The coordinates and standard deviations as written.</param>
public sealed record SnapshotFix(string Station, string Survey, string? Cs, ImmutableArray<string> Values, string File, int Line);

/// <summary>An <c>equate</c>, its stations as full names.</summary>
public sealed record SnapshotEquate(ImmutableArray<string> Stations, string Survey, string File, int Line);

public enum EntranceSource
{
    /// <summary><c>station &lt;name&gt; "…" entrance</c>.</summary>
    StationFlag,
    /// <summary>A survey's <c>-entrance &lt;station&gt;</c>.</summary>
    SurveyOption,
}

public sealed record SnapshotEntrance(string Station, string Survey, EntranceSource Source, string File, int Line);

/// <summary>A file bringing in another (<c>input</c>, <c>source</c>, <c>load</c>), both relative to the project root.</summary>
public sealed record SnapshotInclude(string From, string To);

public sealed class SurveySnapshot
{
    internal SurveySnapshot(ProjectFiles files, string? entry)
    {
        Source = files;
        Entry = entry;
    }

    /// <summary>The files this version was read from.</summary>
    public ProjectFiles Source { get; }

    /// <summary>The entry point (relative), or null when every survey file was read on its own.</summary>
    public string? Entry { get; }

    /// <summary>The files the project reads, entry point first.</summary>
    public ImmutableArray<string> Files { get; internal set; } = [];
    public ImmutableArray<SnapshotSurvey> Surveys { get; internal set; } = [];
    public ImmutableArray<SnapshotCentreline> Centrelines { get; internal set; } = [];
    public ImmutableArray<SnapshotShot> Shots { get; internal set; } = [];
    public ImmutableArray<SnapshotFix> Fixes { get; internal set; } = [];
    public ImmutableArray<SnapshotEquate> Equates { get; internal set; } = [];
    public ImmutableArray<SnapshotEntrance> Entrances { get; internal set; } = [];
    public ImmutableArray<SnapshotInclude> Includes { get; internal set; } = [];
    public ImmutableArray<SnapshotProblem> Problems { get; internal set; } = [];

    /// <summary>The survey a full station name belongs to (<c>1@a.b</c> → <c>a.b</c>, <c>1</c> → the top level).</summary>
    public static string SurveyOfStation(string station)
    {
        int at = station.IndexOf('@');
        return at < 0 ? string.Empty : station[(at + 1)..];
    }
}

public static class SurveySnapshotReader
{
    /// <summary>
    /// Reads the project of <paramref name="files"/> from <paramref name="entry"/> (a relative path to
    /// the <c>.thconfig</c> or top <c>.th</c>). Survey files the entry does not reach are read too, as
    /// detached top-level surveys, so a new file not yet `input` still shows; with no entry (or one this
    /// version lacks) every <c>.th</c> is read that way. Never throws.
    /// </summary>
    public static SurveySnapshot Read(ProjectFiles files, string? entry)
    {
        ArgumentNullException.ThrowIfNull(files);
        var rel = entry is null ? null : ProjectFiles.Normalize(entry);
        var snapshot = new SurveySnapshot(files, rel);
        var builder = new Builder(files);
        var lossy = new HashSet<string>(FilePaths.Comparer);
        var source = files.AsFileSource(f => lossy.Add(f));

        var reached = new HashSet<string>(FilePaths.Comparer);
        bool entryRead = false;
        if (rel is not null && files.Read(rel) is not null && Read(files.Full(rel), source, rel, builder) is { } project)
        {
            entryRead = true;
            builder.Add(project, detached: false);
            foreach (var f in project.Files) if (files.Relative(f) is { } r) reached.Add(r);
        }

        // Survey files nothing reaches: read each, then keep only those no other one brings in.
        var loose = files.Paths
            .Where(p => p.EndsWith(".th", StringComparison.OrdinalIgnoreCase) && !reached.Contains(p))
            .ToList();
        var reads = new List<(string Path, FlatProject Project)>();
        foreach (var path in loose)
            if (Read(files.Full(path), source, path, builder) is { } p) reads.Add((path, p));
        var brought = new HashSet<string>(FilePaths.Comparer);
        foreach (var (_, p) in reads)
            foreach (var (_, to) in p.Includes)
                if (files.Relative(to) is { } r) brought.Add(r);
        var covered = new HashSet<string>(FilePaths.Comparer);
        void Keep(FlatProject p)
        {
            builder.Add(p, detached: entryRead);
            foreach (var f in p.Files) if (files.Relative(f) is { } r) covered.Add(r);
        }
        foreach (var (path, p) in reads)
            if (!brought.Contains(path)) Keep(p);
        // Files that only bring each other in (a cycle): the first of them stands for the rest.
        foreach (var (path, p) in reads)
            if (!covered.Contains(path)) Keep(p);

        foreach (var f in lossy.OrderBy(f => f, StringComparer.Ordinal))
            builder.Problems.Add(new SnapshotProblem(SnapshotProblemKind.NotDecodable, f, 1, ""));
        builder.Fill(snapshot);
        return snapshot;
    }

    private static FlatProject? Read(string fullPath, FlattenFileSource source, string rel, Builder builder)
    {
        try { return ProjectReader.Read(fullPath, source); }
        catch (Exception ex)
        {
            builder.Problems.Add(new SnapshotProblem(SnapshotProblemKind.ReadFailed, rel, 1, ex.Message));
            return null;
        }
    }

    /// <summary>Gathers the reads of one version (the project, then any detached files) into one snapshot.</summary>
    private sealed class Builder(ProjectFiles files)
    {
        public List<SnapshotProblem> Problems { get; } = new();
        private readonly List<string> _files = new();
        private readonly Dictionary<string, SnapshotSurvey> _surveys = new(StringComparer.Ordinal);
        private readonly List<SnapshotCentreline> _centrelines = new();
        private readonly List<SnapshotShot> _shots = new();
        private readonly List<SnapshotFix> _fixes = new();
        private readonly List<SnapshotEquate> _equates = new();
        private readonly List<SnapshotEntrance> _entrances = new();
        private readonly List<SnapshotInclude> _includes = new();
        private readonly HashSet<string> _seenFiles = new(FilePaths.Comparer);
        private int _centrelineOffset;

        private string Rel(string full) => string.IsNullOrEmpty(full) ? "" : files.Relative(full) ?? full;

        public void Add(FlatProject p, bool detached)
        {
            var names = new StationResolver();
            foreach (var f in p.Files)
            {
                var r = Rel(f);
                if (_seenFiles.Add(r)) _files.Add(r);
            }
            foreach (var (from, to) in p.Includes)
            {
                var include = new SnapshotInclude(Rel(from), Rel(to));
                if (!_includes.Contains(include)) _includes.Add(include);
            }
            AddSurveys(p.Root, detached);

            int offset = _centrelineOffset;
            foreach (var c in p.Centrelines)
            {
                _centrelines.Add(new SnapshotCentreline(c.Id + offset, c.Survey.TherionName, Rel(c.Span.FilePath), c.Span.Start.Line,
                    [.. c.Dates], [.. c.Team.Select(Person).Where(n => n.Length > 0)], [.. c.Instruments],
                    [.. c.ExploDates], [.. c.ExploTeam.Select(Person).Where(n => n.Length > 0)]));
                _centrelineOffset = Math.Max(_centrelineOffset, c.Id + offset);
            }
            foreach (var leg in p.Legs)
            {
                _shots.Add(new SnapshotShot(
                    leg.Centreline.Survey.TherionName,
                    leg.From is { } f ? names.Full(f) : null,
                    leg.To is { } t ? names.Full(t) : null,
                    leg.Kind == LegKind.Polar ? leg.Length : double.NaN,
                    leg.Bearing,
                    leg.Gradient,
                    leg.Flags,
                    leg.IsSplay,
                    leg.Centreline.Id + offset,
                    Rel(leg.Span.FilePath),
                    leg.Span.Start.Line));
            }
            foreach (var fix in p.Fixes)
                _fixes.Add(new SnapshotFix(names.Full(fix.Station), fix.Station.Scope.TherionName,
                    string.IsNullOrWhiteSpace(fix.Cs) ? null : fix.Cs.Trim(), fix.Values, Rel(fix.Span.FilePath), fix.Span.Start.Line));
            foreach (var eq in p.Equates)
            {
                if (eq.Stations.Length == 0) continue;
                _equates.Add(new SnapshotEquate([.. eq.Stations.Select(names.Full)], eq.Stations[0].Scope.TherionName,
                    Rel(eq.Span.FilePath), eq.Span.Start.Line));
            }
            foreach (var st in p.StationCommands)
                if (HasEntranceFlag(st.Rest))
                    _entrances.Add(new SnapshotEntrance(names.Full(st.Station), st.Station.Scope.TherionName, EntranceSource.StationFlag,
                        Rel(st.Span.FilePath), st.Span.Start.Line));
            AddSurveyEntrances(p.Root, names);

            // Syntax errors per file (the reader passes on only the parser's errors, and its own).
            foreach (var g in p.Diagnostics
                         .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.Value.StartsWith("TH_FLAT_", StringComparison.Ordinal))
                         .GroupBy(d => Rel(d.Span.FilePath), FilePaths.Comparer))
                AddProblem(new SnapshotProblem(SnapshotProblemKind.ParseError, g.Key, g.Count(), g.First().Message));
            foreach (var (from, to) in p.Includes)
                if (files.Relative(to) is not { } r || files.Read(r) is null)
                    AddProblem(new SnapshotProblem(SnapshotProblemKind.MissingFile, Rel(to), 1, Rel(from)));
        }

        private void AddProblem(SnapshotProblem problem)
        {
            if (!Problems.Contains(problem)) Problems.Add(problem);
        }

        private void AddSurveys(SurveyNode node, bool detached)
        {
            if (!node.IsRoot)
                _surveys.TryAdd(node.TherionName, new SnapshotSurvey(node.TherionName, node.Title, detached));
            foreach (var child in node.Children.Values) AddSurveys(child, detached);
        }

        private void AddSurveyEntrances(SurveyNode node, StationResolver names)
        {
            if (node.Entrance is { } e)
                _entrances.Add(new SnapshotEntrance(names.Full(e), node.TherionName, EntranceSource.SurveyOption,
                    Rel(e.Span.FilePath), e.Span.Start.Line));
            foreach (var child in node.Children.Values) AddSurveyEntrances(child, names);
        }

        public void Fill(SurveySnapshot s)
        {
            // The top level counts as a survey only when something is written there.
            if (!_surveys.ContainsKey("") && _shots.Any(x => x.Survey.Length == 0))
                _surveys[""] = new SnapshotSurvey("", null, false);
            s.Files = [.. _files];
            s.Surveys = [.. _surveys.Values.OrderBy(v => v.Name, StringComparer.Ordinal)];
            s.Centrelines = [.. _centrelines];
            s.Shots = [.. _shots];
            s.Fixes = [.. _fixes];
            s.Equates = [.. _equates];
            s.Entrances = [.. _entrances];
            s.Includes = [.. _includes];
            s.Problems = [.. Problems];
        }
    }

    /// <summary>A team member's name from a <c>team</c> line: the person (quoted, or Name/Surname), without the roles.</summary>
    internal static string Person(string teamLine)
    {
        var args = TherionArgs.Split(teamLine);
        return args.Count == 0 ? string.Empty : string.Join(' ', args[0].Value.Replace('/', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>A <c>station &lt;name&gt; &lt;comment&gt; [&lt;flags&gt;…]</c> line (from the comment on) flags an entrance.</summary>
    internal static bool HasEntranceFlag(string rest) =>
        TherionArgs.Split(rest).Skip(1).Any(a => !a.Quoted && a.Value.Equals("entrance", StringComparison.OrdinalIgnoreCase));

    /// <summary>Station names as Therion resolves them: <c>point@a.b</c> walks down from the survey it is written in.</summary>
    private sealed class StationResolver
    {
        private readonly Dictionary<RawStation, string> _cache = new();

        public string Full(RawStation raw)
        {
            if (_cache.TryGetValue(raw, out var known)) return known;
            return _cache[raw] = Resolve(raw);
        }

        private static string Resolve(RawStation raw)
        {
            var text = raw.Text;
            int at = text.IndexOf('@');
            string point = at < 0 ? text : text[..at];
            var node = raw.Scope;
            if (at >= 0)
            {
                var parts = text[(at + 1)..].Split('.');
                for (int i = parts.Length - 1; i >= 0; i--)
                {
                    // A survey that does not exist: keep the name as written, it matches only itself.
                    if (!node.Children.TryGetValue(parts[i], out var child)) return text;
                    node = child;
                }
            }
            return new StationId(node.Namespace, point).TherionName;
        }
    }
}
