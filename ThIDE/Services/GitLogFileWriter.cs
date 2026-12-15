// The optional Git log file: when turned on (Settings ▸ Git, off by default), every git command ThIDE
// runs is appended to a text file, in the same form as the Git log panel's "Copy". The file is never
// trimmed or rotated; the user chooses where it goes and deletes it when they want.
//
// The records come from GitCommandLog, which has already taken credentials out of them. Writing
// happens on a background task, in order; a failed write (no such folder, no permission, a full disk)
// is reported once until a write succeeds again or the path changes, and never stops git.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Therion.Vcs;

namespace ThIDE.Services;

public sealed class GitLogFileWriter : IDisposable
{
    private readonly GitCommandLog _log;
    private readonly IAppSettingsService _settings;
    private readonly INotificationService? _notifications;
    private readonly ILogService? _appLog;
    private readonly object _gate = new();
    private readonly Queue<(string Path, string Text)> _queue = new();
    private Task _drain = Task.CompletedTask;
    private bool _draining;
    private string? _failedPath;
    private string? _startedPath;
    private bool _disposed;

    public GitLogFileWriter(GitCommandLog log, IAppSettingsService settings,
        INotificationService? notifications = null, ILogService? appLog = null)
    {
        _log = log;
        _settings = settings;
        _notifications = notifications;
        _appLog = appLog;
        _log.Added += OnAdded;
    }

    /// <summary>The default file: logs/git.log in ThIDE's user data folder.</summary>
    public static string DefaultPath => Path.Combine(UserDataFolder.FullPath, "logs", "git.log");

    /// <summary>The file a setting value names: empty for <see cref="DefaultPath"/>; "~" and environment
    /// variables are expanded, a relative path is taken from the user data folder.</summary>
    public static string PathFor(string? setting)
    {
        var p = (setting ?? "").Trim();
        if (p.Length == 0) return DefaultPath;
        p = Environment.ExpandEnvironmentVariables(p);
        if (p == "~" || p.StartsWith("~/", StringComparison.Ordinal) || p.StartsWith("~\\", StringComparison.Ordinal))
            p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), p.Length > 2 ? p[2..] : "");
        return Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(UserDataFolder.FullPath, p));
    }

    /// <summary>One record as it goes into the file. A background run (status, history) that succeeded
    /// is written without its output, which would only repeat the state of the files.</summary>
    public static string Text(GitCommandRecord record) =>
        GitCommandLog.Format([record], withOutput: !record.Background || record.Failed);

    private void OnAdded(object? sender, GitCommandRecord record)
    {
        var s = _settings.Current;
        if (!s.GitLogFileEnabled || _disposed) return;
        string path;
        try { path = PathFor(s.GitLogFilePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Failed(s.GitLogFilePath, ex.Message);
            return;
        }
        var text = Text(record);
        lock (_gate)
        {
            if (!string.Equals(_startedPath, path, StringComparison.Ordinal))
            {
                _startedPath = path;
                text = "---- ThIDE " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture)
                    + "\n" + text;
            }
            _queue.Enqueue((path, text));
            if (_draining) return;
            _draining = true;
            _drain = Task.Run(Drain);
        }
    }

    private void Drain()
    {
        while (true)
        {
            (string Path, string Text) item;
            var batch = new StringBuilder();
            lock (_gate)
            {
                if (_queue.Count == 0) { _draining = false; return; }
                item = _queue.Dequeue();
                batch.Append(item.Text);
                // Records for the same file go in one write.
                while (_queue.Count > 0 && _queue.Peek().Path == item.Path) batch.Append(_queue.Dequeue().Text);
            }
            Write(item.Path, batch.ToString());
        }
    }

    private void Write(string path, string text)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.AppendAllText(path, text, new UTF8Encoding(false));
            _failedPath = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or ArgumentException or NotSupportedException)
        {
            Failed(path, ex.Message);
        }
    }

    private void Failed(string path, string error)
    {
        _appLog?.Warning($"Git log file {path}: {error}");
        if (string.Equals(_failedPath, path, StringComparison.Ordinal)) return;   // already said
        _failedPath = path;
        _notifications?.Warning(Resources.Tr.Get("Pref_Git_LogFile"),
            string.Format(Resources.Tr.Get("Git_LogFile_FailedFmt"), path, error));
    }

    /// <summary>Waits until what was queued so far is written (tests, and closing the app).</summary>
    public Task FlushAsync()
    {
        lock (_gate) return _drain;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _log.Added -= OnAdded;
        try { FlushAsync().Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
    }
}
