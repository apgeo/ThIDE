// live centreline preview. Plots the parsed centreline (from our own model, no Therion
// compile) as a quick plan or projected-profile sketch that refreshes as you edit. Positions are a
// relative spanning-tree layout from shot length/compass/clino; click a leg/point to jump to source.
//
// Surveys are stitched together through the project's `equate` graph: equated stations are merged
// (union-find) so a sub-survey is drawn in continuation of its parent instead of stacking on the
// origin (the cause of the old "superimposed tracks"). Each junction is shown as a clickable marker
// that jumps to the `equate` command. The preview is scoped to the files reachable from the active
// thconfig.
//
// Splays (wall shots) are computed separately from the centreline tree: each splay's far ("wall")
// point is its origin station plus the projected shot vector, so they can be drawn as faded lines or
// just edge points, and clicked to jump to source.
//
// Visibility is grouped by survey / file / component (following the colour mode) and exposed as a
// unified legend-with-checkboxes overlay; hovering a group highlights its extent in the control.
//
// Debug aids: each segment also carries its fully-qualified station names, owning survey, source
// file and connected-component index so the control can label stations and colour legs by
// survey / file / component. "Separate components" tiles any genuinely disconnected pieces (no
// equate/shot link) so they no longer overlap.
//
// The scene itself is built by LivePreviewScene on a pool thread (see the gate below); this view-model
// captures its input, swaps the finished scene in and keeps the cheap view-side state (visibility,
// legend, plane overlay, ringed stations).

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Core;
using Therion.Semantics;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.Views;

namespace ThIDE.ViewModels;

/// <summary>
/// A drawn leg in world coordinates (Y already flipped so north/up points up). Beyond the geometry
/// it carries debug provenance: the endpoints' fully-qualified names, the owning survey, the source
/// file, and the connected-component index it belongs to.
/// </summary>
public sealed record SketchSegment(
    double X1, double Y1, double X2, double Y2, SourceSpan Span,
    string FromName, string ToName, string Survey, string File, int Component);

/// <summary>
/// A splay (wall shot) plotted from its origin station (X1,Y1) to the measured far/"wall" point
/// (X2,Y2). Click→the splay's data row. Carries provenance for colouring/visibility filtering.
/// </summary>
public sealed record SplaySegment(
    double X1, double Y1, double X2, double Y2, SourceSpan Span,
    string Station, string Survey, string File, int Component)
{
    /// <summary>Pre-formatted hover line (origin station, measurements, comment, survey metadata).</summary>
    public string Info { get; init; } = string.Empty;
}

/// <summary>The kind of a hoverable centreline point (drives the highlight + info text).</summary>
public enum StationPointKind { Station, Entrance, Fix, Junction, Lead }

/// <summary>
/// A hoverable / clickable centreline point: a station, entrance, fix (and, computed in the control,
/// junctions and leads). Carries a pre-built <see cref="Info"/> line and the span to navigate to.
/// </summary>
public sealed record StationPoint(
    double X, double Y, string Name, StationPointKind Kind, SourceSpan Span,
    string Info, string Survey, string File, int Component)
{
    /// <summary>Multi-line detail (full name + survey, date, file, leading comments) for the corner box.</summary>
    public string Detail { get; init; } = string.Empty;
}

/// <summary>a lead plotted at a station's world position, coloured by kind, click→source.</summary>
public sealed record LeadMarker(double X, double Y, string Location, LeadKind Kind, SourceSpan Span, int Component = 0);

/// <summary>An <c>equate</c> junction plotted at the merged station's position; click→the equate command.</summary>
public sealed record EquateMarker(double X, double Y, string Label, SourceSpan Span, int Component = 0)
{
    /// <summary>Pre-formatted hover line for the junction.</summary>
    public string Info { get; init; } = string.Empty;
    /// <summary>Multi-line detail (per-station name/date/file, the equate's source file, leading comments).</summary>
    public string Detail { get; init; } = string.Empty;
    /// <summary>The surveys this equate connects (so it can be hidden when all of them are hidden).</summary>
    public ImmutableArray<string> Surveys { get; init; } = ImmutableArray<string>.Empty;
    /// <summary>The file the equate command lives in (used for file-grouped visibility).</summary>
    public string File { get; init; } = string.Empty;
}

/// <summary>
/// A show/hide toggle for one visibility group (survey / file / connected-component, depending on the
/// active grouping). Carries a colour swatch (matching the leg colouring) and the group's world-space
/// extent so the control can draw a "where is it" rectangle when the row is hovered.
/// </summary>
public sealed partial class GroupVisibility : ObservableObject
{
    /// <summary>Stable signature used to remember the choice and to filter the scene.</summary>
    public string Key { get; }
    public string Label { get; }
    /// <summary>The grouping dimension this row belongs to (survey / file / component).</summary>
    public string Dimension { get; }
    /// <summary>Survey/file comment + title/date/team shown when the row is hovered (may be empty).</summary>
    public string Info { get; }
    /// <summary>Legend swatch (immutable so it's safe to build off the layout pass).</summary>
    public IBrush Swatch { get; }
    public double MinX { get; }
    public double MinY { get; }
    public double MaxX { get; }
    public double MaxY { get; }
    public bool HasBounds => MaxX >= MinX && MaxY >= MinY;
    [ObservableProperty] private bool _isVisible;
    private readonly Action<GroupVisibility>? _onChanged;

    public GroupVisibility() { Key = Label = Dimension = Info = string.Empty; Swatch = new ImmutableSolidColorBrush(Colors.Gray); } // design-time
    public GroupVisibility(string key, string label, string dimension, string info, IBrush swatch,
        double minX, double minY, double maxX, double maxY, bool visible, Action<GroupVisibility> onChanged)
    {
        Key = key; Label = label; Dimension = dimension; Info = info; Swatch = swatch;
        MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
        _isVisible = visible; _onChanged = onChanged;
    }

    partial void OnIsVisibleChanged(bool value) => _onChanged?.Invoke(this);
}

/// <summary>
/// A resulted structural-geology plane pushed by the Structural Geology panel: identity, the
/// pre-formatted strike/dip label, the fit's (true-north) azimuths with the declination that was
/// applied to them, the station the plane is anchored at, and whether its grid row is selected.
/// </summary>
public sealed record StructuralPlaneOverlay(
    string Name, string Label, double StrikeDeg, double DipDeg, double DeclinationApplied,
    QualifiedName Anchor, bool IsSelected, string Type = "");

/// <summary>
/// A projected structural-plane line for the control: a thick clickable line through the plane's
/// anchor station, with the strike/dip label drawn at the (X2,Y2) end. Click→the Structural
/// Geology panel selects the matching plane row; IsSelected mirrors that grid's selection back.
/// </summary>
public sealed record PlaneOverlayLine(
    double X1, double Y1, double X2, double Y2, string Name, string Label, bool IsSelected, string Type = "");

/// <summary>Raw spanning-tree layout: a position per (equate-merged) station, its component, and the count.</summary>
public sealed record SketchLayout(
    Dictionary<string, (double E, double N, double Z)> Positions,
    Dictionary<string, int> Components,
    int ComponentCount);

public sealed partial class LivePreviewViewModel : ObservableObject
{
    private readonly IDocumentService? _documents;
    private readonly IWorkspaceSession? _session;

    [ObservableProperty] private IReadOnlyList<SketchSegment> _segments = Array.Empty<SketchSegment>();
    [ObservableProperty] private IReadOnlyList<SplaySegment> _splays = Array.Empty<SplaySegment>();
    [ObservableProperty] private IReadOnlyList<StationPoint> _stationPoints = Array.Empty<StationPoint>();
    // The full (unfiltered) scene the control consults to draw a hovered group even when it's hidden.
    [ObservableProperty] private IReadOnlyList<SketchSegment> _fullSegments = Array.Empty<SketchSegment>();
    [ObservableProperty] private IReadOnlyList<SplaySegment> _fullSplays = Array.Empty<SplaySegment>();
    [ObservableProperty] private IReadOnlyList<LeadMarker> _leadMarkers = Array.Empty<LeadMarker>();
    [ObservableProperty] private IReadOnlyList<EquateMarker> _equateMarkers = Array.Empty<EquateMarker>();
    /// <summary>Legs from this file are drawn emphasised (a survey being linked in); null for none.</summary>
    [ObservableProperty] private string? _emphasizedFile;
    /// <summary>Points ringed in the sketch: the stations a picker has chosen.</summary>
    [ObservableProperty] private IReadOnlyList<StationPoint> _highlightedStations = Array.Empty<StationPoint>();

    // Standalone mode (a preview inside a dialog): the models to draw and the equates still to be
    // written, instead of the workspace scoped to the active thconfig.
    private IReadOnlyList<SemanticModel>? _externalModels;
    private IReadOnlyList<(QualifiedName A, QualifiedName B)> _virtualEquates = Array.Empty<(QualifiedName, QualifiedName)>();
    private IReadOnlyList<QualifiedName> _highlightRequest = Array.Empty<QualifiedName>();
    /// <summary>Structural-plane traces overlaid on the sketch (pushed by the Structural panel).</summary>
    [ObservableProperty] private IReadOnlyList<PlaneOverlayLine> _planeLines = Array.Empty<PlaneOverlayLine>();
    [ObservableProperty] private string _status = "No centreline yet.";

    // ---- view / projection ------------------------------------------------
    /// <summary>Active view: <c>plan</c>, or a projected profile (<c>north</c>/<c>east</c>/<c>south</c>/
    /// <c>west</c>/<c>custom</c>). Profiles differ only by the bearing the section is projected along.</summary>
    [ObservableProperty] private string _viewMode = "plan";
    /// <summary>The projection bearing (0–359°) used when <see cref="ViewMode"/> is <c>custom</c>.</summary>
    [ObservableProperty] private double _customAzimuth = 90;

    /// <summary>True in plan view; drives the north-arrow + Plan button.</summary>
    public bool IsPlan => ViewMode == "plan";
    /// <summary>True in any projected-profile view (mirrors !<see cref="IsPlan"/>); kept for the status line.</summary>
    public bool IsElevation => ViewMode != "plan";
    /// <summary>True only for the custom-bearing profile; reveals the angle slider.</summary>
    public bool IsCustomProfile => ViewMode == "custom";
    /// <summary>The effective projection bearing (degrees) for the active profile. Plan ignores it.</summary>
    public double ProfileAzimuth => ViewMode switch
    {
        "north" => 0, "east" => 90, "south" => 180, "west" => 270,
        "custom" => CustomAzimuth, _ => 90,
    };

    /// <summary>
    /// Caption shown in the drawing-area corner: "Plan view" in plan, else "Projected profile view
    /// (N/E/S/W)" for a cardinal profile, or "Projected profile view (toward &lt;az&gt;°)" for the
    /// custom-bearing profile. Localized and relocalizes live on a language switch.
    /// </summary>
    public string ViewLabel => ViewMode switch
    {
        "plan"   => ThIDE.Resources.Tr.Get("Live_ViewPlan"),
        "custom" => string.Format(ThIDE.Resources.Tr.Get("Live_ViewProfile"),
                        string.Format(ThIDE.Resources.Tr.Get("Live_ViewToward"),
                            System.Math.Round(ProfileAzimuth))),
        _        => string.Format(ThIDE.Resources.Tr.Get("Live_ViewProfile"), CardinalLetter(ViewMode)),
    };

    private static string CardinalLetter(string mode) => mode switch
    {
        "north" => "N", "east" => "E", "south" => "S", "west" => "W", _ => mode,
    };

    // ---- splays (wall shots) ----
    /// <summary>Show splays at all (off by default — they roughly triple the line count).</summary>
    [ObservableProperty] private bool _showSplays;
    /// <summary>Switch 1: draw splays as faded lines (true) or just their far edge points (false).</summary>
    [ObservableProperty] private bool _splaysAsLines = true;

    // ---- debug overlays (render-only; consumed by the control) ----
    /// <summary>Draw a small label at each station.</summary>
    [ObservableProperty] private bool _showStationLabels;
    /// <summary>Qualify station labels as <c>survey.station</c> instead of the bare station name.</summary>
    [ObservableProperty] private bool _showSurveyNames;
    /// <summary>Show the small dot at each station (on by default).</summary>
    [ObservableProperty] private bool _showStationSymbols = true;
    /// <summary>Show the clickable <c>equate</c> junction markers (on by default).</summary>
    [ObservableProperty] private bool _showJunctions = true;
    /// <summary>Show the interactive legend / visibility overlay (on by default).</summary>
    [ObservableProperty] private bool _showLegend = true;
    /// <summary>Leg colouring: <c>none</c> | <c>survey</c> | <c>file</c> | <c>component</c>.</summary>
    [ObservableProperty] private string _colorMode = "none";

    // ---- debug layout (affects geometry → triggers a rebuild) ----
    /// <summary>Tile each disconnected component in its own grid cell instead of stacking at the origin.</summary>
    [ObservableProperty] private bool _separateComponents;

    // ---- per-group visibility ----
    /// <summary>Show/hide toggle per visibility group (survey / file / component, per the colour mode).</summary>
    public ObservableCollection<GroupVisibility> Groups { get; } = new();
    public bool HasGroups => Groups.Count > 1;

    // The full computed scene; what we publish is filtered by the visible group set.
    private IReadOnlyList<SketchSegment> _allSegments = Array.Empty<SketchSegment>();
    private IReadOnlyList<SplaySegment> _allSplays = Array.Empty<SplaySegment>();
    private IReadOnlyList<StationPoint> _allStationPoints = Array.Empty<StationPoint>();
    private IReadOnlyList<LeadMarker> _allLeads = Array.Empty<LeadMarker>();
    private IReadOnlyList<EquateMarker> _allEquates = Array.Empty<EquateMarker>();
    private string? _mainGroupKey;
    // The scene on screen: also the station positions + equate merge that anchor the plane overlay
    // and the ringed stations, the legend's hover lines and the projection it was built for.
    private LivePreviewScene _scene = LivePreviewScene.Empty;
    // Source lines for the hover lines' comments, shared by this preview's builds.
    private readonly LivePreviewScene.SourceLinesCache _sourceLines = new();
    // Remembers each group's show/hide choice across rebuilds, keyed by "dimension\0signature".
    private readonly Dictionary<string, bool> _visibilityByKey = new(StringComparer.Ordinal);
    // Structural-geology overlay: the planes pushed by the Structural Geology panel.
    private IReadOnlyList<StructuralPlaneOverlay> _structuralPlanes = Array.Empty<StructuralPlaneOverlay>();
    // Back-reference so the Mainline Preview panel can host its own copy of the Structural Geology
    // panel's "show planes in preview" toggle (see ShowPlanesInPreview / AttachStructural below).
    private StructuralGeologyViewModel? _structural;
    private bool _suppressApply;

    public LivePreviewViewModel() { } // design-time

    /// <summary>
    /// A preview with no workspace behind it: it draws only what <see cref="SetModels"/> gives it and
    /// navigates nowhere. For previews hosted in dialogs.
    /// </summary>
    public static LivePreviewViewModel CreateStandalone() => new();

    /// <summary>
    /// Draws these models (standalone mode). <paramref name="virtualEquates"/> are merged as if
    /// written — a link being prepared — and <paramref name="emphasizedFile"/>'s legs are emphasised.
    /// Names are the models' own (file-local) station names.
    /// </summary>
    public void SetModels(
        IReadOnlyList<SemanticModel> models,
        IReadOnlyList<(QualifiedName A, QualifiedName B)>? virtualEquates = null,
        string? emphasizedFile = null)
    {
        _externalModels = models;
        _virtualEquates = virtualEquates ?? Array.Empty<(QualifiedName, QualifiedName)>();
        EmphasizedFile = emphasizedFile;
        // At once, not through the gate: the dialogs ring the chosen stations and read the scene
        // right after, and a dialog preview draws a handful of surveys.
        Gate.RefreshNow();
    }

    /// <summary>Rings these stations (model names) in the sketch; kept across rebuilds.</summary>
    public void SetHighlightedStations(IReadOnlyList<QualifiedName> stations)
    {
        _highlightRequest = stations;
        RefreshHighlights();
    }

    private void RefreshHighlights()
    {
        if (_highlightRequest.Count == 0 || _scene.Equates is not { } equates) { HighlightedStations = Array.Empty<StationPoint>(); return; }
        var points = new List<StationPoint>();
        foreach (var qn in _highlightRequest)
            if (_scene.Positions.TryGetValue(equates.Find(qn).ToString(), out var p))
                points.Add(new StationPoint(p.X, p.Y, qn.ToString(), StationPointKind.Station, default, qn.ToString(), LivePreviewScene.SurveyOf(qn), string.Empty, 0));
        HighlightedStations = points;
    }

    /// <summary>Raised when a station point is clicked in the sketch (a picker selects it).</summary>
    public event EventHandler<StationPoint>? StationActivated;

    /// <summary>Called by the view when a station point is clicked.</summary>
    public void ActivateStation(StationPoint point) => StationActivated?.Invoke(this, point);
    public LivePreviewViewModel(IDocumentService documents, IWorkspaceSession? session = null, IPassageHighlightService? highlight = null)
    {
        _documents = documents;
        _session = session;
        AttachHighlight(highlight);
        // DocumentChanged alone is enough: SetActive always raises it right after
        // ActiveDocumentChanged, so subscribing to both rebuilt the preview twice per tab switch.
        // Every source event only marks the sketch stale: it is rebuilt while a view shows it
        // (docked panel or detached window), else when one next does — and never while the
        // preview is turned off in the preferences, as no view then exists.
        _documents.DocumentChanged += (_, _) => Gate.Request();
        // ValidateOnType: the preview is built from the WORKSPACE model (ws.PerFile), not the active
        // doc's own reparse. A live edit only reaches that model when the session re-validates the
        // unsaved buffers (debounced) and raises BuffersRevalidated — DocumentChanged fires earlier,
        // off the reparse, and reads the stale pre-revalidation graph. Without this the preview only
        // caught up on save. Rebuild here so on-type edits refresh the sketch when the graph does.
        if (_session is not null)
            _session.BuffersRevalidated += (_, _) => Gate.Request();
        // Relocalize the drawing-area caption (ViewLabel) and the status line live when the UI language switches.
        ThIDE.Resources.LocProxy.Instance.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ViewLabel));
            Gate.Request();
        };
        Gate.RefreshNow();
    }

    private RefreshGate? _gate;
    /// <summary>Holds project-driven rebuilds while no view shows the sketch (the views report it).</summary>
    public RefreshGate Gate => _gate ??= RefreshGate.Computed<LivePreviewScene>(PrepareScene, ApplyScene,
        run: f => RunBuild is { } run ? run(f) : System.Threading.Tasks.Task.Run(f)).Named("LivePreview");

    /// <summary>Test seam: starts a scene build (default: on a pool thread).</summary>
    internal Func<Func<LivePreviewScene>, System.Threading.Tasks.Task<LivePreviewScene>>? RunBuild { get; set; }

    partial void OnViewModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsPlan));
        OnPropertyChanged(nameof(IsElevation));
        OnPropertyChanged(nameof(IsCustomProfile));
        OnPropertyChanged(nameof(ProfileAzimuth));
        OnPropertyChanged(nameof(ViewLabel));
        Gate.Request();
    }
    // Live-update the custom profile as the angle slider moves (no effect in the preset views).
    partial void OnCustomAzimuthChanged(double value)
    {
        if (ViewMode == "custom")
        {
            OnPropertyChanged(nameof(ProfileAzimuth));
            OnPropertyChanged(nameof(ViewLabel));
            // While a build runs, a drag only moves the angle: cancelling on every step would never
            // let a build finish. The finished build sees the angle moved and builds once more.
            if (Gate.IsIdle) Gate.Request();
        }
    }
    partial void OnSeparateComponentsChanged(bool value) => Gate.Request();
    partial void OnShowSplaysChanged(bool value) => ApplyVisibility();   // status line shows the splay count
    // Switching the colour mode re-buckets the visibility groups (survey ⇄ file ⇄ component).
    partial void OnColorModeChanged(string value)
    {
        if (_allSegments.Count == 0 && _allSplays.Count == 0 && _allStationPoints.Count == 0) return;
        BuildGroups();
        ApplyVisibility();
    }

    [RelayCommand] private void Refresh() => Gate.RefreshNow();

    /// <summary>Switches the view: <c>plan</c>, or a profile bearing (north/east/south/west/custom).</summary>
    [RelayCommand]
    private void SetViewMode(string? mode)
    {
        if (string.IsNullOrEmpty(mode)) return;
        ViewMode = mode;
        // Re-raise so the radio-style buttons refresh their pushed state even when re-clicked.
        OnPropertyChanged(nameof(ViewMode));
    }

    /// <summary>Sets the leg-colouring mode (mirrors the 3D viewer's Color-by buttons).</summary>
    [RelayCommand]
    private void SetColorMode(string? mode)
    {
        if (string.IsNullOrEmpty(mode)) return;
        ColorMode = mode;
        // Re-raise so the choice buttons refresh their pushed state even when re-clicked.
        OnPropertyChanged(nameof(ColorMode));
    }

    /// <summary>Show every group.</summary>
    [RelayCommand]
    private void ShowAllGroups() => Batch(() => { foreach (var g in Groups) g.IsVisible = true; });

    /// <summary>Hide every group.</summary>
    [RelayCommand]
    private void HideAllGroups() => Batch(() => { foreach (var g in Groups) g.IsVisible = false; });

    /// <summary>Invert each group's show/hide state.</summary>
    [RelayCommand]
    private void InvertGroups() => Batch(() => { foreach (var g in Groups) g.IsVisible = !g.IsVisible; });

    /// <summary>Show only the main (largest) group; hide the rest.</summary>
    [RelayCommand]
    private void ShowOnlyMain() => Batch(() => { foreach (var g in Groups) g.IsVisible = g.Key == _mainGroupKey; });

    private void Batch(Action act)
    {
        _suppressApply = true;
        try { act(); } finally { _suppressApply = false; }
        ApplyVisibility();
    }

    private void OnGroupVisibilityChanged(GroupVisibility gv)
    {
        _visibilityByKey[VisKey(gv.Key)] = gv.IsVisible;
        if (!_suppressApply) ApplyVisibility();
    }

    /// <summary>Navigates the editor to a leg / lead / junction / point source (called on click).</summary>
    public void Activate(SourceSpan span)
    {
        if (!span.IsEmpty && !string.IsNullOrEmpty(span.FilePath))
            _ = _documents?.NavigateToSpanAsync(span);
    }

    /// <summary>Raised with the plane's name when a structural-plane line is clicked (grid selects it).</summary>
    public event EventHandler<string>? StructuralPlaneActivated;

    /// <summary>Called by the view when a structural-plane overlay line is clicked.</summary>
    public void ActivatePlane(PlaneOverlayLine line) => StructuralPlaneActivated?.Invoke(this, line.Name);

    /// <summary>Replaces the structural-plane overlay set (pushed by the Structural Geology panel).</summary>
    public void SetStructuralPlanes(IReadOnlyList<StructuralPlaneOverlay> planes)
    {
        _structuralPlanes = planes;
        RebuildPlaneOverlay();
    }

    /// <summary>
    /// Wired once by the Structural Geology view-model so the Mainline Preview panel can carry its
    /// own "Show Structure Planes" button that toggles the very same state (renamed on this panel;
    /// see the Structural Geology panel's "Show in Mainline Map Preview" buttons).
    /// </summary>
    internal void AttachStructural(StructuralGeologyViewModel structural)
    {
        _structural = structural;
        _structural.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StructuralGeologyViewModel.ShowPlanesInPreview))
                OnPropertyChanged(nameof(ShowPlanesInPreview));
        };
    }

    /// <summary>Proxies <see cref="StructuralGeologyViewModel.ShowPlanesInPreview"/> so this panel's
    /// own toggle button stays in perfect sync with the Structural Geology panel's copies.</summary>
    public bool ShowPlanesInPreview
    {
        get => _structural?.ShowPlanesInPreview ?? false;
        set { if (_structural is not null) _structural.ShowPlanesInPreview = value; }
    }

    // ---- scene build ------------------------------------------------------

    // Captures what the build reads on the UI thread; the scene is computed on a pool thread.
    private Func<CancellationToken, LivePreviewScene> PrepareScene()
    {
        var input = new LivePreviewSceneInput(
            _externalModels?.ToArray(),
            _documents?.Workspace,
            _session?.ActiveThconfig?.FullPath,
            _documents?.CurrentSemantics,
            _virtualEquates.ToArray(),
            IsElevation, ProfileAzimuth, SeparateComponents);
        var sourceLines = _sourceLines;
        return ct => LivePreviewScene.Build(input, sourceLines, ct);
    }

    private void ApplyScene(LivePreviewScene scene)
    {
        try { ShowScene(scene); }
        finally { RefreshHighlights(); }
        // The view changed while this scene was being built (an angle-slider drag skips requests
        // while a build runs): build again for the current view.
        if (scene.IsElevation != IsElevation || scene.Azimuth != ProfileAzimuth || scene.SeparateComponents != SeparateComponents)
            Gate.Request();
    }

    private void ShowScene(LivePreviewScene scene)
    {
        _scene = scene;
        _allSegments = scene.Segments;
        _allSplays = scene.Splays;
        _allStationPoints = scene.StationPoints;
        _allLeads = scene.Leads;
        _allEquates = scene.Junctions;
        if (!scene.HasShots)
        {
            PlaneLines = Array.Empty<PlaneOverlayLine>();
            Groups.Clear();
            OnPropertyChanged(nameof(HasGroups));
            Segments = Array.Empty<SketchSegment>();
            Splays = Array.Empty<SplaySegment>();
            StationPoints = Array.Empty<StationPoint>();
            FullSegments = Array.Empty<SketchSegment>();
            FullSplays = Array.Empty<SplaySegment>();
            LeadMarkers = Array.Empty<LeadMarker>();
            EquateMarkers = Array.Empty<EquateMarker>();
            Status = Tr.Get("Live_NoLegs");
            return;
        }

        // Keep the full scene; publish only the pieces whose visibility toggle is on.
        FullSegments = _allSegments;
        FullSplays = _allSplays;
        BuildGroups();
        ApplyVisibility();
        RebuildPlaneOverlay();
    }

    // ---- structural-plane overlay ------------------------------------------

    /// <summary>
    /// Projects each pushed structural plane into the current view as a line through its anchor
    /// station: the strike line in plan, the apparent-dip trace in a profile. Line length ≈ the
    /// cave's largest extent (the scene-bounds diagonal — rough by design) so the plane reads
    /// across the whole sketch. The sketch's frame is magnetic north (raw compass), so any applied
    /// declination is removed from the plane azimuth before projecting; the label keeps the grid's
    /// (true-north) values.
    /// </summary>
    private void RebuildPlaneOverlay()
    {
        if (_structuralPlanes.Count == 0 || _allSegments.Count == 0 || _scene.Positions.Count == 0)
        {
            PlaneLines = Array.Empty<PlaneOverlayLine>();
            return;
        }

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var s in _allSegments)
        {
            minX = Math.Min(minX, Math.Min(s.X1, s.X2)); maxX = Math.Max(maxX, Math.Max(s.X1, s.X2));
            minY = Math.Min(minY, Math.Min(s.Y1, s.Y2)); maxY = Math.Max(maxY, Math.Max(s.Y1, s.Y2));
        }
        double half = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY)) / 2;
        if (half < 1e-6) half = 5;

        var lines = new List<PlaneOverlayLine>(_structuralPlanes.Count);
        foreach (var p in _structuralPlanes)
        {
            var rep = _scene.Equates is { } eq ? eq.Find(p.Anchor).ToString() : p.Anchor.ToString();
            if (!_scene.Positions.TryGetValue(rep, out var at) &&
                !_scene.Positions.TryGetValue(p.Anchor.ToString(), out at))
                continue;   // anchor station isn't in the drawn scene (e.g. thconfig-scoped out)

            // The scene's own projection: the view may have moved on while a newer scene builds.
            var (dx, dy) = PlaneTraceDirection(p.StrikeDeg - p.DeclinationApplied, p.DipDeg, _scene.IsElevation, _scene.Azimuth);
            lines.Add(new PlaneOverlayLine(
                at.X - dx * half, at.Y - dy * half, at.X + dx * half, at.Y + dy * half,
                p.Name, p.Label, p.IsSelected, p.Type));
        }
        PlaneLines = lines;
    }

    /// <summary>
    /// The unit 2-D direction of a plane's trace in the current view. In plan it is the strike
    /// line; in a profile it is the plane's intersection with the vertical section plane (the
    /// apparent-dip trace), so a plane dipping along the view bearing draws at its apparent dip
    /// and a vertical plane draws vertical. Built from the upward plane normal, so a 90° dip needs
    /// no special case; a horizontal plane (no trace) falls back to the strike azimuth. Pure.
    /// </summary>
    public static (double X, double Y) PlaneTraceDirection(
        double strikeDeg, double dipDeg, bool isElevation, double azimuthDeg = 90)
    {
        double dd = (strikeDeg + 90) * Math.PI / 180.0;   // dip direction (right-hand rule)
        double dip = dipDeg * Math.PI / 180.0;
        var n = (E: Math.Sin(dd) * Math.Sin(dip), N: Math.Cos(dd) * Math.Sin(dip), Z: Math.Cos(dip));
        // Normal of the viewing plane: vertical (plan) or horizontal across the section bearing.
        double a = azimuthDeg * Math.PI / 180.0;
        var m = isElevation ? (E: Math.Cos(a), N: -Math.Sin(a), Z: 0.0) : (E: 0.0, N: 0.0, Z: 1.0);
        // Trace = the intersection direction of the geological and viewing planes (n × m).
        var t = (E: n.N * m.Z - n.Z * m.N, N: n.Z * m.E - n.E * m.Z, Z: n.E * m.N - n.N * m.E);
        if (Math.Sqrt(t.E * t.E + t.N * t.N + t.Z * t.Z) < 1e-9)
        {
            double s = strikeDeg * Math.PI / 180.0;       // horizontal plane: use the strike azimuth
            t = (Math.Sin(s), Math.Cos(s), 0.0);
        }
        var d = LivePreviewScene.ProjectVector(t, isElevation, azimuthDeg);
        double len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
        return len < 1e-9 ? (1, 0) : (d.X / len, d.Y / len);
    }

    // ---- per-group visibility ---------------------------------------------

    /// <summary>The grouping dimension follows the colour mode; "none" buckets by survey.</summary>
    private string GroupDimension => ColorMode is "file" or "component" ? ColorMode : "survey";

    private string VisKey(string groupKey) => GroupDimension + "\0" + groupKey;

    private string GroupKeyOf(string survey, string file, int component) => GroupDimension switch
    {
        "file"      => file,
        "component" => "component " + component.ToString(CultureInfo.InvariantCulture),
        _           => survey,
    };

    private string GroupKeyOf(SketchSegment s) => GroupKeyOf(s.Survey, s.File, s.Component);
    private string GroupKeyOf(SplaySegment s) => GroupKeyOf(s.Survey, s.File, s.Component);
    private string GroupKeyOf(StationPoint p) => GroupKeyOf(p.Survey, p.File, p.Component);

    // An equate stays visible while at least one of the groups it touches is visible (so a junction
    // between two hidden surveys/files disappears, but one onto a visible group keeps showing).
    private static bool EquateVisible(EquateMarker m, string dim, HashSet<string> visibleKeys, HashSet<int> visibleComps)
    {
        if (dim == "survey" && !m.Surveys.IsDefaultOrEmpty)
            return m.Surveys.Any(visibleKeys.Contains);
        if (dim == "file" && !string.IsNullOrEmpty(m.File))
            return visibleKeys.Contains(m.File);
        return visibleComps.Contains(m.Component);   // component dimension (or missing provenance)
    }

    /// <summary>Publishes the visible subset of the scene and refreshes the status line.</summary>
    private void ApplyVisibility()
    {
        IReadOnlyList<SketchSegment> segs;
        IReadOnlyList<SplaySegment> splays;
        IReadOnlyList<StationPoint> points;
        if (Groups.Count <= 1)
        {
            segs = _allSegments;
            splays = _allSplays;
            points = _allStationPoints;
            LeadMarkers = _allLeads;
            EquateMarkers = _allEquates;
        }
        else
        {
            var dim = GroupDimension;
            var visible = Groups.Where(g => g.IsVisible).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            segs = _allSegments.Where(s => visible.Contains(GroupKeyOf(s))).ToList();
            splays = _allSplays.Where(s => visible.Contains(GroupKeyOf(s))).ToList();
            points = _allStationPoints.Where(p => visible.Contains(GroupKeyOf(p))).ToList();

            // Leads track their component; an equate is hidden only when ALL the groups it joins are.
            var visibleComps = new HashSet<int>();
            foreach (var s in segs) visibleComps.Add(s.Component);
            foreach (var s in splays) visibleComps.Add(s.Component);
            foreach (var p in points) visibleComps.Add(p.Component);
            LeadMarkers = _allLeads.Where(m => visibleComps.Contains(m.Component)).ToList();
            EquateMarkers = _allEquates.Where(m => EquateVisible(m, dim, visible, visibleComps)).ToList();
        }
        Segments = segs;
        Splays = ShowSplays ? splays : Array.Empty<SplaySegment>();
        StationPoints = points;

        int surveys = segs.Select(s => s.Survey).Distinct(StringComparer.Ordinal).Count();
        int files = segs.Select(s => s.File).Where(f => !string.IsNullOrEmpty(f))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count();

        if (segs.Count == 0)
        {
            Status = Tr.Get(Groups.Count > 1 ? "Live_NothingShown" : "Live_NoDrawableLegs");
            return;
        }

        Status = (_scene.IsElevation ? string.Format(Tr.Culture, Tr.Get("Live_StatusProfile"), _scene.Azimuth) : Tr.Get("Live_StatusPlan"))
                 + $" · {Tr.Plural("Count_Legs", segs.Count)} · {Tr.Plural("Count_Surveys", surveys)} · {Tr.Plural("Count_Files", files)}"
                 + (ShowSplays && splays.Count > 0 ? " · " + Tr.Plural("Count_Splays", splays.Count) : string.Empty)
                 + (Groups.Count > 1 ? " · " + string.Format(Tr.Get("Live_StatusGroups"), Groups.Count(g => g.IsVisible), Groups.Count) : string.Empty)
                 + (EquateMarkers.Count > 0 ? " · " + Tr.Plural("Count_Junctions", EquateMarkers.Count) : string.Empty)
                 + (LeadMarkers.Count > 0 ? " · " + Tr.Plural("Count_Leads", LeadMarkers.Count) : string.Empty)
                 + Tr.Get("Live_StatusPreviewOnly");
    }

    /// <summary>
    /// Rebuilds the visibility-group list for the active dimension (survey / file / component),
    /// computing each group's colour swatch and world extent. Preserves prior show/hide choices and
    /// defaults to "all visible" — except when grouping by component, where (as before) only the main
    /// piece shows so disconnected stacks stay hidden until enabled.
    /// </summary>
    private void BuildGroups()
    {
        var dim = GroupDimension;
        var acc = new Dictionary<string, GroupAcc>(StringComparer.Ordinal);

        void Add(string key, double x, double y, int weight)
        {
            if (!acc.TryGetValue(key, out var a)) acc[key] = a = new GroupAcc();
            a.Weight += weight;
            a.MinX = Math.Min(a.MinX, x); a.MaxX = Math.Max(a.MaxX, x);
            a.MinY = Math.Min(a.MinY, y); a.MaxY = Math.Max(a.MaxY, y);
            acc[key] = a;
        }

        foreach (var s in _allSegments)
        {
            var key = GroupKeyOf(s);
            Add(key, s.X1, s.Y1, 1);
            Add(key, s.X2, s.Y2, 0);
        }
        foreach (var s in _allSplays) Add(GroupKeyOf(s), s.X1, s.Y1, 0);
        foreach (var p in _allStationPoints) Add(GroupKeyOf(p), p.X, p.Y, 0);

        // Main group = the heaviest (most legs); used for the component default + "Only main".
        _mainGroupKey = acc.Count == 0 ? null
            : acc.OrderByDescending(kv => kv.Value.Weight).ThenBy(kv => kv.Key, StringComparer.Ordinal).First().Key;

        Groups.Clear();
        foreach (var (key, a) in acc.OrderByDescending(kv => kv.Value.Weight).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            bool dflt = dim != "component" || key == _mainGroupKey;
            bool visible = _visibilityByKey.TryGetValue(VisKey(key), out var stored) ? stored : dflt;
            _visibilityByKey[VisKey(key)] = visible;
            var swatch = new ImmutableSolidColorBrush(SketchColors.ForKey(key));
            Groups.Add(new GroupVisibility(key, GroupLabel(key, dim, a.Weight), dim, GroupInfo(key, dim), swatch,
                a.MinX, a.MinY, a.MaxX, a.MaxY, visible, OnGroupVisibilityChanged));
        }
        OnPropertyChanged(nameof(HasGroups));
    }

    private struct GroupAcc
    {
        public int Weight;
        public double MinX, MinY, MaxX, MaxY;
        public GroupAcc() { Weight = 0; MinX = MinY = double.MaxValue; MaxX = MaxY = double.MinValue; }
    }

    private string GroupLabel(string key, string dim, int legs)
    {
        string head = dim switch
        {
            "file"      => string.IsNullOrEmpty(key) ? "(no file)" : Path.GetFileName(key),
            "component" => key + (key == _mainGroupKey ? " · main" : string.Empty),
            _           => string.IsNullOrEmpty(key) ? "(root)" : key,
        };
        return legs > 0 ? $"{head}  ({legs})" : head;
    }

    /// <summary>The hover-info line for a group (computed with the scene).</summary>
    private string GroupInfo(string key, string dim) =>
        _scene.GroupInfo.TryGetValue(dim + "\0" + key, out var info) ? info : string.Empty;
    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }
}
