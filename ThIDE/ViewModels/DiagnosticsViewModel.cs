// Implementation Plan §7.3 — Diagnostics panel ViewModel.
// Aggregates parser + semantic + compile diagnostics into a single list for the Diagnostics tool
// window. adds search, severity/category filtering, per-code suppression and F8
// next/prev navigation; surfaces a plain-language explanation + thbook link per code.

using Therion.Workspace.Editing;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed record DiagnosticRow(
    string Code,
    string Severity,
    string Message,
    string File,
    int Line,
    int Column,
    SourceSpan Span)
{
    /// <summary>The severity in the UI language (the Severity column); <see cref="Severity"/> stays the enum name.</summary>
    public string SeverityText => ThIDE.Resources.Tr.Get("Diag_Sev_" + Severity);

    /// <summary>Just the file name (the dedicated File Name column, #3).</summary>
    public string FileName => string.IsNullOrEmpty(File) ? string.Empty : System.IO.Path.GetFileName(File);

    /// <summary>Tab-separated row text for clipboard copy (#3).</summary>
    public string ToClipboardText() => $"{Severity}\t{Code}\t{FileName}\t{Line}\t{Message}";
}

public partial class DiagnosticsViewModel : ViewModelBase
{
    // Reference-resolution codes: the "References" category filter narrows to these.
    private static readonly HashSet<string> ReferenceCodes = new(StringComparer.Ordinal)
    {
        "TH_SEM_001", "TH_SEM_003", "TH_SEM_014", "TH_SEM_016", "TH_WS_001",
    };

    private readonly IThbookDocumentationService? _docs;
    private IReadOnlyList<DiagnosticRow> _allRows = Array.Empty<DiagnosticRow>();
    private readonly HashSet<string> _suppressed = new(StringComparer.Ordinal);

    [ObservableProperty] private IReadOnlyList<DiagnosticRow> _rows = Array.Empty<DiagnosticRow>();
    [ObservableProperty] private int _errorCount;
    [ObservableProperty] private int _warningCount;
    [ObservableProperty] private DiagnosticRow? _selected;
    [ObservableProperty] private bool _showProjectScope;

    // ---- filters ----
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _showErrors = true;
    [ObservableProperty] private bool _showWarnings = true;
    [ObservableProperty] private bool _showInfos = true;
    [ObservableProperty] private bool _onlyReferences;
    [ObservableProperty] private int _suppressedCount;

    public bool HasSuppressions => SuppressedCount > 0;
    partial void OnSuppressedCountChanged(int value) => OnPropertyChanged(nameof(HasSuppressions));

    /// <summary>True when there is at least one error or warning (drives the status-bar badge).</summary>
    public bool HasProblems => ErrorCount > 0 || WarningCount > 0;
    partial void OnErrorCountChanged(int value) => OnPropertyChanged(nameof(HasProblems));
    partial void OnWarningCountChanged(int value) => OnPropertyChanged(nameof(HasProblems));

    // ---- explanation of the selected diagnostic ----
    [ObservableProperty] private string _selectedExplanation = string.Empty;
    [ObservableProperty] private string _selectedExample = string.Empty;
    [ObservableProperty] private bool _hasExplanation;
    [ObservableProperty] private bool _hasExample;
    [ObservableProperty] private bool _hasDocLink;
    private string? _selectedDocTerm;

    /// <summary>Number of distinct files that have at least one warning or error (#3).</summary>
    [ObservableProperty] private int _filesWithIssues;

    public DiagnosticsViewModel() { Gate = RefreshGate.Computed(PrepareRows, ApplyRows).Named("Diagnostics"); } // design-time
    public DiagnosticsViewModel(IThbookDocumentationService? docs, ILanguageService? language = null)
    {
        Gate = RefreshGate.Computed(PrepareRows, ApplyRows).Named("Diagnostics");
        _docs = docs;
        // The roll-up is composed from localized fragments read on each get, so re-raise it when the
        // UI language changes and it re-renders live in the new language; the rows' messages likewise.
        if (language is not null) language.LanguageChanged += (_, _) => { Load(All); UpdateExplanation(Selected); OnPropertyChanged(nameof(SummaryText)); };
    }

    private static string T(string key) => ThIDE.Resources.Tr.Get(key);

    /// <summary>Human-readable roll-up shown beside the scope toggle (#3).</summary>
    public string SummaryText
    {
        get
        {
            if (ErrorCount == 0 && WarningCount == 0) return T("Diag_SummaryNone");
            string warns = string.Format(T(WarningCount == 1 ? "Diag_SummaryWarn1" : "Diag_SummaryWarnN"), WarningCount);
            string errs = string.Format(T(ErrorCount == 1 ? "Diag_SummaryErr1" : "Diag_SummaryErrN"), ErrorCount);
            string files = string.Format(T(FilesWithIssues == 1 ? "Diag_SummaryFile1" : "Diag_SummaryFileN"), FilesWithIssues);
            string suff = SuppressedCount > 0 ? ThIDE.Resources.Tr.Plural("Diag_SummarySuppressedFmt", SuppressedCount) : "";
            return string.Format(T("Diag_SummaryFmt"), warns, errs, files) + suff;
        }
    }

    public event EventHandler<DiagnosticRow>? NavigateRequested;
    /// <summary>Raised when <see cref="ShowProjectScope"/> changes, so the shell can reload with the correct scope.</summary>
    public event EventHandler? ScopeChanged;

    partial void OnShowProjectScopeChanged(bool value) => ScopeChanged?.Invoke(this, EventArgs.Empty);
    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnShowErrorsChanged(bool value) => ApplyFilter();
    partial void OnShowWarningsChanged(bool value) => ApplyFilter();
    partial void OnShowInfosChanged(bool value) => ApplyFilter();
    partial void OnOnlyReferencesChanged(bool value) => ApplyFilter();
    partial void OnSelectedChanged(DiagnosticRow? value)
    {
        UpdateExplanation(value);
        OnPropertyChanged(nameof(CanFixAllSelected));
        OnPropertyChanged(nameof(FixAllHeader));
    }

    /// <summary>Every diagnostic last loaded, unfiltered (fix-all reads their hints).</summary>
    public IReadOnlyList<Diagnostic> All { get; private set; } = Array.Empty<Diagnostic>();

    /// <summary>Raised by Fix on a row; the shell applies the row's fix.</summary>
    public event EventHandler<Diagnostic>? FixRequested;
    /// <summary>Raised by Fix all; the argument is the diagnostic code.</summary>
    public event EventHandler<string>? FixAllRequested;

    /// <summary>The selected row's code has a fix that may be applied everywhere.</summary>
    public bool CanFixAllSelected => Selected is { } r
        && All.FirstOrDefault(d => d.Span == r.Span && d.Code.Value == r.Code) is { } d
        && Therion.Workspace.Fixes.CodeFixes.CanBatchFix(d);
    public string FixAllHeader => Selected is { } r ? string.Format(ThIDE.Resources.Tr.Get("Diag_FixAll"), r.Code) : string.Empty;

    [RelayCommand]
    private void FixSelected()
    {
        if (Selected is { } row && All.FirstOrDefault(d => d.Span == row.Span && d.Code.Value == row.Code) is { } d)
            FixRequested?.Invoke(this, d);
    }

    [RelayCommand]
    private void FixAllSelectedCode()
    {
        if (CanFixAllSelected) FixAllRequested?.Invoke(this, Selected!.Code);
    }

    /// <summary>Holds the row rebuild while the panel is not shown; the counts above stay live.</summary>
    public RefreshGate Gate { get; }

    public void Load(IEnumerable<Diagnostic> diagnostics)
    {
        All = diagnostics as IReadOnlyList<Diagnostic> ?? diagnostics.ToList();

        // Totals reflect ALL diagnostics (badge counts), independent of the visible filter. They are
        // cheap and shown outside the panel (status bar, dashboard), so they are always current.
        int errors = 0, warnings = 0;
        var files = new HashSet<string>(FilePaths.Comparer);
        foreach (var d in All)
        {
            if (d.Severity == DiagnosticSeverity.Error) errors++;
            else if (d.Severity == DiagnosticSeverity.Warning) warnings++;
            else continue;
            if (!string.IsNullOrEmpty(d.Span.FilePath)) files.Add(d.Span.FilePath);
        }
        ErrorCount = errors;
        WarningCount = warnings;
        FilesWithIssues = files.Count;
        OnPropertyChanged(nameof(SummaryText));

        // The rows (localized message, sort, filter) are built when the panel is shown.
        Gate.Request();
    }

    /// <summary>
    /// Builds the rows now if they are behind: commands that read them while the panel is hidden, or
    /// while a rebuild is queued or running on a pool thread (the list shown is then the old one).
    /// </summary>
    private void EnsureRows()
    {
        if (Gate.IsStale || !Gate.IsIdle) Gate.RefreshNow();
    }

    // The rows (localized message, sorted by file and line) are built on a pool thread from the
    // immutable diagnostics list; the UI thread only filters the ready list.
    private Func<System.Threading.CancellationToken, List<DiagnosticRow>> PrepareRows()
    {
        var all = All;
        return ct => BuildRows(all, ct);
    }

    internal static List<DiagnosticRow> BuildRows(IReadOnlyList<Diagnostic> all, System.Threading.CancellationToken ct)
    {
        var rows = new List<DiagnosticRow>(all.Count);
        foreach (var d in all)
        {
            if ((rows.Count & 1023) == 0) ct.ThrowIfCancellationRequested();
            rows.Add(new DiagnosticRow(
                d.Code, d.Severity.ToString(), ThIDE.Resources.DiagnosticText.Message(d),
                d.Span.FilePath ?? string.Empty, d.Span.Start.Line, d.Span.Start.Column, d.Span));
        }
        return rows.OrderBy(r => r.File, StringComparer.Ordinal).ThenBy(r => r.Line).ToList();
    }

    private void ApplyRows(List<DiagnosticRow> rows)
    {
        _allRows = rows;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = SearchText?.Trim() ?? string.Empty;
        IEnumerable<DiagnosticRow> rows = _allRows;

        if (_suppressed.Count > 0) rows = rows.Where(r => !_suppressed.Contains(r.Code));
        if (OnlyReferences) rows = rows.Where(r => ReferenceCodes.Contains(r.Code));
        rows = rows.Where(r => SeverityVisible(r.Severity));
        if (q.Length > 0)
            rows = rows.Where(r =>
                r.Message.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Code.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.FileName.Contains(q, StringComparison.OrdinalIgnoreCase));

        Rows = rows.ToList();
        SuppressedCount = _suppressed.Count;
        OnPropertyChanged(nameof(SummaryText));
    }

    private bool SeverityVisible(string severity) => severity switch
    {
        nameof(DiagnosticSeverity.Error) => ShowErrors,
        nameof(DiagnosticSeverity.Warning) => ShowWarnings,
        _ => ShowInfos,
    };

    private void UpdateExplanation(DiagnosticRow? row)
    {
        var ex = row is null ? null : DiagnosticExplanations.For(row.Code);
        SelectedExplanation = ex is null ? string.Empty : ExplanationText(row!.Code, ex.Summary);
        SelectedExample = ex?.Example ?? string.Empty;
        HasExplanation = ex is not null;
        HasExample = !string.IsNullOrEmpty(ex?.Example);
        _selectedDocTerm = ex?.DocTerm;
        HasDocLink = _docs is { IsAvailable: true } && !string.IsNullOrEmpty(_selectedDocTerm)
                     && _docs.TryGetPage(_selectedDocTerm!, out _);
    }

    /// <summary>
    /// The library's English explanation of <paramref name="code"/> in the UI language: the resx holds
    /// one Diag_Explain_&lt;code&gt; per explained code; a code without one keeps <paramref name="english"/>.
    /// </summary>
    public static string ExplanationText(string code, string english) =>
        ThIDE.Resources.Tr.Find("Diag_Explain_" + code) is { Length: > 0 } text ? text : english;

    /// <summary>All rows as text for "Copy All" (#3).</summary>
    public string AllRowsAsText()
    {
        EnsureRows();
        return string.Join(Environment.NewLine, Rows.Select(r => r.ToClipboardText()));
    }

    public void Clear() => Load(ImmutableArray<Diagnostic>.Empty);

    [RelayCommand]
    private void Navigate(DiagnosticRow? row)
    {
        if (row is null) return;
        NavigateRequested?.Invoke(this, row);
    }

    /// <summary>hide every diagnostic sharing the selected row's code for this session.</summary>
    [RelayCommand]
    private void SuppressSelectedCode()
    {
        if (Selected?.Code is { Length: > 0 } code && _suppressed.Add(code)) ApplyFilter();
    }

    [RelayCommand]
    private void ClearSuppressions()
    {
        if (_suppressed.Count == 0) return;
        _suppressed.Clear();
        ApplyFilter();
    }

    /// <summary>open the thbook page for the selected diagnostic's topic.</summary>
    [RelayCommand]
    private void OpenDocs()
    {
        if (!string.IsNullOrEmpty(_selectedDocTerm)) _docs?.Open(_selectedDocTerm!);
    }

    /// <summary>F8 / Shift+F8: select and navigate to the next / previous visible diagnostic.</summary>
    public void GoToAdjacent(bool forward)
    {
        EnsureRows();
        if (Rows.Count == 0) return;
        int idx = Selected is null ? -1 : IndexOf(Rows, Selected);
        int next = forward ? (idx + 1) % Rows.Count : (idx - 1 + Rows.Count) % Rows.Count;
        Selected = Rows[next];
        NavigateRequested?.Invoke(this, Rows[next]);
    }

    private static int IndexOf(IReadOnlyList<DiagnosticRow> rows, DiagnosticRow row)
    {
        for (int i = 0; i < rows.Count; i++) if (ReferenceEquals(rows[i], row)) return i;
        return -1;
    }
}
