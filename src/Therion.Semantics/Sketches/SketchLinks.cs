// Line-level links between a .th2 sketch and the project's centreline, for an external sketch editor
// that knows files and lines but no Therion semantics (the Mapiah link): which station points resolve,
// which are equated or fixed, which points draw a given station, and where a selected sketch element
// should take the text editor. Sketches are passed in as parsed from the file on disk, so every line
// number refers to the text on disk.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Semantics.Sketches;

/// <summary>A 1-based, inclusive line range.</summary>
public readonly record struct LineRange(int First, int Last)
{
    public bool Contains(int line) => line >= First && line <= Last;

    /// <summary>The lines a span covers. A span that ends at column 1 does not cover that last line.</summary>
    public static LineRange Of(SourceSpan span)
    {
        int first = Math.Max(1, span.Start.Line);
        int last = span.End.Line;
        if (last > first && span.End.Column <= 1) last--;
        return new LineRange(first, Math.Max(first, last));
    }
}

/// <summary>
/// One object of a sketch: a scrap (<see cref="Kind"/> <c>scrap</c>) or a point, line or area in it.
/// <see cref="StationName"/> is the <c>-name</c> of a <c>point … station</c>.
/// </summary>
public sealed record SketchObject(string Kind, string Type, string? Id, string ScrapId, LineRange Lines)
{
    public string? StationName { get; init; }
}

/// <summary>A selected element as an external sketch editor describes it.</summary>
public sealed record SketchSelection(string? Kind, string? Type, string? Id, string? Name, string? Scrap, int FirstLine, int LastLine)
{
    public bool IsStationPoint =>
        !string.IsNullOrEmpty(Name) && Type is { } t && Th2Symbols.SplitType(t).Base.Equals("station", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Where a selected sketch element takes the text editor: lines of the sketch, or a station's definition.</summary>
public sealed record SketchSelectionTarget(LineRange? SketchLines, SourceSpan? StationDefinition);

public enum SketchStationStatus
{
    /// <summary>No station of that name exists where the sketch can see it.</summary>
    Unresolved,
    /// <summary>The bare name matches several stations and the file graph does not settle which.</summary>
    Ambiguous,
    /// <summary>The station is equated with at least one other station.</summary>
    Equated,
    /// <summary>The station has fixed coordinates (<c>fix</c>).</summary>
    Fixed,
}

/// <summary>
/// The check of one station point. <see cref="EquatedWith"/> names the other stations of its equate
/// group as Therion references relative to the stations' common survey (<c>3@entrance</c>);
/// <see cref="IsFixed"/> can accompany <see cref="SketchStationStatus.Equated"/>.
/// </summary>
public sealed record SketchStationCheck(LineRange Lines, string StationName, SketchStationStatus Status)
{
    public QualifiedName? Station { get; init; }
    public ImmutableArray<string> EquatedWith { get; init; } = ImmutableArray<string>.Empty;
    public bool IsFixed { get; init; }
    /// <summary>For <see cref="SketchStationStatus.Ambiguous"/>: how many stations share the name.</summary>
    public int Candidates { get; init; }
}

public static class SketchLinks
{
    /// <summary>Every scrap and every point, line and area in it, in file order.</summary>
    public static ImmutableArray<SketchObject> Objects(TherionFile? sketch)
    {
        var b = ImmutableArray.CreateBuilder<SketchObject>();
        if (sketch is null) return b.ToImmutable();
        foreach (var node in sketch.Children)
        {
            if (node is not ScrapBlock scrap) continue;
            b.Add(new SketchObject("scrap", "scrap", scrap.Id, scrap.Id, LineRange.Of(scrap.Span)));
            foreach (var child in scrap.Children)
            {
                switch (child)
                {
                    case PointObject p:
                        b.Add(new SketchObject("point", p.PointType, p.Id, scrap.Id, LineRange.Of(p.Span))
                        {
                            StationName = p.BaseType.Equals("station", StringComparison.OrdinalIgnoreCase) ? p.Options.Get("name") : null,
                        });
                        break;
                    case LineObject l:
                        b.Add(new SketchObject("line", l.LineType, l.Id, scrap.Id, LineRange.Of(l.Span)));
                        break;
                    case AreaObject a:
                        b.Add(new SketchObject("area", a.AreaType, a.Id, scrap.Id, LineRange.Of(a.Span)));
                        break;
                }
            }
        }
        return b.ToImmutable();
    }

    /// <summary>
    /// The lines to reveal for a caret on <paramref name="line"/>: the whole scrap when the line opens
    /// one (a scrap picked in an outline), otherwise that line.
    /// </summary>
    public static LineRange CaretLines(ImmutableArray<SketchObject> objects, int line)
    {
        foreach (var o in objects)
            if (o.Kind == "scrap" && o.Lines.First == line) return o.Lines;
        return new LineRange(line, line);
    }

    /// <summary>
    /// Where a selected element takes the editor. A station point goes to the station's definition
    /// when <paramref name="preferStationDefinition"/> and the project resolves the name; otherwise the
    /// element's own lines. When the sketch was <paramref name="dirty"/> in the other editor its line
    /// numbers may be stale, so the element is found by its <c>-id</c>, its scrap id or its station
    /// name in the sketch on disk instead — or not at all (null).
    /// </summary>
    public static SketchSelectionTarget? Resolve(WorkspaceSemanticModel? workspace, string sketchPath,
        ImmutableArray<SketchObject> objects, SketchSelection selection, bool dirty, bool preferStationDefinition)
    {
        if (preferStationDefinition && selection.IsStationPoint && workspace is not null
            && workspace.ResolveSketchStation(selection.Name!, sketchPath) is { } station
            && !station.DeclarationSpan.IsEmpty)
            return new SketchSelectionTarget(null, station.DeclarationSpan);

        if (!dirty && selection.FirstLine >= 1)
            return new SketchSelectionTarget(new LineRange(selection.FirstLine, Math.Max(selection.FirstLine, selection.LastLine)), null);

        return Locate(objects, selection) is { } lines ? new SketchSelectionTarget(lines, null) : null;
    }

    /// <summary>Finds an element by identity rather than by line: <c>-id</c>, then scrap id, then station name.</summary>
    public static LineRange? Locate(ImmutableArray<SketchObject> objects, SketchSelection selection)
    {
        bool isScrap = string.Equals(selection.Kind, "scrap", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(selection.Id))
            foreach (var o in objects)
                if ((o.Kind == "scrap") == isScrap && string.Equals(o.Id, selection.Id, StringComparison.Ordinal)) return o.Lines;

        if (isScrap && !string.IsNullOrEmpty(selection.Scrap))
            foreach (var o in objects)
                if (o.Kind == "scrap" && string.Equals(o.Id, selection.Scrap, StringComparison.Ordinal)) return o.Lines;

        if (selection.IsStationPoint)
        {
            LineRange? anyScrap = null;
            foreach (var o in objects)
            {
                if (!string.Equals(o.StationName, selection.Name, StringComparison.Ordinal)) continue;
                if (string.IsNullOrEmpty(selection.Scrap) || string.Equals(o.ScrapId, selection.Scrap, StringComparison.Ordinal)) return o.Lines;
                anyScrap ??= o.Lines;
            }
            return anyScrap;
        }
        return null;
    }

    /// <summary>The lines of every station point in the sketch whose <c>-name</c> resolves to <paramref name="station"/>.</summary>
    public static ImmutableArray<LineRange> PointsReferencing(WorkspaceSemanticModel workspace, string sketchPath,
        ImmutableArray<SketchObject> objects, QualifiedName station)
    {
        var b = ImmutableArray.CreateBuilder<LineRange>();
        foreach (var o in objects)
        {
            if (o.StationName is not { Length: > 0 } name) continue;
            if (workspace.ResolveSketchStation(name, sketchPath) is { } s && s.Name.Equals(station)) b.Add(o.Lines);
        }
        return b.ToImmutable();
    }

    /// <summary>
    /// The station whose name is under <paramref name="offset"/> in a <c>.th</c> file (a centreline
    /// row, an <c>equate</c>, a <c>fix</c>, a <c>station</c> command), or null.
    /// </summary>
    public static StationSymbol? StationAt(WorkspaceSemanticModel? workspace, SemanticModel? fileModel, string filePath, int offset)
    {
        if (fileModel?.Occurrences.At(offset) is { Symbol.Kind: SymbolKind.Station, Status: ResolutionStatus.Resolved } local)
        {
            var qn = local.Symbol.Name;
            if (workspace is not null && workspace.StationsByQn.TryGetValue(qn.ToString(), out var ws)) return ws;
            if (fileModel.Stations.TryGetValue(qn, out var own)) return own;
        }
        if (workspace is null) return null;

        // A reference only the workspace resolves (an equate naming a station of another file).
        foreach (var (symbol, occurrences) in workspace.StationOccurrences)
        {
            if (symbol.Kind != SymbolKind.Station) continue;
            foreach (var o in occurrences)
                if (offset >= o.Span.StartOffset && offset < o.Span.StartOffset + o.Span.Length
                    && workspace.PerFile.Comparer.Equals(o.Span.FilePath, filePath))
                    return workspace.StationsByQn.TryGetValue(symbol.Name.ToString(), out var s) ? s : null;
        }
        return null;
    }

    /// <summary>
    /// Checks every station point of the sketch against the project: a name that resolves nowhere is
    /// unresolved, one that matches several stations ambiguous; a resolved station is reported when
    /// it is equated with other stations or fixed. Other station points are not listed.
    /// </summary>
    public static ImmutableArray<SketchStationCheck> CheckStations(WorkspaceSemanticModel workspace, string sketchPath,
        ImmutableArray<SketchObject> objects)
    {
        var b = ImmutableArray.CreateBuilder<SketchStationCheck>();
        Dictionary<QualifiedName, ImmutableArray<QualifiedName>>? groups = null;

        foreach (var o in objects)
        {
            if (o.StationName is not { Length: > 0 } name) continue;
            var station = workspace.ResolveSketchStation(name, sketchPath);
            if (station is null)
            {
                var point = StationRef.Parse(name.Trim()).Point;
                int candidates = !StationRef.Parse(name.Trim()).HasSurvey
                                 && workspace.StationsByLastName.TryGetValue(point, out var same) ? same.Length : 0;
                b.Add(new SketchStationCheck(o.Lines, name, candidates > 1 ? SketchStationStatus.Ambiguous : SketchStationStatus.Unresolved)
                {
                    Candidates = candidates,
                });
                continue;
            }

            groups ??= EquateGroups(workspace);
            bool isFixed = IsFixed(workspace, station);
            var others = groups.TryGetValue(station.Name, out var group)
                ? Others(group, station.Name)
                : ImmutableArray<string>.Empty;
            if (!others.IsEmpty)
                b.Add(new SketchStationCheck(o.Lines, name, SketchStationStatus.Equated) { Station = station.Name, EquatedWith = others, IsFixed = isFixed });
            else if (isFixed)
                b.Add(new SketchStationCheck(o.Lines, name, SketchStationStatus.Fixed) { Station = station.Name, IsFixed = true });
        }
        return b.ToImmutable();
    }

    /// <summary>A Therion reference to <paramref name="station"/> written relative to the survey it shares with <paramref name="from"/>.</summary>
    public static string RelativeReference(QualifiedName station, QualifiedName from)
    {
        var a = station.Parts;
        var f = from.Parts;
        int common = 0;
        while (common < a.Length - 1 && common < f.Length - 1 && string.Equals(a[common], f[common], StringComparison.Ordinal)) common++;
        return Linking.StationReference.Format(station, a.RemoveRange(common, a.Length - common)) ?? station.ToString();
    }

    private static ImmutableArray<string> Others(ImmutableArray<QualifiedName> group, QualifiedName self)
    {
        var b = ImmutableArray.CreateBuilder<string>();
        foreach (var qn in group)
            if (!qn.Equals(self)) b.Add(RelativeReference(qn, self));
        b.Sort(StringComparer.Ordinal);
        return b.ToImmutable();
    }

    private static Dictionary<QualifiedName, ImmutableArray<QualifiedName>> EquateGroups(WorkspaceSemanticModel workspace)
    {
        var eq = new EquateGraph();
        foreach (var model in workspace.PerFile.Values)
            foreach (var rec in model.EquateRecords)
            {
                QualifiedName? first = null;
                foreach (var raw in rec.Stations)
                {
                    if (ResolveEquateMember(workspace, raw, rec.Scope) is not { } s) continue;
                    eq.Add(s.Name);
                    if (first is null) first = s.Name; else eq.Union(first.Value, s.Name);
                }
            }
        var map = new Dictionary<QualifiedName, ImmutableArray<QualifiedName>>();
        foreach (var group in eq.Groups())
            foreach (var qn in group) map[qn] = group;
        return map;
    }

    /// <summary>An equate member as written in survey <paramref name="scope"/>. A bare name (<c>equate 4 b@side</c>
    /// inside <c>survey cave</c>) is a station of that survey: written out as <c>4@cave</c> it resolves like
    /// the <c>@</c> members do.</summary>
    private static StationSymbol? ResolveEquateMember(WorkspaceSemanticModel workspace, string raw, ImmutableArray<string> scope)
    {
        if (workspace.ResolveStationSymbol(raw, scope) is { } s) return s;
        if (raw.Contains('@') || scope.IsDefaultOrEmpty) return null;
        var path = string.Join('.', scope.Reverse());
        return workspace.ResolveStationSymbol(raw.Trim() + "@" + path, ImmutableArray<string>.Empty);
    }

    private static bool IsFixed(WorkspaceSemanticModel workspace, StationSymbol station)
    {
        if (station.FixX is not null) return true;
        foreach (var model in workspace.PerFile.Values)
            if (model.Stations.TryGetValue(station.Name, out var s) && s.FixX is not null) return true;
        return false;
    }
}
