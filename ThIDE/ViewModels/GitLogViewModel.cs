// The Git log panel: every git command ThIDE ran (kept by GitCommandLog, a ring buffer), newest
// last: time, operation, command line (credentials removed), exit code, duration, and what git wrote
// (expand a row). Filter by operation, by "only failed", and whether background runs (the status
// and history refreshes) show; copy the selection or everything shown; clear.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using ThIDE.Resources;

namespace ThIDE.ViewModels;

/// <summary>One row of the Git log panel.</summary>
public sealed partial class GitLogEntry : ObservableObject
{
    public GitLogEntry(GitCommandRecord record) => Record = record;

    public GitCommandRecord Record { get; }
    [ObservableProperty] private bool _isExpanded;

    public string Time => Record.Started.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public string FullTime => Record.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
    /// <summary>The operation's name; a run outside any named operation is named by git's command
    /// ("Other (git config)"), a background run by "background".</summary>
    public string Operation => Record.Operation is { } op ? DisplayName(op)
        : Record.Background ? Tr.Get("GitLog_Background")
        : string.Format(Tr.Get("GitLog_OtherFmt"), Record.Subcommand);

    /// <summary>An operation's name in the interface language ("Sync" → "Sincronizare").</summary>
    public static string DisplayName(string operation) => Tr.Find("GitLog_Op_" + operation) ?? operation;
    public string CommandLine => Record.CommandLine;
    public bool Failed => Record.Failed;
    public string Exit => Record.TimedOut ? Tr.Get("GitLog_TimedOut")
        : Record.Cancelled ? Tr.Get("GitLog_Cancelled")
        : Record.StartError is not null ? Tr.Get("GitLog_NotStarted")
        : Record.ExitCode.ToString(CultureInfo.InvariantCulture);
    public string Duration => Record.Duration.TotalSeconds >= 10
        ? Record.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
        : ((int)Record.Duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms";

    /// <summary>Where it ran, the start problem, standard error and standard output (shown when expanded).</summary>
    public string Details
    {
        get
        {
            var parts = new List<string> { string.Format(Tr.Get("GitLog_FolderFmt"), Record.Folder) };
            if (Record.StartError is { } se) parts.Add(se);
            if (Record.Error.Trim().Length > 0) parts.Add(Tr.Get("GitLog_Stderr") + "\n" + Record.Error.TrimEnd());
            if (Record.Output.Trim().Length > 0) parts.Add(Tr.Get("GitLog_Stdout") + "\n" + Record.Output.TrimEnd());
            return string.Join("\n\n", parts);
        }
    }
}

public sealed partial class GitLogViewModel : ObservableObject, IDisposable
{
    /// <summary>The operation filter's value for every operation.</summary>
    public static string AllOperations => Tr.Get("GitLog_AllOperations");

    private readonly GitCommandLog _log;
    private readonly Action<Action> _onUi;
    private readonly List<GitLogEntry> _all = new();

    public ObservableCollection<GitLogEntry> Entries { get; } = new();
    public ObservableCollection<string> Operations { get; } = new();
    [ObservableProperty] private string _operation;
    [ObservableProperty] private bool _onlyFailed;
    /// <summary>Show the background runs (status, history) too; off by default, they are many.</summary>
    [ObservableProperty] private bool _showBackground;
    [ObservableProperty] private GitLogEntry? _selected;

    public GitLogViewModel() : this(new GitCommandLog()) { }

    public GitLogViewModel(GitCommandLog log, Action<Action>? onUi = null)
    {
        _log = log;
        _onUi = onUi ?? OnUi;
        _operation = AllOperations;
        Operations.Add(AllOperations);
        foreach (var r in log.Snapshot()) Take(r);
        Refilter();
        _log.Added += OnAdded;
        _log.Cleared += OnCleared;
    }

    public int Capacity => _log.Capacity;
    public string Summary => string.Format(Tr.Get("GitLog_SummaryFmt"), Entries.Count, _all.Count, _log.Capacity);
    public bool IsEmpty => Entries.Count == 0;

    partial void OnOperationChanged(string value) => Refilter();
    partial void OnOnlyFailedChanged(bool value) => Refilter();
    partial void OnShowBackgroundChanged(bool value) => Refilter();

    private void OnAdded(object? sender, GitCommandRecord record) => _onUi(() =>
    {
        var entry = Take(record);
        if (Shows(entry)) Entries.Add(entry);
        // The ring buffer dropped the oldest: drop it here too.
        while (_all.Count > _log.Capacity)
        {
            var old = _all[0];
            _all.RemoveAt(0);
            Entries.Remove(old);
        }
        Changed();
    });

    private void OnCleared(object? sender, EventArgs e) => _onUi(() =>
    {
        _all.Clear();
        Entries.Clear();
        Operations.Clear();
        Operations.Add(AllOperations);
        Operation = AllOperations;
        Changed();
    });

    private GitLogEntry Take(GitCommandRecord record)
    {
        var entry = new GitLogEntry(record);
        _all.Add(entry);
        if (record.Operation is not null && !Operations.Contains(entry.Operation)) Operations.Add(entry.Operation);
        return entry;
    }

    private bool Shows(GitLogEntry e) =>
        (ShowBackground || !e.Record.Background || e.Failed)
        && (!OnlyFailed || e.Failed)
        && (Operation == AllOperations || string.IsNullOrEmpty(Operation) || (e.Record.Operation is not null && e.Operation == Operation));

    private void Refilter()
    {
        Entries.Clear();
        foreach (var e in _all.Where(Shows)) Entries.Add(e);
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>The rows shown, as text (with what git wrote).</summary>
    public string ShownText() => GitCommandLog.Format(Entries.Select(e => e.Record));

    /// <summary>The given rows as text, or the selected one, or every row shown when none is given.</summary>
    public string TextOf(IEnumerable<GitLogEntry>? rows)
    {
        var list = rows?.ToList() ?? [];
        if (list.Count == 0 && Selected is { } s) list.Add(s);
        return list.Count == 0 ? ShownText() : GitCommandLog.Format(list.OrderBy(e => e.Record.Id).Select(e => e.Record));
    }

    [RelayCommand]
    private void Clear() => _log.Clear();

    [RelayCommand]
    private void ToggleExpanded(GitLogEntry? entry)
    {
        if (entry is not null) entry.IsExpanded = !entry.IsExpanded;
    }

    public void Dispose()
    {
        _log.Added -= OnAdded;
        _log.Cleared -= OnCleared;
    }

    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }
}
