// "The project as it was": builds the project of a commit or a tag with Therion in a temporary folder and
// shows its lengths and counts beside today's, the difference per survey, and its maps and models beside
// today's. Started from History, the tags, the Git menu or the command palette. One at a time; the normal
// build can run meanwhile. The temporary folder lasts while its result is shown: until another version is
// built, Remove is pressed, the project is closed or the app ends.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Build.Isolation;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>One number then and today.</summary>
public sealed record PastTotalItem(string Name, string Then, string Today, string Difference);

/// <summary>A file the old version's build wrote, and today's of the same name.</summary>
public sealed record PastOutputItem(PastBuildOutput Output, string Name, string Kind, string TodayText)
{
    public bool HasToday => Output.TodayPath is not null;
    public string OpenThenName => string.Format(Tr.Culture, Tr.Get("Past_OpenThenNameFmt"), Name);
    public string OpenTodayName => string.Format(Tr.Culture, Tr.Get("Past_OpenTodayNameFmt"), Name);
}

public sealed partial class PastBuildViewModel : ObservableObject, IDisposable
{
    private readonly IPastBuildService? _service;
    private readonly IPastBuildDialogs? _dialogs;
    private readonly Func<string, string, Task<bool>>? _ensureTrusted;
    private readonly Func<string, bool>? _isTrusted;
    private readonly object _logGate = new();
    private readonly List<string> _logPending = [];
    private bool _logScheduled;
    private bool _projectChanged;
    private CancellationTokenSource? _cts;
    private PastBuildCopy? _copy;
    private PastComparison? _comparison;

    public PastBuildViewModel() { } // design-time

    /// <param name="ensureTrusted">The trust gate: folder and reason to answer.</param>
    /// <param name="sync">Whose list of tags can ask for a build.</param>
    /// <param name="isTrusted">Whether a folder is trusted already (null: never), without asking.</param>
    public PastBuildViewModel(IPastBuildService service, IPastBuildDialogs dialogs, Func<string, string, Task<bool>>? ensureTrusted = null, IGitSyncService? sync = null,
        Func<string, bool>? isTrusted = null)
    {
        _isTrusted = isTrusted;
        if (sync is not null) sync.PastBuildRequested += (_, v) => _ = StartAsync(v.Revision, v.Label);
        _service = service;
        _dialogs = dialogs;
        _ensureTrusted = ensureTrusted;
        SetMessage(Tr.Get("Past_Hint"));
    }

    /// <summary>Raised to show the view.</summary>
    public event EventHandler? ShowRequested;
    /// <summary>Raised to open an output (full path).</summary>
    public event EventHandler<string>? OpenRequested;

    public ObservableCollection<PastTotalItem> Totals { get; } = [];
    public ObservableCollection<ReportSurveyItem> Surveys { get; } = [];
    public ObservableCollection<PastOutputItem> Outputs { get; } = [];
    public ObservableCollection<ReportLineItem> Missing { get; } = [];
    public ObservableCollection<ReportLineItem> Notes { get; } = [];
    public ObservableCollection<string> Log { get; } = [];

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _hasMessage;
    /// <summary>The result is not what was asked for (Therion failed, or did not run).</summary>
    [ObservableProperty] private bool _isProblem;
    [ObservableProperty] private bool _isBusy;
    /// <summary>The numbers of both versions are shown.</summary>
    [ObservableProperty] private bool _hasTotals;
    [ObservableProperty] private bool _hasSurveys;
    [ObservableProperty] private bool _hasNoSurveyChanges;
    [ObservableProperty] private bool _hasOutputs;
    [ObservableProperty] private bool _hasMissing;
    [ObservableProperty] private bool _hasNotes;
    [ObservableProperty] private bool _hasLog;
    /// <summary>Therion was not started because files are missing; it can be started all the same.</summary>
    [ObservableProperty] private bool _canBuildAnyway;
    /// <summary>A temporary copy is kept for the shown result.</summary>
    [ObservableProperty] private bool _canRemove;

    // ---- starting ------------------------------------------------------------------------------

    /// <summary>Asks which version, then builds it.</summary>
    [RelayCommand]
    private Task Pick() => RunAsync(async ct =>
    {
        var versions = await _service!.VersionsAsync(ct).ConfigureAwait(true);
        if (await _dialogs!.PickVersionAsync(versions).ConfigureAwait(true) is not { } picked) return;
        await BuildVersionAsync(picked.Revision, picked.Label, ct).ConfigureAwait(true);
    });

    /// <summary>Builds the project as it was at <paramref name="revision"/>.</summary>
    /// <param name="label">What to call it: the tag, or the commit's id and subject.</param>
    public Task StartAsync(string revision, string label) => RunAsync(ct => BuildVersionAsync(revision, label, ct));

    /// <summary>Starts Therion although files are missing.</summary>
    [RelayCommand]
    private Task BuildAnyway() => _copy is null || _comparison is null || !CanBuildAnyway ? Task.CompletedTask : RunAsync(ct =>
    {
        CanBuildAnyway = false;
        return CompileAsync(_copy, _comparison, ct);
    });

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Clears the result and removes the temporary copy.</summary>
    [RelayCommand]
    private void Remove()
    {
        if (IsBusy) return;
        Clear();
        Title = "";
        SetMessage(Tr.Get("Past_Hint"));
    }

    /// <summary>The project was closed or another one opened.</summary>
    public void OnProjectChanged()
    {
        _projectChanged = IsBusy;
        _cts?.Cancel();
        Remove();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _copy?.Dispose();
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (_service is null || _dialogs is null) return;
        if (IsBusy)
        {
            ShowRequested?.Invoke(this, EventArgs.Empty);   // its progress and Cancel are there
            return;
        }
        IsBusy = true;
        using var cts = _cts = new CancellationTokenSource();
        try { await work(cts.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) { SetMessage(Tr.Get("Past_Cancelled")); }
        catch (PastBuildException ex) { SetProblem(ex.Message); }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException or IOException or UnauthorizedAccessException)
        {
            SetProblem(string.Format(Tr.Culture, Tr.Get("Past_FailedFmt"), ex.Message));
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            FlushLog();
            CanRemove = _copy is not null;
            if (_projectChanged) Remove();   // what was being built is no longer the open project
            _projectChanged = false;
        }
    }

    // ---- one version -----------------------------------------------------------------------------

    private async Task BuildVersionAsync(string revision, string label, CancellationToken ct)
    {
        Clear();
        ShowRequested?.Invoke(this, EventArgs.Empty);
        Title = string.Format(Tr.Culture, Tr.Get("Past_TitleFmt"), label);
        SetMessage(Tr.Get("Past_Step_Reading"));
        var version = await _service!.ResolveAsync(revision, label, ct).ConfigureAwait(true);
        if (version.Configurations.Count == 0) throw new PastBuildException(Tr.Get("Past_NoConfiguration"));
        var entry = version.Configurations.Count == 1 ? version.Configurations[0]
            : await _dialogs!.PickConfigurationAsync(label, version.Configurations, version.Preferred).ConfigureAwait(true);
        if (entry is null) throw new OperationCanceledException();
        ct.ThrowIfCancellationRequested();

        SetMessage(Tr.Get("Past_Step_Copying"));
        var copy = await _service.CopyAsync(version, entry, ct).ConfigureAwait(true);
        _copy = copy;
        try
        {
            var run = false;
            // The commands today's project runs too, in a project the user trusts, need no new answer.
            var unasked = copy.Project.Commands.Count > 0 && copy.CommandsAsToday && _isTrusted?.Invoke(version.Context.ProjectFolder) == true;
            if (unasked) run = true;
            else if (copy.Project.Commands.Count > 0)
            {
                var answer = await _dialogs!.AskCommandsAsync(label, copy.Project.Commands).ConfigureAwait(true);
                if (answer == PastCommandsAnswer.Cancel) throw new OperationCanceledException();
                run = answer == PastCommandsAnswer.Run
                    && (_ensureTrusted is null || await _ensureTrusted(version.Context.ProjectFolder, Tr.Get("Past_TrustReason")).ConfigureAwait(true));
            }
            ct.ThrowIfCancellationRequested();
            await Task.Run(() => copy.Project.Apply(run), ct).ConfigureAwait(true);

            SetMessage(Tr.Get("Past_Step_Comparing"));
            var comparison = _comparison = await _service.CompareAsync(copy, ct).ConfigureAwait(true);
            FillNotes(copy, comparison, run, unasked);
            FillTotals(comparison, null);
            foreach (var row in comparison.Report?.Surveys ?? []) Surveys.Add(ReportSurveyItem.From(row));
            HasSurveys = Surveys.Count > 0;
            HasNoSurveyChanges = comparison.Report is not null && !HasSurveys;

            if (copy.Project.Missing.Any(m => m.Required))
            {
                CanBuildAnyway = true;
                SetProblem(Tr.Get("Past_NotStarted"));
                return;
            }
        }
        catch when (_comparison is null)
        {
            // Nothing to show for it.
            _copy = null;
            await Task.Run(copy.Dispose).ConfigureAwait(true);
            throw;
        }
        await CompileAsync(copy, _comparison, ct).ConfigureAwait(true);
    }

    private async Task CompileAsync(PastBuildCopy copy, PastComparison comparison, CancellationToken ct)
    {
        SetMessage(Tr.Get("Past_Step_Building"));
        var result = await _service!.BuildAsync(copy, comparison, new LogProgress(this), ct).ConfigureAwait(true);
        FillTotals(comparison, result);
        Outputs.Clear();
        foreach (var o in result.Outputs)
            Outputs.Add(new PastOutputItem(o, o.Name, o.Kind, Tr.Get(o.TodayPath is null ? "Past_Output_NoToday" : o.TodayIsOld ? "Past_Output_TodayOld" : "Past_Output_Today")));
        HasOutputs = Outputs.Count > 0;
        if (!result.TherionFound) SetProblem(Tr.Get("Past_NoTherion"));
        else if (!result.Succeeded) SetProblem(string.Format(Tr.Culture, Tr.Get("Past_TherionFailedFmt"), result.ExitCode));
        else SetMessage(string.Format(Tr.Culture, Tr.Get("Past_DoneFmt"), result.TherionVersion ?? ""));
    }

    private void Clear()
    {
        var old = _copy;
        _copy = null;
        _comparison = null;
        if (old is not null) _ = Task.Run(old.Dispose);
        Totals.Clear();
        Surveys.Clear();
        Outputs.Clear();
        Missing.Clear();
        Notes.Clear();
        lock (_logGate) _logPending.Clear();
        Log.Clear();
        HasTotals = HasSurveys = HasNoSurveyChanges = HasOutputs = HasMissing = HasNotes = HasLog = CanBuildAnyway = CanRemove = false;
    }

    private void SetMessage(string text)
    {
        IsProblem = false;
        Message = text;
        HasMessage = text.Length > 0;
    }

    private void SetProblem(string text)
    {
        SetMessage(text);
        IsProblem = true;
    }

    // ---- showing ---------------------------------------------------------------------------------

    private static string Metres(double m) => string.Format(Tr.Culture, Tr.Get("Past_MetresFmt"), m.ToString("0.0", Tr.Culture));
    private static string Signed(double d, Func<double, string> text) => (d > 0 ? "+" : d < 0 ? "−" : "") + text(Math.Abs(d));

    private void FillTotals(PastComparison c, PastBuildRun? run)
    {
        Totals.Clear();
        var (then, today) = (c.Then, c.Today);
        void Add(string key, double before, double? now, Func<double, string> text) =>
            Totals.Add(new PastTotalItem(Tr.Get(key), text(before), now is { } n ? text(n) : "–", now is { } m ? Signed(Math.Round(m - before, 2), text) : ""));
        Add("Past_Total_Length", then.Length, today?.Length, Metres);
        // Therion's own number has a row of its own, always named as such.
        if (run?.LengthByTherion is not null || c.TodayByTherion is not null)
        {
            var old = run?.LengthByTherion;
            var now = c.TodayByTherion;
            Totals.Add(new PastTotalItem(Tr.Get("Past_Total_LengthTherion"), old is { } o ? Metres(o) : "–",
                now is null ? "–" : now.IsOld ? string.Format(Tr.Culture, Tr.Get("Past_OldLogFmt"), Metres(now.Metres)) : Metres(now.Metres),
                old is { } a && now is { IsOld: false } b ? Signed(Math.Round(b.Metres - a, 2), Metres) : ""));
        }
        static string Count(double n) => n.ToString("0", Tr.Culture);
        Add("Past_Total_Surveys", then.Surveys, today?.Surveys, Count);
        Add("Past_Total_Shots", then.Shots, today?.Shots, Count);
        Add("Past_Total_Stations", then.Stations, today?.Stations, Count);
        if (then.Splays + (today?.Splays ?? 0) > 0) Add("Past_Total_Splays", then.Splays, today?.Splays, Count);
        if (then.Entrances + (today?.Entrances ?? 0) > 0) Add("Past_Total_Entrances", then.Entrances, today?.Entrances, Count);
        HasTotals = true;
    }

    private void FillNotes(PastBuildCopy copy, PastComparison c, bool commandsRun, bool unasked)
    {
        void Note(string key, params object[] args) => Notes.Add(new ReportLineItem(string.Format(Tr.Culture, Tr.Get(key), args)));
        var project = copy.Project;
        foreach (var m in project.Missing.OrderByDescending(m => m.Required))
        {
            var line = string.Format(Tr.Culture, Tr.Get(m.Required ? "Past_MissingFmt" : "Past_MissingOptionalFmt"), m.Path, m.From, m.Line, Tr.Get("Past_Missing_" + m.Reason));
            if (m.OriginalPath is { } today && File.Exists(today)) line += " " + Tr.Get("Past_MissingButToday");
            Missing.Add(new ReportLineItem(line));
        }
        HasMissing = Missing.Count > 0;

        if (c.TodayEntry is null) Note("Past_Note_NoToday");
        else
        {
            Note("Past_Note_EntryFmt", copy.Entry);
            if (c.TodayEntry != copy.Entry) Note("Past_Note_OtherEntryFmt", c.TodayEntry);
            Note("Past_Note_Saved");
        }
        foreach (var r in project.Redirected) Note("Past_Note_RedirectedFmt", r.Requested, r.From, r.Line);
        if (project.Commands.Count > 0) Note(unasked ? "Past_Note_CommandsAsTodayFmt" : commandsRun ? "Past_Note_CommandsRunFmt" : "Past_Note_CommandsLeftOutFmt", project.Commands.Count);
        if (project.TemporaryFolderIgnored) Note("Past_Note_TemporaryFolder");
        foreach (var e in project.External) Note("Past_Note_ExternalFmt", e);
        if (c.ThenUnread.Count > 0) Note("Past_Note_UnreadThenFmt", string.Join(", ", c.ThenUnread));
        if (c.TodayUnread.Count > 0) Note("Past_Note_UnreadTodayFmt", string.Join(", ", c.TodayUnread));
        HasNotes = Notes.Count > 0;
    }

    [RelayCommand]
    private void OpenThen(PastOutputItem? item)
    {
        if (item is not null) OpenRequested?.Invoke(this, item.Output.Path);
    }

    [RelayCommand]
    private void OpenToday(PastOutputItem? item)
    {
        if (item?.Output.TodayPath is { } path) OpenRequested?.Invoke(this, path);
    }

    // ---- the log -----------------------------------------------------------------------------------

    // Therion's lines come from two threads, many at a time: they are shown in batches.
    private sealed class LogProgress(PastBuildViewModel owner) : IProgress<CompilerOutputLine>
    {
        public void Report(CompilerOutputLine value)
        {
            lock (owner._logGate)
            {
                owner._logPending.Add(value.Text);
                if (owner._logScheduled) return;
                owner._logScheduled = true;
            }
            // Without an app (tests) the lines are taken when the run ends.
            if (Avalonia.Application.Current is not null) Avalonia.Threading.Dispatcher.UIThread.Post(owner.FlushLog, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    private void FlushLog()
    {
        List<string> lines;
        lock (_logGate)
        {
            lines = [.. _logPending];
            _logPending.Clear();
            _logScheduled = false;
        }
        foreach (var line in lines) Log.Add(line);
        HasLog = Log.Count > 0;
    }
}
