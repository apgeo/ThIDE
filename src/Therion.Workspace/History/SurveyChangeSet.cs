// What changed in the survey data between two versions of a project: per survey, the shots added,
// removed and changed, the length they add or take away, splays counted apart, stations added, removed
// and moved, and the centreline headers; across the project, fixed points, equates, `input` lines and
// files. Plain records with invariant numbers (metres and degrees), so the app can show them, a commit
// message can be made from them and they serialize as they are.

using System.Collections.Immutable;
using Therion.Semantics;

namespace Therion.Workspace.History;

public enum ChangeKind { Added, Removed, Changed }

public enum FileChangeKind { Added, Removed, Modified, Renamed }

/// <summary>Which version of a comparison something was found in.</summary>
public enum ChangeSide { Before, After }

/// <summary>A centreline header line, as a survey's header changes compare them.</summary>
public enum HeaderField { Title, Date, Team, Instruments, ExploDate, ExploTeam }

/// <summary>A shot added, removed or changed. Stations are full names; numbers are metres and degrees.</summary>
/// <param name="Length">The shot's length (the new one when changed); 0 for a <c>nosurvey</c> shot.</param>
/// <param name="LengthDelta">New minus old length (changed shots only).</param>
/// <param name="BearingDelta">New minus old compass, −180…180 (changed shots only; 0 when either is plumbed).</param>
/// <param name="GradientDelta">New minus old clino (changed shots only).</param>
/// <param name="FlagsChanged">The shot's flags (duplicate, surface, approximate…) differ.</param>
/// <param name="File">The file it is in (the new version, or the old one for a removed shot), relative.</param>
public sealed record ShotChange(
    ChangeKind Kind,
    string From,
    string To,
    double Length,
    double LengthDelta,
    double BearingDelta,
    double GradientDelta,
    bool FlagsChanged,
    ShotFlags Flags,
    string File,
    int Line)
{
    /// <summary>The team of the centreline the shot is in (the old one's, for a removed shot).</summary>
    public ImmutableArray<string> Team { get; init; } = [];
}

/// <summary>A team member's part in the shots added to a survey: shots and the length they count.</summary>
public sealed record TeamShare(string Name, int Shots, double Length);

public sealed record HeaderChange(HeaderField Field, ImmutableArray<string> Added, ImmutableArray<string> Removed);

/// <summary>A station whose computed position differs between the versions by <paramref name="Distance"/> metres.</summary>
public sealed record MovedStation(string Station, double Distance);

/// <summary>The changes in one survey.</summary>
/// <param name="Survey">Therion's full name (<c>inner.outer</c>); empty for the top level.</param>
/// <param name="Kind">Added: only the new version has it; Removed: only the old; Changed: both.</param>
/// <param name="Detached">The survey's file is not reached by any <c>input</c> of the project (new version).</param>
/// <param name="LengthAdded">Length of the added shots that count (not splay, duplicate or surface).</param>
/// <param name="LengthRemoved">Length of the removed shots that count.</param>
/// <param name="LengthChange">The survey's counted length, new minus old (covers edited lengths and flags too).</param>
/// <param name="Shots">Every added, removed and changed shot that is not a splay.</param>
/// <param name="StationsAdded">Stations of this survey's namespace only the new version has.</param>
/// <param name="Team">The team of the centrelines the added shots are in (all of a new survey's, the old ones of a removed survey).</param>
/// <param name="Dates">Their dates, as written in Therion (<c>2026.02.14</c>).</param>
/// <param name="AddedBy">Shots and length added, per team member.</param>
public sealed record SurveyChange(
    string Survey,
    string? Title,
    ChangeKind Kind,
    bool Detached,
    int ShotsAdded,
    int ShotsRemoved,
    int ShotsChanged,
    double LengthAdded,
    double LengthRemoved,
    double LengthChange,
    int SplaysAdded,
    int SplaysRemoved,
    ImmutableArray<ShotChange> Shots,
    ImmutableArray<string> StationsAdded,
    ImmutableArray<string> StationsRemoved,
    ImmutableArray<MovedStation> StationsMoved,
    ImmutableArray<HeaderChange> Header,
    ImmutableArray<string> Team,
    ImmutableArray<string> Dates,
    ImmutableArray<string> Instruments,
    ImmutableArray<TeamShare> AddedBy);

/// <summary>A fixed point added, removed or changed (its coordinate system or values).</summary>
/// <param name="Cs">The coordinate system now (before, for a removed one); null for local coordinates.</param>
public sealed record FixChange(
    ChangeKind Kind,
    string Station,
    string Survey,
    string? Cs,
    ImmutableArray<string> Values,
    string? OldCs,
    ImmutableArray<string> OldValues,
    string File,
    int Line);

public sealed record EquateChange(ChangeKind Kind, ImmutableArray<string> Stations, string File, int Line);

/// <param name="OldPath">The path before, for a rename.</param>
public sealed record FileChange(FileChangeKind Kind, string Path, string? OldPath = null);

/// <summary>An <c>input</c> (or <c>source</c>) line that appeared or went: <paramref name="From"/> brings in <paramref name="To"/>.</summary>
public sealed record IncludeChange(ChangeKind Kind, string From, string To);

/// <param name="InChangedFile">The file is one this change adds, modifies or renames.</param>
public sealed record ChangeProblem(ChangeSide Side, SnapshotProblem Problem, bool InChangedFile);

public sealed record ChangeTotals(
    int SurveysAdded,
    int SurveysRemoved,
    int SurveysChanged,
    int ShotsAdded,
    int ShotsRemoved,
    int ShotsChanged,
    double LengthAdded,
    double LengthRemoved,
    double LengthChange,
    int SplaysAdded,
    int SplaysRemoved,
    int StationsAdded,
    int StationsRemoved,
    int StationsMoved,
    int FixesChanged,
    int EquatesChanged,
    int FilesChanged);

/// <param name="MovedStationsComputed">False when the comparison was asked not to compute moved stations.</param>
public sealed record SurveyChangeSet(
    ImmutableArray<SurveyChange> Surveys,
    ImmutableArray<FixChange> Fixes,
    ImmutableArray<EquateChange> Equates,
    ImmutableArray<FileChange> Files,
    ImmutableArray<IncludeChange> Includes,
    ImmutableArray<ChangeProblem> Problems,
    ChangeTotals Totals,
    bool MovedStationsComputed)
{
    /// <summary>Something in the survey data changed (not only files, drawings or layout).</summary>
    public bool HasSurveyChanges => !Surveys.IsEmpty || !Fixes.IsEmpty || !Equates.IsEmpty;

    public bool IsEmpty => !HasSurveyChanges && Files.IsEmpty && Includes.IsEmpty;
}
