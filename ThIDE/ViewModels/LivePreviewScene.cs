// The Mainline Preview's scene: lays the centreline out from the shots (equated stations merged,
// fixed components anchored), projects it into the active view and builds the legs, splays, hover
// points, lead and junction markers with their hover lines. Pure over an input captured on the UI
// thread, so it runs on a pool thread and the view-model only swaps the finished scene in; heavier
// preview computations belong here as well, not in the view-model.

using Therion.Workspace.Editing;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Therion.Core;
using Therion.Semantics;

namespace ThIDE.ViewModels;

/// <summary>
/// What one scene build needs, captured on the UI thread. <paramref name="Models"/> set: draw these
/// (a preview in a dialog); null: the workspace scoped to <paramref name="ActiveThconfig"/>, or the
/// active file's model when the workspace has none. Leads come from <paramref name="Workspace"/>.
/// </summary>
public sealed record LivePreviewSceneInput(
    IReadOnlyList<SemanticModel>? Models,
    WorkspaceSemanticModel? Workspace,
    string? ActiveThconfig,
    SemanticModel? CurrentSemantics,
    IReadOnlyList<(QualifiedName A, QualifiedName B)> VirtualEquates,
    bool IsElevation,
    double Azimuth,
    bool SeparateComponents);

/// <summary>One built scene: everything the sketch draws, in the projection it was built for.</summary>
public sealed class LivePreviewScene
{
    public static readonly LivePreviewScene Empty = new();

    /// <summary>False when the models had no shots at all (nothing to lay out).</summary>
    public bool HasShots { get; init; }
    public IReadOnlyList<SketchSegment> Segments { get; init; } = Array.Empty<SketchSegment>();
    public IReadOnlyList<SplaySegment> Splays { get; init; } = Array.Empty<SplaySegment>();
    public IReadOnlyList<StationPoint> StationPoints { get; init; } = Array.Empty<StationPoint>();
    public IReadOnlyList<LeadMarker> Leads { get; init; } = Array.Empty<LeadMarker>();
    public IReadOnlyList<EquateMarker> Junctions { get; init; } = Array.Empty<EquateMarker>();
    public int ComponentCount { get; init; }
    /// <summary>Projected position per equate-merged station (keyed by the representative's name).</summary>
    public IReadOnlyDictionary<string, (double X, double Y)> Positions { get; init; } =
        new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
    /// <summary>The equate merge the positions are keyed by. Handed to the UI thread with the scene; only it uses it then.</summary>
    public EquateGraph? Equates { get; init; }
    /// <summary>Legend hover lines, keyed by "survey\0name" and "file\0path".</summary>
    public IReadOnlyDictionary<string, string> GroupInfo { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public bool IsElevation { get; init; }
    public double Azimuth { get; init; } = 90;
    public bool SeparateComponents { get; init; }

    /// <summary>Builds the scene; checks <paramref name="ct"/> between phases. Any thread.</summary>
    public static LivePreviewScene Build(LivePreviewSceneInput input, SourceLinesCache sourceLines, CancellationToken ct)
    {
        var (shots, models) = Gather(input);
        if (shots.Count == 0)
            return new LivePreviewScene { IsElevation = input.IsElevation, Azimuth = input.Azimuth, SeparateComponents = input.SeparateComponents };
        ct.ThrowIfCancellationRequested();

        // Merge equated stations (within- AND cross-file) so connected surveys lay out in continuation.
        var equates = BuildEquateGraph(models);
        foreach (var (a, b) in input.VirtualEquates) equates.Union(a, b);
        equates.Freeze();   // read-only from here on, also by the UI thread once the scene is shown
        string Rep(QualifiedName qn) => equates.Find(qn).ToString();
        ct.ThrowIfCancellationRequested();

        var layout = ComputeLayout(shots, equates);

        // Anchor each component that carries a `fix` to its absolute coordinates (translation only —
        // compass already gives absolute orientation). This positions independently-fixed systems
        // correctly relative to each other instead of stacking unrelated pieces at the origin.
        var fixes = BuildFixes(models, equates);
        AnchorByFixes(layout.Positions, layout.Components, layout.ComponentCount, fixes);
        ct.ThrowIfCancellationRequested();

        // Project every (merged) station into the current view's 2-D plane, then optionally spread
        // any genuinely disconnected components so they no longer overlap at the origin.
        var p2d = new Dictionary<string, (double X, double Y)>(layout.Positions.Count, StringComparer.Ordinal);
        foreach (var (key, p) in layout.Positions) p2d[key] = ProjectVector(p, input.IsElevation, input.Azimuth);
        if (input.SeparateComponents && layout.ComponentCount > 1)
            TileComponents(p2d, layout.Components, layout.ComponentCount);

        var segs = new List<SketchSegment>(shots.Count);
        foreach (var shot in shots)
        {
            if ((shot.Flags & ShotFlags.Splay) != 0) continue;
            var fromRep = Rep(shot.From);
            var toRep = Rep(shot.To);
            if (!p2d.TryGetValue(fromRep, out var a) || !p2d.TryGetValue(toRep, out var b))
                continue;
            var survey = SurveyOf(shot.From);
            var file = shot.Span.FilePath ?? string.Empty;
            var component = layout.Components.TryGetValue(fromRep, out var ci) ? ci : 0;
            // Labels show each leg's own station names, even though equated endpoints share a point.
            segs.Add(new SketchSegment(a.X, a.Y, b.X, b.Y, shot.Span,
                shot.From.ToString(), shot.To.ToString(), survey, file, component));
        }
        ct.ThrowIfCancellationRequested();

        var text = new HoverText(BuildSurveyLookup(models), sourceLines);
        var splays = BuildSplays(shots, equates, p2d, layout.Components, input.IsElevation, input.Azimuth, text);
        ct.ThrowIfCancellationRequested();
        var points = BuildStationPoints(models, equates, p2d, layout.Components, text);
        ct.ThrowIfCancellationRequested();
        var leads = BuildLeadMarkers(input.Workspace, p2d, equates, layout.Components);
        ct.ThrowIfCancellationRequested();
        var junctions = BuildEquateMarkers(models, equates, p2d, layout.Components, text);
        ct.ThrowIfCancellationRequested();

        return new LivePreviewScene
        {
            HasShots = true,
            Segments = segs,
            Splays = splays,
            StationPoints = points,
            Leads = leads,
            Junctions = junctions,
            ComponentCount = layout.ComponentCount,
            Positions = p2d,
            Equates = equates,
            GroupInfo = BuildGroupInfo(segs, splays, points, text),
            IsElevation = input.IsElevation,
            Azimuth = input.Azimuth,
            SeparateComponents = input.SeparateComponents,
        };
    }

    // ---- legend hover lines -------------------------------------------------

    // Every survey and file the scene draws, so the legend can switch dimension without a rebuild.
    private static Dictionary<string, string> BuildGroupInfo(
        IReadOnlyList<SketchSegment> segs, IReadOnlyList<SplaySegment> splays, IReadOnlyList<StationPoint> points, HoverText text)
    {
        var info = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string survey, string file)
        {
            var sk = "survey\0" + survey;
            if (!info.ContainsKey(sk)) info[sk] = text.GroupInfo(survey, "survey");
            var fk = "file\0" + file;
            if (!info.ContainsKey(fk)) info[fk] = text.GroupInfo(file, "file");
        }
        foreach (var s in segs) Add(s.Survey, s.File);
        foreach (var s in splays) Add(s.Survey, s.File);
        foreach (var p in points) Add(p.Survey, p.File);
        return info;
    }

    /// <summary>Survey metadata and source comments for the hover lines, read once per file per build.</summary>
    private sealed class HoverText(Dictionary<string, SurveySymbol> surveyByName, SourceLinesCache cache)
    {
        private readonly Dictionary<string, string[]?> _lines = new(StringComparer.OrdinalIgnoreCase);

        public bool TryGetSurvey(string name, out SurveySymbol survey) => surveyByName.TryGetValue(name, out survey!);

        /// <summary>The hover-info line for a group: survey title/date/team + leading comment, or a file's.</summary>
        public string GroupInfo(string key, string dim)
        {
            if (dim == "survey")
            {
                var parts = new List<string>();
                if (SurveyMeta(key) is { } meta) parts.Add(meta);
                if (surveyByName.TryGetValue(key, out var sv) && SurveyLeadingComment(sv) is { Length: > 0 } c) parts.Add(c);
                var head = "Survey " + (string.IsNullOrEmpty(key) ? "(root)" : key);
                return parts.Count > 0 ? head + " · " + string.Join(" · ", parts) : head;
            }
            if (dim == "file")
            {
                var name = string.IsNullOrEmpty(key) ? "(no file)" : Path.GetFileName(key);
                var c = string.IsNullOrEmpty(key) ? null : FileLeadingComment(key);
                return string.IsNullOrEmpty(c) ? "File " + name : "File " + name + " · " + c;
            }
            return string.Empty;   // component groups carry no metadata
        }

        /// <summary>A survey's <c>title · dates · team</c> summary, or null when it carries none.</summary>
        public string? SurveyMeta(string surveyName)
        {
            if (!surveyByName.TryGetValue(surveyName, out var sv)) return null;
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(sv.Title)) parts.Add('"' + sv.Title + '"');
            if (!sv.Dates.IsDefaultOrEmpty && sv.Dates.Length > 0) parts.Add(string.Join(", ", sv.Dates));
            if (!sv.Team.IsDefaultOrEmpty && sv.Team.Length > 0) parts.Add("team " + string.Join(", ", sv.Team));
            return parts.Count > 0 ? string.Join(" · ", parts) : null;
        }

        private string[]? FileLines(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (!_lines.TryGetValue(path, out var lines)) _lines[path] = lines = cache.Get(path);
            return lines;
        }

        /// <summary>The contiguous <c>#</c> comment block immediately above a <c>survey</c> declaration.</summary>
        private string? SurveyLeadingComment(SurveySymbol sv)
        {
            var lines = FileLines(sv.DeclarationSpan.FilePath);
            if (lines is null) return null;
            int idx = sv.DeclarationSpan.Start.Line - 1;   // 0-based index of the `survey` line
            if (idx <= 0 || idx > lines.Length) return null;
            var collected = new List<string>();
            for (int i = idx - 1; i >= 0; i--)
            {
                var t = lines[i].Trim();
                if (t.StartsWith('#')) collected.Add(StripComment(t));
                else break;
            }
            collected.Reverse();
            return JoinComment(collected);
        }

        /// <summary>The first contiguous <c>#</c> comment block at the top of a file (after blank lines).</summary>
        private string? FileLeadingComment(string path)
        {
            var lines = FileLines(path);
            if (lines is null) return null;
            var collected = new List<string>();
            foreach (var raw in lines)
            {
                var t = raw.Trim();
                if (t.Length == 0) { if (collected.Count > 0) break; else continue; }   // skip leading blanks
                if (t.StartsWith('#')) collected.Add(StripComment(t));
                else break;
            }
            return JoinComment(collected);
        }

        /// <summary>
        /// The contiguous <c>#</c> comment block immediately above <paramref name="line1Based"/> in a file,
        /// one entry per comment line, top-to-bottom. Stops at a blank line or any non-comment line (i.e.
        /// another command) — matching "all comments without an empty line between or another command".
        /// </summary>
        public IReadOnlyList<string> LeadingCommentLines(string? path, int line1Based)
        {
            var lines = FileLines(path);
            var outp = new List<string>();
            if (lines is null) return outp;
            int idx = line1Based - 1;   // 0-based index of the target line
            if (idx <= 0 || idx > lines.Length) return outp;
            for (int i = idx - 1; i >= 0; i--)
            {
                var t = lines[i].Trim();
                if (t.StartsWith('#')) outp.Add(StripComment(t));
                else break;   // blank line or another command ends the block
            }
            outp.Reverse();
            return outp;
        }

        private static string StripComment(string trimmed) => trimmed.TrimStart('#').Trim();

        private static string? JoinComment(List<string> parts)
        {
            var joined = string.Join(" ", parts.Where(p => p.Length > 0));
            if (joined.Length == 0) return null;
            return joined.Length > 200 ? joined[..200] + "…" : joined;
        }
    }

    /// <summary>
    /// Source lines per file, re-read when the file's write time changes. Shared by the builds of one
    /// preview, which may overlap (a superseded build still finishing), so it is thread-safe.
    /// </summary>
    public sealed class SourceLinesCache
    {
        private readonly ConcurrentDictionary<string, (DateTime Stamp, string[] Lines)> _byPath = new(FilePaths.Comparer);

        public string[]? Get(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var stamp = File.GetLastWriteTimeUtc(path);
                if (_byPath.TryGetValue(path, out var c) && c.Stamp == stamp) return c.Lines;
                var lines = File.ReadAllLines(path);
                _byPath[path] = (stamp, lines);
                return lines;
            }
            catch { return null; }
        }
    }

    private static Dictionary<string, SurveySymbol> BuildSurveyLookup(IReadOnlyList<SemanticModel> models)
    {
        var d = new Dictionary<string, SurveySymbol>(StringComparer.Ordinal);
        foreach (var model in models)
            foreach (var sv in model.Surveys.Values)
                d[sv.Name.ToString()] = sv;
        return d;
    }

    // ---- data gathering + thconfig scoping --------------------------------

    internal static string SurveyOf(QualifiedName name) => name.HasParent ? name.Parent().ToString() : "(root)";

    /// <summary>The centreline shots + their per-file models, scoped to the active thconfig.</summary>
    private static (List<ShotSymbol> Shots, List<SemanticModel> Models) Gather(LivePreviewSceneInput input)
    {
        var models = input.Models is { } external ? external.ToList() : ScopedModels(input.Workspace, input.ActiveThconfig);
        if (models.Count == 0 && input.Models is null && input.CurrentSemantics is { } m) models = new List<SemanticModel> { m };
        var shots = new List<ShotSymbol>();
        foreach (var model in models) shots.AddRange(model.Shots);
        return (shots, models);
    }

    /// <summary>Per-file models reachable from the active thconfig (all of them when none is active).</summary>
    private static List<SemanticModel> ScopedModels(WorkspaceSemanticModel? ws, string? cfg)
    {
        if (ws is null || ws.PerFile.Count == 0) return new List<SemanticModel>();
        if (string.IsNullOrEmpty(cfg)) return ws.PerFile.Values.ToList();

        var reachable = ReachableFiles(cfg, ws.FileGraphEdges);
        var scoped = new List<SemanticModel>();
        foreach (var (path, model) in ws.PerFile)
            if (reachable.Contains(SafeFull(path))) scoped.Add(model);

        // If the thconfig's source graph wasn't captured, don't show an empty panel — fall back.
        return scoped.Count > 0 ? scoped : ws.PerFile.Values.ToList();
    }

    /// <summary>BFS the file-dependency edges (thconfig→source→input…) from <paramref name="root"/>.</summary>
    private static HashSet<string> ReachableFiles(string root, ImmutableArray<FileGraphEdge> edges)
    {
        var next = new Dictionary<string, List<string>>(FilePaths.Comparer);
        foreach (var (from, to, _) in edges)
        {
            var key = SafeFull(from);
            if (!next.TryGetValue(key, out var targets)) next[key] = targets = [];
            targets.Add(SafeFull(to));
        }
        var seen = new HashSet<string>(FilePaths.Comparer) { SafeFull(root) };
        var queue = new Queue<string>();
        queue.Enqueue(SafeFull(root));
        while (queue.Count > 0)
        {
            if (!next.TryGetValue(queue.Dequeue(), out var targets)) continue;
            foreach (var to in targets)
                if (seen.Add(to)) queue.Enqueue(to);
        }
        return seen;
    }

    private static string SafeFull(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    /// <summary>
    /// Builds the workspace equate union-find for the given models. Two passes:
    ///   1. merge each file's already-resolved equate classes (handles relative tokens via the
    ///      binder's scope), and
    ///   2. resolve every <c>equate</c> record's tokens against the global station set and union
    ///      them — this catches <b>cross-file</b> equates (e.g. <c>equate 0@a 0@b</c> in a master
    ///      file whose per-file binder couldn't see the referenced surveys). Pure.
    /// </summary>
    public static EquateGraph BuildEquateGraph(IReadOnlyList<SemanticModel> models)
    {
        var graph = new EquateGraph();

        // Pass 1 — within-file equate classes (scope-resolved).
        foreach (var model in models)
            foreach (var group in model.Equates.Groups())
                for (int i = 1; i < group.Length; i++)
                    graph.Union(group[0], group[i]);

        // Pass 2 — cross-file: union tokens that resolve against any model's station namespace.
        var known = new HashSet<QualifiedName>();
        foreach (var model in models)
            foreach (var qn in model.Stations.Keys) known.Add(qn);
        foreach (var model in models)
            foreach (var rec in model.EquateRecords)
            {
                QualifiedName? first = null;
                foreach (var raw in NormalizeEquateTokens(rec.Stations))
                {
                    if (ResolveAgainstKnown(raw, known) is not { } qn) continue;
                    if (first is null) first = qn; else graph.Union(first.Value, qn);
                }
            }
        return graph;
    }

    /// <summary>Maps each equate-merged station that carries a <c>fix</c> to its absolute coords + cs.</summary>
    private static Dictionary<string, (double X, double Y, double Z, string? Cs)> BuildFixes(
        IReadOnlyList<SemanticModel> models, EquateGraph equates)
    {
        var fixes = new Dictionary<string, (double X, double Y, double Z, string? Cs)>(StringComparer.Ordinal);
        foreach (var model in models)
            foreach (var st in model.Stations.Values)
                if (st.FixX is { } x && st.FixY is { } y)
                    fixes.TryAdd(equates.Find(st.Name).ToString(), (x, y, st.FixZ ?? 0, st.Cs));   // first fix per node wins
        return fixes;
    }

    /// <summary>
    /// Translates each connected component so its <c>fix</c>ed station lands at the fix coordinates,
    /// expressed relative to a single global reference (the first fixed component) to keep numbers
    /// local. Only fixes sharing the reference's coordinate system are honoured (so UTM and lat/long
    /// fixes aren't mixed into one frame). Components without a (compatible) fix keep their relative
    /// layout. Pure — operates in place. No-op when there are no fixes.
    /// </summary>
    public static void AnchorByFixes(
        Dictionary<string, (double E, double N, double Z)> pos,
        IReadOnlyDictionary<string, int> component,
        int count,
        IReadOnlyDictionary<string, (double X, double Y, double Z, string? Cs)> fixes)
    {
        if (count <= 0 || pos.Count == 0 || fixes.Count == 0) return;

        // Pick one drawn, fixed station per component (deterministic: smallest rep name).
        var fixedOf = new (string Rep, (double X, double Y, double Z, string? Cs) Abs)?[count];
        foreach (var (rep, abs) in fixes)
        {
            if (!pos.ContainsKey(rep)) continue;                       // isolated fix (no shots) — can't place
            if (!component.TryGetValue(rep, out var c) || c < 0 || c >= count) continue;
            if (fixedOf[c] is { } cur && string.CompareOrdinal(cur.Rep, rep) <= 0) continue;
            fixedOf[c] = (rep, abs);
        }

        // Global reference = the lowest-index fixed component (keeps coords small; defines the cs).
        (double X, double Y, double Z, string? Cs)? reference = null;
        for (int c = 0; c < count; c++) if (fixedOf[c] is { } f) { reference = f.Abs; break; }
        if (reference is not { } refAbs) return;

        var dE = new double[count]; var dN = new double[count]; var dZ = new double[count];
        var has = new bool[count];
        for (int c = 0; c < count; c++)
        {
            if (fixedOf[c] is not { } f) continue;
            if (!SameCs(f.Abs.Cs, refAbs.Cs)) continue;               // don't mix coordinate systems
            var rel = pos[f.Rep];
            dE[c] = (f.Abs.X - refAbs.X) - rel.E;
            dN[c] = (f.Abs.Y - refAbs.Y) - rel.N;
            dZ[c] = (f.Abs.Z - refAbs.Z) - rel.Z;
            has[c] = true;
        }

        foreach (var key in pos.Keys.ToList())
        {
            if (!component.TryGetValue(key, out var c) || c < 0 || c >= count || !has[c]) continue;
            var p = pos[key];
            pos[key] = (p.E + dE[c], p.N + dN[c], p.Z + dZ[c]);
        }
    }

    private static bool SameCs(string? a, string? b) =>
        string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    // ---- splays + hover points --------------------------------------------

    /// <summary>The 3-D vector (E,N,Z) of a complete shot, in metres. Caller must check the values exist.</summary>
    public static (double E, double N, double Z) ShotVector(ShotSymbol s)
    {
        double cl = s.Clino!.Value * Math.PI / 180.0, c = s.Compass!.Value * Math.PI / 180.0;
        double horiz = s.Length!.Value * Math.Cos(cl);
        return (horiz * Math.Sin(c), horiz * Math.Cos(c), s.Length.Value * Math.Sin(cl));
    }

    /// <summary>
    /// Linear projection of a world vector/delta into the current 2-D view plane. In plan it is
    /// east-vs-north (north up). In a profile it is the horizontal distance along the projection
    /// bearing (<paramref name="azimuthDeg"/>) vs up — so the section "extends" along that bearing.
    /// The default 90° keeps the classic east-vs-up elevation. Pure.
    /// </summary>
    public static (double X, double Y) ProjectVector(
        (double E, double N, double Z) v, bool isElevation, double azimuthDeg = 90)
    {
        if (!isElevation) return (v.E, -v.N);   // plan: east vs north (north up)
        double a = azimuthDeg * Math.PI / 180.0;
        return (v.E * Math.Sin(a) + v.N * Math.Cos(a), -v.Z);   // distance along the bearing vs up
    }

    /// <summary>The projected far ("wall") point of a splay: its origin plus the projected vector. Pure.</summary>
    public static (double X, double Y) SplayEndpoint(
        (double X, double Y) origin, (double E, double N, double Z) vector, bool isElevation, double azimuthDeg = 90)
    {
        var d = ProjectVector(vector, isElevation, azimuthDeg);
        return (origin.X + d.X, origin.Y + d.Y);
    }

    /// <summary>
    /// Builds a splay segment per splay shot: from its origin station (whichever endpoint is a drawn
    /// node) to the measured far/"wall" point (origin + projected shot vector). The projection is the
    /// same linear map as the legs, so it tracks the current plan/profile view.
    /// </summary>
    private static IReadOnlyList<SplaySegment> BuildSplays(
        IReadOnlyList<ShotSymbol> shots, EquateGraph equates,
        IReadOnlyDictionary<string, (double X, double Y)> p2d, IReadOnlyDictionary<string, int> components,
        bool isElevation, double azimuth, HoverText text)
    {
        var outp = new List<SplaySegment>();
        foreach (var shot in shots)
        {
            if ((shot.Flags & ShotFlags.Splay) == 0) continue;
            if (shot.Length is null || shot.Compass is null || shot.Clino is null) continue;
            var d = ProjectVector(ShotVector(shot), isElevation, azimuth);   // project the leg vector as a delta

            var fromRep = equates.Find(shot.From).ToString();
            var toRep = equates.Find(shot.To).ToString();
            double ox, oy, fx, fy;
            QualifiedName originName;
            int comp;
            if (p2d.TryGetValue(fromRep, out var a))
            {
                ox = a.X; oy = a.Y; fx = a.X + d.X; fy = a.Y + d.Y;
                originName = shot.From;
                comp = components.TryGetValue(fromRep, out var c0) ? c0 : 0;
            }
            else if (p2d.TryGetValue(toRep, out var b))
            {
                // The anonymous/wall end is the drawn node; the splay points back the other way.
                ox = b.X; oy = b.Y; fx = b.X - d.X; fy = b.Y - d.Y;
                originName = shot.To;
                comp = components.TryGetValue(toRep, out var c1) ? c1 : 0;
            }
            else continue;

            var survey = SurveyOf(originName);
            outp.Add(new SplaySegment(ox, oy, fx, fy, shot.Span,
                originName.ToString(), survey, shot.Span.FilePath ?? string.Empty, comp)
            {
                Info = BuildSplayInfo(originName.ToString(), survey, shot, text),
            });
        }
        return outp;
    }

    private static string BuildSplayInfo(string station, string survey, ShotSymbol shot, HoverText text)
    {
        var info = $"Splay · from {station}";
        if (shot.Length is { } len && shot.Compass is { } c && shot.Clino is { } cl)
            info += $"  ({Num(len)} m, {Num(c)}°/{Num(cl)}°)";
        if (!string.IsNullOrEmpty(shot.Comment)) info += " — " + shot.Comment;
        if (text.SurveyMeta(survey) is { } meta) info += " · " + meta;
        return info;
    }

    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// Builds the hoverable/clickable centreline points (stations, entrances, fixes) at their drawn
    /// positions, with a pre-formatted info line and the span to navigate to. De-duplicates equated
    /// stations to one point, keeping the most informative kind (fix &gt; entrance &gt; station).
    /// </summary>
    private static IReadOnlyList<StationPoint> BuildStationPoints(
        IReadOnlyList<SemanticModel> models, EquateGraph equates,
        IReadOnlyDictionary<string, (double X, double Y)> p2d, IReadOnlyDictionary<string, int> components, HoverText text)
    {
        var byRep = new Dictionary<string, StationPoint>(StringComparer.Ordinal);
        foreach (var model in models)
            foreach (var st in model.Stations.Values)
            {
                var rep = equates.Find(st.Name).ToString();
                if (!p2d.TryGetValue(rep, out var p)) continue;
                var kind = st.FixX is not null && st.FixY is not null ? StationPointKind.Fix
                         : st.IsEntrance ? StationPointKind.Entrance
                         : StationPointKind.Station;
                if (byRep.TryGetValue(rep, out var existing) && Priority(existing.Kind) >= Priority(kind))
                    continue;   // keep the richer point already recorded for this merged node
                var comp = components.TryGetValue(rep, out var c) ? c : 0;
                var survey = SurveyOf(st.Name);
                var info = BuildPointInfo(st, kind);
                if (text.SurveyMeta(survey) is { } meta) info += " · " + meta;
                byRep[rep] = new StationPoint(p.X, p.Y, st.Name.ToString(), kind, st.DeclarationSpan,
                    info, survey, st.DeclarationSpan.FilePath ?? string.Empty, comp)
                {
                    Detail = BuildStationDetail(st, kind, survey, text),
                };
            }
        return byRep.Values.ToList();
    }

    private static int Priority(StationPointKind k) => k switch
    {
        StationPointKind.Fix => 3,
        StationPointKind.Entrance => 2,
        StationPointKind.Station => 1,
        _ => 0,
    };

    private static string BuildPointInfo(StationSymbol st, StationPointKind kind)
    {
        var name = st.Name.ToString();
        string head = kind switch
        {
            StationPointKind.Fix => $"Fix · {name}" +
                (st.FixX is { } x && st.FixY is { } y
                    ? $" · {x.ToString("0.##", CultureInfo.InvariantCulture)}, {y.ToString("0.##", CultureInfo.InvariantCulture)}" +
                      (st.FixZ is { } z ? $", {z.ToString("0.##", CultureInfo.InvariantCulture)}" : string.Empty)
                    : string.Empty) +
                (string.IsNullOrEmpty(st.Cs) ? string.Empty : $" ({st.Cs})"),
            StationPointKind.Entrance => $"Entrance · {name}",
            _ => $"Station · {name}",
        };
        if (!st.Flags.IsDefaultOrEmpty)
        {
            var extra = string.Join(", ", st.Flags.Where(f => !string.Equals(f, "entrance", StringComparison.OrdinalIgnoreCase)));
            if (extra.Length > 0) head += $" · [{extra}]";
        }
        return string.IsNullOrEmpty(st.Comment) ? head : $"{head} — {st.Comment}";
    }

    /// <summary>
    /// The multi-line detail shown in the bottom-left info box when a station is hovered: full name
    /// (with survey), fix coordinates / flags where relevant, the survey's date, the source file name,
    /// then any contiguous comment lines directly above the station's declaration.
    /// </summary>
    private static string BuildStationDetail(StationSymbol st, StationPointKind kind, string survey, HoverText text)
    {
        var lines = new List<string> { st.Name.ToString() };   // full station name with survey

        if (kind == StationPointKind.Fix && st.FixX is { } x && st.FixY is { } y)
            lines.Add($"{Num(x)}, {Num(y)}" + (st.FixZ is { } z ? $", {Num(z)}" : string.Empty) +
                      (string.IsNullOrEmpty(st.Cs) ? string.Empty : $" ({st.Cs})"));

        if (!st.Flags.IsDefaultOrEmpty)
        {
            var extra = string.Join(", ", st.Flags.Where(f => !string.Equals(f, "entrance", StringComparison.OrdinalIgnoreCase)));
            if (extra.Length > 0) lines.Add("[" + extra + "]");
        }

        if (text.TryGetSurvey(survey, out var sv) && !sv.Dates.IsDefaultOrEmpty && sv.Dates.Length > 0)
            lines.Add(string.Join(", ", sv.Dates));
        if (!string.IsNullOrEmpty(st.DeclarationSpan.FilePath))
            lines.Add(Path.GetFileName(st.DeclarationSpan.FilePath));

        foreach (var c in text.LeadingCommentLines(st.DeclarationSpan.FilePath, st.DeclarationSpan.Start.Line)) lines.Add(c);
        if (!string.IsNullOrEmpty(st.Comment)) lines.Add(st.Comment);
        return string.Join("\n", lines);
    }

    // ---- markers ----------------------------------------------------------

    // project each lead whose location is a centreline station into the sketch's frame.
    private static IReadOnlyList<LeadMarker> BuildLeadMarkers(WorkspaceSemanticModel? workspace,
        IReadOnlyDictionary<string, (double X, double Y)> p2d, EquateGraph equates,
        IReadOnlyDictionary<string, int> components)
    {
        var leads = LeadAnalysis.Analyze(workspace);
        if (leads.IsDefaultOrEmpty) return Array.Empty<LeadMarker>();
        var markers = new List<LeadMarker>();
        foreach (var lead in leads)
        {
            if (SafeParse(lead.Location) is not { } qn) continue;
            var rep = equates.Find(qn).ToString();
            if (!p2d.TryGetValue(rep, out var p)) continue;   // th2/scrap leads aren't centreline stations
            var comp = components.TryGetValue(rep, out var c) ? c : 0;
            markers.Add(new LeadMarker(p.X, p.Y, lead.Location, lead.Kind, lead.Span, comp));
        }
        return markers;
    }

    // One clickable junction per equate command, placed at the merged station's position.
    private static IReadOnlyList<EquateMarker> BuildEquateMarkers(
        IReadOnlyList<SemanticModel> models, EquateGraph equates,
        IReadOnlyDictionary<string, (double X, double Y)> p2d, IReadOnlyDictionary<string, int> components, HoverText text)
    {
        // Fallback index: a station's last (point) name → its drawn node key, for relative tokens.
        var byLast = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in p2d.Keys) byLast.TryAdd(LastComponent(key), key);

        // Station lookup so each equated token can resolve to its declaring station (for the per-station
        // name/date/file detail lines).
        var stationLookup = new Dictionary<QualifiedName, StationSymbol>();
        foreach (var model in models)
            foreach (var st in model.Stations.Values) stationLookup.TryAdd(st.Name, st);
        var known = new HashSet<QualifiedName>(stationLookup.Keys);
        StationSymbol? Resolve(string tok)
        {
            if (SafeParse(tok) is not { } qn) return null;
            if (stationLookup.TryGetValue(qn, out var s0)) return s0;
            return ResolveAgainstKnown(tok, known) is { } r && stationLookup.TryGetValue(r, out var s1) ? s1 : null;
        }

        var markers = new List<EquateMarker>();
        foreach (var model in models)
            foreach (var rec in model.EquateRecords)
            {
                var tokens = NormalizeEquateTokens(rec.Stations);
                if (LocateEquate(tokens, equates, p2d, byLast) is not { } repKey) continue;
                var p = p2d[repKey];
                var comp = components.TryGetValue(repKey, out var c) ? c : 0;
                var label = string.Join(" = ", tokens);
                var surveys = EquateSurveys(tokens);
                var info = "Junction · " + label +
                           (surveys.Length > 0 ? " · " + string.Join(" ↔ ", surveys) : string.Empty);
                markers.Add(new EquateMarker(p.X, p.Y, label, rec.Span, comp)
                {
                    Info = info,
                    Detail = BuildEquateDetail(tokens, rec.Span, Resolve, text),
                    Surveys = surveys,
                    File = rec.Span.FilePath ?? string.Empty,
                });
            }
        return markers;
    }

    /// <summary>
    /// The multi-line detail shown in the bottom-left info box when an equate junction is hovered:
    /// one line per equated station (full name with survey · date · file), then the equate command's
    /// own source file, then any contiguous comment lines directly above it.
    /// </summary>
    private static string BuildEquateDetail(IReadOnlyList<string> tokens, SourceSpan equateSpan,
        Func<string, StationSymbol?> resolve, HoverText text)
    {
        var lines = new List<string>();
        foreach (var tok in tokens)
        {
            if (resolve(tok) is not { } st) { lines.Add(tok); continue; }
            var survey = SurveyOf(st.Name);
            var parts = new List<string> { st.Name.ToString() };   // full name with survey
            if (text.TryGetSurvey(survey, out var sv) && !sv.Dates.IsDefaultOrEmpty && sv.Dates.Length > 0)
                parts.Add(string.Join(", ", sv.Dates));
            if (!string.IsNullOrEmpty(st.DeclarationSpan.FilePath))
                parts.Add(Path.GetFileName(st.DeclarationSpan.FilePath));
            lines.Add(string.Join(" · ", parts));
        }
        if (!string.IsNullOrEmpty(equateSpan.FilePath))
            lines.Add("equate: " + Path.GetFileName(equateSpan.FilePath));
        foreach (var c in text.LeadingCommentLines(equateSpan.FilePath, equateSpan.Start.Line)) lines.Add(c);
        return string.Join("\n", lines);
    }

    /// <summary>The distinct surveys an equate's station tokens belong to.</summary>
    private static ImmutableArray<string> EquateSurveys(IReadOnlyList<string> tokens)
    {
        var set = new List<string>();
        foreach (var t in tokens)
        {
            var s = TokenSurvey(t);
            if (s.Length > 0 && !set.Contains(s, StringComparer.Ordinal)) set.Add(s);
        }
        return set.ToImmutableArray();
    }

    // The survey a station token names: the path after '@' for the `point@survey` form, otherwise the
    // dotted parent. (Matches the segment's Survey key so equate visibility lines up with the legend.)
    private static string TokenSurvey(string token)
    {
        token = token?.Trim() ?? string.Empty;
        if (token.Length == 0) return string.Empty;
        int at = token.IndexOf('@');
        if (at >= 0) return token[(at + 1)..].Trim();
        return SafeParse(token) is { } qn ? SurveyOf(qn) : string.Empty;
    }

    /// <summary>
    /// Re-joins <c>point@survey</c> references that the lexer split into two tokens (<c>point</c> +
    /// <c>@survey</c>), so equate references resolve regardless of the <c>@</c>/dotted form used.
    /// </summary>
    private static List<string> NormalizeEquateTokens(ImmutableArray<string> raw)
    {
        var outp = new List<string>(raw.Length);
        foreach (var t in raw)
        {
            if (t.StartsWith('@') && outp.Count > 0) outp[^1] += t;   // glue "@survey" back onto "point"
            else outp.Add(t);
        }
        return outp;
    }

    // Resolves any one of an equate's stations to its drawn node key (the members share a point once
    // merged, so the first that resolves wins). Tries the exact (rep) name, then a last-name fallback.
    private static string? LocateEquate(
        IReadOnlyList<string> stations, EquateGraph equates,
        IReadOnlyDictionary<string, (double X, double Y)> p2d, Dictionary<string, string> byLast)
    {
        foreach (var raw in stations)
        {
            if (SafeParse(raw) is { } qn)
            {
                var rep = equates.Find(qn).ToString();
                if (p2d.ContainsKey(rep)) return rep;
                var self = qn.ToString();
                if (p2d.ContainsKey(self)) return self;
            }
            if (byLast.TryGetValue(LastComponent(raw), out var k)) return k;
        }
        return null;
    }

    /// <summary>
    /// Resolves an equate token to a known station, trying each candidate interpretation
    /// (<see cref="ParseCandidates"/>) most-specific first. For each: an exact match, then an
    /// input-nesting fallback — the per-file binder doesn't prefix a child survey with the parent's
    /// scope, so a fully-qualified token (<c>cave.a.0</c>) may not match the child's per-file name
    /// (<c>a.0</c>); accept a known station whose name is a suffix of the token, but only when
    /// unambiguous. Trying candidates in turn lets a dotted token resolve both as a literal
    /// station name (<c>N32.23</c>) and, failing that, as a dotted survey path (<c>cave.a.1</c>).
    /// </summary>
    private static QualifiedName? ResolveAgainstKnown(string raw, HashSet<QualifiedName> known)
    {
        foreach (var qn in ParseCandidates(raw))
        {
            if (known.Contains(qn)) return qn;

            QualifiedName? match = null;
            bool ambiguous = false;
            foreach (var k in known)
            {
                if (!IsSuffix(qn.Parts, k.Parts)) continue;
                if (match is not null) { ambiguous = true; break; }   // ambiguous for this candidate
                match = k;
            }
            if (!ambiguous && match is { } m) return m;
        }
        return null;
    }

    /// <summary>True when <paramref name="tail"/> is a (non-empty) trailing slice of <paramref name="full"/>.</summary>
    private static bool IsSuffix(ImmutableArray<string> full, ImmutableArray<string> tail)
    {
        if (tail.Length == 0 || tail.Length > full.Length) return false;
        for (int i = 1; i <= tail.Length; i++)
            if (!string.Equals(full[^i], tail[^i], StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>
    /// The primary qualified-name interpretation of a station token (the first of
    /// <see cref="ParseCandidates"/>): the point kept <b>whole</b> (its dots are literal — Therion
    /// station names like <c>N32.23</c> are legal), qualified by any <c>@survey</c> path.
    /// </summary>
    private static QualifiedName? SafeParse(string raw)
    {
        foreach (var qn in ParseCandidates(raw)) return qn;
        return null;
    }

    /// <summary>
    /// Candidate qualified names for a station token, most-specific first:
    /// <list type="number">
    /// <item>the point kept whole (dots literal), qualified by any <c>@survey</c> path — this is the
    /// form the binder stores via <see cref="QualifiedName.OfStation"/>, so <c>N32.23@a</c> and a
    /// dotted-name station <c>N32.23</c> match;</item>
    /// <item>for a bare token containing '.', the legacy dotted survey-path split
    /// (<c>cave.a.1</c> → survey <c>cave.a</c> + station <c>1</c>), so fully-qualified references
    /// still resolve.</item>
    /// </list>
    /// (Using only <see cref="QualifiedName.Parse"/> — which splits every dot — would wrongly turn the
    /// station <c>N32.23</c> into survey <c>N32</c> + station <c>23</c> and never match the binder.)
    /// </summary>
    private static IEnumerable<QualifiedName> ParseCandidates(string raw)
    {
        raw = raw?.Trim() ?? string.Empty;
        if (raw.Length == 0) yield break;

        QualifiedName? whole = null, split = null;
        try
        {
            var r = StationRef.Parse(raw);
            whole = QualifiedName.OfStation(r.SurveyPathTopDown, r.Point);
            // Only a bare (no-@) dotted token is ambiguous between a literal name and a survey path.
            if (!r.HasSurvey && raw.Contains('.')) split = QualifiedName.Parse(raw);
        }
        catch { yield break; }

        if (whole is { } w) yield return w;
        if (split is { } s && !s.Equals(whole)) yield return s;
    }

    /// <summary>The last (point) component of a station token, ignoring any <c>@survey</c> suffix.</summary>
    private static string LastComponent(string raw)
    {
        raw = raw?.Trim() ?? string.Empty;
        int at = raw.IndexOf('@');
        if (at >= 0) raw = raw[..at];
        int dot = raw.LastIndexOf('.');
        return dot >= 0 && dot < raw.Length - 1 ? raw[(dot + 1)..] : raw;
    }

    // ---- layout -----------------------------------------------------------

    /// <summary>
    /// Relative spanning-tree layout: BFS each component from an arbitrary root at the origin,
    /// accumulating each leg's 3-D vector. Splays and incomplete legs are skipped. Stations are
    /// keyed by their equate representative (<paramref name="equates"/>) so equated endpoints merge
    /// into one node — stitching surveys together. Also records each node's connected-component
    /// index (used to colour / separate the pieces). Pure.
    /// </summary>
    public static SketchLayout ComputeLayout(IReadOnlyList<ShotSymbol> shots, EquateGraph? equates = null)
    {
        string Rep(QualifiedName qn) => equates is null ? qn.ToString() : equates.Find(qn).ToString();

        var adj = new Dictionary<string, List<(string To, double E, double N, double Z)>>(StringComparer.Ordinal);
        void Link(string a, string b, double e, double n, double z)
        {
            (adj.TryGetValue(a, out var la) ? la : adj[a] = new()).Add((b, e, n, z));
            (adj.TryGetValue(b, out var lb) ? lb : adj[b] = new()).Add((a, -e, -n, -z));
        }

        foreach (var shot in shots)
        {
            if ((shot.Flags & ShotFlags.Splay) != 0) continue;
            if (shot.Length is not { } len || shot.Compass is not { } c || shot.Clino is not { } cl) continue;
            double cl2 = cl * Math.PI / 180.0, c2 = c * Math.PI / 180.0, horiz = len * Math.Cos(cl2);
            Link(Rep(shot.From), Rep(shot.To),
                horiz * Math.Sin(c2), horiz * Math.Cos(c2), len * Math.Sin(cl2));
        }

        var pos = new Dictionary<string, (double E, double N, double Z)>(StringComparer.Ordinal);
        var component = new Dictionary<string, int>(StringComparer.Ordinal);
        int next = 0;
        foreach (var start in adj.Keys)
        {
            if (pos.ContainsKey(start)) continue;
            pos[start] = (0, 0, 0);
            component[start] = next;
            var queue = new Queue<string>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var u = queue.Dequeue();
                var pu = pos[u];
                foreach (var (v, e, n, z) in adj[u])
                    if (!pos.ContainsKey(v))
                    {
                        pos[v] = (pu.E + e, pu.N + n, pu.Z + z);
                        component[v] = next;
                        queue.Enqueue(v);
                    }
            }
            next++;
        }
        return new SketchLayout(pos, component, next);
    }

    /// <summary>
    /// Spreads disconnected components into a square-ish grid (in projected 2-D space) so they stop
    /// overlapping at the shared origin. Each component keeps its own shape; only the whole piece is
    /// translated into its cell. Pure (operates in place on the supplied 2-D positions).
    /// </summary>
    public static void TileComponents(
        Dictionary<string, (double X, double Y)> p2d, IReadOnlyDictionary<string, int> component, int count)
    {
        if (count <= 1 || p2d.Count == 0) return;

        // Per-component bounding boxes in projected space.
        var minX = new double[count]; var minY = new double[count];
        var maxX = new double[count]; var maxY = new double[count];
        for (int i = 0; i < count; i++) { minX[i] = minY[i] = double.MaxValue; maxX[i] = maxY[i] = double.MinValue; }
        foreach (var (key, p) in p2d)
        {
            int c = component.TryGetValue(key, out var ci) ? ci : 0;
            if (c < 0 || c >= count) continue;
            minX[c] = Math.Min(minX[c], p.X); maxX[c] = Math.Max(maxX[c], p.X);
            minY[c] = Math.Min(minY[c], p.Y); maxY[c] = Math.Max(maxY[c], p.Y);
        }

        double cellW = 1, cellH = 1;
        for (int i = 0; i < count; i++)
        {
            if (maxX[i] < minX[i]) { minX[i] = maxX[i] = 0; }   // empty component → point at origin
            if (maxY[i] < minY[i]) { minY[i] = maxY[i] = 0; }
            cellW = Math.Max(cellW, maxX[i] - minX[i]);
            cellH = Math.Max(cellH, maxY[i] - minY[i]);
        }
        double gapX = cellW * 0.25, gapY = cellH * 0.25;
        int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(count)));

        // Per-component translation: align each piece's top-left to its grid cell.
        var dx = new double[count]; var dy = new double[count];
        for (int i = 0; i < count; i++)
        {
            int col = i % cols, rowi = i / cols;
            dx[i] = col * (cellW + gapX) - minX[i];
            dy[i] = rowi * (cellH + gapY) - minY[i];
        }

        foreach (var key in p2d.Keys.ToList())
        {
            int c = component.TryGetValue(key, out var ci) ? ci : 0;
            if (c < 0 || c >= count) continue;
            var p = p2d[key];
            p2d[key] = (p.X + dx[c], p.Y + dy[c]);
        }
    }
}
