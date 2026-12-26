// Implementation Plan �5.2 � bind + resolve passes.
// Walks a TherionFile AST, collecting surveys, stations, shots and equates.
// Builds qualified names by prefixing the current survey scope.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Semantics;

/// <summary>Stateless binder � call <see cref="Bind"/> to produce a <see cref="SemanticModel"/>.</summary>
public sealed class SemanticBinder
{
    /// <summary>Therion's implicit reading order when a centreline declares no <c>data</c> command.</summary>
    private static readonly DataCommand DefaultNormalData = new(
        SourceSpan.None, "normal",
        ImmutableArray.Create("from", "to", "length", "compass", "clino"));

    /// <param name="buildOccurrences">
    /// When true (default) the token-level <see cref="OccurrenceIndex"/> is built (needed for rename /
    /// find-refs / highlight). Batch/analytics binds that never need it can pass false to skip the
    /// per-occurrence allocation.
    /// </param>
    public SemanticModel Bind(TherionFile file, bool buildOccurrences = true)
    {
        var ctx = new BindContext { BuildOccurrences = buildOccurrences };
        WalkChildren(file.Children, ctx, scope: ImmutableArray<string>.Empty,
            dataFields: null);

        // Resolve all equate references; emit TH_SEM_001 for unresolved.
        // Equate groups are resolved as a post-pass so all stations declared
        // anywhere in the file are visible regardless of source order.
        for (int g = 0; g < ctx.EquateGroups.Count; g++)
        {
            var group = ctx.EquateGroups[g];
            var members = new QualifiedName?[group.Count];
            QualifiedName? firstResolved = null;
            for (int m = 0; m < group.Count; m++)
            {
                var (raw, span, scope) = group[m];
                var resolved = TryResolveRef(raw, scope, ctx.Stations.Keys);
                if (resolved is null)
                {
                    // This file can't see cross-file / @-qualified targets, so don't warn here —
                    // record the reference for the workspace-level validator, which has cross-file
                    // and @ visibility. (Falls back to a per-file warning when there's no workspace.)
                    ctx.UnresolvedEquateRefs.Add(new EquateRef(raw, span, NearestHint(raw, scope, ctx.Stations.Keys)) { Scope = scope });
                    continue;
                }
                var st = ctx.Stations[resolved.Value];
                ctx.Stations[resolved.Value] = st with { References = st.References.Add(span) };
                AddStationOccurrence(ctx, resolved.Value, span, raw, OccurrenceRole.Reference);
                // An `x@sub` member can only have matched the placeholder a same-file `fix x@sub` (or
                // shot / station / mark) recorded. Keep it in this file's class, but defer the token to
                // the workspace tier too, which attributes it to the real station (as for the fix).
                if (raw.IndexOf('@') >= 0) RecordAtQualifiedStationRef(ctx, raw, span, scope);
                else members[m] = resolved;
                ctx.Equates.Add(resolved.Value);
                if (firstResolved is null) firstResolved = resolved;
                else ctx.Equates.Union(firstResolved.Value, resolved.Value);
            }
            ctx.EquateRecords[g] = ctx.EquateRecords[g] with { ResolvedMembers = members.ToImmutableArray() };
        }

        var stations = ctx.Stations.ToFrozenDictionary();
        var surveys = ctx.Surveys.ToFrozenDictionary();
        var scraps = ctx.Scraps.ToFrozenDictionary(System.StringComparer.Ordinal);
        var maps = ctx.Maps.ToFrozenDictionary(System.StringComparer.Ordinal);
        ctx.Equates.Freeze();   // the binder is done with it: the model takes it without a copy
        return new SemanticModel(
            stations,
            surveys,
            ctx.Shots.ToImmutable(),
            ctx.Equates,
            ctx.Diagnostics.ToImmutable())
        {
            Scraps = scraps,
            Maps = maps,
            InputCoordinateSystem = ctx.InputCs,
            Declination = ctx.Declination,
            EquateRecords = ctx.EquateRecords.ToImmutable(),
            UnresolvedEquateRefs = ctx.UnresolvedEquateRefs.ToImmutable(),
            Occurrences = buildOccurrences ? new OccurrenceIndex(ctx.Occurrences) : OccurrenceIndex.Empty,
        };
    }

    /// <summary>
    /// A single-value <c>declination</c> command's value in degrees (east positive), or null for the
    /// reset / dated-list / value-less forms. Grad/mil/minute units are converted to degrees.
    /// </summary>
    private static double? DeclinationToDegrees(DeclinationCommand decl)
    {
        if (decl.IsReset || decl.SingleValue is not { } v) return null;
        var unit = string.IsNullOrWhiteSpace(decl.Unit)
            ? AngleUnit.Degree
            : MeasurementUnits.TryAngle(decl.Unit) ?? AngleUnit.Degree;
        return unit switch
        {
            AngleUnit.Grad => v * 0.9,                 // 400 grad = 360°
            AngleUnit.Mil => v * 360.0 / 6400.0,       // 6400 mil = 360°
            AngleUnit.Minute => v / 60.0,
            _ => v,                                     // Degree (and any non-azimuth unit) → degrees
        };
    }

    // ---- walk ------------------------------------------------------------

    private void WalkChildren(
        ImmutableArray<TherionNode> children,
        BindContext ctx,
        ImmutableArray<string> scope,
        DataCommand? dataFields,
        ShotFlags initialFlags = ShotFlags.None,
        ReadingUnits? initialUnits = null)
    {
        var currentFields = dataFields;
        // Flags are stateful within a centreline body, and a comment line directly
        // above a data row binds to that row. Both are tracked across this child list.
        // A `group` starts from the state in force before it (passed in) and its own changes stay local.
        var activeFlags = initialFlags;
        // Active reading units. A `units` command earlier in this body switches degrees↔grads↔…
        // for the range checks that follow, and metres↔feet↔… (with an optional factor) for the
        // conversion of the readings into the metres and degrees every shot is stored in. A
        // `calibrate` command is part of the same state (and saved and restored by `group` with it).
        var units = initialUnits ?? ReadingUnits.Default;
        TrivialComment? pendingComment = null;
        // `data … station … newline …` (interleaved): rows alternate between a station row and the
        // readings of the shot to the next station row. Reset by a new `data` order and by `break`.
        var interleave = new InterleaveState();
        // The survey these direct children belong to (team/date attach here).
        QualifiedName? currentSurvey = scope.IsEmpty ? null : new QualifiedName(scope);
        foreach (var node in children)
        {
            switch (node)
            {
                case TeamCommand team when currentSurvey is { } tsv && !string.IsNullOrWhiteSpace(team.Name):
                    AppendSurveyTeam(ctx, tsv, team.Name);
                    break;
                case DateCommand date when currentSurvey is { } dsv && !string.IsNullOrWhiteSpace(date.Value):
                    AppendSurveyDate(ctx, dsv, date.Value);
                    break;
                case TrivialComment tc:
                    pendingComment = tc;
                    continue; // keep the comment pending; don't reset it below.
                case SurveyCommand sv:
                    BindSurvey(sv, ctx, scope);
                    break;
                case CentrelineCommand cl:
                    // centreline body inherits the enclosing survey scope.
                    BindCentreline(cl, ctx, scope);
                    break;
                case GroupCommand grp:
                    // `group` is transparent: process its children in the current scope,
                    // inheriting the active data-field definition, flags and units (it may sit in a
                    // centreline). Therion saves that state at `group` and restores it at `endgroup`,
                    // so changes inside the group do not leak out.
                    WalkChildren(grp.Children, ctx, scope, currentFields, activeFlags, units);
                    break;
                case StationFix fix:
                    BindFix(fix, ctx, scope);
                    break;
                case EquateCommand eq:
                    BindEquate(eq, ctx, scope);
                    break;
                case FlagsCommand flags:
                    activeFlags = ApplyFlags(activeFlags, flags.Tokens);
                    break;
                case UnitsCommand unitsCmd:
                    units = ApplyUnits(unitsCmd, units);
                    break;
                case CalibrateCommand calibrate:
                    units = ApplyCalibrate(calibrate, units);
                    break;
                case DataCommand d:
                    currentFields = d;
                    interleave = new InterleaveState();
                    break;
                case BreakCommand:
                    interleave = new InterleaveState();
                    break;
                case DataRow irow when currentFields is { } idata && DataStyles.IsStationInterleaved(idata.Fields):
                    BindInterleavedRow(irow, idata, ref interleave, ctx, scope, activeFlags,
                        CombineComments(AdjacentLeadingComment(pendingComment, irow), irow.TrailingComment), units);
                    break;
                case DataRow row:
                    // A centreline with no `data` command uses Therion's default reading order
                    // `normal from to length compass clino` (thbook §"data"). Without this the rows
                    // wouldn't bind at all — no shots, no station occurrences — on the many real
                    // files that rely on the default.
                    var fields = currentFields ?? DefaultNormalData;
                    ValidateRowArity(row, fields, ctx);
                    ValidateRowValues(row, fields, ctx, units.Compass, units.Clino);
                    var leading = AdjacentLeadingComment(pendingComment, row);
                    BindShot(row, fields, ctx, scope, activeFlags,
                        CombineComments(leading, row.TrailingComment), units);
                    break;
                case ScrapBlock scrap:
                    BindScrap(scrap, ctx, scope);
                    break;
                case MapCommand map:
                    BindMap(map, ctx);
                    break;
                case StationCommand st:
                    BindStationCommand(st, ctx, scope);
                    break;
                case MarkCommand mk:
                    BindMark(mk, ctx, scope);
                    break;
                case CsCommand cs:
                    ctx.InputCs ??= cs.System;
                    ctx.CurrentCs = cs.System;
                    break;
                case DeclinationCommand decl:
                    ctx.Declination ??= DeclinationToDegrees(decl);
                    break;
            }
            pendingComment = null;
        }
    }

    /// <summary>
    /// Binds a <c>station &lt;name&gt; "comment" [flags]</c> command: attaches the comment + flags
    /// to the (possibly implicitly declared) station. Does not create a shot.
    /// </summary>
    private static void BindStationCommand(StationCommand st, BindContext ctx, ImmutableArray<string> scope)
    {
        if (string.IsNullOrEmpty(st.Station)) return;
        var qn = QualifyLocal(st.Station, scope);
        AddStationOccurrence(ctx, qn, st.StationSpan, st.Station, OccurrenceRole.Declaration);
        RecordAtQualifiedStationRef(ctx, st.Station, st.StationSpan, scope);
        var existing = ctx.Stations.TryGetValue(qn, out var s)
            ? s
            : new StationSymbol(qn, st.Span, StationDeclarationKind.Shot, ImmutableArray<SourceSpan>.Empty);
        ctx.Stations[qn] = existing with
        {
            Comment = st.Comment ?? existing.Comment,
            Flags = st.Flags.IsDefaultOrEmpty ? existing.Flags : existing.Flags.AddRange(st.Flags),
        };
        ctx.Equates.Add(qn);
    }

    /// <summary>Appends a team member to the enclosing survey.</summary>
    private static void AppendSurveyTeam(BindContext ctx, QualifiedName survey, string name)
    {
        if (ctx.Surveys.TryGetValue(survey, out var sv))
            ctx.Surveys[survey] = sv with { Team = sv.Team.Add(name) };
    }

    /// <summary>Appends a survey date to the enclosing survey.</summary>
    private static void AppendSurveyDate(BindContext ctx, QualifiedName survey, string date)
    {
        if (ctx.Surveys.TryGetValue(survey, out var sv))
            ctx.Surveys[survey] = sv with { Dates = sv.Dates.Add(date) };
    }

    /// <summary>Binds a <c>mark [&lt;stations&gt;] &lt;type&gt;</c> command, tagging the listed stations.</summary>
    private static void BindMark(MarkCommand mk, BindContext ctx, ImmutableArray<string> scope)
    {
        if (string.IsNullOrEmpty(mk.MarkType)) return;
        for (int i = 0; i < mk.Stations.Length; i++)
        {
            var raw = mk.Stations[i];
            var qn = QualifyLocal(raw, scope);
            var span = i < mk.StationSpans.Length ? mk.StationSpans[i] : default;
            // Declared at its own token (one `mark` can name several stations; see BindShot).
            if (!ctx.Stations.TryGetValue(qn, out var s))
                s = new StationSymbol(qn, span.IsEmpty ? mk.Span : span,
                    StationDeclarationKind.Shot, ImmutableArray<SourceSpan>.Empty);
            ctx.Stations[qn] = s with { MarkType = mk.MarkType };
            ctx.Equates.Add(qn);
            AddStationOccurrence(ctx, qn, span, raw, OccurrenceRole.Reference);
            RecordAtQualifiedStationRef(ctx, raw, span, scope);
        }
    }

    /// <summary>
    /// Defers an <c>@</c>-qualified <c>fix</c>/<c>station</c>/<c>mark</c> token to the workspace
    /// tier, exactly like a cross-file equate member. The per-file walk cannot resolve <c>@</c> at
    /// all (it qualifies the raw token into a scope-local name), so without this the workspace
    /// occurrence index never attributes these tokens to the declaring station and a rename misses
    /// them (the alpha.th shape: a root file whose centreline is all <c>fix X@sub</c> /
    /// <c>station X@sub</c> lines). The <paramref name="scope"/> goes with it: the <c>@</c> path is
    /// relative to the survey the token is written in.
    /// </summary>
    private static void RecordAtQualifiedStationRef(BindContext ctx, string raw, SourceSpan span, ImmutableArray<string> scope)
    {
        if (span.IsEmpty || raw.IndexOf('@') < 0) return;
        ctx.UnresolvedEquateRefs.Add(new EquateRef(raw, span) { Scope = scope });
    }

    /// <summary>Folds a <c>flags [not] name...</c> token list into the active flag set.</summary>
    private static ShotFlags ApplyFlags(ShotFlags active, ImmutableArray<string> tokens)
    {
        bool negate = false;
        foreach (var raw in tokens)
        {
            var t = raw.ToLowerInvariant();
            if (t is "not")
            {
                negate = true;
                continue;
            }
            var flag = t switch
            {
                "surface"                   => ShotFlags.Surface,
                "duplicate"                 => ShotFlags.Duplicate,
                "splay"                     => ShotFlags.Splay,
                "approximate" or "approx"   => ShotFlags.Approximate,
                "artificial"                => ShotFlags.Artificial,
                _                           => ShotFlags.None,
            };
            if (flag != ShotFlags.None)
                active = negate ? active & ~flag : active | flag;
            negate = false;
        }
        return active;
    }

    /// <summary>Returns the comment text only when it sits on the line directly above the row.</summary>
    private static string? AdjacentLeadingComment(TrivialComment? comment, DataRow row)
    {
        if (comment is null) return null;
        if (comment.Span.End.Line != row.Span.Start.Line - 1) return null;
        return CleanComment(comment.Text);
    }

    /// <summary>Strips the leading <c>#</c> and surrounding whitespace from a comment.</summary>
    private static string? CleanComment(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        var s = raw.TrimStart();
        if (s.StartsWith('#')) s = s[1..];
        s = s.Trim();
        return s.Length == 0 ? null : s;
    }

    private static string? CombineComments(string? leading, string? trailing)
    {
        if (string.IsNullOrEmpty(leading)) return string.IsNullOrEmpty(trailing) ? null : trailing;
        if (string.IsNullOrEmpty(trailing)) return leading;
        return $"{leading} | {trailing}";
    }

    private void BindScrap(ScrapBlock scrap, BindContext ctx, ImmutableArray<string> scope)
    {
        if (!string.IsNullOrEmpty(scrap.Id) && !ctx.Scraps.ContainsKey(scrap.Id))
            ctx.Scraps[scrap.Id] = new ScrapSymbol(scrap.Id, scrap.Span);
        WalkChildren(scrap.Children, ctx, scope, dataFields: null);
    }

    /// <summary>Records a <c>map &lt;id&gt;</c> declaration (first one wins per id), with members.</summary>
    private static void BindMap(MapCommand map, BindContext ctx)
    {
        if (string.IsNullOrEmpty(map.Id) || ctx.Maps.ContainsKey(map.Id)) return;
        var memberIds = map.Members.IsDefaultOrEmpty
            ? ImmutableArray<string>.Empty
            : map.Members.Select(m => m.Id).ToImmutableArray();
        ctx.Maps[map.Id] = new MapSymbol(map.Id, map.Span)
        {
            Title = ExtractTitle(map.OptionsRaw),
            Projection = map.Projection,
            Members = memberIds,
        };
    }

    /// <summary>Extracts the value of a <c>-title "..."</c> option (quote-aware) from a raw option string.</summary>
    private static string? ExtractTitle(string optionsRaw)
    {
        if (string.IsNullOrEmpty(optionsRaw)) return null;
        bool wantValue = false;
        foreach (var token in TherionStrings.SplitArguments(optionsRaw))
        {
            if (wantValue) return token;
            if (string.Equals(token, "-title", StringComparison.OrdinalIgnoreCase)) wantValue = true;
        }
        return null;
    }

    private void BindSurvey(SurveyCommand sv, BindContext ctx, ImmutableArray<string> scope)
    {
        if (string.IsNullOrEmpty(sv.Name)) return;
        var newScope = scope.Add(sv.Name);
        var qn = new QualifiedName(newScope);
        AddOccurrence(ctx, new SymbolId(SymbolKind.Survey, qn), sv.NameSpan, OccurrenceRole.Declaration);
        var parent = scope.IsEmpty ? (QualifiedName?)null : new QualifiedName(scope);

        ctx.Surveys[qn] = new SurveySymbol(qn, sv.Span, parent,
            ImmutableArray<QualifiedName>.Empty)
        {
            Title = ExtractTitle(sv.OptionsRaw),
        };

        // attach as child of parent
        if (parent is { } p && ctx.Surveys.TryGetValue(p, out var ps))
            ctx.Surveys[p] = ps with { Children = ps.Children.Add(qn) };

        WalkChildren(sv.Children, ctx, newScope, dataFields: null);
    }

    private void BindCentreline(CentrelineCommand cl, BindContext ctx, ImmutableArray<string> scope)
    {
        WalkChildren(cl.Children, ctx, scope, dataFields: null);
    }

    private void BindFix(StationFix fix, BindContext ctx, ImmutableArray<string> scope)
    {
        var qn = QualifyLocal(fix.Station, scope);
        AddStationOccurrence(ctx, qn, fix.StationSpan, fix.Station, OccurrenceRole.Declaration);
        RecordAtQualifiedStationRef(ctx, fix.Station, fix.StationSpan, scope);
        if (ctx.Stations.TryGetValue(qn, out var existing))
        {
            if (existing.Kind == StationDeclarationKind.Fix)
            {
                ctx.Diagnostics.Add(Diagnostic.Create(
                    SemanticDiagnosticCodes.DuplicateFix,
                    DiagnosticSeverity.Warning,
                    $"Station '{qn}' is fixed more than once.",
                    fix.Span));
            }
            ctx.Stations[qn] = existing with
            {
                Kind = StationDeclarationKind.Fix, DeclarationSpan = fix.Span,
                FixX = fix.X, FixY = fix.Y, FixZ = fix.Z, Cs = ctx.CurrentCs,
            };
        }
        else
        {
            ctx.Stations[qn] = new StationSymbol(qn, fix.Span,
                StationDeclarationKind.Fix, ImmutableArray<SourceSpan>.Empty)
            {
                FixX = fix.X, FixY = fix.Y, FixZ = fix.Z, Cs = ctx.CurrentCs,
            };
        }
        ctx.Equates.Add(qn);
    }

    private void BindEquate(EquateCommand eq, BindContext ctx, ImmutableArray<string> scope)
    {
        var group = new List<(string Raw, SourceSpan Span, ImmutableArray<string> Scope)>(eq.Stations.Length);
        for (int i = 0; i < eq.Stations.Length; i++)
        {
            // Use the per-member token span (falling back to the whole-command span) so rename /
            // find-refs can target the individual equate member, not the whole line.
            var span = i < eq.StationSpans.Length ? eq.StationSpans[i] : eq.Span;
            group.Add((eq.Stations[i], span, scope));
        }
        if (group.Count > 0)
        {
            ctx.EquateGroups.Add(group);
            ctx.EquateRecords.Add(new EquateRecord(eq.Stations, eq.Span) { Scope = scope });
        }
    }

    /// <summary>
    /// warns when a data row supplies the wrong number of columns for its declared
    /// reading order. Skipped for interleaved / <c>ignoreall</c> styles (expected == -1).
    /// </summary>
    private static void ValidateRowArity(DataRow row, DataCommand data, BindContext ctx)
    {
        int expected = DataStyles.ExpectedColumnCount(data.Fields);
        if (expected < 0) return; // interleaved / ignoreall → arity is open
        if (row.Values.Length == expected) return;
        ctx.Diagnostics.Add(Diagnostic.Create(
            SemanticDiagnosticCodes.DataRowArity,
            DiagnosticSeverity.Warning,
            $"Data row has {row.Values.Length} value(s) but the '{data.Style}' reading order " +
            $"expects {expected}.",
            row.Span));
    }

    /// <summary>
    /// validates each value of a data row against the reading declared for its column —
    /// that a number column actually holds a number, and that compass/clino/length values fall in
    /// range. Only runs on fully-determined fixed-arity rows (not interleaved / <c>ignoreall</c>),
    /// so the value↔reading mapping is unambiguous.
    /// </summary>
    private static void ValidateRowValues(DataRow row, DataCommand data, BindContext ctx,
        AngleUnit compassUnit, AngleUnit clinoUnit)
    {
        int expected = DataStyles.ExpectedColumnCount(data.Fields);
        if (expected < 0 || row.Values.Length != expected || data.Fields.Length != row.Values.Length)
            return;

        for (int i = 0; i < row.Values.Length; i++)
        {
            if (DataReadingValidation.CheckValue(data.Fields[i], row.Values[i], compassUnit, clinoUnit)
                is not { } problem)
                continue;

            var span = !row.ValueSpans.IsDefaultOrEmpty && i < row.ValueSpans.Length
                ? row.ValueSpans[i]
                : row.Span;
            ctx.Diagnostics.Add(Diagnostic.Create(
                problem.IsError ? SemanticDiagnosticCodes.DataValueInvalid : SemanticDiagnosticCodes.DataValueRange,
                problem.IsError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                problem.Message,
                span));
        }
    }

    /// <summary>
    /// The units the readings of a centreline body are written in: metres per written tape unit
    /// (foresight and backsight; the <c>units</c> factor folded in) and the compass/clino angle units,
    /// with the <c>calibrate</c> in force for the tape, compass and clino.
    /// </summary>
    private readonly record struct ReadingUnits(
        double TapeScale, double BackTapeScale, AngleUnit Compass, AngleUnit Clino,
        ReadingCalibration LengthCal, ReadingCalibration CompassCal, ReadingCalibration ClinoCal)
    {
        public static ReadingUnits Default { get; } = new(1.0, 1.0, AngleUnit.Degree, AngleUnit.Degree,
            ReadingCalibration.None, ReadingCalibration.None, ReadingCalibration.None);
    }

    /// <summary>Folds an in-body <c>units</c> command into the active reading units.</summary>
    private static ReadingUnits ApplyUnits(UnitsCommand cmd, ReadingUnits units)
    {
        if (MeasurementUnits.TryLength(cmd.Unit) is { } length)
        {
            double scale = (cmd.Factor ?? 1.0) * UnitConverter.Instance.ToMetres(new Length(1.0, length));
            foreach (var q in cmd.Quantities)
                switch (q.ToLowerInvariant())
                {
                    // `length`/`tape` covers the backsight tape too unless that is given its own units.
                    case "length" or "tape":
                        units = units with { TapeScale = scale, BackTapeScale = scale }; break;
                    case "backlength" or "backtape":
                        units = units with { BackTapeScale = scale }; break;
                }
            return units;
        }

        if (MeasurementUnits.TryAngle(cmd.Unit) is not { } angle) return units;
        foreach (var q in cmd.Quantities)
        {
            switch (q.ToLowerInvariant())
            {
                case "compass" or "bearing" or "backcompass" or "backbearing":
                    units = units with { Compass = angle }; break;
                case "clino" or "gradient" or "backclino" or "backgradient":
                    units = units with { Clino = angle }; break;
            }
        }
        return units;
    }

    /// <summary>
    /// Folds an in-body <c>calibrate</c> command into the active reading units. Therion applies it to
    /// the reading as written, before the unit conversion, and the backsight columns use the
    /// foresight's calibration (thdata.cxx); <c>calibrate backlength</c> changes nothing. Only the
    /// quantities a shot is bound from are tracked.
    /// </summary>
    private static ReadingUnits ApplyCalibrate(CalibrateCommand cmd, ReadingUnits units)
    {
        // A scale of 0 is an error in Therion, and more than two numbers is a piecewise table that a
        // zero error and a scale cannot express: leave the readings as written rather than guess.
        int numbers = cmd.Raw.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - cmd.Quantities.Length;
        if (cmd.Scale == 0 || numbers > 2) return units;
        var calibration = new ReadingCalibration(cmd.ZeroError, cmd.Scale ?? 1.0);
        foreach (var q in cmd.Quantities)
            switch (q.ToLowerInvariant())
            {
                case "length" or "tape":
                    units = units with { LengthCal = calibration }; break;
                case "compass" or "bearing":
                    units = units with { CompassCal = calibration }; break;
                case "clino" or "gradient":
                    units = units with { ClinoCal = calibration }; break;
            }
        return units;
    }

    private void BindShot(DataRow row, DataCommand data, BindContext ctx, ImmutableArray<string> scope,
        ShotFlags flags, string? comment, ReadingUnits units)
    {
        var (fromIdx, toIdx) = DataStyles.FindFromTo(data.Fields);
        if (fromIdx < 0 || toIdx < 0) return;
        if (row.Values.Length <= Math.Max(fromIdx, toIdx)) return;

        BindLeg(row.Values[fromIdx], ValueSpan(row, fromIdx), row.Values[toIdx], ValueSpan(row, toIdx),
                row, data, ctx, scope, flags, comment, units);
    }

    /// <summary>
    /// One row of station-interleaved data (<c>data normal station newline length compass clino</c>).
    /// A station row names a station (and may carry its depth, count or LRUD); the row after it holds
    /// the readings of the shot from that station to the station of the next station row. The shot
    /// is bound when that next station row arrives, with the readings row as its
    /// <see cref="ShotSymbol.SourceRow"/> and the readings after <c>newline</c> as its
    /// <see cref="ShotSymbol.FieldDefinition"/>, so column lookups by reading name work on it as on
    /// any other shot. An order without <c>newline</c> (<c>dimensions station …</c>) has only
    /// station rows and binds no shots.
    /// </summary>
    private void BindInterleavedRow(DataRow row, DataCommand data, ref InterleaveState state, BindContext ctx,
        ImmutableArray<string> scope, ShotFlags flags, string? comment, ReadingUnits units)
    {
        if (!ReferenceEquals(state.Data, data))
        {
            var (stationReadings, legReadings) = DataStyles.SplitInterleaved(data.Fields);
            state = new InterleaveState
            {
                Data = data,
                StationData = new DataCommand(data.Span, data.Style, stationReadings),
                LegData = legReadings.IsEmpty ? null : new DataCommand(data.Span, data.Style, legReadings),
            };
        }

        if (state.ExpectLeg && state.LegData is { } legData)
        {
            ValidateRowArity(row, legData, ctx);
            ValidateRowValues(row, legData, ctx, units.Compass, units.Clino);
            state.Leg = new PendingLeg(row, state.ShotFlags, comment, units);
            state.ExpectLeg = false;
            return;
        }

        var stationData = state.StationData!;
        ValidateRowArity(row, stationData, ctx);
        ValidateRowValues(row, stationData, ctx, units.Compass, units.Clino);
        int idx = IndexOf(stationData.Fields, "station");
        if (idx < 0 || idx >= row.Values.Length) return;
        var raw = row.Values[idx];
        var span = ValueSpan(row, idx);

        if (state.Previous is { } prev && state.Leg is { } leg)
            BindLeg(prev.Raw, prev.Span, raw, span, leg.Row, state.LegData!, ctx, scope,
                leg.Flags, leg.Comment, leg.Units);
        else if (!IsSplayMarker(raw))
        {
            // The first station of a run: declared here, as a shot endpoint would be.
            var qn = QualifyLocal(raw, scope);
            DeclareImplicit(ctx, qn, span.IsEmpty ? row.Span : span);
            AddStationOccurrence(ctx, qn, span, raw, OccurrenceRole.Reference);
            RecordAtQualifiedStationRef(ctx, raw, span, scope);
        }

        state.Previous = (raw, span);
        state.ShotFlags = flags;   // Therion begins the next shot at this row (thdata.cxx insert_data_leg)
        state.Leg = null;
        state.ExpectLeg = state.LegData is not null;
    }

    private sealed record PendingLeg(DataRow Row, ShotFlags Flags, string? Comment, ReadingUnits Units);

    private struct InterleaveState
    {
        public DataCommand? Data;
        public DataCommand? StationData;
        public DataCommand? LegData;
        public (string Raw, SourceSpan Span)? Previous;
        public ShotFlags ShotFlags;
        public PendingLeg? Leg;
        public bool ExpectLeg;
    }

    /// <summary>Binds one shot between two named endpoints, its readings taken from
    /// <paramref name="row"/> laid out by <paramref name="data"/>.</summary>
    private void BindLeg(string fromRaw, SourceSpan fromSpan, string toRaw, SourceSpan toSpan,
        DataRow row, DataCommand data, BindContext ctx, ImmutableArray<string> scope,
        ShotFlags flags, string? comment, ReadingUnits units)
    {
        // A '.' or '-' endpoint is not a station: the shot is a splay (one real station + a
        // ray to a feature/wall). Don't create a phantom station for the marker, and tag the
        // shot as a splay so connectivity skips it (it doesn't extend the survey skeleton).
        bool fromSplay = IsSplayMarker(fromRaw);
        bool toSplay   = IsSplayMarker(toRaw);

        var from = fromSplay ? QualifiedName.Of(fromRaw) : QualifyLocal(fromRaw, scope);
        var to   = toSplay   ? QualifiedName.Of(toRaw)   : QualifyLocal(toRaw,   scope);
        // Each endpoint is declared at its own token, not at the shared row span: go-to-definition
        // returns the declaration span and rename / find-refs turn it back into the station, so two
        // stations first written in one row must not share it.
        if (!fromSplay) DeclareImplicit(ctx, from, fromSpan.IsEmpty ? row.Span : fromSpan);
        if (!toSplay)   DeclareImplicit(ctx, to,   toSpan.IsEmpty ? row.Span : toSpan);

        // Token-level occurrences (rename / find-refs) — the row's per-value spans, not row.Span.
        // A `point@survey` endpoint is also deferred to the workspace tier, which attributes it to the
        // real station (the per-file walk can only record a placeholder for it).
        if (!fromSplay)
        {
            AddStationOccurrence(ctx, from, fromSpan, fromRaw, OccurrenceRole.Reference);
            RecordAtQualifiedStationRef(ctx, fromRaw, fromSpan, scope);
        }
        if (!toSplay)
        {
            AddStationOccurrence(ctx, to, toSpan, toRaw, OccurrenceRole.Reference);
            RecordAtQualifiedStationRef(ctx, toRaw, toSpan, scope);
        }

        var effectiveFlags = fromSplay || toSplay ? flags | ShotFlags.Splay : flags;

        var (length, compass, clino) = ExtractMeasurements(row, data, units);
        ctx.Shots.Add(new ShotSymbol(from, to, length, compass, clino, row.Span)
        {
            SourceRow = row,
            FieldDefinition = data,
            LengthScale = units.TapeScale,
            CompassUnit = units.Compass,
            ClinoUnit = units.Clino,
            LengthCalibration = units.LengthCal,
            CompassCalibration = units.CompassCal,
            ClinoCalibration = units.ClinoCal,
            Flags = effectiveFlags,
            Comment = comment,
        });
    }

    /// <summary>
    /// Reads a shot's distance / bearing / inclination, honouring Therion's field synonyms and
    /// backsight variants (not just the literal <c>length</c>/<c>compass</c>/<c>clino</c>):
    /// <list type="bullet">
    /// <item><c>length</c> ≡ <c>tape</c> (and <c>backtape</c>/<c>backlength</c>);</item>
    /// <item><c>compass</c> ≡ <c>bearing</c>; a backsight <c>backcompass</c>/<c>backbearing</c> is
    /// reduced to its foresight equivalent (± 180°);</item>
    /// <item><c>clino</c> ≡ <c>gradient</c>; a backsight <c>backclino</c>/<c>backgradient</c> is negated.</item>
    /// </list>
    /// Foresight readings win when both are present. Without this, backsight-only or <c>tape</c>-based
    /// legs (very common in real projects) bind with null measurements, which drops them from the
    /// centreline layout and undercounts survey-length statistics.
    /// <para>The values are returned in metres and degrees whatever <paramref name="units"/> the body
    /// declares, with its <c>calibrate</c> applied, and a clino written as a plumb/level keyword
    /// (<c>down</c>, <c>+V</c>, <c>level</c>, …) is read as ±90° / 0°, so every consumer sees one
    /// convention.</para>
    /// </summary>
    private static (double? Length, double? Compass, double? Clino) ExtractMeasurements(
        DataRow row, DataCommand data, ReadingUnits units)
    {
        double? length = Calibrated(TryGet(row, data, "length") ?? TryGet(row, data, "tape"), units.LengthCal);
        length = length * units.TapeScale
              ?? Calibrated(TryGet(row, data, "backtape") ?? TryGet(row, data, "backlength"), units.LengthCal)
                 * units.BackTapeScale;

        double? compass = Bearing(Degrees(Calibrated(
            TryGet(row, data, "compass") ?? TryGet(row, data, "bearing"), units.CompassCal), units.Compass));
        if (compass is null
            && Degrees(Calibrated(TryGet(row, data, "backcompass") ?? TryGet(row, data, "backbearing"), units.CompassCal),
                units.Compass) is { } backCompass)
            compass = Bearing(backCompass + 180.0);

        double? clino = TryGetClino(row, data, "clino", units.Clino, units.ClinoCal)
                     ?? TryGetClino(row, data, "gradient", units.Clino, units.ClinoCal);
        if (clino is null
            && (TryGetClino(row, data, "backclino", units.Clino, units.ClinoCal)
                ?? TryGetClino(row, data, "backgradient", units.Clino, units.ClinoCal)) is { } backClino)
            clino = -backClino;

        return (length, compass, clino);
    }

    private static double? Calibrated(double? reading, ReadingCalibration calibration) =>
        reading is { } r ? calibration.Apply(r) : null;

    /// <summary>A bearing brought into [0, 360), as Therion stores it (a calibrated 0.2 − 0.5 is 359.7).</summary>
    private static double? Bearing(double? degrees) => degrees is { } d ? (d % 360.0 + 360.0) % 360.0 : null;

    private static double? Degrees(double? value, AngleUnit unit) =>
        value is { } v && unit != AngleUnit.Degree ? UnitConverter.Instance.ToDegrees(new Angle(v, unit)) : value;

    /// <summary>
    /// A clino column value in degrees: a number in <paramref name="unit"/> (calibrated), or one of the
    /// plumb/level keywords Therion and Survex accept, which no calibration changes. A lone <c>-</c>
    /// stays "not read" (null), not level.
    /// </summary>
    private static double? TryGetClino(DataRow row, DataCommand data, string field, AngleUnit unit,
        ReadingCalibration calibration)
    {
        int i = IndexOf(data.Fields, field);
        if (i < 0 || i >= row.Values.Length) return null;
        return row.Values[i].ToLowerInvariant() switch
        {
            "up" or "u" or "+v" => 90.0,
            "down" or "d" or "-v" => -90.0,
            "level" or "h" or "horizontal" => 0.0,
            _ => Degrees(Calibrated(TryGet(row, data, field), calibration), unit),
        };
    }

    /// <summary>The span of the row's <paramref name="index"/>-th value, or an empty span when the row has none.</summary>
    private static SourceSpan ValueSpan(DataRow row, int index) =>
        !row.ValueSpans.IsDefaultOrEmpty && index < row.ValueSpans.Length ? row.ValueSpans[index] : default;

    /// <summary>A '.' (feature) or '-' (wall) endpoint marks the shot as a splay, not a station.</summary>
    private static bool IsSplayMarker(string token) => token is "." or "-";

    /// <summary>
    /// Records a token-level station occurrence (rename / find-refs substrate). The span is narrowed
    /// to the point-name part (before <c>@</c> or <c>:</c>) so rename rewrites only the name.
    /// </summary>
    private static void AddOccurrence(
        BindContext ctx, SymbolId symbol, SourceSpan span,
        OccurrenceRole role, ResolutionStatus status = ResolutionStatus.Resolved)
    {
        if (!ctx.BuildOccurrences || span.IsEmpty) return;
        ctx.Occurrences.Add(new SymbolOccurrence(span, symbol, role, status));
    }

    private static void AddStationOccurrence(
        BindContext ctx, QualifiedName qn, SourceSpan tokenSpan, string raw,
        OccurrenceRole role, ResolutionStatus status = ResolutionStatus.Resolved)
    {
        if (tokenSpan.IsEmpty) return;
        AddOccurrence(ctx, new SymbolId(SymbolKind.Station, qn),
            StationTokenSpans.NarrowToPoint(tokenSpan, raw), role, status);
        // A point@survey token also references each survey component — emit those too (rename surveys).
        if (ctx.BuildOccurrences && raw.IndexOf('@') >= 0)
            foreach (var (sid, sp) in SurveyRefDecomposer.Decompose(raw, tokenSpan, qn))
                AddOccurrence(ctx, sid, sp, OccurrenceRole.Reference, status);
    }

    private static void DeclareImplicit(BindContext ctx, QualifiedName qn, SourceSpan span)
    {
        if (!ctx.Stations.ContainsKey(qn))
        {
            ctx.Stations[qn] = new StationSymbol(qn, span,
                StationDeclarationKind.Shot, ImmutableArray<SourceSpan>.Empty);
        }
        ctx.Equates.Add(qn);
    }

    private static int IndexOf(ImmutableArray<string> fields, string name)
    {
        for (int i = 0; i < fields.Length; i++)
            if (string.Equals(fields[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static double? TryGet(DataRow row, DataCommand data, string field)
    {
        int i = IndexOf(data.Fields, field);
        if (i < 0 || i >= row.Values.Length) return null;
        return double.TryParse(row.Values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d : null;
    }

    // ---- resolution ------------------------------------------------------

    /// <summary>
    /// Builds a qualified name for a locally-declared station <paramref name="token"/> relative to
    /// the current survey <paramref name="scope"/>. The token is a station name and is kept whole —
    /// a '.' inside it is a literal character (e.g. <c>N32.11</c>), not a survey separator. Therion
    /// expresses cross-survey references with the <c>@</c> notation (handled by <see cref="StationRef"/>),
    /// not by dotted station tokens.
    /// </summary>
    private static QualifiedName QualifyLocal(string token, ImmutableArray<string> scope)
        => QualifiedName.OfStation(scope, token);

    /// <summary>
    /// Therion-style ancestor lookup: try the reference in the local scope first, then walk outward.
    /// Station names may contain '.', so the <b>whole</b> token is tried first (so <c>N32.11</c> is
    /// not split); only if that resolves nowhere do we fall back to the legacy top-down dotted-path
    /// interpretation (<c>survey.survey.station</c>), which keeps any such reference working.
    /// </summary>
    private static QualifiedName? TryResolveRef(
        string raw, ImmutableArray<string> scope,
        IReadOnlyCollection<QualifiedName> known)
    {
        // Primary: treat `raw` as one whole station name (dots are literal).
        if (TryResolveWith(new[] { raw }, scope, known) is { } whole) return whole;
        // Fallback: the raw carried '.' and did not resolve whole — try the dotted-path split.
        return raw.Contains('.') ? TryResolveWith(raw.Split('.'), scope, known) : null;
    }

    /// <summary>Walks the scope from innermost to root, testing <paramref name="parts"/> appended at each depth.</summary>
    private static QualifiedName? TryResolveWith(
        string[] parts, ImmutableArray<string> scope, IReadOnlyCollection<QualifiedName> known)
    {
        for (int depth = scope.Length; depth >= 0; depth--)
        {
            var candidate = ImmutableArray.CreateRange(scope, 0, depth, x => x).AddRange(parts);
            var qn = new QualifiedName(candidate);
            if (known.Contains(qn)) return qn;
        }
        return null;
    }

    private static string? NearestHint(string raw, ImmutableArray<string> scope, IReadOnlyCollection<QualifiedName> known)
    {
        // A candidate is named as it would be written at the reference: a station of the equate's own
        // survey by its bare name (comparing `a2` with `cave.a1` never came close), any other by its path.
        QualifiedName? here = scope.IsEmpty ? null : new QualifiedName(scope);
        string? best = null;
        int bestDist = int.MaxValue;
        foreach (var k in known)
        {
            bool local = here is { } h ? k.HasParent && k.Parent().Equals(h) : !k.HasParent;
            var name = local ? k.Last : k.ToString();
            int d = Levenshtein(raw, name);
            if (d < bestDist) { bestDist = d; best = name; }
        }
        return (best is not null && bestDist <= Math.Max(2, raw.Length / 3))
            ? $"did you mean '{best}'?"
            : null;
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur  = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    // ---- mutable context -------------------------------------------------

    private sealed class BindContext
    {
        public Dictionary<QualifiedName, StationSymbol> Stations { get; } = new();
        public Dictionary<QualifiedName, SurveySymbol> Surveys { get; } = new();
        public Dictionary<string, ScrapSymbol> Scraps { get; } = new(System.StringComparer.Ordinal);
        public Dictionary<string, MapSymbol> Maps { get; } = new(System.StringComparer.Ordinal);
        public ImmutableArray<ShotSymbol>.Builder Shots { get; } = ImmutableArray.CreateBuilder<ShotSymbol>();
        public EquateGraph Equates { get; } = new();
        public ImmutableArray<Diagnostic>.Builder Diagnostics { get; } = ImmutableArray.CreateBuilder<Diagnostic>();
        public List<List<(string Raw, SourceSpan Span, ImmutableArray<string> Scope)>> EquateGroups { get; } = new();
        public ImmutableArray<EquateRecord>.Builder EquateRecords { get; } = ImmutableArray.CreateBuilder<EquateRecord>();
        /// <summary>Token-level symbol occurrences (rename / find-refs substrate). LANG occurrence index.</summary>
        public List<SymbolOccurrence> Occurrences { get; } = new();
        /// <summary>Whether to record occurrences at all (off for batch/perf-sensitive binds).</summary>
        public bool BuildOccurrences { get; init; } = true;
        /// <summary>Equate references unresolved in this file (re-checked at the workspace level).</summary>
        public ImmutableArray<EquateRef>.Builder UnresolvedEquateRefs { get; } = ImmutableArray.CreateBuilder<EquateRef>();
        /// <summary>First <c>cs</c> declared in the file (input coordinate system), if any.</summary>
        public string? InputCs { get; set; }
        /// <summary>The <c>cs</c> in force at the current point of the walk (for fix coords).</summary>
        public string? CurrentCs { get; set; }
        /// <summary>First single-value <c>declination</c> in the file, in degrees east-positive.</summary>
        public double? Declination { get; set; }
    }
}
