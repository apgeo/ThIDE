// #3 — Log panel content VM. Accumulates a read-only running text of activity-log entries that
// meet the selected verbosity threshold AT THE TIME they arrive. Changing the threshold only
// affects subsequent entries (no re-filter of already-shown text), per spec.
// A burst of entries (a long build, a project load) updates the text once, after input and
// painting, and the text keeps only the newest lines so it cannot grow without bound.

using System;
using System.Collections.Generic;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class LogViewModel : ObservableObject
{
    private readonly StringBuilder _buffer = new();
    private bool _textQueued;

    /// <summary>The text keeps at most this many characters, dropping whole lines from the start.</summary>
    internal const int MaxChars = 512 * 1024;

    /// <summary>The verbosity choices shown in the selector (verbose → most important).</summary>
    public IReadOnlyList<LogVerbosity> Levels { get; } = new[]
    {
        LogVerbosity.Verbose, LogVerbosity.Info, LogVerbosity.Warning, LogVerbosity.Error,
    };

    /// <summary>Minimum level for <em>new</em> entries to be shown. Default: Info (hides verbose noise).</summary>
    [ObservableProperty] private LogVerbosity _minLevel = LogVerbosity.Info;

    /// <summary>The running read-only log text.</summary>
    [ObservableProperty] private string _text = string.Empty;

    public LogViewModel() { } // design-time

    public LogViewModel(ILogService log)
    {
        log.EntryAdded += (_, e) => OnUi(() => Append(e));
    }

    private void Append(LogEntry entry)
    {
        // Threshold is applied once, at arrival; lowering it later does not resurrect dropped lines.
        if (entry.Level < MinLevel) return;
        _buffer.Append(entry.Time.ToString("HH:mm:ss"))
               .Append("  ").Append(Tag(entry.Level))
               .Append("  ").Append(entry.Message)
               .Append('\n');
        if (_buffer.Length > MaxChars) TrimToNewest(_buffer, MaxChars * 3 / 4);
        if (_textQueued) return;
        _textQueued = true;
        Dispatcher.UIThread.Post(() => { _textQueued = false; Text = _buffer.ToString(); }, DispatcherPriority.Background);
    }

    /// <summary>Drops whole lines from the start until at most <paramref name="keep"/> characters remain.</summary>
    internal static void TrimToNewest(StringBuilder sb, int keep)
    {
        int cut = sb.Length - keep;
        if (cut <= 0) return;
        while (cut < sb.Length && sb[cut - 1] != '\n') cut++;
        sb.Remove(0, cut);
    }

    [RelayCommand]
    private void Clear()
    {
        _buffer.Clear();
        _textQueued = false;
        Text = string.Empty;
    }

    private static string Tag(LogVerbosity level) => level switch
    {
        LogVerbosity.Error => "[ERROR]",
        LogVerbosity.Warning => "[WARN ]",
        LogVerbosity.Info => "[INFO ]",
        _ => "[VERB ]",
    };

    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }
}
