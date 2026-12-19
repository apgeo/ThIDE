// survey-domain analytics view-model. Reads the workspace semantic model
// (via IDocumentService) and the project-analytics feature toggle (via IAppSettingsService),
// projecting DataAnalytics results into bind-friendly rows. Heavy work is gated by the setting so
// big projects can turn it off (DATA performance switch).

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Semantics;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed record StatLine(string Label, string Value);
/// <summary>One chart bar; <see cref="BarWidth"/> is pre-scaled to pixels for the lightweight bar view.</summary>
public sealed record ChartBar(string Label, string Value, double Fraction)
{
    public double BarWidth => Math.Max(1, Fraction * 240);
}
public sealed record TeamRow(string Name, int Surveys, string Length);
public sealed record TripRow(string Date, int Surveys, string Length, string Members);
public sealed record FixedRow(string Station, string Kind, string Coordinates, string Cs, string Location,
    Therion.Core.SourceSpan Span);
/// <summary>One data-quality metric. <see cref="Filter"/> drills into the matching rows in the Object Browser.</summary>
public sealed record QualityRow(string Metric, int Count, BrowserFilter? Filter = null);

public sealed partial class DataAnalyticsViewModel : ObservableObject
{
    private readonly IDocumentService? _documents;
    private readonly IAppSettingsService? _settings;

    public ObservableCollection<StatLine> Statistics { get; } = new();
    public ObservableCollection<ChartBar> LengthBySurvey { get; } = new();
    public ObservableCollection<ChartBar> LengthByDate { get; } = new();
    public ObservableCollection<TeamRow> Team { get; } = new();
    public ObservableCollection<TripRow> Trips { get; } = new();
    public ObservableCollection<FixedRow> FixedPoints { get; } = new();
    public ObservableCollection<QualityRow> Quality { get; } = new();

    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _summary = "—";

    public DataAnalyticsViewModel() { } // design-time

    public DataAnalyticsViewModel(IDocumentService documents, IAppSettingsService settings,
        IWorkspaceSession? session = null)
    {
        _documents = documents;
        _settings = settings;
        // Rebuilt only while one of its tabs is shown (else when next shown).
        _documents.DocumentChanged += (_, _) => RequestIfModelChanged();
        // The graph rebuilt from unsaved buffers (typing, or a dirty tab closed with "Don't save")
        // raises only BuffersRevalidated: without it the figures kept a discarded edit until Refresh.
        if (session is not null) session.BuffersRevalidated += (_, _) => Gate.Request();
        _settings.Changed += (_, _) => Gate.Request();
        Gate.RefreshNow();
    }

    private RefreshGate? _gate;
    /// <summary>Holds rebuilds while no analytics tab is shown (the view reports it).</summary>
    public RefreshGate Gate => _gate ??= RefreshGate.Computed(PrepareRebuild, Apply).Named("Analytics");

    /// <summary>The model the figures describe (set when they are swapped in, so a failed build is retried).</summary>
    private WorkspaceSemanticModel? _built;
    /// <summary>The model of the build last started.</summary>
    private WorkspaceSemanticModel? _building;

    /// <summary>Test seam: runs in the build, before the figures are computed.</summary>
    internal Action? BeforeCompute { get; set; }

    // A tab switch or a re-parse of the active file raises DocumentChanged without a new project model.
    private void RequestIfModelChanged()
    {
        var ws = _documents?.Workspace;
        if (ReferenceEquals(ws, _built)) return;
        if (ReferenceEquals(ws, _building) && !Gate.IsIdle) return;   // being built now
        Gate.Request();
    }

    [RelayCommand] private void Refresh() => Gate.RefreshNow();

    [RelayCommand] private void CopyStatistics() =>
        ClipboardHelper.SetText(DataExport.ToMarkdown(new[] { "Metric", "Value" },
            Statistics.Select(s => (IReadOnlyList<string>)new[] { s.Label, s.Value })));

    [RelayCommand] private void CopyTeam() =>
        ClipboardHelper.SetText(DataExport.ToCsv(new[] { "Name", "Surveys", "Length" },
            Team.Select(t => (IReadOnlyList<string>)new[] { t.Name, t.Surveys.ToString(), t.Length })));

    /// <summary>Jump to an entrance / fixed-point's declaration (double-click in the Entrances grid).</summary>
    [RelayCommand]
    private void OpenFixedPoint(FixedRow? row)
    {
        if (row is { Span: { IsEmpty: false } span }) _ = _documents?.NavigateToSpanAsync(span);
    }

    [RelayCommand] private void CopyFixedPoints() =>
        ClipboardHelper.SetText(DataExport.ToCsv(new[] { "Station", "Kind", "Coordinates", "CRS", "Location" },
            FixedPoints.Select(f => (IReadOnlyList<string>)new[] { f.Station, f.Kind, f.Coordinates, f.Cs, f.Location })));

    /// <summary>The analytics of one snapshot, computed on a pool thread and swapped in at once.</summary>
    private sealed class Built
    {
        public WorkspaceSemanticModel? Model;
        public bool Enabled;
        public string Summary = string.Empty;
        public readonly List<StatLine> Statistics = new();
        public readonly List<ChartBar> LengthBySurvey = new();
        public readonly List<ChartBar> LengthByDate = new();
        public readonly List<TeamRow> Team = new();
        public readonly List<TripRow> Trips = new();
        public readonly List<FixedRow> FixedPoints = new();
        public readonly List<QualityRow> Quality = new();
    }

    // Captures the snapshot and the switch on the UI thread; the figures are computed on a pool thread.
    private Func<System.Threading.CancellationToken, Built> PrepareRebuild()
    {
        bool enabled = _settings?.Current.EnableProjectAnalytics ?? true;
        var model = _documents?.Workspace;
        _building = model;
        var before = BeforeCompute;
        return ct => { before?.Invoke(); return Compute(enabled, model, ct); };
    }

    private static Built Compute(bool enabled, WorkspaceSemanticModel? model, System.Threading.CancellationToken ct)
    {
        var b = new Built { Model = model, Enabled = enabled };
        if (!enabled) { b.Summary = ThIDE.Resources.Tr.Get("Proj_AnalyticsOff"); return b; }
        if (model is null || model.PerFile.Count == 0) { b.Summary = "No project open."; return b; }

        BuildStatistics(b, model);
        ct.ThrowIfCancellationRequested();
        BuildCharts(b, model);
        ct.ThrowIfCancellationRequested();
        BuildTeam(b, model);
        BuildFixedPoints(b, model);
        ct.ThrowIfCancellationRequested();
        BuildQuality(b, model);
        b.Summary = $"{b.Statistics.Count} metrics · {b.Team.Count} people · {b.FixedPoints.Count} fixed/entrance points";
        return b;
    }

    private void Apply(Built b)
    {
        _built = b.Model;
        IsEnabled = b.Enabled;
        Fill(Statistics, b.Statistics);
        Fill(LengthBySurvey, b.LengthBySurvey);
        Fill(LengthByDate, b.LengthByDate);
        Fill(Team, b.Team);
        Fill(Trips, b.Trips);
        Fill(FixedPoints, b.FixedPoints);
        Fill(Quality, b.Quality);
        Summary = b.Summary;

        static void Fill<T>(ObservableCollection<T> target, List<T> rows)
        {
            target.Clear();
            foreach (var r in rows) target.Add(r);
        }
    }

    private static void BuildStatistics(Built b, WorkspaceSemanticModel model)
    {
        var t = DataAnalytics.ComputeDetailedTotals(model);
        b.Statistics.Add(new("Surveys", t.Surveys.ToString()));
        b.Statistics.Add(new("Stations", t.Stations.ToString()));
        b.Statistics.Add(new("Legs (shots)", t.Shots.ToString()));
        b.Statistics.Add(new("Splay shots", t.SplayShots.ToString()));
        b.Statistics.Add(new("Duplicate shots", t.DuplicateShots.ToString()));
        b.Statistics.Add(new("Surface shots", t.SurfaceShots.ToString()));
        b.Statistics.Add(new("Total length", ProjectFormat.Length(t.TotalLength)));
        b.Statistics.Add(new("  underground", ProjectFormat.Length(t.UndergroundLength)));
        b.Statistics.Add(new("  surface", ProjectFormat.Length(t.SurfaceLength)));
        b.Statistics.Add(new("  duplicate (excl.)", ProjectFormat.Length(t.DuplicateLength)));
        b.Statistics.Add(new("  splay (excl.)", ProjectFormat.Length(t.SplayLength)));
        b.Statistics.Add(new("Vertical range", ProjectFormat.Length(t.VerticalRange)));
        if (t.HighestStation is not null) b.Statistics.Add(new("  highest station", t.HighestStation));
        if (t.LowestStation is not null) b.Statistics.Add(new("  lowest station", t.LowestStation));
        b.Statistics.Add(new("Horizontal extent", $"{ProjectFormat.Length(t.EastWestExtent)} E–W · {ProjectFormat.Length(t.NorthSouthExtent)} N–S"));
        b.Statistics.Add(new("Entrances", t.Entrances.ToString()));
        b.Statistics.Add(new("Fixed points", t.FixedPoints.ToString()));
    }

    private static void BuildCharts(Built b, WorkspaceSemanticModel model)
    {
        Fill(b.LengthBySurvey, DataAnalytics.LengthBySurvey(model).Take(30)
            .Select(b => (b.Key, b.Length)));
        Fill(b.LengthByDate, DataAnalytics.LengthByDate(model)
            .Select(b => (b.Key, b.Length)));

        static void Fill(List<ChartBar> target, IEnumerable<(string Key, double Length)> src)
        {
            var list = src.ToList();
            double max = list.Count == 0 ? 0 : list.Max(b => b.Length);
            foreach (var (key, len) in list)
                target.Add(new ChartBar(key, ProjectFormat.Length(len),
                    max > 0 ? Math.Clamp(len / max, 0, 1) : 0));
        }
    }

    private static void BuildTeam(Built b, WorkspaceSemanticModel model)
    {
        foreach (var m in DataAnalytics.TeamMembers(model))
            b.Team.Add(new TeamRow(m.Name, m.Surveys, ProjectFormat.Length(m.Length)));
        foreach (var e in DataAnalytics.Trips(model))
            b.Trips.Add(new TripRow(e.Date, e.Surveys, ProjectFormat.Length(e.Length),
                string.Join(", ", e.Members)));
    }

    private static void BuildFixedPoints(Built b, WorkspaceSemanticModel model)
    {
        foreach (var f in DataAnalytics.FixedPoints(model))
        {
            string coords = f.X is not null && f.Y is not null
                ? $"{Fmt(f.X)} {Fmt(f.Y)} {Fmt(f.Z)}"
                : "—";
            string kind = (f.IsFixed, f.IsEntrance) switch
            {
                (true, true) => "fixed entrance",
                (true, false) => "fixed",
                (false, true) => "entrance",
                _ => "",
            };
            b.FixedPoints.Add(new FixedRow(f.Station, kind, coords, f.Cs,
                $"{System.IO.Path.GetFileName(f.File)}:{f.Line}", f.Span));
        }
    }

    private static void BuildQuality(Built b, WorkspaceSemanticModel model)
    {
        var q = DataAnalytics.DataQuality(model);
        // Each metric carries a drill-down filter that reproduces its count in the Object Browser:
        // the same predicate the count is computed from, so the two never diverge.
        // The leg rows leave splays out (they have their own row), so "Total legs" agrees with the
        // "Legs (shots)" figure on Statistics.
        b.Quality.Add(Q("Total legs", q.TotalLegs, BrowserTab.Shots, Leg(_ => true)));
        b.Quality.Add(Q("Zero-length legs", q.ZeroLength, BrowserTab.Shots, Leg(DataQualityChecks.IsZeroLength)));
        b.Quality.Add(Q("Legs missing length", q.MissingLength, BrowserTab.Shots, Leg(DataQualityChecks.IsMissingLength)));
        b.Quality.Add(Q("Legs missing compass", q.MissingCompass, BrowserTab.Shots, Leg(DataQualityChecks.IsMissingCompass)));
        b.Quality.Add(Q("Legs missing clino", q.MissingClino, BrowserTab.Shots, Leg(DataQualityChecks.IsMissingClino)));
        b.Quality.Add(Q("Legs without backsight style", q.NoBacksight, BrowserTab.Shots, Leg(DataQualityChecks.HasNoBacksight)));
        b.Quality.Add(Q("Legs without LRUD", q.NoLrud, BrowserTab.Shots, Leg(DataQualityChecks.HasNoLrud)));
        b.Quality.Add(Q("Steep legs (80–90°)", q.SteepLegs, BrowserTab.Shots, Leg(DataQualityChecks.IsSteep)));
        b.Quality.Add(Q("Splay shots", q.SplayShots, BrowserTab.Shots, Shot(DataQualityChecks.IsSplay)));
        b.Quality.Add(Q("Duplicate shots", q.DuplicateShots, BrowserTab.Shots, Shot(DataQualityChecks.IsDuplicate)));
        b.Quality.Add(Q("Undated surveys", q.UndatedSurveys, BrowserTab.Surveys, Survey(DataQualityChecks.IsUndated)));
        b.Quality.Add(Q("Surveys without team", q.TeamlessSurveys, BrowserTab.Surveys, Survey(DataQualityChecks.IsTeamless)));

        static QualityRow Q(string metric, int count, BrowserTab tab, Func<object, bool> predicate) =>
            new(metric, count, new BrowserFilter(tab, metric, predicate));
        static Func<object, bool> Shot(Func<ShotSymbol, bool> p) => o => o is ShotRow { Source: { } s } && p(s);
        static Func<object, bool> Leg(Func<ShotSymbol, bool> p) => Shot(s => DataQualityChecks.IsLeg(s) && p(s));
        static Func<object, bool> Survey(Func<SurveySymbol, bool> p) => o => o is SurveyEntityRow { Source: { } s } && p(s);
    }

    /// <summary>Raised when a Quality metric is clicked — carries the Object Browser drill-down filter.</summary>
    public event EventHandler<BrowserFilter>? QualityDrilldownRequested;

    /// <summary>Click handler for a Quality metric hyperlink: routes its filter to the Object Browser.</summary>
    [RelayCommand]
    private void ShowQuality(QualityRow? row)
    {
        if (row?.Filter is { } filter) QualityDrilldownRequested?.Invoke(this, filter);
    }

    private static string Fmt(double? v) =>
        v is { } d ? d.ToString("0.##", CultureInfo.InvariantCulture) : "—";
}
