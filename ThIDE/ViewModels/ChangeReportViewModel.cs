// "What changed": the survey data a range of commits added, removed or corrected, per survey, per team
// member and per commit, with totals, the fixed points and files touched. Opened after a Sync or Pull
// that brought in teammates' work ("See what changed"), and from History (since a commit, or between
// two). Computed by Therion.Workspace.History through IGitSurveyService; exported as Markdown or CSV.
// The legs the report shows as added or removed become the new passages the 3D viewer and the Mainline
// Preview highlight; "Show in 3D" on a survey or a team member frames theirs.

using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <param name="Key">The survey's full name as the report gives it (empty for the top level).</param>
/// <param name="CanShow3D">The survey has new or removed legs to frame in the 3D viewer.</param>
public sealed record ReportSurveyItem(string Survey, string Title, string Change, string Shots, string Length, string Net, string Stations, string Team, string Dates, string Key = "", bool CanShow3D = false)
{
    public static ReportSurveyItem From(SurveyReportRow s, bool canShow3D = false) => new(
        s.Survey.Length == 0 ? Tr.Get("Git_Report_TopLevel") : s.Survey, s.Title ?? "", ChangeReportViewModel.Kind(s.Kind),
        "+" + ChangeReportViewModel.N(s.ShotsAdded) + " / −" + ChangeReportViewModel.N(s.ShotsRemoved) + (s.ShotsChanged > 0 ? " / " + string.Format(Tr.Culture, Tr.Get("Git_Report_CorrectedFmt"), s.ShotsChanged) : ""),
        "+" + ChangeReportViewModel.M(s.LengthAdded) + " / −" + ChangeReportViewModel.M(s.LengthRemoved), ChangeReportViewModel.Signed(s.LengthChange),
        "+" + ChangeReportViewModel.N(s.StationsAdded) + (s.StationsMoved > 0 ? " / " + string.Format(Tr.Culture, Tr.Get("Git_Report_MovedFmt"), s.StationsMoved) : ""),
        string.Join(", ", s.Team), IsoDates.Range(s.Dates) ?? "", s.Survey, canShow3D);
}
public sealed record ReportTeamItem(string Name, string Shots, string Length, string Surveys, bool CanShow3D = false);
public sealed record ReportCommitItem(string Id, string Author, string Date, string Subject, string Shots, string Length, string Net);
public sealed record ReportLineItem(string Text);

public sealed partial class ChangeReportViewModel : ObservableObject
{
    private readonly IGitSurveyService? _survey;
    private readonly IGitSyncService? _sync;
    private readonly IPassageHighlightService? _highlight;
    private CancellationTokenSource? _cts;
    private int _generation;

    public ChangeReportViewModel() { } // design-time

    public ChangeReportViewModel(IGitSurveyService survey, IGitSyncService? sync = null, IPassageHighlightService? highlight = null)
    {
        _survey = survey;
        _sync = sync;
        _highlight = highlight;
        SetMessage(Tr.Get("Git_Report_Hint"));
        if (sync is not null)
        {
            sync.WhatChangedRequested += (_, r) => OnUi(() => _ = ShowAsync(r));
            sync.StateChanged += (_, _) => OnUi(() => HasLastIncoming = sync.LastIncoming is not null);
        }
    }

    /// <summary>Raised to show the report view.</summary>
    public event EventHandler? ShowRequested;

    public ObservableCollection<ReportSurveyItem> Surveys { get; } = new();
    public ObservableCollection<ReportTeamItem> Team { get; } = new();
    public ObservableCollection<ReportCommitItem> Commits { get; } = new();
    public ObservableCollection<ReportLineItem> Other { get; } = new();

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _rangeText = "";
    [ObservableProperty] private string _totalsText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _hasMessage;
    [ObservableProperty] private bool _hasReport;
    [ObservableProperty] private bool _hasLastIncoming;
    [ObservableProperty] private bool _hasTeam;
    [ObservableProperty] private bool _hasCommits;
    [ObservableProperty] private bool _hasOther;
    [ObservableProperty] private string _commitsNote = "";

    /// <summary>The report shown, for export.</summary>
    public ChangeReport? Report { get; private set; }

    /// <summary>A file name for the export of the shown report.</summary>
    public string ExportName(string extension) =>
        "what-changed-" + Short(Report?.From ?? "") + "-" + Short(Report?.To ?? "") + extension;

    /// <summary>Computes and shows the report for <paramref name="range"/>.</summary>
    public async Task ShowAsync(ChangeRange range)
    {
        ShowRequested?.Invoke(this, EventArgs.Empty);
        var generation = ++_generation;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        Clear();
        Title = range.Title;
        RangeText = Short(range.From) + " → " + Short(range.To);
        IsBusy = true;
        SetMessage(Tr.Get("Git_Report_Working"));
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.WhatChanged);
        try
        {
            if (_survey is null || await _survey.ContextAsync().ConfigureAwait(true) is not { } ctx)
            {
                SetMessage(Tr.Get("Git_History_NotReady"));
                return;
            }
            var report = await _survey.BuildReportAsync(ctx, range.From, range.To, cts.Token).ConfigureAwait(true);
            if (generation != _generation) return;
            Fill(report);
            SetMessage(report.Surveys.IsEmpty && report.Fixes.IsEmpty ? Tr.Get("Git_Report_NoSurveyChanges") : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            if (generation == _generation) SetMessage(string.Format(Tr.Culture, Tr.Get("Git_Panel_ErrorFmt"), ex.Message));
        }
        finally
        {
            if (generation == _generation) IsBusy = false;
        }
    }

    [RelayCommand]
    private void ShowLastIncoming() => _sync?.ShowLastIncoming();

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Frames the new (and removed) legs of a survey row in the 3D viewer.</summary>
    [RelayCommand]
    private void ShowSurveyIn3D(ReportSurveyItem? item)
    {
        if (item is null || Report is not { } r) return;
        _highlight?.Focus([.. PassageHighlight.OfSurvey(r.Legs, item.Key)], item.Survey);
    }

    /// <summary>Frames the legs of the centrelines a team member surveyed in the 3D viewer.</summary>
    [RelayCommand]
    private void ShowTeamIn3D(ReportTeamItem? item)
    {
        if (item is null || Report is not { } r) return;
        _highlight?.Focus([.. PassageHighlight.OfTeamMember(r.Legs, item.Name)], item.Name);
    }

    private void Clear()
    {
        Report = null;
        HasReport = false;
        Surveys.Clear();
        Team.Clear();
        Commits.Clear();
        Other.Clear();
        TotalsText = "";
        CommitsNote = "";
        HasTeam = HasCommits = HasOther = false;
    }

    private void SetMessage(string text)
    {
        Message = text;
        HasMessage = text.Length > 0;
    }

    internal static string M(double metres) => metres.ToString("0.0", Tr.Culture);
    internal static string Signed(double metres) => (metres > 0 ? "+" : "") + M(metres);
    internal static string N(int n) => n.ToString(Tr.Culture);
    private static string Short(string rev) => rev.Length == 40 ? rev[..7] : rev;
    internal static string Kind(ChangeKind k) => Tr.Get("Git_Report_" + k);

    private void Fill(ChangeReport report)
    {
        Report = report;
        var t = report.Totals;
        TotalsText = string.Format(Tr.Culture, Tr.Get("Git_Report_TotalsFmt"),
            N(t.SurveysAdded), N(t.SurveysChanged), N(t.SurveysRemoved), N(t.ShotsAdded), M(t.LengthAdded),
            N(t.ShotsRemoved), M(t.LengthRemoved), N(t.ShotsChanged), Signed(t.LengthChange), N(t.StationsAdded), N(t.StationsMoved));
        foreach (var s in report.Surveys)
            Surveys.Add(ReportSurveyItem.From(s, _highlight is not null && PassageHighlight.OfSurvey(report.Legs, s.Survey).Any()));
        foreach (var r in report.Team)
            Team.Add(new ReportTeamItem(r.Name, N(r.ShotsAdded), M(r.LengthAdded), string.Join(", ", r.Surveys),
                _highlight is not null && PassageHighlight.OfTeamMember(report.Legs, r.Name).Any()));
        foreach (var c in report.Commits)
            Commits.Add(new ReportCommitItem(Short(c.Commit.Id), c.Commit.Author,
                c.Commit.Date?.LocalDateTime.ToString("d", Tr.Culture) ?? "", c.Commit.Subject,
                "+" + N(c.ShotsAdded), "+" + M(c.LengthAdded), Signed(c.LengthChange)));
        if (report.Commits.Length >= GitSurveyService.MaxCommitRows)
            CommitsNote = string.Format(Tr.Culture, Tr.Get("Git_Report_CommitsCappedFmt"), GitSurveyService.MaxCommitRows);
        foreach (var f in report.Fixes)
            Other.Add(new ReportLineItem(string.Format(Tr.Culture, Tr.Get("Git_Report_FixFmt"), f.Station, Kind(f.Kind), f.Cs ?? Tr.Get("Git_Report_LocalCs"))));
        foreach (var f in report.Files)
            Other.Add(new ReportLineItem(Tr.Get("Git_Report_File" + f.Kind) + "  " + f.Path + (f.OldPath is { } old ? "  ← " + old : "")));
        foreach (var p in report.Problems.Where(p => p.Side == ChangeSide.After))
            Other.Add(new ReportLineItem(string.Format(Tr.Culture, Tr.Get("Git_Report_ProblemFmt"), p.Problem.File, p.Problem.Message)));
        HasTeam = Team.Count > 0;
        HasCommits = Commits.Count > 0;
        HasOther = Other.Count > 0;
        HasReport = true;
        _highlight?.Set(report.Legs, Title);
    }

    // ---- export ------------------------------------------------------------------------------

    private static string? Label(string name) => Tr.Find("Git_Report_Col_" + name);

    /// <summary>The shown report as Markdown, in the app's language; empty when none is shown.</summary>
    public string ToMarkdown() => Report is { } r ? ChangeReportExport.ToMarkdown(r, Label, Tr.Culture) : "";

    /// <summary>The shown report as CSV (numbers with a dot); empty when none is shown.</summary>
    public string ToCsv() => Report is { } r ? ChangeReportExport.ToCsv(r, Label) : "";

    private static void OnUi(Action action)
    {
        if (Avalonia.Application.Current is null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }
}
