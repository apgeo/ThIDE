// Implementation Plan �5 � cross-file model + indexes.
// Implements ISymbolIndex from Therion.Processing.Abstractions.

using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using Therion.Core;
using Therion.Processing.Abstractions;

namespace Therion.Semantics;

/// <summary>
/// Immutable result of running <see cref="SemanticBinder"/> over a parse tree.
/// Exposes Roslyn-style snapshot indexes (�8: FrozenDictionary on .NET 8).
/// </summary>
public sealed class SemanticModel : ISymbolIndex
{
    public FrozenDictionary<QualifiedName, StationSymbol> Stations { get; }
    public FrozenDictionary<QualifiedName, SurveySymbol> Surveys { get; }
    public ImmutableArray<ShotSymbol> Shots { get; }
    /// <summary>
    /// The file's equate classes. Frozen (read-only, safe to read from several threads):
    /// <see cref="EquateGraph.Union"/> or <see cref="EquateGraph.Add"/> of a new name throws.
    /// </summary>
    public EquateGraph Equates { get; }
    public ImmutableArray<Diagnostic> Diagnostics { get; }
    /// <summary>
    /// Cross-file XVI index, populated at the workspace level (Plan �5.1).
    /// Per-file models leave this at <see cref="XviIndex.Empty"/>.
    /// </summary>
    public XviIndex Xvi { get; init; } = XviIndex.Empty;

    /// <summary>Scrap declarations in this file, keyed by scrap id (Plan �7.3 / M6 #7).</summary>
    public FrozenDictionary<string, ScrapSymbol> Scraps { get; init; } =
        FrozenDictionary<string, ScrapSymbol>.Empty;

    /// <summary>Map declarations in this file, keyed by map id (<c>map &lt;id&gt; ... endmap</c>).</summary>
    public FrozenDictionary<string, MapSymbol> Maps { get; init; } =
        FrozenDictionary<string, MapSymbol>.Empty;

    /// <summary>
    /// The input coordinate system declared via <c>cs &lt;system&gt;</c> in this file, if any.
    /// </summary>
    public string? InputCoordinateSystem { get; init; }

    /// <summary>
    /// The survey's magnetic declination in degrees (east positive) from a single-value
    /// <c>declination</c> command, if any. Null when absent, reset, or a dated list.
    /// Used to correct structural strike/dip to true north.
    /// </summary>
    public double? Declination { get; init; }

    /// <summary><c>equate</c> relationships declared in this file.</summary>
    public ImmutableArray<EquateRecord> EquateRecords { get; init; } = ImmutableArray<EquateRecord>.Empty;

    /// <summary>
    /// Token-level symbol occurrence index (rename / find-refs / highlight substrate).
    /// See <c>.claude/symbol-occurrence-index-design.md</c>. Currently populated for stations.
    /// </summary>
    public OccurrenceIndex Occurrences { get; init; } = OccurrenceIndex.Empty;

    /// <summary>
    /// Station references this file couldn't resolve on its own (cross-file / <c>@</c> targets):
    /// <c>equate</c> members plus <c>@</c>-qualified <c>fix</c>/<c>station</c>/<c>mark</c> tokens.
    /// The workspace re-validates these with cross-file visibility (<see cref="WorkspaceSemanticModel
    /// .ValidateEquateReferences"/>) and finalizes them into the workspace occurrence index; use
    /// <see cref="UnresolvedEquateDiagnostics"/> only when no workspace is available (a standalone file).
    /// </summary>
    public ImmutableArray<EquateRef> UnresolvedEquateRefs { get; init; } = ImmutableArray<EquateRef>.Empty;

    /// <summary>
    /// TH_SEM_001 warnings for every <see cref="UnresolvedEquateRefs"/> — the fallback for a file
    /// with no workspace to consult (where a cross-file target genuinely can't be checked). A
    /// <c>point@survey</c> whose survey is declared in this same file (a connecting shot written in
    /// the parent, <c>1@a 1@b …</c>) is checked here, by the rule the workspace uses.
    /// </summary>
    public ImmutableArray<Diagnostic> UnresolvedEquateDiagnostics()
    {
        if (UnresolvedEquateRefs.IsDefaultOrEmpty) return ImmutableArray<Diagnostic>.Empty;
        HashSet<string>? local = null;
        var b = ImmutableArray.CreateBuilder<Diagnostic>(UnresolvedEquateRefs.Length);
        foreach (var r in UnresolvedEquateRefs)
        {
            if (ResolvesInThisFile(r.Raw, ref local)) continue;
            b.Add(Diagnostic.Create(
                SemanticDiagnosticCodes.UnresolvedStation,
                DiagnosticSeverity.Warning,
                $"Unresolved station reference '{r.Raw}'.",
                r.Span,
                hint: r.Hint));
        }
        return b.ToImmutable();
    }

    /// <summary>
    /// True when the <c>point@survey</c> <paramref name="raw"/> names a station of this file: by its
    /// full path, or by its innermost survey's name and the point (<see cref="WorkspaceSemanticModel.ResolveStationSymbol"/>).
    /// </summary>
    private bool ResolvesInThisFile(string raw, ref HashSet<string>? local)
    {
        var r = StationRef.Parse(raw.Trim());
        if (r.SurveyLastName is not { } survey) return false;
        if (local is null)
        {
            local = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var qn in Stations.Keys)
            {
                if (qn.Parts.Length < 2 || qn.Last.Contains('@')) continue;   // root or placeholder
                local.Add(qn.ToString());
                local.Add(WorkspaceSemanticModel.SurveyPointKey(qn.Parts[^2], qn.Last));
            }
        }
        return local.Contains(r.StationQuery) || local.Contains(WorkspaceSemanticModel.SurveyPointKey(survey, r.Point));
    }

    /// <param name="equates">
    /// The file's equate classes. The model keeps a frozen copy (<see cref="EquateGraph.ToFrozen"/>),
    /// so the caller's graph stays editable; a graph that is already frozen is kept as is. The
    /// model's <see cref="Equates"/> is read-only: to extend it, union its
    /// <see cref="EquateGraph.Groups"/> into a new graph.
    /// </param>
    public SemanticModel(
        FrozenDictionary<QualifiedName, StationSymbol> stations,
        FrozenDictionary<QualifiedName, SurveySymbol> surveys,
        ImmutableArray<ShotSymbol> shots,
        EquateGraph equates,
        ImmutableArray<Diagnostic> diagnostics)
    {
        Stations = stations;
        Surveys = surveys;
        Shots = shots;
        // A model is read by several panels on pool threads at once; a frozen graph's lookups don't write.
        Equates = equates.ToFrozen();
        Diagnostics = diagnostics;
    }

    public static SemanticModel Empty { get; } = new(
        FrozenDictionary<QualifiedName, StationSymbol>.Empty,
        FrozenDictionary<QualifiedName, SurveySymbol>.Empty,
        ImmutableArray<ShotSymbol>.Empty,
        new EquateGraph(),
        ImmutableArray<Diagnostic>.Empty);

    // ---- ISymbolIndex ----------------------------------------------------

    public bool TryResolve(string qualifiedName, out SourceSpan declarationSpan)
    {
        var name = QualifiedName.Parse(qualifiedName);
        if (Stations.TryGetValue(name, out var s))
        {
            declarationSpan = s.DeclarationSpan;
            return true;
        }
        if (Surveys.TryGetValue(name, out var sv))
        {
            declarationSpan = sv.DeclarationSpan;
            return true;
        }
        if (Scraps.TryGetValue(qualifiedName, out var sc))
        {
            declarationSpan = sc.DeclarationSpan;
            return true;
        }
        if (Maps.TryGetValue(qualifiedName, out var m))
        {
            declarationSpan = m.DeclarationSpan;
            return true;
        }
        declarationSpan = SourceSpan.None;
        return false;
    }

    public ImmutableArray<SourceSpan> FindReferences(string qualifiedName)
    {
        var name = QualifiedName.Parse(qualifiedName);
        if (Stations.TryGetValue(name, out var s)) return s.References;
        return ImmutableArray<SourceSpan>.Empty;
    }
}
