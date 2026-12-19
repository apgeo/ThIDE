// Phase 3 — content view-model for the Structural Geology dock tool.
//
// Drives the tab wizard (Detect → Measurements → Resulted Planes → Plot). Pulls the active file's
// (or whole project's) SemanticModel from IDocumentService, runs the pure Therion.Structural pipeline
// (detect → fit → declination), and exposes the raw measurements (with include checkboxes) + resulted
// planes as grid rows. Toggling a measurement's inclusion recomputes only its batch's plane, live.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Core;
using Therion.Semantics;
using Therion.Structural;
using Therion.Syntax;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class StructuralGeologyViewModel : ObservableObject
{
    private readonly IDocumentService? _documents;
    private readonly IWorkspaceSession? _session;
    private readonly IStructuralPlotAssetHost? _plotHost;
    private readonly IAppSettingsService? _settings;
    private readonly LivePreviewViewModel? _preview;

    private const int TabCount = 5;
    private const int PlotTab = 3;      // the 3D plot tab (pop-out-able)
    private const int NetTab = 4;       // the stereonet tab (pop-out-able)

    /// <summary>Per-plane colours shared by the 3D plot discs, the stereonet arcs and the inset
    /// (same hexes as the JS PALETTE previously hardcoded in structural.js).</summary>
    internal static readonly string[] PlanePalette =
    {
        "#4FC3F7", "#FF8A65", "#AED581", "#BA68C8", "#FFD54F", "#4DB6AC", "#F06292", "#9575CD",
        "#DCE775", "#64B5F6", "#FFB74D", "#81C784",
    };

    private bool _previewViewing;  // the Mainline Preview counts as a viewer of the analysis (see Gate)
    private bool _suspend;         // batch option changes during a programmatic reset / settings load
    private bool _bulk;            // suppress per-row recompute during a check-all / per-station toggle
    private bool _loaded;          // persisted state applied → persist subsequent changes
    private bool _plotReady;       // the three.js page reported {type:"ready"}
    private ImmutableArray<(Vec3 A, Vec3 B)> _caveLegs = ImmutableArray<(Vec3, Vec3)>.Empty;
    private ImmutableArray<(Vec3 A, Vec3 B)> _caveSplays = ImmutableArray<(Vec3, Vec3)>.Empty;
    private Avalonia.Threading.DispatcherTimer? _persistTimer;

    /// <summary>Per-grid column visibility (header → shown). Persisted; applied by the view on attach.</summary>
    public Dictionary<string, bool> MeasurementColumns { get; private set; } = new();
    public Dictionary<string, bool> PlaneColumns { get; private set; } = new();

    public StructuralGeologyViewModel() { }   // design-time

    public StructuralGeologyViewModel(
        IDocumentService documents,
        IWorkspaceSession? session = null,
        IStructuralPlotAssetHost? plotHost = null,
        IAppSettingsService? settings = null,
        ILanguageService? language = null,
        LivePreviewViewModel? preview = null)
    {
        _documents = documents;
        _session = session;
        _plotHost = plotHost;
        _settings = settings;
        _preview = preview;
        // Clicking a plane line in the Mainline Preview selects the matching resulted-planes row.
        if (_preview is not null)
        {
            _preview.StructuralPlaneActivated += (_, name) =>
                SelectedPlane = Planes.FirstOrDefault(p => p.Name == name) ?? SelectedPlane;
            // Lets the Mainline Preview panel host its own "Show Structure Planes" button.
            _preview.AttachStructural(this);
            _preview.Gate.ShownChanged += (_, _) => UpdatePreviewViewer();
        }
        // Every source event only marks the analysis stale: it re-runs while something shows its
        // results, else when something next does.
        if (_documents is not null) _documents.DocumentChanged += (_, _) => Gate.Request();
        // Re-run the analysis when the UI language changes so the status line and the localized row
        // labels (Kind, declination note, invalid-plane reason) re-render in the new language.
        if (language is not null) language.LanguageChanged += (_, _) => Gate.Request();
        if (_settings is not null)
        {
            _persistTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _persistTimer.Tick += (_, _) => { _persistTimer!.Stop(); WriteSettings(); };
        }
        LoadSettings();
    }

    /// <summary>Raised to navigate the editor to a measurement's source span (double-click).</summary>
    public event EventHandler<SourceSpan>? NavigateRequested;

    /// <summary>Raised with a JS snippet the plot View should run via InvokeScript (C#→JS).</summary>
    public event EventHandler<string>? PlotScriptRequested;

    // ---- wizard state ----------------------------------------------------------------------------

    [ObservableProperty] private int _selectedTab;

    [ObservableProperty] private bool _projectScope = true;     // default whole project (#8); false = active file
    [ObservableProperty] private bool _groupByStation = true;   // #10: group the measurements grid by station
    [ObservableProperty] private bool _showFullStationName;     // full survey.station vs. the station only

    // detection options (bound in the Detect tab)
    [ObservableProperty] private bool _useNameKeyword = true;
    [ObservableProperty] private string _nameKeywords = "geo";
    [ObservableProperty] private bool _matchComment;
    [ObservableProperty] private string _commentMarkers = "plane, geo";
    [ObservableProperty] private bool _matchStationFlag;
    [ObservableProperty] private string _stationFlags = "";
    [ObservableProperty] private GroupingMode _grouping = GroupingMode.ByFromStation;
    [ObservableProperty] private SplayPolicy _splays = SplayPolicy.Exclude;
    [ObservableProperty] private bool _includeOriginPoint;

    // declination (Phase 3a: None / Manual; survey-declared + WMM-auto wired in 3b)
    [ObservableProperty] private DeclinationSource _declinationSource = DeclinationSource.None;
    [ObservableProperty] private double _declinationDegrees;

    // 3D plot disc-size multiplier (planes are tiny vs. the cave; let the user inflate them).
    [ObservableProperty] private double _discScale = 1;
    public double[] DiscScales { get; } = { 1, 5, 10, 20, 50 };
    [ObservableProperty] private bool _whiteBackground;   // #4: white vs. dark plot background
    // 3D plot: show the splay (wall) shots, off by default; and optionally render them in a faded
    // colour blended toward the background so they read as subtle context on white or dark.
    [ObservableProperty] private bool _plotSplays;
    [ObservableProperty] private bool _fadedSplays;

    // Overlay the visible resulted planes on the Mainline Preview (push button in the planes grid).
    [ObservableProperty] private bool _showPlanesInPreview;

    // ---- stereonet (Wulff / Schmidt) options -------------------------------------------------
    [ObservableProperty] private StereonetProjection _netProjection = StereonetProjection.EqualAngle;
    [ObservableProperty] private bool _netShowPoles = true;         // poles to planes
    [ObservableProperty] private bool _netShowMeasurements;         // raw shot directions as points
    [ObservableProperty] private bool _netShowGrid = true;          // 10° graticule
    [ObservableProperty] private bool _netShowLabels = true;        // plane-name labels on the arcs
    [ObservableProperty] private bool _netWhiteBackground = true;   // classic paper look by default
    [ObservableProperty] private bool _netInPlot = true;            // camera-synced inset in the 3D plot

    /// <summary>The prepared, pre-projected stereonet scene the StereonetControl draws.</summary>
    [ObservableProperty] private StereonetPlotModel? _stereonetModel;

    public StereonetProjection[] NetProjections { get; } =
        { StereonetProjection.EqualAngle, StereonetProjection.EqualArea };

    // results
    public ObservableCollection<StructuralMeasurementRow> Measurements { get; } = new();
    public ObservableCollection<StructuralPlaneRow> Planes { get; } = new();
    [ObservableProperty] private StructuralPlaneRow? _selectedPlane;
    [ObservableProperty] private string _status = "Open a survey and press Detect.";

    // combo item sources
    public Array GroupingModes { get; } = Enum.GetValues(typeof(GroupingMode));
    public Array SplayPolicies { get; } = Enum.GetValues(typeof(SplayPolicy));
    public DeclinationSource[] DeclinationSources { get; } =
        { DeclinationSource.None, DeclinationSource.Manual, DeclinationSource.SurveyDeclared, DeclinationSource.WmmAuto };

    public bool DeclinationIsManual => DeclinationSource == DeclinationSource.Manual;

    // ---- option-change → re-run (immediate effect) -----------------------------------------------

    partial void OnProjectScopeChanged(bool value) => RerunAndPersist();
    partial void OnUseNameKeywordChanged(bool value) => RerunAndPersist();
    partial void OnNameKeywordsChanged(string value) => RerunAndPersist();
    partial void OnMatchCommentChanged(bool value) => RerunAndPersist();
    partial void OnCommentMarkersChanged(string value) => RerunAndPersist();
    partial void OnMatchStationFlagChanged(bool value) => RerunAndPersist();
    partial void OnStationFlagsChanged(string value) => RerunAndPersist();
    partial void OnGroupingChanged(GroupingMode value) => RerunAndPersist();
    partial void OnSplaysChanged(SplayPolicy value) => RerunAndPersist();
    partial void OnIncludeOriginPointChanged(bool value) => RerunAndPersist();
    partial void OnDeclinationSourceChanged(DeclinationSource value)
    {
        OnPropertyChanged(nameof(DeclinationIsManual));
        RerunAndPersist();
    }
    partial void OnDeclinationDegreesChanged(double value) => RerunAndPersist();

    private void RerunAndPersist()
    {
        if (!_suspend) Gate.Request();
        Persist();
    }

    private RefreshGate? _gate;
    /// <summary>
    /// Holds re-runs while nothing shows the results. The viewers are the Structural Geology panel,
    /// its popped-out plot and stereonet (their views report it) and the Mainline Preview while it is
    /// shown with the planes on: it draws them, so it must not keep stale ones.
    /// </summary>
    public RefreshGate Gate => _gate ??= RefreshGate.Computed<Analysis>(PrepareRerun, ApplyRerun).Named("StructuralGeology");

    private void UpdatePreviewViewer()
    {
        bool viewing = _preview is { Gate.IsShown: true } && ShowPlanesInPreview;
        if (viewing == _previewViewing) return;
        _previewViewing = viewing;
        Gate.SetShown(viewing);
    }

    [RelayCommand] private void Refresh() => Gate.RefreshNow();

    [RelayCommand]
    private void NavigateToSelectedPlane()
    {
        if (SelectedPlane is { } p) NavigateRequested?.Invoke(this, p.Span);
    }

    public void Navigate(SourceSpan span)
    {
        if (!span.IsEmpty) NavigateRequested?.Invoke(this, span);
    }

    /// <summary>
    /// Context-menu action: highlights <paramref name="plane"/>'s line in the Mainline Preview even
    /// if "Show in Mainline Map Preview" is currently off — turns that toggle on (activating it
    /// everywhere it's mirrored) and selects the plane, exactly as if the row had been clicked.
    /// </summary>
    public void HighlightInPreview(StructuralPlaneRow plane)
    {
        SelectedPlane = plane;
        ShowPlanesInPreview = true;
    }

    // ---- wizard tab navigation -------------------------------------------------------------------
    // The Plot and Stereonet tabs can each be popped out into their own panel (hiding the tab), so
    // Prev/Next walk to the nearest *visible* tab instead of just ±1.

    [RelayCommand(CanExecute = nameof(CanGoPrev))]
    private void GoPrev() { int t = Step(SelectedTab, -1); if (t >= 0) SelectedTab = t; }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void GoNext() { int t = Step(SelectedTab, +1); if (t >= 0) SelectedTab = t; }

    /// <summary>Public so the view can hide (not just disable) the buttons on the first/last tab (#6).</summary>
    public bool CanGoPrev => Step(SelectedTab, -1) >= 0;
    public bool CanGoNext => Step(SelectedTab, +1) >= 0;

    private bool TabVisible(int i) =>
        i >= 0 && i < TabCount && i switch
        {
            PlotTab => !PlotPoppedOut,
            NetTab => !StereonetPoppedOut,
            _ => true,
        };

    /// <summary>Nearest visible tab from <paramref name="from"/> in direction ±1, or −1.</summary>
    private int Step(int from, int dir)
    {
        for (int i = from + dir; i >= 0 && i < TabCount; i += dir)
            if (TabVisible(i)) return i;
        return -1;
    }

    /// <summary>True once the 3D Plot has been moved into its own dockable/floatable panel (in-memory
    /// only — like the Structural Geology panel itself, it doesn't auto-reopen across restarts).</summary>
    [ObservableProperty] private bool _plotPoppedOut;

    /// <summary>Same for the Stereonet tab.</summary>
    [ObservableProperty] private bool _stereonetPoppedOut;

    /// <summary>Raised when the user pops the 3D Plot out; the shell shows/activates its own panel.</summary>
    public event EventHandler? PlotPopOutRequested;

    /// <summary>Raised when the user pops the Stereonet out; the shell shows/activates its own panel.</summary>
    public event EventHandler? StereonetPopOutRequested;

    [RelayCommand]
    private void PopOutPlot()
    {
        PlotPoppedOut = true;
        PlotPopOutRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void PopOutStereonet()
    {
        StereonetPoppedOut = true;
        StereonetPopOutRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnPlotPoppedOutChanged(bool value)
    {
        if (value && SelectedTab == PlotTab) SelectedTab = Step(PlotTab, -1);
        RefreshNav();
    }

    partial void OnStereonetPoppedOutChanged(bool value)
    {
        if (value && SelectedTab == NetTab) SelectedTab = Step(NetTab, -1);
        RefreshNav();
    }

    private void RefreshNav()
    {
        OnPropertyChanged(nameof(CanGoPrev));
        OnPropertyChanged(nameof(CanGoNext));
        GoPrevCommand.NotifyCanExecuteChanged();
        GoNextCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedTabChanged(int value)
    {
        RefreshNav();
        Persist();
    }

    partial void OnDiscScaleChanged(double value) { PushPlot(); Persist(); }
    partial void OnWhiteBackgroundChanged(bool value) { PushBackground(); Persist(); }
    partial void OnPlotSplaysChanged(bool value) { PushPlot(); Persist(); }
    partial void OnFadedSplaysChanged(bool value) { PushPlot(); Persist(); }
    partial void OnShowPlanesInPreviewChanged(bool value) { PushPreview(); Persist(); UpdatePreviewViewer(); }

    // Stereonet options: rebuild the 2D net; the inset toggle re-pushes the 3D plot too.
    partial void OnNetProjectionChanged(StereonetProjection value) { RebuildStereonet(); Persist(); }
    partial void OnNetShowPolesChanged(bool value) { RebuildStereonet(); Persist(); }
    partial void OnNetShowMeasurementsChanged(bool value) { RebuildStereonet(); Persist(); }
    partial void OnNetShowGridChanged(bool value) { RebuildStereonet(); Persist(); }
    partial void OnNetShowLabelsChanged(bool value) { RebuildStereonet(); Persist(); }
    partial void OnNetWhiteBackgroundChanged(bool value) { RebuildStereonet(); Persist(); }
    partial void OnNetInPlotChanged(bool value) { PushPlot(); Persist(); }
    // Selection sync: highlight the selected plane's line in the Mainline Preview overlay, and its
    // disc in the 3D plot, no matter which of the three views (grid / preview / plot) picked it.
    partial void OnSelectedPlaneChanged(StructuralPlaneRow? value) { PushPreview(); PushPlot(); }

    /// <summary>Raised when group-by-station toggles so the view can rebuild the grid's grouped view.</summary>
    public event EventHandler? GroupingChanged;
    partial void OnGroupByStationChanged(bool value) { GroupingChanged?.Invoke(this, EventArgs.Empty); Persist(); }

    // Toggling full/short station names just re-reads the From/To columns (no re-fit); like the .th editor.
    partial void OnShowFullStationNameChanged(bool value)
    {
        foreach (var r in Measurements) r.RefreshStationNames();
        Persist();
    }

    // ---- bulk selection (check all / none / invert, and per-station toggles) ----------------------

    [RelayCommand] private void CheckAll() => SetAll(_ => true);
    [RelayCommand] private void CheckNone() => SetAll(_ => false);
    [RelayCommand] private void InvertSelection() => SetAll(r => !r.Include);

    private void SetAll(Func<StructuralMeasurementRow, bool> select)
    {
        _bulk = true;
        foreach (var r in Measurements) if (!r.IsOrigin) r.Include = select(r);
        _bulk = false;
        RecomputeAll();
    }

    // ---- plane visibility in the 3D plot (Resulted-planes grid checkboxes) ------------------------

    [RelayCommand] private void ShowAllPlanes() => SetAllPlanesVisible(_ => true);
    [RelayCommand] private void HideAllPlanes() => SetAllPlanesVisible(_ => false);
    [RelayCommand] private void InvertPlaneVisibility() => SetAllPlanesVisible(p => !p.Visible);

    private void SetAllPlanesVisible(Func<StructuralPlaneRow, bool> select)
    {
        _bulk = true;
        foreach (var p in Planes) p.Visible = select(p);
        _bulk = false;
        PushPlot();
        PushPreview();
    }

    /// <summary>A single plane's "Visible" checkbox toggled — re-push the plot (unless in a bulk op).</summary>
    public void OnPlaneVisibilityChanged()
    {
        if (_bulk) return;
        PushPlot();
        PushPreview();
    }

    /// <summary>Predefined plane-type suggestions (localized); custom values are also allowed.</summary>
    public static IReadOnlyList<string> PlaneTypeSuggestions => new[]
    {
        ThIDE.Resources.Tr.Get("Struct_Type_Fault"),
        ThIDE.Resources.Tr.Get("Struct_Type_Bedding"),
        ThIDE.Resources.Tr.Get("Struct_Type_Joint"),
    };

    /// <summary>A plane's Type cell was edited — recolour its Mainline Preview line.</summary>
    public void OnPlaneTypeChanged() { if (!_bulk) PushPreview(); }

    /// <summary>
    /// Check/uncheck every real measurement of one station (its plane batch) in one go. The synthetic
    /// origin point is left alone — it stays governed by the Detect-tab "include origin" option, so the
    /// master toggle never silently pulls the origin into the fit.
    /// </summary>
    public void SetAllInPlane(StructuralPlaneRow plane, bool include)
    {
        _bulk = true;
        foreach (var r in plane.Rows) if (!r.IsOrigin) r.Include = include;
        _bulk = false;
        RecomputePlane(plane);
        PushPlot();
        PushPreview();
    }

    /// <summary>Recompute one batch's plane after the user toggled a single measurement's inclusion.</summary>
    public void RecomputeBatch(StructuralPlaneRow row)
    {
        if (_bulk) return;   // a bulk op recomputes once at the end
        RecomputePlane(row);
        PushPlot();
        PushPreview();
    }

    private void RecomputePlane(StructuralPlaneRow row)
    {
        var included = row.Rows.Where(r => r.Include).Select(r => r.Measurement).ToList();
        row.UpdatePlane(StructuralAnalysis.Recompute(row.Batch, included, row.Delta));
        row.RefreshIncludeAll();
    }

    private void RecomputeAll()
    {
        foreach (var p in Planes) RecomputePlane(p);
        PushPlot();
        PushPreview();
    }

    // ---- analysis --------------------------------------------------------------------------------

    /// <summary>The detection and declination of one scope, computed on a pool thread; null: no data.</summary>
    private sealed record Analysis(AnalysisResult? Result);

    // Captures the snapshot and the options on the UI thread; the analysis runs on a pool thread.
    private Func<System.Threading.CancellationToken, Analysis> PrepareRerun()
    {
        var workspace = _documents?.Workspace;
        var current = _documents?.CurrentSemantics;
        bool hasDocuments = _documents is not null, projectScope = ProjectScope;
        var detection = BuildDetectionOptions();
        var source = DeclinationSource;
        double degrees = DeclinationDegrees;
        return ct =>
        {
            var model = hasDocuments ? BuildScopedModel(projectScope, workspace, current) : null;
            if (model is null || model.Shots.IsDefaultOrEmpty) return new Analysis(null);
            ct.ThrowIfCancellationRequested();
            var options = new StructuralOptions
            {
                Detection = detection,
                Declination = new DeclinationOptions { Source = source, ManualDegrees = degrees },
                DeclinationInputs = ComputeDeclinationInputs(model, source),
                BatchDeclinationInputs = BatchDeclinationInputs(model, source, projectScope ? workspace?.PerFile : null),
            };
            return new Analysis(StructuralAnalysis.Analyze(model, options));
        };
    }

    private void ApplyRerun(Analysis analysis)
    {
        // Re-runs come from every document event (tab switch, re-parse) as well as option changes;
        // keep the user's per-row choices across the rebuild instead of resetting them to defaults.
        var kept = CaptureRowState();
        Measurements.Clear();
        Planes.Clear();
        SelectedPlane = null;

        if (analysis.Result is not { } result)
        {
            Status = ThIDE.Resources.Tr.Get("Struct_StatusNoData");
            PushPreview();   // clear any stale overlay lines
            PushPlot();      // …and the stale 3D plot / stereonet
            return;
        }

        _caveLegs = result.CaveLegs;
        _caveSplays = result.CaveSplays;

        _bulk = true;   // restoring kept state must not recompute / push per row
        for (int i = 0; i < result.Batches.Length; i++)
        {
            var planeRow = new StructuralPlaneRow(this, result.Batches[i], result.Planes[i])
            {
                ColorHex = PlanePalette[i % PlanePalette.Length],
                Delta = result.BatchDeclinations[i].Delta,
            };
            if (kept.Planes.TryGetValue(planeRow.Batch.Key, out var ps))
            {
                planeRow.Visible = ps.Visible;
                planeRow.Type = ps.Type;
            }
            foreach (var (m, key) in MeasurementKeys(result.Batches[i]))
            {
                var row = new StructuralMeasurementRow(this, planeRow, m);
                if (key is { } k && kept.Includes.TryGetValue(k, out var include)) row.Include = include;
                planeRow.Rows.Add(row);
                Measurements.Add(row);
            }
            // Rows default to all-checked (except the opt-in origin), so the initial plane must be
            // refit from that state rather than the core's splay-aware DefaultIncluded() result.
            RecomputePlane(planeRow);
            Planes.Add(planeRow);
        }
        _bulk = false;

        var deltaText = DeltaText(result.BatchDeclinations.IsDefaultOrEmpty
            ? [result.Declination.Delta]
            : result.BatchDeclinations.Select(d => d.Delta));
        var declNote = result.Declination.Effective switch
        {
            DeclinationSource.Manual => string.Format(ThIDE.Resources.Tr.Get("Struct_DeclManual"), deltaText),
            DeclinationSource.SurveyDeclared => string.Format(ThIDE.Resources.Tr.Get("Struct_DeclSurvey"), deltaText),
            DeclinationSource.WmmAuto => string.Format(ThIDE.Resources.Tr.Get("Struct_DeclWmm"), deltaText),
            _ => result.Declination.Note is { } n ? $" · {n}" : "",
        };
        Status = string.Format(ThIDE.Resources.Tr.Get("Struct_StatusFmt"),
            ThIDE.Resources.Tr.Plural("Count_Planes", Planes.Count),
            ThIDE.Resources.Tr.Plural("Count_Measurements", Measurements.Count(m => !m.IsOrigin)), declNote);
        PushPlot();
        PushPreview();
    }

    /// <summary>Identifies a measurement row across re-runs: its batch, its shot's stations and the
    /// occurrence of that shot within the batch (a station pair can be measured more than once).
    /// Source spans are not used because typing above the shot shifts them on every re-parse.</summary>
    private readonly record struct MeasurementKey(string Batch, QualifiedName From, QualifiedName To, int Occurrence);

    private readonly record struct PlaneState(bool Visible, string Type);

    /// <summary>The user's per-row choices (inclusion, plane visibility and type) before a rebuild.</summary>
    private (Dictionary<MeasurementKey, bool> Includes, Dictionary<string, PlaneState> Planes) CaptureRowState()
    {
        var includes = new Dictionary<MeasurementKey, bool>();
        var planes = new Dictionary<string, PlaneState>(StringComparer.Ordinal);
        foreach (var p in Planes)
        {
            planes[p.Batch.Key] = new PlaneState(p.Visible, p.Type);
            // Rows were built in the batch's measurement order (see Rerun).
            foreach (var (row, (_, key)) in p.Rows.Zip(MeasurementKeys(p.Batch)))
                if (key is { } k) includes[k] = row.Include;
        }
        return (includes, planes);
    }

    /// <summary>Each measurement of a batch with its <see cref="MeasurementKey"/>; the synthetic origin
    /// gets none, so it keeps following the Detect-tab "include origin" option.</summary>
    private static IEnumerable<(StructuralMeasurement M, MeasurementKey? Key)> MeasurementKeys(StructuralBatch batch)
    {
        var seen = new Dictionary<(QualifiedName, QualifiedName), int>();
        foreach (var m in batch.Measurements)
        {
            if (m.IsOrigin) { yield return (m, null); continue; }
            seen.TryGetValue((m.From, m.To), out var n);
            seen[(m.From, m.To)] = n + 1;
            yield return (m, new MeasurementKey(batch.Key, m.From, m.To, n));
        }
    }

    // ---- Mainline Preview overlay (planes as strike / apparent-dip lines) -------------------------

    /// <summary>
    /// Pushes the visible, valid resulted planes to the Mainline Preview as overlay lines — or
    /// clears them when the push button is off. Each plane is anchored at its batch's from-station;
    /// the label carries the grid's strike/dip values, and the grid-selected row rides along so the
    /// preview can highlight its line.
    /// </summary>
    private void PushPreview()
    {
        if (_preview is null) return;
        if (!ShowPlanesInPreview)
        {
            _preview.SetStructuralPlanes(Array.Empty<StructuralPlaneOverlay>());
            return;
        }
        var list = new List<StructuralPlaneOverlay>(Planes.Count);
        foreach (var row in Planes)
        {
            if (!row.Plane.IsValid || !row.Visible) continue;
            if (row.Rows.FirstOrDefault(r => !r.IsOrigin)?.Measurement.From is not { } anchor) continue;
            list.Add(new StructuralPlaneOverlay(
                row.Name,
                $"{row.Plane.Strike:0}/{row.Plane.Dip:0}°",
                row.Plane.Strike, row.Plane.Dip, row.Plane.DeclinationApplied,
                anchor, ReferenceEquals(row, SelectedPlane), row.Type));
        }
        _preview.SetStructuralPlanes(list);
    }

    // ---- 3D plot (three.js in a NativeWebView) ---------------------------------------------------

    public bool IsPlotAvailable => _plotHost?.IsAvailable ?? false;

    /// <summary>Called by the plot View when it creates the web control; returns the URL or null.</summary>
    public string? EnsurePlotStarted()
    {
        if (_plotHost is null || !_plotHost.IsAvailable) return null;
        return _plotHost.TryStart() ? _plotHost.ViewerUrl : null;
    }

    /// <summary>JS→C# bridge: the page is ready, or a plane disc was clicked.</summary>
    public void OnPlotMessage(string? json)
    {
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "ready":
                    _plotReady = true;
                    PushBackground();
                    PushPlot();
                    break;
                case "pick":
                    var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (name is not null)
                        SelectedPlane = Planes.FirstOrDefault(p => p.Name == name) ?? SelectedPlane;
                    break;
                case "image":
                    var data = doc.RootElement.TryGetProperty("data", out var d) ? d.GetString() : null;
                    if (!string.IsNullOrEmpty(data)) PlotImageReady?.Invoke(this, data!);
                    break;
            }
        }
        catch { /* ignore malformed bridge messages */ }
    }

    /// <summary>Raised with a PNG data-URL the view should save (image export, #5).</summary>
    public event EventHandler<string>? PlotImageReady;

    [RelayCommand] private void ExportPlotImage() => PlotScriptRequested?.Invoke(this, "stExport()");

    private void PushBackground()
    {
        if (_plotReady) PlotScriptRequested?.Invoke(this, $"stSetBackground('{(WhiteBackground ? "#ffffff" : "#1e1e1e")}')");
    }

    private void PushPlot()
    {
        // The 2D stereonet rides on the same triggers as the 3D plot but has no WebView gate.
        RebuildStereonet();
        if (!_plotReady) return;
        PlotScriptRequested?.Invoke(this, $"stRender({BuildPlotJson()})");
    }

    // ---- stereonet (Wulff / Schmidt) ---------------------------------------------------------

    /// <summary>Selects the plane row picked in the stereonet (arc/pole click) — same sync as the
    /// 3D plot's pick message.</summary>
    public void SelectPlaneByName(string name) =>
        SelectedPlane = Planes.FirstOrDefault(p => p.Name == name) ?? SelectedPlane;

    private static readonly Dictionary<StereonetProjection, StereonetGraticule> GraticuleCache = new();

    private static StereonetGraticule CachedGraticule(StereonetProjection p)
    {
        lock (GraticuleCache)
        {
            if (!GraticuleCache.TryGetValue(p, out var g)) GraticuleCache[p] = g = Stereonet.Graticule(p);
            return g;
        }
    }

    /// <summary>
    /// Rebuilds the immutable stereonet scene from the visible, valid planes. The 2D net plots the
    /// declination-applied strike/dip (true north when a declination source is active — same values
    /// as the grid columns); raw measurements get the same δ added to their azimuths.
    /// </summary>
    private void RebuildStereonet()
    {
        var proj = NetProjection;
        var arcs = ImmutableArray.CreateBuilder<StereonetArc>();
        var poles = ImmutableArray.CreateBuilder<StereonetMark>();
        var meas = ImmutableArray.CreateBuilder<StereonetMark>();

        foreach (var row in Planes)
        {
            if (!row.Plane.IsValid || !row.Visible) continue;
            var color = Avalonia.Media.Color.Parse(row.ColorHex);
            bool selected = ReferenceEquals(row, SelectedPlane);

            arcs.Add(new StereonetArc(row.Name, $"{row.Plane.Strike:0}/{row.Plane.Dip:0}°",
                Stereonet.GreatCircle(row.Plane.Strike, row.Plane.Dip, proj), color, selected));

            if (NetShowPoles)
            {
                var (t, p) = Stereonet.PoleOfPlane(row.Plane.Strike, row.Plane.Dip);
                poles.Add(new StereonetMark(row.Name, Stereonet.ProjectLine(t, p, proj), color, selected));
            }

            if (NetShowMeasurements)
                foreach (var mr in row.Rows)
                    if (mr.Include && !mr.IsOrigin &&
                        mr.Measurement.Compass is { } compass && mr.Measurement.Clino is { } clino)
                    {
                        var (t, p) = Stereonet.ShotToLine(compass, clino, row.Delta);
                        meas.Add(new StereonetMark(row.Name, Stereonet.ProjectLine(t, p, proj), color, selected));
                    }
        }

        StereonetModel = new StereonetPlotModel(proj, NetShowGrid ? CachedGraticule(proj) : null,
            arcs.ToImmutable(), poles.ToImmutable(), meas.ToImmutable(), NetShowLabels, NetWhiteBackground);
    }

    /// <summary>Flattens world-space segments to the [x,y,z, x,y,z, …] array three.js draws as LineSegments.</summary>
    private static double[] FlattenSegments(ImmutableArray<(Vec3 A, Vec3 B)> segs)
    {
        var arr = new double[segs.Length * 6];
        for (int i = 0; i < segs.Length; i++)
        {
            var (a, b) = segs[i];
            int o = i * 6;
            arr[o] = a.E; arr[o + 1] = a.N; arr[o + 2] = a.Z;
            arr[o + 3] = b.E; arr[o + 4] = b.N; arr[o + 5] = b.Z;
        }
        return arr;
    }

    private string BuildPlotJson()
    {
        var legs = FlattenSegments(_caveLegs);
        // Splays only travel to the plot when the toggle is on; the fade flag lets the JS blend their
        // colour toward the current background so they stay subtle.
        var splays = PlotSplays ? FlattenSegments(_caveSplays) : System.Array.Empty<double>();

        var planes = new List<PlotPlaneDto>(Planes.Count);
        var netArcs = new List<NetArcDto>(Planes.Count);
        foreach (var row in Planes)
        {
            var plane = row.Plane;
            if (!plane.IsValid || !row.Visible) continue;   // hidden planes are dropped from the plot
            planes.Add(new PlotPlaneDto(
                row.Name,
                new[] { plane.Centroid.E, plane.Centroid.N, plane.Centroid.Z },
                new[] { plane.Normal.E, plane.Normal.N, plane.Normal.Z },
                DiscRadius(row, plane.Centroid) * DiscScale,
                true,
                ReferenceEquals(row, SelectedPlane),
                row.ColorHex));

            // Inset stereonet arcs use the raw fitted normal — the same (survey) frame as the cave
            // lines the inset rotates with, unlike the 2D net's declination-applied azimuths.
            if (NetInPlot)
            {
                var arc3 = Stereonet.GreatCircle3D(plane.Normal, stepDeg: 6);
                var pts = new double[arc3.Length * 3];
                for (int i = 0; i < arc3.Length; i++)
                {
                    pts[i * 3] = arc3[i].E; pts[i * 3 + 1] = arc3[i].N; pts[i * 3 + 2] = arc3[i].Z;
                }
                var pole = (-1.0 * plane.Normal).Normalized();   // downward normal = lower-hemisphere pole
                netArcs.Add(new NetArcDto(row.Name, row.ColorHex, ReferenceEquals(row, SelectedPlane),
                    pts, new[] { pole.E, pole.N, pole.Z }));
            }
        }

        return JsonSerializer.Serialize(
            new PlotDto(legs, splays, FadedSplays, planes.ToArray(), NetInPlot, netArcs.ToArray()),
            PlotJsonOptions);
    }

    // Disc radius = farthest included point from the fitted centroid (in the fit frame).
    private static double DiscRadius(StructuralPlaneRow row, Vec3 centroid)
    {
        double max = 0;
        var inc = row.Rows.Where(r => r.Include).Select(r => r.Measurement).ToList();
        bool world = inc.Count > 0 && inc.All(m => m.World is not null);
        foreach (var m in inc)
        {
            var p = world ? m.World!.Value : m.Local;
            max = Math.Max(max, (p - centroid).Length);
        }
        return max > 1e-6 ? max : 1.0;
    }

    private static readonly JsonSerializerOptions PlotJsonOptions =
        new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record PlotPlaneDto(string Name, double[] Centroid, double[] Normal, double Radius, bool Valid, bool Selected, string Color);
    private sealed record NetArcDto(string Name, string Color, bool Selected, double[] Pts, double[] Pole);
    private sealed record PlotDto(double[] Legs, double[] Splays, bool SplayFade, PlotPlaneDto[] Planes, bool NetShow, NetArcDto[] Net);

    // ---- tabular export (CSV / formatted copy) ---------------------------------------------------

    /// <summary>Column headers + string rows for the measurements grid (respects the name-length toggle).</summary>
    public (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows) MeasurementsTable()
    {
        var headers = new[] { "Plane", "Kind", "From", "To", "Length", "Azimuth", "Clino", "Include", "Comment", "File", "Line" };
        var rows = Measurements.Select(r => (IReadOnlyList<string>)new[]
        {
            r.Plane, r.Kind, r.From, r.To, r.Length, r.Compass, r.Clino,
            r.Include ? "yes" : "no", r.Comment, r.File, r.Line.ToString(),
        }).ToList();
        return (headers, rows);
    }

    /// <summary>Column headers + string rows for the resulted-planes grid.</summary>
    public (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows) PlanesTable()
    {
        var headers = new[] { "Plane", "Type", "Dip °", "Strike °", "Dip dir °", "North ref", "Points", "RMS", "Visible", "File", "Line" };
        var rows = Planes.Select(p => (IReadOnlyList<string>)new[]
        {
            p.Name, p.Type, p.Dip, p.Strike, p.DipDirection, p.Declination, p.Points, p.Quality,
            p.Visible ? "yes" : "no", p.File, p.Line.ToString(),
        }).ToList();
        return (headers, rows);
    }

    // ---- persistence (#2/#9: all tab settings + column visibility) -------------------------------

    private void LoadSettings()
    {
        var json = _settings?.Current.StructuralGeologySettings;
        if (string.IsNullOrEmpty(json)) { _loaded = true; return; }
        try
        {
            if (JsonSerializer.Deserialize<PanelState>(json) is { } s)
            {
                _suspend = true;
                ProjectScope = s.ProjectScope;
                GroupByStation = s.GroupByStation;
                ShowFullStationName = s.ShowFullStationName;
                UseNameKeyword = s.UseNameKeyword;
                NameKeywords = s.NameKeywords ?? NameKeywords;
                MatchComment = s.MatchComment;
                CommentMarkers = s.CommentMarkers ?? CommentMarkers;
                MatchStationFlag = s.MatchStationFlag;
                StationFlags = s.StationFlags ?? StationFlags;
                Grouping = s.Grouping;
                Splays = s.Splays;
                IncludeOriginPoint = s.IncludeOriginPoint;
                DeclinationSource = s.DeclinationSource;
                DeclinationDegrees = s.DeclinationDegrees;
                DiscScale = s.DiscScale <= 0 ? 1 : s.DiscScale;
                WhiteBackground = s.WhiteBackground;
                PlotSplays = s.PlotSplays;
                FadedSplays = s.FadedSplays;
                ShowPlanesInPreview = s.ShowPlanesInPreview;
                NetProjection = s.NetProjection;
                NetShowPoles = s.NetShowPoles;
                NetShowMeasurements = s.NetShowMeasurements;
                NetShowGrid = s.NetShowGrid;
                NetShowLabels = s.NetShowLabels;
                NetWhiteBackground = s.NetWhiteBackground;
                NetInPlot = s.NetInPlot;
                SelectedTab = Math.Clamp(s.SelectedTab, 0, TabCount - 1);
                if (s.MeasColumns is { } mc) MeasurementColumns = mc;
                if (s.PlaneColumns is { } pc) PlaneColumns = pc;
                _suspend = false;
            }
        }
        catch { _suspend = false; }
        _loaded = true;
    }

    /// <summary>Debounced persist; the view also calls this after toggling a column's visibility.</summary>
    public void Persist()
    {
        if (!_loaded || _settings is null) return;
        _persistTimer?.Stop();
        _persistTimer?.Start();
    }

    private void WriteSettings()
    {
        if (_settings is null) return;
        var state = new PanelState(
            ProjectScope, GroupByStation, UseNameKeyword, NameKeywords, MatchComment, CommentMarkers,
            MatchStationFlag, StationFlags, Grouping, Splays, IncludeOriginPoint, DeclinationSource,
            DeclinationDegrees, DiscScale, WhiteBackground, SelectedTab, MeasurementColumns, PlaneColumns,
            ShowFullStationName, ShowPlanesInPreview, PlotSplays, FadedSplays,
            NetProjection, NetShowPoles, NetShowMeasurements, NetShowGrid, NetShowLabels,
            NetWhiteBackground, NetInPlot);
        try { _settings.Update(st => st with { StructuralGeologySettings = JsonSerializer.Serialize(state) }); }
        catch { /* best-effort persistence */ }
    }

    private sealed record PanelState(
        bool ProjectScope, bool GroupByStation, bool UseNameKeyword, string NameKeywords, bool MatchComment,
        string CommentMarkers, bool MatchStationFlag, string StationFlags, GroupingMode Grouping, SplayPolicy Splays,
        bool IncludeOriginPoint, DeclinationSource DeclinationSource, double DeclinationDegrees, double DiscScale,
        bool WhiteBackground, int SelectedTab, Dictionary<string, bool> MeasColumns, Dictionary<string, bool> PlaneColumns,
        bool ShowFullStationName = false, bool ShowPlanesInPreview = false,
        bool PlotSplays = false, bool FadedSplays = false,
        StereonetProjection NetProjection = StereonetProjection.EqualAngle, bool NetShowPoles = true,
        bool NetShowMeasurements = false, bool NetShowGrid = true, bool NetShowLabels = true,
        bool NetWhiteBackground = true, bool NetInPlot = true);

    private DetectionOptions BuildDetectionOptions() => new()
    {
        NameKeywords = UseNameKeyword ? SplitTokens(NameKeywords) : ImmutableArray<string>.Empty,
        MatchComment = MatchComment,
        CommentMarkers = SplitTokens(CommentMarkers),
        MatchStationFlag = MatchStationFlag,
        StationFlags = SplitTokens(StationFlags),
        Splays = Splays,
        Grouping = Grouping,
        IncludeOriginPoint = IncludeOriginPoint,
    };

    private static ImmutableArray<string> SplitTokens(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? ImmutableArray<string>.Empty
            : text.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                  .ToImmutableArray();

    /// <summary>The SemanticModel to analyse: the active file, or a merged whole-project model. Pure.</summary>
    private static SemanticModel? BuildScopedModel(bool projectScope, WorkspaceSemanticModel? ws, SemanticModel? current)
    {
        if (!projectScope) return current;
        if (ws is null || ws.PerFile.Count == 0) return current;

        var models = ws.PerFile.Values.ToList();
        var shots = models.SelectMany(m => m.Shots).ToImmutableArray();
        var stations = models
            .SelectMany(m => (IEnumerable<KeyValuePair<QualifiedName, StationSymbol>>)m.Stations)
            .GroupBy(kv => kv.Key)
            .ToFrozenDictionary(g => g.Key, g => g.First().Value);
        // Surveys carry the dates the WMM-auto declination is evaluated at.
        var surveys = models
            .SelectMany(m => (IEnumerable<KeyValuePair<QualifiedName, SurveySymbol>>)m.Surveys)
            .GroupBy(kv => kv.Key)
            .ToFrozenDictionary(g => g.Key, g => g.First().Value);
        var equates = LivePreviewScene.BuildEquateGraph(models);
        return new SemanticModel(
            stations,
            surveys,
            shots,
            equates,
            ImmutableArray<Diagnostic>.Empty)
        {
            Declination = models.Select(m => m.Declination).FirstOrDefault(d => d is not null),
        };
    }

    // ---- declination inputs (Phase 3b: WMM-auto from the fix point + survey date) ----------------

    /// <summary>"+2.0", or "+2.0 … +5.0" when the batches were corrected by different amounts.</summary>
    private static string DeltaText(IEnumerable<double> deltas)
    {
        var list = deltas.ToList();
        static string F(double d) => d.ToString("+0.0;-0.0", System.Globalization.CultureInfo.CurrentCulture);
        if (list.Count == 0) return F(0);
        double min = list.Min(), max = list.Max();
        return F(min) == F(max) ? F(min) : F(min) + " … " + F(max);
    }

    /// <summary>The inputs for the whole scope: the summary in the status line, and the fallback.</summary>
    private static DeclinationInputs ComputeDeclinationInputs(SemanticModel model, DeclinationSource source)
    {
        if (source == DeclinationSource.SurveyDeclared)
            return new DeclinationInputs(SurveyDeclaredDegrees: model.Declination);
        if (source != DeclinationSource.WmmAuto) return default;
        return WmmInputs(model, ScopeYear(model));
    }

    /// <summary>
    /// Per batch: the declination declared in the batch's own file, and WMM at the date of the batch's
    /// own survey. One file's declination or one survey's date applied to the whole project would
    /// correct every other file's planes by the wrong amount. Null when every batch shares the inputs.
    /// </summary>
    private static Func<StructuralBatch, DeclinationInputs>? BatchDeclinationInputs(SemanticModel model,
        DeclinationSource source, IReadOnlyDictionary<string, SemanticModel>? perFile)
    {
        if (source == DeclinationSource.SurveyDeclared)
        {
            if (perFile is null || perFile.Count == 0) return null;
            return batch => new DeclinationInputs(SurveyDeclaredDegrees:
                batch.SourceFile is { } file && perFile.TryGetValue(file, out var fileModel)
                    ? fileModel.Declination
                    : model.Declination);
        }

        if (source != DeclinationSource.WmmAuto) return null;
        if (WmmField(model) is not { } field) return null;   // the scope-wide inputs carry the reason
        double scopeYear = ScopeYear(model);
        var byYear = new Dictionary<double, DeclinationInputs>();
        return batch =>
        {
            double year = BatchStation(batch) is { } station
                ? SurveyDates.DecimalYearOf(model, station) ?? scopeYear
                : scopeYear;
            if (!byYear.TryGetValue(year, out var inputs))
                byYear[year] = inputs = field.At(year);
            return inputs;
        };
    }

    private static QualifiedName? BatchStation(StructuralBatch batch)
    {
        foreach (var m in batch.Measurements)
            if (m.Shot is not null) return m.From;
        return null;
    }

    private static DeclinationInputs WmmInputs(SemanticModel model, double year) =>
        WmmField(model) is { } field ? field.At(year) : new DeclinationInputs(WmmNote: WmmProblem(model));

    /// <summary>The magnetic model at the scope's fix point, or null when one of the two is missing.</summary>
    private static WmmAtFix? WmmField(SemanticModel model)
    {
        if (FirstFix(model) is not { } fix) return null;
        if (!CoordinateTransform.TryToWgs84(fix.Cs, fix.FixX!.Value, fix.FixY!.Value, out var ll)) return null;
        return GeoMagneticModelLoader.TryLoadDefault() is { } geo ? new WmmAtFix(geo, ll.Lat, ll.Lon) : null;
    }

    private static string WmmProblem(SemanticModel model)
    {
        if (FirstFix(model) is not { } fix) return "WMM: no fix point in scope";
        if (!CoordinateTransform.TryToWgs84(fix.Cs, fix.FixX!.Value, fix.FixY!.Value, out _))
            return $"WMM: can't convert fix cs '{fix.Cs ?? "?"}' to lat/lon";
        return string.Format(ThIDE.Resources.Tr.Get("Struct_WmmNoModel"), UserDataFolder.FullPath);
    }

    private static StationSymbol? FirstFix(SemanticModel model)
    {
        foreach (var s in model.Stations.Values)
            if (s.FixX is not null && s.FixY is not null) return s;
        return null;
    }

    private sealed record WmmAtFix(GeoMagneticModel Geo, double Lat, double Lon)
    {
        public DeclinationInputs At(double year) => new(
            WmmAutoDegrees: Geo.Declination(Lat, Lon, 0, year),
            WmmNote: $"WMM {Geo.Name} · {Lat:0.0},{Lon:0.0} · {year:0.0}");
    }

    /// <summary>The first survey date found in scope, else today.</summary>
    private static double ScopeYear(SemanticModel model)
    {
        if (SurveyDates.FirstDecimalYear(model) is { } y) return y;
        var now = System.DateTime.UtcNow;
        return now.Year + (now.DayOfYear - 1) / 365.0;
    }
}

/// <summary>A row in the raw-measurements grid; its <see cref="Include"/> drives the live re-fit.</summary>
public sealed partial class StructuralMeasurementRow : ObservableObject
{
    private readonly StructuralGeologyViewModel _owner;
    public StructuralPlaneRow PlaneRow { get; }
    public StructuralMeasurement Measurement { get; }

    [ObservableProperty] private bool _include;

    public StructuralMeasurementRow(StructuralGeologyViewModel owner, StructuralPlaneRow planeRow, StructuralMeasurement m)
    {
        _owner = owner;
        PlaneRow = planeRow;
        Measurement = m;
        // Default: every real measurement (leg/splay) checked; the synthetic origin point stays opt-in.
        _include = m.IsOrigin ? m.IncludedByDefault : true;
    }

    partial void OnIncludeChanged(bool value) => _owner.RecomputeBatch(PlaneRow);

    public string Plane => PlaneRow.Name;
    public string From => Measurement.IsOrigin ? "⟨origin⟩" : StationName(Measurement.From);
    public string To => Measurement.IsOrigin ? "" : StationName(Measurement.To);
    // Full "survey.station" vs. the bare station name, matching the .th editor's measurements toggle.
    private string StationName(QualifiedName n) => _owner.ShowFullStationName ? n.ToString() : n.Last;
    public string Length => Measurement.Length?.ToString("0.##") ?? "";
    public string Compass => Measurement.Compass?.ToString("0.#") ?? "";
    public string Clino => Measurement.Clino?.ToString("0.#") ?? "";
    public string Kind => Measurement.IsOrigin ? ThIDE.Resources.Tr.Get("Struct_KindOrigin")
        : Measurement.IsSplay ? ThIDE.Resources.Tr.Get("Struct_KindSplay")
        : ThIDE.Resources.Tr.Get("Struct_KindLeg");
    public bool IsOrigin => Measurement.IsOrigin;
    public string Comment => Measurement.Comment ?? "";
    /// <summary>Comment clipped to a compact grid width (full text is shown in the cell tooltip).</summary>
    public string CommentShort => Comment.Length > 25 ? Comment[..25] + "…" : Comment;
    public string File => string.IsNullOrEmpty(Measurement.SourceFile) ? "" : Path.GetFileName(Measurement.SourceFile);
    public int Line => Measurement.Line;
    public SourceSpan Span => Measurement.Span;

    /// <summary>Re-read the From/To columns after the full/short station-name toggle flips.</summary>
    public void RefreshStationNames() { OnPropertyChanged(nameof(From)); OnPropertyChanged(nameof(To)); }

    public void NavigateToSource() => _owner.Navigate(Span);
}

/// <summary>A row in the resulted-planes grid; updated in place when its batch is re-fitted.</summary>
public sealed partial class StructuralPlaneRow : ObservableObject
{
    private readonly StructuralGeologyViewModel _owner;

    public StructuralBatch Batch { get; }
    public List<StructuralMeasurementRow> Rows { get; } = new();

    [ObservableProperty] private FittedPlane _plane;

    /// <summary>Whether this plane's disc is drawn in the 3D plot (checkbox in the resulted-planes grid).</summary>
    [ObservableProperty] private bool _visible = true;

    /// <summary>Stable palette colour shared by the 3D disc, the stereonet arc/pole and the inset.</summary>
    public string ColorHex { get; init; } = StructuralGeologyViewModel.PlanePalette[0];

    /// <summary>The declination δ this plane's batch is corrected by (its own file's or survey date's).</summary>
    public double Delta { get; init; }

    /// <summary>User-assigned plane type (Fault / Bedding plane / Joint, or a custom value). Drives the
    /// per-type colouring of the plane's line in the Mainline Preview. Editable free text with the
    /// predefined values offered as suggestions.</summary>
    [ObservableProperty] private string _type = string.Empty;

    /// <summary>Predefined plane types offered in the grid's Type cell (custom values are also allowed).</summary>
    public IReadOnlyList<string> TypeSuggestions => StructuralGeologyViewModel.PlaneTypeSuggestions;

    public StructuralPlaneRow(StructuralGeologyViewModel owner, StructuralBatch batch, FittedPlane plane)
    {
        _owner = owner;
        Batch = batch;
        _plane = plane;
    }

    partial void OnVisibleChanged(bool value) => _owner.OnPlaneVisibilityChanged();
    partial void OnTypeChanged(string value) => _owner.OnPlaneTypeChanged();

    public void UpdatePlane(FittedPlane plane) => Plane = plane;

    // Refresh every derived display column when the fit changes.
    partial void OnPlaneChanged(FittedPlane value) => OnPropertyChanged(string.Empty);

    /// <summary>
    /// Master toggle for this station's measurements (a two-state "select all": checked only when every
    /// real measurement is on; a partial station reads as unchecked). The synthetic origin point is
    /// excluded from the tally, so a freshly-detected station — where every leg/splay is on by default
    /// and only the opt-in origin is off — still reads as checked. Setting it checks/unchecks the whole
    /// station in one recompute. Bound by the per-station group header checkbox.
    /// </summary>
    public bool IncludeAllChecked
    {
        get
        {
            bool any = false;
            foreach (var r in Rows)
            {
                if (r.IsOrigin) continue;
                if (!r.Include) return false;
                any = true;
            }
            return any;
        }
        set => _owner.SetAllInPlane(this, value);
    }

    /// <summary>Raised by the owner after this station's inclusion changed so the toggle re-reads.</summary>
    public void RefreshIncludeAll() => OnPropertyChanged(nameof(IncludeAllChecked));

    // Group label when the measurements grid groups by PlaneRow (#10).
    public override string ToString() => Name;

    public string Name => Batch.Name;
    public string Dip => Plane.IsValid ? Plane.Dip.ToString("0.0") : "—";
    public string Strike => Plane.IsValid ? Plane.Strike.ToString("0.0") : "—";
    public string DipDirection => Plane.IsValid ? Plane.DipDirection.ToString("0.0") : "—";
    public string Declination => !Plane.IsValid ? "—"
        : Plane.DeclinationApplied != 0 ? $"{Plane.DeclinationApplied:+0.0;-0.0}° (true N)" : "magnetic";
    public string Points => Plane.PointCount.ToString();
    public string Quality => Plane.IsValid ? Plane.RmsResidual.ToString("0.###") + " m" : (Plane.ErrorReason ?? ThIDE.Resources.Tr.Get("Struct_Invalid"));
    public bool IsValid => Plane.IsValid;
    public string File => string.IsNullOrEmpty(Batch.SourceFile) ? "" : Path.GetFileName(Batch.SourceFile);
    public int Line => Rows.FirstOrDefault(r => !r.IsOrigin)?.Line ?? 0;
    public SourceSpan Span => Rows.FirstOrDefault(r => !r.IsOrigin)?.Span ?? SourceSpan.None;
}

// ---- stereonet scene records (consumed by Views.StereonetControl) ----------------------------

/// <summary>One plane's great circle on the net, pre-projected to unit-disc points.</summary>
public sealed record StereonetArc(
    string Name, string Label, System.Collections.Immutable.ImmutableArray<StereonetPoint> Points,
    Avalonia.Media.Color Color, bool Selected);

/// <summary>A point feature on the net (a pole or a raw measurement), pre-projected.</summary>
public sealed record StereonetMark(string Name, StereonetPoint Point, Avalonia.Media.Color Color, bool Selected);

/// <summary>Everything the stereonet control draws, prepared by the view-model.</summary>
public sealed record StereonetPlotModel(
    StereonetProjection Projection,
    StereonetGraticule? Graticule,
    System.Collections.Immutable.ImmutableArray<StereonetArc> Arcs,
    System.Collections.Immutable.ImmutableArray<StereonetMark> Poles,
    System.Collections.Immutable.ImmutableArray<StereonetMark> Measurements,
    bool ShowLabels,
    bool WhiteBackground);
