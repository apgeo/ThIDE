// content view-model for the embedded 3D model viewer (CaveView.js, or LochViewer, in a NativeWebView).
//
// Owns the model/shading state and the C#↔JS protocol; the View owns the NativeWebView control
// and bridges it: it subscribes to NavigateRequested/ScriptRequested (C#→JS) and forwards the
// control's WebMessageReceived to OnWebMessage (JS→C#). Keeping the control out of the VM keeps
// this logic unit-testable and the View thin. Station picks resolve to a `.th` span via
// IStationSourceResolver and navigate the editor (Phase 3).
//
// Two host pages speak the same protocol: viewer.html (CaveView.js) and lochviewer.html (LochViewer, the
// vendored dankez-caveview library), chosen by the Model3DViewerEngine setting. LochViewer's page reports
// what its viewer can do on 'ready' (capabilities, colourings, option keys); a control the viewer lacks is
// greyed out and never sent. CaveView's page reports nothing, and everything stays enabled.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Workspace;
using Therion.Build;
using Therion.CaveView;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class Model3DViewerViewModel : ObservableObject
{
    private readonly ICaveview3DAssetHost? _host;
    private readonly IStationSourceResolver? _resolver;
    private readonly IDocumentService? _documents;
    private readonly IShellOpener? _shell;
    private readonly ILogService? _log;
    private readonly IAppSettingsService? _settings;
    private readonly IWorkspaceSession? _session;

    [ObservableProperty] private string _status = "Build a 3D model (.lox / .3d) to view it here.";
    [ObservableProperty] private string? _currentModelPath;
    [ObservableProperty] private string _shadingMode = "height";
    [ObservableProperty] private bool _isStale;
    /// <summary>Bottom-bar notice for an old model (e.g. "Generated …. Recompile for a fresh model.").</summary>
    [ObservableProperty] private string _generatedNotice = string.Empty;
    /// <summary>False when the OS web engine (WebView2 / WebKit) is missing — drives the fallback panel.</summary>
    [ObservableProperty] private bool _isEngineAvailable = true;

    // ---- external control bar state (mirrors the project maintainer link reference viewer) ----
    [ObservableProperty] private bool _wallsOn = true;          // walls visible by default
    [ObservableProperty] private bool _splaysOn;
    [ObservableProperty] private bool _surfaceOn;
    [ObservableProperty] private bool _stationsOn;
    [ObservableProperty] private bool _labelsOn;
    [ObservableProperty] private bool _namesOn;
    [ObservableProperty] private bool _boxOn = true;
    [ObservableProperty] private bool _autoRotateOn;
    [ObservableProperty] private bool _directionalLightOn;
    [ObservableProperty] private bool _hudOn = true;
    [ObservableProperty] private bool _sidebarOn;
    /// <summary>Current orientation button selection (none/plan/north/south/east/west).</summary>
    [ObservableProperty] private string _currentView = "none";
    /// <summary>True when the camera is orthographic (else perspective).</summary>
    [ObservableProperty] private bool _isOrthographic;
    /// <summary>True while the panel is shown full-screen (drives the toolbar's Exit-fullscreen state).</summary>
    [ObservableProperty] private bool _isFullscreen;
    /// <summary>"Show in 3D" zooms in on the station (close-up) rather than only centring it. Remembered.</summary>
    [ObservableProperty] private bool _zoomOnShow = true;

    // ---- model dropdown (BUILD export-model targets + detected .lox/.3d) ----
    public ObservableCollection<Model3DOption> Models { get; } = new();
    [ObservableProperty] private Model3DOption? _selectedModel;
    private bool _suppressModelSelection;   // guards SelectedModel ↔ LoadModel re-entrancy

    private bool _viewerReady;
    private bool _started;
    private string _engine = Model3DEngines.CaveView;   // the page the web view shows (see Engine)
    // What the page's viewer can do, from its 'ready' message; null = everything (CaveView's page).
    private HashSet<string>? _capabilities;
    private HashSet<string>? _shadings;
    private HashSet<string>? _optionKeys;
    private string? _pendingModelName;   // staged name awaiting the page's 'ready' message
    private Model3DTarget? _pendingSelect;   // "Show in 3D" waiting for the page and its model
    private bool _modelLoading;              // a cvLoadModel() not yet answered by 'loaded'

    /// <summary>True when the assets of the viewer the panel shows are installed.</summary>
    public bool IsAvailable => _host?.IsEngineAvailable(Engine) ?? false;

    /// <summary>
    /// The viewer the panel shows a model with (<see cref="Model3DEngines"/>): the setting, or CaveView when
    /// LochViewer is chosen but its files are missing.
    /// </summary>
    public string Engine => _engine;

    /// <summary>True when the panel shows LochViewer.</summary>
    public bool IsLochViewer => _engine == Model3DEngines.LochViewer;

    /// <summary>The engine a setting value gives, given what is installed. Pure (unit-tested).</summary>
    internal static string EffectiveEngine(string? setting, Func<string, bool> isAvailable)
    {
        var wanted = Model3DEngines.Normalize(setting);
        return wanted == Model3DEngines.LochViewer && !isAvailable(Model3DEngines.LochViewer) ? Model3DEngines.CaveView : wanted;
    }

    // ---- what the viewer can do (greys out the toolbar; LochViewer's 'ready' says, CaveView's does not) ----
    private bool Can(string capability) => _capabilities is null || _capabilities.Contains(capability);
    private bool HasOption(string key) => _optionKeys is null || _optionKeys.Contains(key);
    /// <summary>True when the viewer can colour by <paramref name="shading"/> (height/survey/length/inclination/single/depth).</summary>
    public bool CanShade(string shading) => _shadings is null || _shadings.Contains(shading);

    public bool CanSetView => Can("views");
    public bool CanResetView => Can("views");
    public bool CanSetProjection => HasOption("projection");
    public bool CanToggleWalls => HasOption("walls");
    public bool CanToggleSplays => HasOption("splays");
    public bool CanToggleSurface => HasOption("surfaceLegs");
    public bool CanToggleStations => HasOption("stations");
    public bool CanToggleLabels => HasOption("stationLabels");
    public bool CanToggleNames => HasOption("entrances");
    public bool CanToggleBox => HasOption("box");
    public bool CanToggleAutoRotate => HasOption("autoRotate");
    /// <summary>The directional light on a terrain: CaveView only (LochViewer's library build has no terrain).</summary>
    public bool CanToggleLight => HasOption("light");
    public bool CanToggleHud => HasOption("hud");
    /// <summary>The viewer's own full interface (CaveView's side menu, LochViewer's full chrome).</summary>
    public bool CanShowSidebar => Can("chrome.full");
    public bool CanShadeHeight => CanShade("height");
    public bool CanShadeSurvey => CanShade("survey");
    public bool CanShadeLength => CanShade("length");
    public bool CanShadeInclination => CanShade("inclination");
    public bool CanShadeSingle => CanShade("single");

    private static readonly string[] CapabilityProperties =
    {
        nameof(CanSetView), nameof(CanResetView), nameof(CanSetProjection), nameof(CanToggleWalls),
        nameof(CanToggleSplays), nameof(CanToggleSurface), nameof(CanToggleStations), nameof(CanToggleLabels),
        nameof(CanToggleNames), nameof(CanToggleBox), nameof(CanToggleAutoRotate), nameof(CanToggleLight),
        nameof(CanToggleHud), nameof(CanShowSidebar), nameof(CanShadeHeight), nameof(CanShadeSurvey),
        nameof(CanShadeLength), nameof(CanShadeInclination), nameof(CanShadeSingle),
    };

    /// <summary>Takes in what the page's 'ready' says the viewer can do; a page that says nothing can do everything.</summary>
    private void SetCapabilities(JsonElement ready)
    {
        static HashSet<string>? Set(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array) return null;
            return a.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!).ToHashSet(StringComparer.Ordinal);
        }
        _capabilities = Set(ready, "capabilities");
        _shadings = Set(ready, "shadings");
        _optionKeys = Set(ready, "options");
        RaiseCapabilitiesChanged();
    }

    private void ClearCapabilities()
    {
        if (_capabilities is null && _shadings is null && _optionKeys is null) return;
        _capabilities = _shadings = _optionKeys = null;
        RaiseCapabilitiesChanged();
    }

    private void RaiseCapabilitiesChanged()
    {
        foreach (var name in CapabilityProperties) OnPropertyChanged(name);
        OnPropertyChanged(nameof(CanOpenFullViewer));
    }

    // ---- the full viewer: LochViewer's whole interface in a ThIDE window of its own ----

    private string? _shownModelName;   // the staged file the page shows; the full viewer opens the same one

    /// <summary>The "Full viewer" button: LochViewer with a model on screen and its full interface available.</summary>
    public bool CanOpenFullViewer => IsLochViewer && _viewerReady && !_modelLoading && HasModel && _shownModelName is not null
        && Can("chrome.full");

    /// <summary>Raised with the full viewer's page address and window title; the View opens the window.</summary>
    public event EventHandler<FullViewerRequest>? FullViewerRequested;

    /// <summary>Asks the page for the state the full viewer continues from; its answer ('fullViewer') opens the window.</summary>
    [RelayCommand]
    private void OpenFullViewer()
    {
        if (CanOpenFullViewer) ScriptRequested?.Invoke(this, "cvRequestFullViewer()");
    }

    /// <summary>
    /// The full viewer's address: <c>lochviewer-full.html</c> beside the panel's page, with the staged model, the
    /// language, and the panel's state (camera, mark, options) as URI-encoded JSON in the fragment. Pure (unit-tested).
    /// </summary>
    internal static string FullViewerUrl(string panelPageUrl, string stagedModel, string languageQuery, string stateJson)
    {
        var folder = panelPageUrl[..(panelPageUrl.LastIndexOf('/') + 1)];
        var lang = languageQuery.StartsWith("?lang=", StringComparison.Ordinal) ? "&lang=" + languageQuery["?lang=".Length..] : string.Empty;
        return folder + Caveview3DAssetHost.LochViewerFullPage + "?model=" + Uri.EscapeDataString(stagedModel) + lang
            + "#" + Uri.EscapeDataString(stateJson);
    }

    /// <summary>The page answered cvRequestFullViewer(): open the window with what it reported.</summary>
    private void OnFullViewerState(JsonElement root)
    {
        if (!CanOpenFullViewer || _host?.ViewerUrlFor(Model3DEngines.LochViewer) is not { } page) return;
        var state = new Dictionary<string, JsonElement>();
        foreach (var key in new[] { "camera", "mark", "options", "shading" })
            if (root.TryGetProperty(key, out var v)) state[key] = v.Clone();
        var url = FullViewerUrl(page, _shownModelName!, ViewerLanguageQuery(Tr.Culture, Model3DEngines.LochViewer),
            JsonSerializer.Serialize(state));
        var title = string.Format(CultureInfo.CurrentCulture, Tr.Get("M3D_FullViewerTitle"), Path.GetFileName(CurrentModelPath));
        FullViewerRequested?.Invoke(this, new FullViewerRequest(url, title, Path.GetFileName(CurrentModelPath) ?? string.Empty));
    }

    /// <summary>
    /// A message from a full viewer window's page: a station clicked there opens its line in the source as in the
    /// panel; console output goes to the Log. Answers the window's status line ("" for the model shown, a reason
    /// when it could not be), or null to leave it. Never throws.
    /// </summary>
    public string? OnFullViewerMessage(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            switch (Str(root, "type"))
            {
                case "station":
                    HandlePick(root);
                    return null;
                case "console":
                    LogConsole(root);
                    return null;
                case "error":
                    _log?.Warning("3D full viewer: " + Str(root, "code") + ": " + Str(root, "message"));
                    return null;
                case "fullLoaded":
                    return string.Empty;
                case "fullFailed":
                    _log?.Warning("3D full viewer: " + Str(root, "code") + " " + Str(root, "detail"));
                    return ViewerFailure(Str(root, "code")) ?? Tr.Get("M3D_FailViewer");
                default:
                    return null;
            }
        }
        catch { return null; }
    }
    public bool HasModel => !string.IsNullOrEmpty(CurrentModelPath);
    /// <summary>A model is loaded, or at least one export-model output exists on disk.</summary>
    public bool HasAnyModel => HasModel || Models.Any(m => m.Exists);
    /// <summary>True when the editor's "Open in 3D" can do something useful (assets present + a model exists).</summary>
    public bool CanShowInViewer => IsAvailable && HasAnyModel;

    /// <summary>Show the "can't render in-app" panel instead of the web view (assets or engine missing).</summary>
    public bool ShowFallback => !IsAvailable || !IsEngineAvailable;

    // ---- View bridge (the View wires this to the NativeWebView control) ----
    /// <summary>Raised with a JS snippet the View should run via InvokeScript.</summary>
    public event EventHandler<string>? ScriptRequested;
    /// <summary>Raised when the user toggles full-screen; the View reparents the panel accordingly.</summary>
    public event EventHandler<bool>? FullscreenRequested;

    public Model3DViewerViewModel() { } // design-time

    public Model3DViewerViewModel(
        ICaveview3DAssetHost host,
        IStationSourceResolver resolver,
        IDocumentService documents,
        IShellOpener shell,
        ILogService? log = null,
        IAppSettingsService? settings = null,
        IWorkspaceSession? session = null,
        IPassageHighlightService? highlight = null)
    {
        _host = host;
        _resolver = resolver;
        _documents = documents;
        _shell = shell;
        _log = log;
        _settings = settings;
        _session = session;
        if (_settings?.Current.Model3DShadingMode is { Length: > 0 } m) _shadingMode = m;
        if (_settings is not null) _zoomOnShow = _settings.Current.Model3DZoomOnShow;
        _engine = EffectiveEngine(_settings?.Current.Model3DViewerEngine, e => _host.IsEngineAvailable(e));
        // The engine setting (Preferences) applies at once: the panel loads the other viewer's page.
        if (_settings is not null) _settings.Changed += (_, _) => ProjectFormat.OnUi(OnSettingsChanged);
        // Read once, like the engine switch it goes with (Preferences ▸ Debug applies after a restart).
        ShowDeveloperTools = _settings?.Current.EnableWebDeveloperTools == true;
        // Marshal to the UI thread: the session raises Changed on a background thread (its graph
        // rebuild runs under Task.Run/ConfigureAwait(false)), and OnSessionChanged mutates the
        // UI-bound Models collection — doing that off-thread throws "the calling thread cannot
        // access this object". Every other session subscriber marshals; keep this one consistent.
        if (_session is not null) _session.Changed += (_, _) => ProjectFormat.OnUi(OnSessionChanged);
        LocProxy.Instance.PropertyChanged += (_, _) => ProjectFormat.OnUi(OnUiLanguageChanged);
        AttachHighlight(highlight);
        RefreshModels();
    }

    /// <summary>The DevTools and "open a web address" toolbar buttons: Preferences ▸ Debug ▸ Enable web developer tools.</summary>
    public bool ShowDeveloperTools { get; }

    partial void OnCurrentModelPathChanged(string? value) => OnPropertyChanged(nameof(HasModel));

    /// <summary>Title of the full-screen window: the panel's name and the model's file name.</summary>
    public string WindowTitle => HasModel
        ? Tr.Get("Tool_Model3D") + " — " + Path.GetFileName(CurrentModelPath)
        : Tr.Get("Tool_Model3D");

    /// <summary>
    /// Called by the View when it creates the web control: starts the loopback asset host
    /// (idempotent) and returns the URL the View should navigate to, or null if unavailable.
    /// </summary>
    public string? EnsureStarted()
    {
        if (_host is null) return null;
        _started = true;
        if (!_host.IsAvailable)
        {
            Status = "The 3D viewer components are not installed.";
            return null;
        }
        if (!_host.TryStart() || _host.ViewerUrlFor(Engine) is not { } url)
        {
            Status = "Could not start the 3D viewer.";
            return null;
        }
        // Tr.Culture, not CultureInfo.CurrentUICulture: the ambient culture flows with the execution
        // context and could still name the language the app started in.
        _pageLanguageQuery = ViewerLanguageQuery(Tr.Culture, Engine);
        return url + _pageLanguageQuery;
    }

    /// <summary>
    /// The engine setting changed (Preferences): once the panel is showing, load the other viewer's page;
    /// the current model comes back on its 'ready'. Before that, the next start opens the new one.
    /// </summary>
    internal void OnSettingsChanged()
    {
        if (_host is null || _settings is null) return;
        var engine = EffectiveEngine(_settings.Current.Model3DViewerEngine, e => _host.IsEngineAvailable(e));
        if (engine == _engine) return;
        _engine = engine;
        OnPropertyChanged(nameof(Engine));
        OnPropertyChanged(nameof(IsLochViewer));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(ShowFallback));
        OnPropertyChanged(nameof(CanOpenFullViewer));
        ClearCapabilities();
        if (!_started || _host.ViewerUrlFor(engine) is not { } url) return;
        _pageLanguageQuery = ViewerLanguageQuery(Tr.Culture, engine);
        PrepareViewerReload();
        NavigateRequested?.Invoke(this, url + _pageLanguageQuery);
    }

    private string? _pageLanguageQuery;   // the ?lang= the viewer page was opened with

    /// <summary>Raised with the viewer page's URL when the View should load it again (a UI language switch).</summary>
    public event EventHandler<string>? NavigateRequested;

    /// <summary>
    /// After a UI language switch: CaveView reads its interface language (the HUD's "height" caption,
    /// its panels) when the page starts, so an open viewer page is loaded again in the new language;
    /// the current model comes back on the page's 'ready'.
    /// </summary>
    internal void OnUiLanguageChanged()
    {
        if (!_started || _pageLanguageQuery is null || _host?.ViewerUrlFor(Engine) is not { } url) return;
        var query = ViewerLanguageQuery(Tr.Culture, Engine);
        if (query == _pageLanguageQuery) return;
        _pageLanguageQuery = query;
        PrepareViewerReload();
        NavigateRequested?.Invoke(this, url + query);
    }

    /// <summary>"?lang=xx" for an interface language CaveView has a catalogue for; English needs none.</summary>
    internal static string ViewerLanguageQuery(CultureInfo culture) => ViewerLanguageQuery(culture, Model3DEngines.CaveView);

    /// <summary>
    /// "?lang=xx" for the page of <paramref name="engine"/>: CaveView's only for a language it has a catalogue
    /// for; LochViewer's for any language but English (the viewer falls back to English itself).
    /// </summary>
    internal static string ViewerLanguageQuery(CultureInfo culture, string engine)
    {
        // the invariant culture's "iv" is no language
        if (culture.Equals(CultureInfo.InvariantCulture)) return string.Empty;
        var lang = culture.TwoLetterISOLanguageName;
        if (lang == "en" || lang.Length != 2) return string.Empty;
        return engine == Model3DEngines.LochViewer || CaveViewRuntime.Languages.Contains(lang) ? "?lang=" + lang : string.Empty;
    }

    /// <summary>The View reports the OS web engine is unavailable (no WebView2 / WebKit).</summary>
    public void SetEngineUnavailable(string? reason)
    {
        IsEngineAvailable = false;
        Status = string.IsNullOrEmpty(reason)
            ? "The system web engine required for the 3D view isn’t available — use “Open externally”."
            : reason;
    }

    partial void OnIsEngineAvailableChanged(bool value) => OnPropertyChanged(nameof(ShowFallback));

    /// <summary>
    /// The View is about to (re)navigate the web control to a full page — the URL-testing button,
    /// away to an external site or back to the viewer page. Drops the ready handshake and
    /// re-stages the current model so the next viewer page load re-shows it on its 'ready'.
    /// </summary>
    public void PrepareViewerReload()
    {
        _viewerReady = false;
        ClearCapabilities();
        _modelLoading = false;
        _shownModelName = null;
        OnPropertyChanged(nameof(CanOpenFullViewer));
        _pendingModelName = CurrentModelPath is { } p ? _host?.StageModel(p) : null;
    }

    /// <summary>Loads (stages + displays) a specific .lox/.3d model file.</summary>
    public void LoadModel(string path)
    {
        if (_host is null || string.IsNullOrEmpty(path)) return;
        string? name;
        using (ThIDE.Services.Performance.PerfProbe.Measure("3D.Stage")) name = _host.StageModel(path);
        if (name is null)
        {
            Status = $"Can’t load {Path.GetFileName(path)} — only .lox / .3d models are supported.";
            return;
        }
        CurrentModelPath = path;
        _modelConfig = _session?.ActiveThconfig?.FullPath;
        _modelStamp = StampOf(path);
        _reloadWhenShown = false;
        Status = $"Loading {Path.GetFileName(path)}…";
        GeneratedNotice = GeneratedNoticeFor(path);
        SyncSelectedModel(path);
        if (_viewerReady) SendLoad(name);
        else _pendingModelName = name;
    }

    /// <summary>"Generated …. Recompile for a fresh model." when the model file isn't from today; else empty.</summary>
    internal static string GeneratedNoticeFor(string path)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            var when = File.GetLastWriteTime(path);
            if (when.Date == DateTime.Today) return string.Empty;
            return $"Generated {when:yyyy-MM-dd HH:mm}. Recompile for a fresh model.";
        }
        catch { return string.Empty; }
    }

    /// <summary>Select the matching dropdown entry without re-triggering a load.</summary>
    private void SyncSelectedModel(string path)
    {
        var match = Models.FirstOrDefault(m => PathsEqual(m.Path, path));
        if (ReferenceEquals(match, SelectedModel)) return;
        _suppressModelSelection = true;
        try { SelectedModel = match; }
        finally { _suppressModelSelection = false; }
    }

    partial void OnSelectedModelChanged(Model3DOption? value)
    {
        if (_suppressModelSelection || value is null) return;
        if (!PathsEqual(value.Path, CurrentModelPath))
        {
            if (File.Exists(value.Path)) LoadModel(value.Path);
            else Status = $"{value.Title} hasn’t been built yet — run the export to generate it.";
        }
    }

    private static bool PathsEqual(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>parallel: load the newest 3D model from a build (.lox preferred, then .3d).</summary>
    public void ShowLatest(IEnumerable<ArtifactRow> artifacts)
    {
        if (PickBestModel(artifacts) is not { } best) return;
        IsStale = best.IsStale;
        LoadModel(best.Path);
    }

    /// <summary>
    /// Chooses which build artifact to show in 3D: the newest .lox (CaveView's richer native
    /// format) when present, else the newest .3d; null when neither exists. Pure (unit-tested).
    /// </summary>
    public static ArtifactRow? PickBestModel(IEnumerable<ArtifactRow> artifacts)
    {
        var rows = artifacts as IReadOnlyList<ArtifactRow> ?? artifacts.ToList();
        return rows.Where(a => HasExt(a.Path, ".lox")).OrderByDescending(a => a.LastWriteUtc).FirstOrDefault()
            ?? rows.Where(a => HasExt(a.Path, ".3d")).OrderByDescending(a => a.LastWriteUtc).FirstOrDefault();
    }

    /// <summary>"Show in 3D": fly to a station/survey by its full dotted path in the model.</summary>
    public void SelectInModel(string label) => SelectInModel(new Model3DTarget(label));

    /// <summary>
    /// "Show in 3D": fly to a station (close-up or centred, per <see cref="ZoomOnShow"/>) and put a
    /// crosshair on it, frame a survey, or mark the end of a splay. The page reports what it found
    /// ("shown"), which sets the status line.
    /// </summary>
    public void SelectInModel(Model3DTarget target)
    {
        if (_host is null || string.IsNullOrWhiteSpace(target?.Name)) return;
        if (!_started) EnsureStarted();
        // a crosshair on the end of a splay points at nothing while splays are hidden
        if (target.IsSplay) SplaysOn = true;
        // sent once the model is up and its controls re-asserted ('loaded'), so a view change
        // made then does not undo the flight
        if (_viewerReady && !_modelLoading) ScriptRequested?.Invoke(this, ShowScript(target, ZoomOnShow));
        else _pendingSelect = target;
        Status = string.Format(CultureInfo.CurrentCulture, Tr.Get("M3D_Showing"), target.Name);
    }

    /// <summary>The <c>cvShow(name, opts)</c> call for a target. Pure (unit-tested).</summary>
    internal static string ShowScript(Model3DTarget target, bool zoom)
    {
        object? splay = target.IsSplay
            ? new { length = target.SplayLength ?? 1, compass = target.SplayCompass ?? 0, clino = target.SplayClino ?? 0 }
            : null;
        return $"cvShow({JsStr(target.Name)},{JsonSerializer.Serialize(new { zoom, splay })})";
    }

    /// <summary>The status line for the page's "shown" report. Pure (unit-tested).</summary>
    internal static string ShownStatus(string target, string? kind, string? name, string? splay, int? angle)
    {
        var shown = string.IsNullOrEmpty(name) ? target : name;
        string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Tr.Get(key), args);
        return (kind, splay) switch
        {
            ("station", "matched") => F("M3D_ShownSplay", shown),
            ("station", "closest") => F("M3D_ShownSplayClosest", shown, angle ?? 0),
            ("station", "missing") => F("M3D_ShownSplayMissing", shown),
            // LochViewer cannot mark the end of a splay yet (Q18): it shows and marks the station.
            ("station", "unsupported") => F("M3D_ShownSplayUnsupported", shown),
            ("station", _) => F("M3D_ShownStation", shown),
            ("survey", _) => F("M3D_ShownSurvey", target),
            ("cancelled", _) => string.Empty,
            _ => F("M3D_ShownNone", target),
        };
    }

    partial void OnZoomOnShowChanged(bool value)
    {
        if (_settings is not null && _settings.Current.Model3DZoomOnShow != value)
            _settings.Update(st => st with { Model3DZoomOnShow = value });
    }

    /// <summary>Handles a JSON message posted by the host page (JS→C#). Never throws.</summary>
    public void OnWebMessage(string? json)
    {
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "ready":
                    _viewerReady = true;
                    SetCapabilities(root);
                    ApplyShading();
                    ApplyAllControls();
                    if (_pendingModelName is { } pending) { SendLoad(pending); _pendingModelName = null; }
                    // A reparent (full-screen toggle) can reload the page after a model was shown;
                    // re-stage the current model so it doesn't come back blank.
                    else if (CurrentModelPath is { } cur) LoadModel(cur);
                    break;
                case "loaded":
                    // Re-assert toggles/orientation: a freshly loaded cave can reset feature layers,
                    // and a full-screen reparent reloads the page, so this also restores state then.
                    _modelLoading = false;
                    OnPropertyChanged(nameof(CanOpenFullViewer));
                    ApplyAllControls();
                    Status = HasModel
                        ? $"{Path.GetFileName(CurrentModelPath)}{(IsStale ? "  ·  ⚠ stale (rebuild to refresh)" : string.Empty)}"
                        : "Model loaded.";
                    OnModelLoadedHighlight();
                    if (_pendingSelect is { } sel) { _pendingSelect = null; SelectInModel(sel); }
                    break;
                case "highlight":
                    // all there: the model's own status line stays; some missing: the model is older than the change
                    if (Int(root, "missing") > 0) Status = HighlightStatus(Int(root, "drawn"), Int(root, "missing"));
                    break;
                case "focused":
                    Status = HighlightStatus(Int(root, "found"), Int(root, "missing"));
                    break;
                case "station":
                    HandlePick(root);
                    break;
                case "surface":
                    HandleSurface(root);
                    break;
                case "shown":
                    var shownStatus = ShownStatus(
                        Str(root, "target") ?? string.Empty, Str(root, "kind"), Str(root, "name"), Str(root, "splay"),
                        root.TryGetProperty("angle", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : null);
                    if (shownStatus.Length > 0) Status = shownStatus;
                    break;
                case "error":
                    _log?.Warning("3D viewer: " + (Str(root, "code") is { } c ? c + ": " : string.Empty)
                        + (root.TryGetProperty("message", out var m) ? m.GetString() : "error"));
                    // The viewer itself could not start (LochViewer's page reports a code): say so.
                    if (ViewerFailure(Str(root, "code")) is { } failure) Status = failure;
                    break;
                case "alert":
                    // CaveView reports a model it could not read or build with alert(), and then never
                    // sends 'loaded': end the load here, or the status says "Loading…" for good.
                    // LochViewer's page sends an error code (and a detail for the log) instead of a sentence.
                    var code = Str(root, "code");
                    var alert = Str(root, "message") ?? string.Empty;
                    _log?.Warning("3D viewer: " + alert + (Str(root, "detail") is { Length: > 0 } detail ? " (" + detail + ")" : string.Empty));
                    if (_modelLoading)
                    {
                        _modelLoading = false;
                        _pendingSelect = null;
                        _pendingFocus = null;
                        Status = string.Format(CultureInfo.CurrentCulture, Tr.Get("M3D_LoadFailed"),
                            Path.GetFileName(CurrentModelPath), code is null ? alert : LoadFailureReason(code));
                    }
                    break;
                case "fullscreen":
                    // The viewer's own full-screen control (LochViewer's full interface) asks; ThIDE does it.
                    if (root.TryGetProperty("on", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False
                        && on.GetBoolean() != IsFullscreen)
                        ToggleFullscreen();
                    break;
                case "console":
                    LogConsole(root);
                    break;
                case "fullViewer":
                    OnFullViewerState(root);
                    break;
                case "esc":
                    // Esc inside the web control (#3): exit full screen if we're in it.
                    if (IsFullscreen) ToggleFullscreen();
                    break;
            }
        }
        catch { /* malformed bridge message — ignore */ }
    }

    /// <summary>Why a model could not be shown, from LochViewer's error code. Pure (unit-tested).</summary>
    internal static string LoadFailureReason(string code) => code switch
    {
        "unsupported_format" => Tr.Get("M3D_FailFormat"),
        "unreadable" or "empty_model" => Tr.Get("M3D_FailUnreadable"),
        _ => Tr.Get("M3D_FailViewer"),
    };

    /// <summary>The status line for a viewer that cannot run at all, or null for any other error. Pure (unit-tested).</summary>
    internal static string? ViewerFailure(string? code) => code switch
    {
        "webgl_unavailable" or "context_lost" => Tr.Get("M3D_FailWebGl"),
        "library_missing" => Tr.Get("M3D_FailLibrary"),
        _ => null,
    };

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Routes a forwarded page console message (#2) into the in-app Log at the right level.</summary>
    private void LogConsole(JsonElement root)
    {
        if (_log is null) return;
        var msg = root.TryGetProperty("message", out var m) ? m.GetString() : null;
        if (string.IsNullOrWhiteSpace(msg)) return;
        var level = root.TryGetProperty("level", out var l) ? l.GetString() : "log";
        var text = "3D viewer JS: " + msg;
        switch (level)
        {
            case "error": _log.Error(text); break;
            case "warn":  _log.Warning(text); break;
            default:      _log.Info(text); break;
        }
    }

    private void HandlePick(JsonElement root)
    {
        var label = root.TryGetProperty("station", out var s) ? s.GetString() : null;
        if (string.IsNullOrEmpty(label) || _resolver is null) return;

        var result = _resolver.Resolve(label, _documents?.Workspace, _documents?.CurrentSemantics);
        Status = result.Message;
        if (result.Found && _documents is not null)
            _ = _documents.NavigateToSpanAsync(result.Span!.Value);
        else
            _log?.Info("3D pick — " + result.Message);
    }

    private void ApplyShading()
    {
        if (_viewerReady && CanShade(ShadingMode)) ScriptRequested?.Invoke(this, $"cvSetShading({JsStr(ShadingMode)})");
    }

    private void SendLoad(string stagedName)
    {
        _modelLoading = true;
        _shownModelName = stagedName;
        OnPropertyChanged(nameof(CanOpenFullViewer));
        ScriptRequested?.Invoke(this, $"cvLoadModel({JsStr(stagedName)})");
    }

    // ---- toolbar commands (Phase 4) ----

    [RelayCommand]
    private void SetShading(string? mode)
    {
        if (string.IsNullOrEmpty(mode)) return;
        ShadingMode = mode;
        // Re-assert so the Color-by toggle bindings refresh even when the active button is
        // re-clicked (no value change → no automatic notification → it would look un-pushed).
        OnPropertyChanged(nameof(ShadingMode));
        ApplyShading();
        if (_settings is not null)
            _settings.Update(st => st with { Model3DShadingMode = mode });
    }

    [RelayCommand] private void ResetView() { if (CanResetView) ScriptRequested?.Invoke(this, "cvResetView()"); }

    [RelayCommand] private void Refresh() { if (CurrentModelPath is { } p) LoadModel(p); }

    /// <summary>Fallback: open the model in the OS-default 3D viewer (loch/aven via file association).</summary>
    [RelayCommand] private void OpenExternally() { if (HasModel) _shell?.Open(CurrentModelPath!); }

    // ---- external control bar (orientation / camera / feature toggles / fullscreen) ----

    /// <summary>Orientation: plan or one of the four elevation profiles (north/south/east/west).</summary>
    [RelayCommand]
    private void SetView(string? view)
    {
        if (string.IsNullOrEmpty(view)) return;
        CurrentView = view.ToLowerInvariant();
        if (_viewerReady && CanSetView) ScriptRequested?.Invoke(this, $"cvSetView({JsStr(CurrentView)})");
    }

    /// <summary>Camera projection: perspective or orthographic.</summary>
    [RelayCommand]
    private void SetCamera(string? camera)
    {
        IsOrthographic = string.Equals(camera, "orthographic", StringComparison.OrdinalIgnoreCase);
        if (_viewerReady && CanSetProjection) ScriptRequested?.Invoke(this, $"cvSetCamera({JsStr(IsOrthographic ? "orthographic" : "perspective")})");
    }

    /// <summary>Toggle full-screen for the whole 3D panel (handled by the View via reparenting).</summary>
    [RelayCommand]
    private void ToggleFullscreen()
    {
        IsFullscreen = !IsFullscreen;
        // Let the page forward Esc back to us while full-screen, even when it has keyboard focus (#3).
        if (_viewerReady) ScriptRequested?.Invoke(this, $"cvSetFullscreen({(IsFullscreen ? "true" : "false")})");
        FullscreenRequested?.Invoke(this, IsFullscreen);
    }

    /// <summary>#6: return every control switch (toggles / orientation / camera / shading) to its default.</summary>
    [RelayCommand]
    private void ResetControls()
    {
        WallsOn = true;
        SplaysOn = SurfaceOn = StationsOn = LabelsOn = NamesOn = AutoRotateOn = DirectionalLightOn = SidebarOn = false;
        BoxOn = true;
        HudOn = true;
        CurrentView = "none";
        IsOrthographic = false;
        ShadingMode = "height";
        OnPropertyChanged(nameof(ShadingMode));   // refresh the Color-by toggle bindings
        ApplyShading();
        ApplyAllControls();
    }

    // ---- export the model as a stand-alone web page (Therion.CaveView) ----

    /// <summary>Raised when the user asks to export the model as a web page; the View collects the options.</summary>
    public event EventHandler? ExportWebPageRequested;

    [RelayCommand]
    private void ExportWebPage()
    {
        if (!HasModel || !File.Exists(CurrentModelPath)) { Status = Tr.Get("M3D_ExportNoModel"); return; }
        ExportWebPageRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A title for the page: the model's file name without its extension.</summary>
    public string DefaultPageTitle => HasModel ? Path.GetFileNameWithoutExtension(CurrentModelPath!) : string.Empty;

    /// <summary>How the model is displayed right now, as the page's opening view.</summary>
    public ModelPageView CurrentPageView() => new()
    {
        Shading = ShadingMode,
        Walls = WallsOn,
        Splays = SplaysOn,
        Stations = StationsOn,
        StationLabels = LabelsOn,
        Entrances = NamesOn,
        BoundingBox = BoxOn,
        Orientation = CurrentView,
        Orthographic = IsOrthographic,
        AutoRotate = AutoRotateOn,
    };

    /// <summary>
    /// Writes the current model as a web page into <paramref name="folder"/> and reveals it in the
    /// file manager. Returns the page's index.html, or null on failure (the status says why).
    /// </summary>
    public async Task<string?> WriteWebPageAsync(string folder, string title, string? description,
        bool includePlaces, bool embedModel, bool currentView)
    {
        if (CurrentModelPath is not { } model || !File.Exists(model)) { Status = Tr.Get("M3D_ExportNoModel"); return null; }
        var lang = Tr.Culture.TwoLetterISOLanguageName;
        var options = new ModelPageOptions
        {
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(model) : title.Trim(),
            Description = description,
            Language = CaveViewRuntime.Languages.Contains(lang) ? lang : "en",
            View = currentView ? CurrentPageView() : new ModelPageView(),
            EmbedModel = embedModel,
            CloseUp = ZoomOnShow,
            Generator = "ThIDE " + AppEnvironmentInfo.AppVersion(),
        };
        try
        {
            var index = await Task.Run(() =>
            {
                var o = includePlaces ? options with { Places = ModelPlaces.FromFile(model) } : options;
                return ModelPageExporter.WriteToDirectory(ModelPageModel.FromFile(model), o, folder);
            });
            Status = string.Format(CultureInfo.CurrentCulture, Tr.Get("M3D_ExportDone"), folder);
            _log?.Info("3D viewer: web page written to " + index);
            try { _shell?.RevealInFileManager(index); } catch { /* best-effort */ }
            return index;
        }
        catch (Exception ex)
        {
            Status = string.Format(CultureInfo.CurrentCulture, Tr.Get("M3D_ExportFailed"), ex.Message);
            _log?.Warning("3D viewer: web page export failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>#5: raised when the user asks for the web engine's developer tools; the View handles it.</summary>
    public event EventHandler? DevToolsRequested;
    [RelayCommand] private void OpenDevTools() => DevToolsRequested?.Invoke(this, EventArgs.Empty);

    // Each feature toggle pushes a single cvToggle() when the page is ready; otherwise the full
    // state is asserted by ApplyAllControls() once 'ready' arrives.
    partial void OnWallsOnChanged(bool value) => Toggle("walls", value);
    partial void OnSplaysOnChanged(bool value) => Toggle("splays", value);
    partial void OnSurfaceOnChanged(bool value) => Toggle("surface", value);
    partial void OnStationsOnChanged(bool value) => Toggle("stations", value);
    partial void OnLabelsOnChanged(bool value) => Toggle("labels", value);
    partial void OnNamesOnChanged(bool value) => Toggle("names", value);
    partial void OnBoxOnChanged(bool value) => Toggle("box", value);
    partial void OnAutoRotateOnChanged(bool value) => Toggle("autorotate", value);
    partial void OnDirectionalLightOnChanged(bool value) => Toggle("light", value);
    partial void OnHudOnChanged(bool value) => Toggle("hud", value);
    partial void OnSidebarOnChanged(bool value)
    {
        if (_viewerReady && CanShowSidebar) ScriptRequested?.Invoke(this, $"cvSetSidebar({(value ? "true" : "false")})");
    }

    private void Toggle(string feature, bool on)
    {
        if (_viewerReady && CanToggle(feature)) ScriptRequested?.Invoke(this, $"cvToggle({JsStr(feature)},{(on ? "true" : "false")})");
    }

    /// <summary>Whether the viewer has the layer behind one of the toolbar's toggles (cvToggle's names).</summary>
    private bool CanToggle(string feature) => feature switch
    {
        "walls" => CanToggleWalls,
        "splays" => CanToggleSplays,
        "surface" => CanToggleSurface,
        "stations" => CanToggleStations,
        "labels" => CanToggleLabels,
        "names" => CanToggleNames,
        "box" => CanToggleBox,
        "autorotate" => CanToggleAutoRotate,
        "light" => CanToggleLight,
        "hud" => CanToggleHud,
        _ => false,
    };

    /// <summary>Re-asserts the full control state (called on 'ready', after each load, after a reload).</summary>
    private void ApplyAllControls()
    {
        if (!_viewerReady) return;
        Toggle("walls", WallsOn);
        Toggle("splays", SplaysOn);
        Toggle("surface", SurfaceOn);
        Toggle("stations", StationsOn);
        Toggle("labels", LabelsOn);
        Toggle("names", NamesOn);
        Toggle("box", BoxOn);
        Toggle("autorotate", AutoRotateOn);
        Toggle("light", DirectionalLightOn);
        Toggle("hud", HudOn);
        if (CanSetProjection)
            ScriptRequested?.Invoke(this, $"cvSetCamera({JsStr(IsOrthographic ? "orthographic" : "perspective")})");
        if (CanSetView && !string.Equals(CurrentView, "none", StringComparison.Ordinal))
            ScriptRequested?.Invoke(this, $"cvSetView({JsStr(CurrentView)})");
        if (CanShowSidebar) ScriptRequested?.Invoke(this, $"cvSetSidebar({(SidebarOn ? "true" : "false")})");
        ScriptRequested?.Invoke(this, $"cvSetFullscreen({(IsFullscreen ? "true" : "false")})");
        ApplySurfacePicking();
        ApplyPointMarkers();
    }

    // ---- model dropdown + default-open ----

    /// <summary>
    /// Called by the shell when the 3D Viewer pane becomes active: ensures the engine is started,
    /// refreshes the model list, and auto-opens the default model (first existing export-model
    /// output) when nothing is loaded yet.
    /// </summary>
    public void OnPanelActivated()
    {
        if (!_started) EnsureStarted();
        RefreshModels();
        OpenDefaultModel();
    }

    /// <summary>
    /// The session raises Changed for a thconfig switch and for every tracked file saved or changed on
    /// disk. Only a switch to another project unloads the model (#4) and opens the new project's
    /// default one; within the same project the shown model, and its camera, stay unless the model
    /// file itself changed on disk. A model is staged (copied for the viewer page) only while the
    /// panel is shown — otherwise when it is next shown — as staging a large model costs seconds.
    /// </summary>
    private void OnSessionChanged()
    {
        var cfg = _session?.ActiveThconfig?.FullPath;
        if (HasModel && PathsEqual(cfg, _modelConfig) && File.Exists(CurrentModelPath))
        {
            RefreshModels();
            if (StampOf(CurrentModelPath) == _modelStamp) return;
            if (_panelShown) LoadModel(CurrentModelPath!);
            else _reloadWhenShown = true;
            return;
        }
        ForgetHighlightOfOtherProject();
        UnloadCurrentModel();
        RefreshModels();
        if (_panelShown) OpenDefaultModel();
    }

    private bool _panelShown;
    private bool _reloadWhenShown;
    private string? _modelConfig;
    private (long Length, DateTime WriteUtc)? _modelStamp;

    /// <summary>The view reports whether the panel is on screen; a model waiting for it is staged then.</summary>
    public void SetPanelShown(bool shown)
    {
        if (_panelShown == shown) return;
        _panelShown = shown;
        if (!shown) return;
        if (_reloadWhenShown && CurrentModelPath is { } p && File.Exists(p)) LoadModel(p);
        _reloadWhenShown = false;
        if (!HasModel) { RefreshModels(); OpenDefaultModel(); }
    }

    private static (long, DateTime)? StampOf(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return null;
            var fi = new FileInfo(path);
            return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc) : null;
        }
        catch { return null; }
    }

    /// <summary>Opens the first existing model in the populated list when nothing is loaded yet.
    /// Skipped when the 3D viewer is disabled or its assets are missing (the panel can't be shown,
    /// so there is no point staging a — possibly large — model file).</summary>
    private void OpenDefaultModel()
    {
        if (HasModel || !IsAvailable) return;
        if (_settings?.Current.EnableModel3DViewer == false) return;
        if (Models.FirstOrDefault(m => m.Exists) is { } first) LoadModel(first.Path);
    }

    /// <summary>Clears the displayed model + its state (without touching the control toggles).</summary>
    private void UnloadCurrentModel()
    {
        CurrentModelPath = null;
        _modelConfig = null;
        _modelStamp = null;
        _reloadWhenShown = false;
        IsStale = false;
        GeneratedNotice = string.Empty;
        _pendingModelName = null;
        _pendingFocus = null;
        _modelLoading = false;
        _shownModelName = null;
        OnPropertyChanged(nameof(CanOpenFullViewer));
        _suppressModelSelection = true;
        try { SelectedModel = null; } finally { _suppressModelSelection = false; }
        if (_viewerReady) ScriptRequested?.Invoke(this, "cvClear()");
        Status = "Build a 3D model (.lox / .3d) to view it here.";
    }

    /// <summary>Rebuilds <see cref="Models"/> from the active thconfig's export-model targets + detected files.</summary>
    public void RefreshModels()
    {
        var cfg = _session?.ActiveThconfig?.FullPath;
        IReadOnlyList<Model3DOption> options = Array.Empty<Model3DOption>();
        if (cfg is not null && File.Exists(cfg))
        {
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(cfg)) ?? string.Empty;
                options = BuildModelOptions(File.ReadAllText(cfg), dir, File.Exists, DetectModelFiles(dir));
            }
            catch { /* unreadable thconfig → empty list */ }
        }

        // Mutate the existing collection in place so the ComboBox keeps a valid selection.
        Models.Clear();
        foreach (var o in options) Models.Add(o);
        if (CurrentModelPath is { } p) SyncSelectedModel(p);
    }

    /// <summary>Top-level .lox/.3d files next to the thconfig ("detected as valid file").</summary>
    private static IEnumerable<string> DetectModelFiles(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return Array.Empty<string>();
            return new DirectoryInfo(dir).EnumerateFiles("*.*", SearchOption.TopDirectoryOnly)
                .Where(f => IsViewable(f.Name))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.FullName)
                .ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>
    /// Pure list builder: every <c>export model</c> target with a viewable (.lox/.3d) output, in source
    /// order, followed by any other detected model files. Existence is decided by <paramref name="fileExists"/>.
    /// </summary>
    public static IReadOnlyList<Model3DOption> BuildModelOptions(
        string thconfigText, string thconfigDir, Func<string, bool> fileExists, IEnumerable<string> detectedFiles)
    {
        var list = new List<Model3DOption>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ex in ThconfigExportEditor.ParseExports(thconfigText))
        {
            // ExportTargetInfo.Title is "export <type> …"; keep only the model exports.
            if (!ex.Title.StartsWith("export model", StringComparison.Ordinal)) continue;
            if (string.IsNullOrWhiteSpace(ex.Output) || !IsViewable(ex.Output!)) continue;
            var full = ResolveOutput(thconfigDir, ex.Output!);
            if (!seen.Add(full)) continue;
            bool exists = SafeExists(fileExists, full);
            list.Add(new Model3DOption(Path.GetFileName(full) + (exists ? string.Empty : "  " + Tr.Get("M3D_NotBuilt")), full, exists));
        }

        foreach (var f in detectedFiles)
        {
            if (string.IsNullOrEmpty(f) || !IsViewable(f)) continue;
            var full = SafeFullPath(f);
            if (!seen.Add(full)) continue;
            list.Add(new Model3DOption(Path.GetFileName(full), full, true));
        }
        return list;
    }

    private static bool IsViewable(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".lox" or ".3d";
    }

    private static string ResolveOutput(string dir, string output)
    {
        var rel = output.Trim().Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar);
        try { return Path.GetFullPath(Path.IsPathRooted(rel) ? rel : Path.Combine(dir, rel)); }
        catch { return rel; }
    }

    private static string SafeFullPath(string p) { try { return Path.GetFullPath(p); } catch { return p; } }
    private static bool SafeExists(Func<string, bool> exists, string p) { try { return exists(p); } catch { return false; } }

    private static bool HasExt(string path, string ext) =>
        path.EndsWith(ext, StringComparison.OrdinalIgnoreCase);

    /// <summary>JSON-encode a string into a safe JS string literal for InvokeScript.</summary>
    private static string JsStr(string s) => JsonSerializer.Serialize(s);
}

/// <summary>One entry in the 3D-viewer model dropdown: a label + the model file path.</summary>
public sealed record Model3DOption(string Title, string Path, bool Exists)
{
    public override string ToString() => Title;   // ComboBox display without a DataTemplate
}

/// <summary>The full viewer window to open: its page's address, the window's title and the model's file name.</summary>
public sealed record FullViewerRequest(string Url, string Title, string ModelName);
