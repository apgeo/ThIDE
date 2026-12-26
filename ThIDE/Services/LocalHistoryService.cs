// Local history: a copy of the project's files at every save, and of what ThIDE is about to write over,
// delete or let git change, kept in ThIDE's own data folder and independent of git. The recording and the
// store are Therion.Workspace.LocalHistory's; this service gives them the settings and the open project,
// puts versions back (into the open editor too), and says once when nothing can be recorded.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Vcs;
using Therion.Workspace.Editing;
using Therion.Workspace.LocalHistory;
using ThIDE.Resources;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Services;

public enum LocalRestoreStatus
{
    /// <summary>The file holds the version now.</summary>
    Done,
    /// <summary>The version's content is gone or damaged; nothing was changed.</summary>
    Unreadable,
    /// <summary>What would be replaced could not be kept first, so nothing was changed.</summary>
    NotKept,
    /// <summary>The user kept another program's unsaved edits of the file.</summary>
    Cancelled,
    /// <summary>The file could not be written.</summary>
    Failed,
}

/// <param name="Message">What happened, in the UI language (empty when cancelled).</param>
public sealed record LocalRestoreOutcome(LocalRestoreStatus Status, string Message);

public interface ILocalHistoryService
{
    /// <summary>Raised on any thread after something was recorded or removed.</summary>
    event EventHandler? Changed;

    /// <summary>The folder the histories are kept in.</summary>
    string Folder { get; }
    /// <summary>Why the last version could not be recorded; empty when all is well.</summary>
    string LastProblem { get; }
    /// <summary>The open project's folder, or null.</summary>
    string? ProjectRoot { get; }
    /// <summary>Versions of the open project's files are being kept.</summary>
    bool IsOn { get; }
    /// <summary>Starts keeping versions of the open project's files, whatever the setting for all projects is.</summary>
    void TurnOnForProject();

    /// <summary>A file's versions, newest first.</summary>
    Task<IReadOnlyList<LocalHistoryItem>> HistoryOfAsync(string path);
    /// <summary>The open project's files that have versions and are no longer there.</summary>
    Task<IReadOnlyList<MissingFile>> MissingFilesAsync();

    /// <summary>
    /// Puts a version back as the file's content, or brings the file back when it is gone. What is
    /// replaced (the file, and the unsaved text of its editor) is recorded first; when that fails,
    /// nothing is changed. On the UI thread.
    /// </summary>
    Task<LocalRestoreOutcome> RestoreAsync(LocalHistoryItem version);

    /// <summary>Records a file, or a folder's files, before a delete. Give the result to <see cref="Deleted"/> afterwards.</summary>
    Task<IReadOnlyList<string>> KeepBeforeDeleteAsync(string path);
    void Deleted(IReadOnlyList<string> files);

    /// <summary>Records a file as it is before it is opened in another program.</summary>
    Task KeepBeforeOutsideEditAsync(string path);

    /// <summary>Records what git is about to change; dispose the result when it is done.</summary>
    Task<IAsyncDisposable> WatchGitAsync(IReadOnlyCollection<string> changedFiles);

    /// <summary>Bytes taken by the open project's history and by all of them.</summary>
    Task<(long Project, long All)> UsedBytesAsync();
    Task DeleteProjectHistoryAsync();
    Task DeleteAllHistoryAsync();

    /// <summary>ThIDE is closing: waits a moment for what is still being written.</summary>
    void Flush(TimeSpan limit);
}

public sealed class LocalHistoryService : ILocalHistoryService, IAsyncDisposable
{
    private readonly IAppSettingsService _settings;
    private readonly IWorkspaceSession _session;
    private readonly IDocumentService _documents;
    private readonly ILogService? _log;
    private readonly INotificationService? _notifications;
    private readonly LocalHistoryRecorder _recorder;
    private readonly CancellationTokenSource _closing = new();
    private LocalHistoryOptions _applied;
    private bool _told;

    public LocalHistoryService(IAppSettingsService settings, IWorkspaceSession session, IDocumentService documents,
        ILogService? log = null, INotificationService? notifications = null)
        : this(settings, session, documents, log, notifications, DefaultFolder())
    {
        // The limits hold for the projects that are not opened any more, too.
        _ = PruneLaterAsync(TimeSpan.FromMinutes(1));
    }

    internal LocalHistoryService(IAppSettingsService settings, IWorkspaceSession session, IDocumentService documents,
        ILogService? log, INotificationService? notifications, string folder, TimeProvider? clock = null, Func<string, long?>? freeBytes = null)
    {
        _settings = settings;
        _session = session;
        _documents = documents;
        _log = log;
        _notifications = notifications;
        _applied = Options(settings.Current, session.RootPath);
        _recorder = new LocalHistoryRecorder(new LocalHistoryArchive(folder, freeBytes), () => _session.RootPath,
            () => Options(_settings.Current, _session.RootPath), IsExcluded, OnFailed, clock);
        _recorder.Recorded += OnRecorded;
        _settings.Changed += OnSettingsChanged;
        _session.ExternalFileChanged += OnExternalFileChanged;
    }

    /// <summary>The machine's own data folder, not the roaming one: copies of survey data stay on this computer.</summary>
    internal static string DefaultFolder()
    {
        var local = Therion.Core.UserFolders.Local;
        return string.IsNullOrEmpty(local) ? Path.Combine(UserDataFolder.FullPath, "local-history") : Path.Combine(local, "ThIDE", "local-history");
    }

    /// <summary>The open project's own answer when it has one, else the setting for all projects.</summary>
    internal static bool IsOnFor(AppSettings s, string? root) =>
        ProjectChoice(s, root) ?? s.LocalHistoryEnabled;

    /// <summary>On or off for this project alone; null: as the setting for all projects.</summary>
    internal static bool? ProjectChoice(AppSettings s, string? root)
    {
        if (string.IsNullOrEmpty(root) || s.LocalHistoryByProject.Count == 0) return null;
        var full = FilePaths.Full(root);
        foreach (var (folder, on) in s.LocalHistoryByProject)
            if (FilePaths.Comparer.Equals(folder, full)) return on;
        return null;
    }

    internal static AppSettings WithProjectChoice(AppSettings s, string root, bool? on)
    {
        var full = FilePaths.Full(root);
        var map = s.LocalHistoryByProject.Where(p => !FilePaths.Comparer.Equals(p.Key, full)).ToDictionary(p => p.Key, p => p.Value);
        if (on is { } value) map[full] = value;
        return s with { LocalHistoryByProject = map };
    }

    internal static LocalHistoryOptions Options(AppSettings s, string? root = null) => new(IsOnFor(s, root),
        TimeSpan.FromDays(Math.Clamp(s.LocalHistoryDays, 1, 3650)),
        Math.Clamp(s.LocalHistoryMaxMb, 10, 100_000) * 1024L * 1024L,
        Math.Clamp(s.LocalHistoryMaxFileMb, 1, 100) * 1024L * 1024L);

    // Read-only copies of a project at a tag, and ThIDE's own note of the last sync.
    private static bool IsExcluded(string path) => ReadOnlySnapshot.IsSnapshot(path) || Path.GetFileName(path) == GitLastSync.FileName;

    public event EventHandler? Changed;
    public string Folder => _recorder.Archive.Root;
    public string LastProblem { get; private set; } = "";
    public string? ProjectRoot => _session.RootPath;
    public bool IsOn => IsOnFor(_settings.Current, ProjectRoot);

    public void TurnOnForProject()
    {
        if (ProjectRoot is not { Length: > 0 } root) return;
        _settings.Update(s => WithProjectChoice(s, root, true));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // The session's own watcher tells; nothing else is watched. Only sketches: they are what is edited in
    // another program (Mapiah) beside ThIDE, many times in a row.
    private void OnExternalFileChanged(object? sender, ExternalFileChange e)
    {
        if (!e.Deleted && IsSketch(e.Path)) _recorder.ChangedOutside(e.Path);
    }

    private static bool IsSketch(string path) => Path.GetExtension(path).Equals(".th2", StringComparison.OrdinalIgnoreCase);

    private void OnRecorded()
    {
        LastProblem = "";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // On the history's worker, or the thread that writes a file: only posts. Told once a session; every
    // new reason is in the log.
    private void OnFailed(Exception ex)
    {
        var reason = IoErrorText.Reason(ex);
        if (reason == LastProblem) return;
        LastProblem = reason;
        _log?.Warning("local history: " + ex.Message);
        if (_told) return;
        _told = true;
        _notifications?.Warning(Tr.Get("LocalHistory_Title"), string.Format(Tr.Get("LocalHistory_NotRecordedFmt"), reason));
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        var now = Options(_settings.Current, _session.RootPath);
        if (now == _applied) return;
        _applied = now;
        _ = PruneLaterAsync(TimeSpan.Zero);
    }

    private async Task PruneLaterAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _closing.Token).ConfigureAwait(false);
            await _recorder.PruneAsync().ConfigureAwait(false);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { /* closing */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Warning("local history: " + ex.Message); }
    }

    // ---- reading -------------------------------------------------------------------------------

    public Task<IReadOnlyList<LocalHistoryItem>> HistoryOfAsync(string path) =>
        ReadAsync(() => _recorder.Archive.HistoryOf(LocalHistoryRecorder.Real(path)));

    public Task<IReadOnlyList<MissingFile>> MissingFilesAsync() =>
        ReadAsync(() => ProjectRoot is { Length: > 0 } root ? _recorder.Archive.MissingFiles(root) : []);

    // What was just saved is in the answer.
    private async Task<IReadOnlyList<T>> ReadAsync<T>(Func<IReadOnlyList<T>> read)
    {
        await _recorder.FlushAsync().ConfigureAwait(false);
        return await Task.Run(read).ConfigureAwait(false);
    }

    public Task<(long Project, long All)> UsedBytesAsync() => Task.Run(() =>
        (ProjectRoot is { Length: > 0 } root ? _recorder.Archive.ForProject(root).UsedBytes() : 0, _recorder.Archive.UsedBytes()));

    // ---- restoring -----------------------------------------------------------------------------

    public async Task<LocalRestoreOutcome> RestoreAsync(LocalHistoryItem version)
    {
        var path = version.FullPath;
        var name = Path.GetFileName(path);
        if (await Task.Run(version.Read).ConfigureAwait(true) is not { } content)
            return new(LocalRestoreStatus.Unreadable, string.Format(Tr.Get("LocalHistory_UnreadableFmt"), name));
        if (!await _session.ConfirmSelfWriteAsync([path]).ConfigureAwait(true)) return new(LocalRestoreStatus.Cancelled, "");

        bool existed;
        while (true)
        {
            var doc = OpenDocument(path);
            var unsaved = doc is { IsDirty: true } ? doc.DocumentText : null;
            byte[]? found;
            byte[]? buffer = null;
            try
            {
                found = File.Exists(path) ? await Task.Run(() => File.ReadAllBytes(path)).ConfigureAwait(true) : null;
                if (unsaved is not null) buffer = SourceFileIo.EncodeForSave(path, unsaved, doc!.Format).Bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(LocalRestoreStatus.Failed, string.Format(Tr.Get("LocalHistory_FailedFmt"), name, IoErrorText.Reason(ex)));
            }
            catch (UnrepresentableCharacterException)
            {
                return new(LocalRestoreStatus.NotKept, string.Format(Tr.Get("LocalHistory_UnsavedNotKeptFmt"), name));
            }
            // The file last: the write below finds it again, and the same content is not recorded twice in a row.
            if (buffer is not null && !await _recorder.KeepAsync(path, buffer, FileChangeCause.Unsaved, version.Store.ProjectRoot).ConfigureAwait(true)
                || found is not null && !await _recorder.KeepAsync(path, found, FileChangeCause.Restore, version.Store.ProjectRoot).ConfigureAwait(true))
                return new(LocalRestoreStatus.NotKept, string.Format(Tr.Get("LocalHistory_NotKeptFmt"), name, LastProblem));

            // Typed or saved while that was written: keep that too. From here to the write nothing else runs
            // on this thread.
            doc = OpenDocument(path);
            if ((doc is { IsDirty: true } ? doc.DocumentText : null) != unsaved) continue;
            try
            {
                existed = File.Exists(path);
                if (existed != (found is not null) || existed && !File.ReadAllBytes(path).AsSpan().SequenceEqual(found)) continue;
                var target = SourceFileIo.LinkTargetOf(path);
                using var cause = FileChanges.Because(FileChangeCause.Restore);
                void Write() => _session.WriteOwn(path, () =>
                {
                    if (existed) SourceFileIo.WriteOver(target, content);
                    else SourceFileIo.CreateBytes(path, content);
                });
                if (string.Equals(target, path, StringComparison.Ordinal)) Write();
                else _session.WriteOwn(target, Write);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(LocalRestoreStatus.Failed, string.Format(Tr.Get("LocalHistory_FailedFmt"), name, IoErrorText.Reason(ex)));
            }
            break;
        }

        var open = OpenDocument(path);
        if (open is not null)
        {
            var file = SourceFileIo.Read(path, content);
            open.Format = SourceFileIo.FormatOf(file);
            open.SetText(file.Text, reparse: true);
            open.DismissExternalCommand.Execute(null);
            // A restored tab that was shown while its file could not be read: it can be now.
            if (open.ReadErrorText is not null) open.EnsureLoaded();
        }
        // No editor tells the project about a file without a loaded tab, or about one that is back.
        if ((!existed || open is not { IsLoaded: true } && _session.Covers(path)) && _session.ActiveThconfig is { } active)
            await _session.SetActiveThconfigAsync(active.FullPath).ConfigureAwait(true);

        return new(LocalRestoreStatus.Done, string.Format(Tr.Get(existed ? "LocalHistory_RestoredFmt" : "LocalHistory_BroughtBackFmt"),
            name, version.Entry.Time.LocalDateTime.ToString("g", Tr.Culture)));
    }

    private FileDocumentViewModel? OpenDocument(string path) => _documents.Documents.FirstOrDefault(d =>
        !string.IsNullOrEmpty(d.FilePath) && Path.IsPathRooted(d.FilePath)
        && (FilePaths.Same(d.FilePath, path) || FilePaths.Comparer.Equals(LocalHistoryRecorder.Real(d.FilePath), path)));

    // ---- recording what others change ------------------------------------------------------------

    public Task<IReadOnlyList<string>> KeepBeforeDeleteAsync(string path) => _recorder.KeepFilesAsync([path], FileChangeCause.Delete);
    public void Deleted(IReadOnlyList<string> files) => _recorder.Deleted(files);
    public async Task KeepBeforeOutsideEditAsync(string path)
    {
        if (IsSketch(path)) await _recorder.KeepFilesAsync([path], FileChangeCause.Outside).ConfigureAwait(false);
    }
    public Task<IAsyncDisposable> WatchGitAsync(IReadOnlyCollection<string> changedFiles) => _recorder.WatchFolderAsync(changedFiles, FileChangeCause.Git);

    // ---- removing ----------------------------------------------------------------------------------

    public async Task DeleteProjectHistoryAsync()
    {
        if (ProjectRoot is not { Length: > 0 } root) return;
        await _recorder.DeleteProjectAsync(root).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteAllHistoryAsync()
    {
        await _recorder.DeleteAllAsync().ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Flush(TimeSpan limit)
    {
        try { _recorder.FlushAsync().Wait(limit); }
        catch (AggregateException) { /* closing; the files themselves are saved */ }
    }

    public async ValueTask DisposeAsync()
    {
        _settings.Changed -= OnSettingsChanged;
        _session.ExternalFileChanged -= OnExternalFileChanged;
        await _closing.CancelAsync().ConfigureAwait(false);
        await _recorder.DisposeAsync().ConfigureAwait(false);
        _closing.Dispose();
    }
}
