// Live link with Mapiah: ThIDE starts Mapiah connected to a loopback listener (Therion.Build's
// MapiahBridgeServer), then keeps the two in step — a selection in one shows the same place in the
// other, ThIDE's knowledge of the project is drawn in Mapiah as highlight layers (git changes, station
// checks, diagnostics, stations the survey data moved), and files written by either side are reloaded
// by the other. Mapiah knows files and lines only; every bit of Therion meaning comes from here (via
// Therion.Semantics.Sketches and Therion.Workspace.History).
// All state lives on the UI thread; the server's events are posted there.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build.Git;
using Therion.Build.Mapiah.Bridge;
using Therion.Core;
using Therion.Semantics.Sketches;
using Therion.Syntax;
using Therion.Workspace.Editing;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Services;

public enum MapiahEditOutcome { OpenedInLinkedMapiah, Launched, NotInstalled, LaunchFailed }

public sealed record MapiahEditResult(MapiahEditOutcome Outcome, string? Error = null);

/// <summary>The highlight layers ThIDE draws in Mapiah.</summary>
[Flags]
public enum MapiahOverlayLayers
{
    None = 0, Git = 1, Stations = 2, Diagnostics = 4,
    /// <summary>Station points whose station the survey data moved against the git base (switched with <see cref="Git"/>).</summary>
    GitStations = 8,
    All = Git | Stations | Diagnostics | GitStations,
}

public interface IMapiahLinkService : ISelfWriteGuard
{
    /// <summary>True while a Mapiah is connected.</summary>
    bool IsLinked { get; }
    /// <summary>The linked program's name and version ("Mapiah 1.5.0"), or null.</summary>
    string? PeerDescription { get; }
    /// <summary>True once ThIDE has started a Mapiah with the link this session.</summary>
    bool HasLaunchedLinked { get; }
    /// <summary>
    /// The Mapiah ThIDE last started with the link when it did not connect in time (a Mapiah without the
    /// link ignores the option), or null. Cleared when a Mapiah links.
    /// </summary>
    string? UnlinkedMapiahPath { get; }
    /// <summary>Raised on the UI thread when the link comes up or goes, or Mapiah opens, closes or edits a file.</summary>
    event EventHandler? StateChanged;

    bool IsOpenInMapiah(string path);
    bool IsDirtyInMapiah(string path);

    /// <summary>"Edit with Mapiah": switches the linked Mapiah to the file, or starts Mapiah on it.</summary>
    Task<MapiahEditResult> EditAsync(string th2Path, CancellationToken ct = default);

    /// <summary>True when "Show in Mapiah" can do something for this file now.</summary>
    bool CanShowInMapiah(string filePath);

    /// <summary>
    /// Shows in Mapiah what the caret is on: the element on that line of a sketch, or every station point
    /// drawing the station named at the caret in a .th file. Raises Mapiah's window.
    /// </summary>
    Task<bool> ShowInMapiahAsync(string filePath, int offset, int line);

    Task FocusMapiahAsync();
    Task DisconnectAsync();

    /// <summary>
    /// Shows the next (or previous) git change of the sketch Mapiah shows, wrapping around, from the
    /// git layer last sent. Returns the message for the status bar ("Git change 3 / 11", "No git changes
    /// in this sketch"), or null when no Mapiah is linked.
    /// </summary>
    Task<string?> GoToGitChangeAsync(bool forward);

    /// <summary>
    /// Source Control's "Show Changes in Mapiah": opens the sketch in the linked Mapiah (or starts Mapiah on
    /// it), turns on the git layer, and shows its first change once the layer has been sent.
    /// </summary>
    Task<bool> ShowGitChangesAsync(string th2Path);

    /// <summary>Raised with the status-bar message after every <see cref="GoToGitChangeAsync"/> and "Show Changes in Mapiah".</summary>
    event EventHandler<string>? ChangeNavigated;

    /// <summary>The commit a branch, tag or commit id names (its full object id), or null when it names none.</summary>
    Task<string?> ResolveGitRefAsync(string? gitRef, string? nearFile = null);

    /// <summary>A note for the status bar about the git layer (the base the user named is gone), or null.</summary>
    string? GitNote { get; }

    /// <summary>Asks the user whether to overwrite sketches with unsaved Mapiah edits (set by the main window).</summary>
    Func<IReadOnlyList<string>, Task<bool>>? AskOverwrite { get; set; }
}

/// <summary>Seams for tests: where UI work runs and how long the follow debounce waits.</summary>
public sealed record MapiahLinkOptions
{
    public Action<Action>? Post { get; init; }
    public TimeSpan FollowDelay { get; init; } = TimeSpan.FromMilliseconds(300);
    public TimeSpan ReloadDelay { get; init; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan ModelRefreshDelay { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>How long a Mapiah started with the link has to connect before the status bar says it did not.</summary>
    public TimeSpan LinkWait { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Reads the git layer's changed lines (tests). Default: through the git service, so git
    /// runs only where the user allowed it; without a git service, no git layer.</summary>
    public GitLineChangeReader? Git { get; init; }
    /// <summary>How long after HEAD or a branch moved the git layer is read again.</summary>
    public TimeSpan GitRefreshDelay { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>How long Mapiah has to answer a request; null: the bridge's own limit.</summary>
    public TimeSpan? AnswerWait { get; init; }
    /// <summary>The clock <see cref="LinkWait"/> and the end of a reveal's echo are measured by.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

public sealed class MapiahLinkService : IMapiahLinkService, IAsyncDisposable
{
    private readonly IAppSettingsService _settings;
    private readonly IMapiahService _mapiah;

    /// <summary>Told the sketch before Mapiah gets it (local history keeps it as it is).</summary>
    internal Func<string, System.Threading.Tasks.Task>? BeforeEdit { get; init; }

    private readonly IDocumentService _documents;
    private readonly IWorkspaceSession _session;
    private readonly ILogService? _log;
    private readonly Action<Action> _post;
    private readonly MapiahLinkOptions _options;
    private readonly GitLineChangeReader _git;
    private readonly IGitService? _gitService;
    private readonly IGitSurveyService? _survey;
    private string? _gitKey;
    private CancellationTokenSource? _gitCts;
    // Stations the survey data moved: computed once per (base commit, workspace model version, tolerance)
    // and shared by every sketch; a computation for an older key is cancelled.
    private int _modelVersion;
    private string? _movedKey;
    private Task<IReadOnlyDictionary<string, double>?>? _moved;
    private CancellationTokenSource? _movedCts;

    private MapiahBridgeServer? _server;
    private readonly HashSet<string> _open = new(FilePaths.Comparer);
    private readonly HashSet<string> _dirty = new(FilePaths.Comparer);
    private readonly HashSet<string> _overwriteAllowed = new(FilePaths.Comparer);
    private readonly Dictionary<string, CancellationTokenSource> _pendingReloads = new(FilePaths.Comparer);
    // What each sketch held when Mapiah last saved it: the watcher reports that save too, and Mapiah has it already.
    private readonly Dictionary<string, byte[]> _savedByMapiah = new(FilePaths.Comparer);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SketchCacheEntry> _sketches = new(FilePaths.Comparer);
    private LinkSettings _last;
    private bool _wasLinked;
    private CancellationTokenSource? _followCts;
    private CancellationTokenSource? _modelCts;
    private IReadOnlyList<RevealTarget>? _lastReveal;
    private Echo? _echo;
    // The git layer's change spans last sent per sketch, so moving between changes needs no git call.
    private readonly Dictionary<string, IReadOnlyList<ChangeSpan>> _gitSpans = new(FilePaths.Comparer);
    // Where Mapiah is: the sketch it shows and the last line revealed or selected in each.
    private readonly Dictionary<string, int> _lastLine = new(FilePaths.Comparer);
    private string? _shownFile;
    // "Show Changes in Mapiah" waits here for the git layer of this sketch to be sent.
    private string? _revealFirstOf;
    private object? _overlayModel;

    public MapiahLinkService(IAppSettingsService settings, IMapiahService mapiah, IDocumentService documents,
        IWorkspaceSession session, ILogService? log = null, MapiahLinkOptions? options = null, IGitService? git = null,
        IGitSurveyService? survey = null)
    {
        _settings = settings;
        _mapiah = mapiah;
        _documents = documents;
        _session = session;
        _log = log;
        _options = options ?? new MapiahLinkOptions();
        _post = _options.Post ?? (a => Avalonia.Threading.Dispatcher.UIThread.Post(a));
        _gitService = git;
        _survey = survey;
        _git = _options.Git ?? new GitLineChangeReader(git is null ? GitServiceCommands.None : GitServiceCommands.Runner(git));
        _last = LinkSettings.Of(settings.Current);

        _session.WriteGuard = this;
        _session.SelfWriteAnnounced += (_, path) => _post(() => OnSelfWrite(path));
        _session.ExternalFileChanged += (_, e) => { if (!e.Deleted) _post(() => OnChangedOutside(e.Path)); };
        _session.Changed += (_, _) => _post(() =>
        {
            _modelVersion++;
            ScheduleModelRefresh();
        });
        _documents.CaretMoved += (_, span) => OnCaretMoved(span);
        _settings.Changed += (_, _) => _post(OnSettingsChanged);
        if (git is not null)
        {
            _gitKey = GitKey(git.Current);
            git.Changed += (_, _) => _post(OnGitChanged);
        }
    }

    public bool IsLinked => _server?.IsConnected == true;

    public string? PeerDescription => _server?.Peer is { } p
        ? string.IsNullOrEmpty(p.Version) ? p.Name : p.Name + " " + p.Version
        : null;

    public bool HasLaunchedLinked { get; private set; }
    public string? UnlinkedMapiahPath { get; private set; }
    private int _linkedLaunches;
    /// <summary>Ends when the last linked launch has had its <see cref="MapiahLinkOptions.LinkWait"/> (tests).</summary>
    internal Task LinkWatch { get; private set; } = Task.CompletedTask;

    public event EventHandler? StateChanged;

    public Func<IReadOnlyList<string>, Task<bool>>? AskOverwrite { get; set; }

    /// <summary>The listening port, or 0 before the first linked launch (tests).</summary>
    internal int Port => _server?.Port ?? 0;
    /// <summary>The session token (tests play Mapiah with it).</summary>
    internal string? Token => _server?.Token;

    public bool IsOpenInMapiah(string path) => _open.Contains(Norm(path));
    public bool IsDirtyInMapiah(string path) => _dirty.Contains(Norm(path));

    private AppSettings Settings => _settings.Current;

    // ------------------------------------------------------------------ open / launch

    public async Task<MapiahEditResult> EditAsync(string th2Path, CancellationToken ct = default)
    {
        var file = Norm(th2Path);
        if (IsLinked)
        {
            var answer = await _server!.OpenDocumentAsync(file, focus: true, ct).ConfigureAwait(true);
            if (answer is { Ok: true }) return new MapiahEditResult(MapiahEditOutcome.OpenedInLinkedMapiah);
            // One Mapiah per ThIDE: a second one could not link, so it is not started.
            return new MapiahEditResult(MapiahEditOutcome.LaunchFailed, answer?.Error ?? Tr.Get("MapiahLink_OpenFailed"));
        }

        MapiahBridgeLaunch? bridge = null;
        if (Settings.MapiahLinkEnabled)
        {
            try
            {
                var server = EnsureServer();
                bridge = new MapiahBridgeLaunch(server.Start(), server.Token);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException)
            {
                _log?.Warning("Mapiah link: could not listen on 127.0.0.1 (" + ex.Message + "); starting Mapiah without the link.");
            }
        }

        if (BeforeEdit is { } keep) await keep(file).ConfigureAwait(true);
        var result = await _mapiah.EditAsync(file, bridge, ct).ConfigureAwait(true);
        if (bridge is not null && result.Status == MapiahLaunchStatus.Launched)
        {
            HasLaunchedLinked = true;
            UnlinkedMapiahPath = null;
            RaiseStateChanged();
            LinkWatch = WatchLinkAsync(++_linkedLaunches, result.ExePath);
        }
        return result.Status switch
        {
            MapiahLaunchStatus.Launched => new MapiahEditResult(MapiahEditOutcome.Launched, result.Error),
            MapiahLaunchStatus.NotInstalled => new MapiahEditResult(MapiahEditOutcome.NotInstalled),
            _ => new MapiahEditResult(MapiahEditOutcome.LaunchFailed, result.Error),
        };
    }

    /// <summary>
    /// A Mapiah that doesn't know the link ignores the option and runs unlinked; say so in the status bar
    /// instead of leaving the user to wonder. Only the latest launch counts.
    /// </summary>
    private async Task WatchLinkAsync(int launch, string? exePath)
    {
        await Task.Delay(_options.LinkWait, _options.Time).ConfigureAwait(false);
        _post(() =>
        {
            if (launch != _linkedLaunches || IsLinked) return;
            UnlinkedMapiahPath = exePath ?? string.Empty;
            _log?.Warning("Mapiah link: the Mapiah started from " + (exePath ?? "?") + " did not connect within "
                + (int)_options.LinkWait.TotalSeconds + " s. Mapiah has the live link from 1.5.0; an older one ignores --ide_bridge.");
            RaiseStateChanged();
        });
    }

    private MapiahBridgeServer EnsureServer()
    {
        if (_server is not null) return _server;
        var server = new MapiahBridgeServer(BridgeToken.Create(), "ThIDE", AppEnvironmentInfo.AppVersion(),
            handshakeTimeout: _options.AnswerWait, requestTimeout: _options.AnswerWait);
        server.ConnectionChanged += (_, _) => _post(OnConnectionChanged);
        server.SelectionChanged += (_, e) => _post(() => _ = OnSelectionChangedAsync(e));
        server.DocumentOpened += (_, e) => _post(() => OnDocumentOpened(e.File));
        server.DocumentClosed += (_, e) => _post(() => OnDocumentClosed(e.File));
        server.DocumentDirtyChanged += (_, e) => _post(() => OnDocumentDirty(e.File, e.Dirty));
        server.DocumentSaved += (_, e) => _post(() => LastSave = OnDocumentSavedAsync(e.File));
        _server = server;
        return server;
    }

    public Task FocusMapiahAsync() => _server?.FocusWindowAsync() ?? Task.CompletedTask;

    public async Task DisconnectAsync()
    {
        if (_server is null) return;
        await _server.DisconnectAsync().ConfigureAwait(true);
    }

    private void OnConnectionChanged()
    {
        bool linked = IsLinked;
        if (linked == _wasLinked) return;
        _wasLinked = linked;
        if (linked)
        {
            UnlinkedMapiahPath = null;
            _log?.Info("Mapiah link: connected to " + PeerDescription + ".");
        }
        else
        {
            _log?.Info("Mapiah link: disconnected.");
            _open.Clear();
            _dirty.Clear();
            _overwriteAllowed.Clear();
            _lastReveal = null;
            _gitSpans.Clear();
            _lastLine.Clear();
            _shownFile = null;
            _revealFirstOf = null;
        }
        RaiseStateChanged();
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    // ------------------------------------------------------------------ Mapiah → ThIDE

    private void OnDocumentOpened(string file)
    {
        var path = Norm(file);
        _shownFile = path;
        if (!_open.Add(path)) return;
        RaiseStateChanged();
        _ = RefreshOverlaysAsync(path, MapiahOverlayLayers.All);
    }

    private void OnDocumentClosed(string file)
    {
        var path = Norm(file);
        _open.Remove(path);
        _dirty.Remove(path);
        _overwriteAllowed.Remove(path);
        _gitSpans.Remove(path);
        _lastLine.Remove(path);
        if (FilePaths.Comparer.Equals(_shownFile, path)) _shownFile = null;
        RaiseStateChanged();
    }

    private void OnDocumentDirty(string file, bool dirty)
    {
        var path = Norm(file);
        _overwriteAllowed.Remove(path);   // a new round of edits asks again
        bool changed = dirty ? _dirty.Add(path) : _dirty.Remove(path);
        if (changed) RaiseStateChanged();
    }

    /// <summary>Mapiah wrote the file: reload it now (not when the watcher gets to it), then resend highlights.</summary>
    private async Task OnDocumentSavedAsync(string file)
    {
        var path = Norm(file);
        bool wasDirty = _dirty.Remove(path);
        _overwriteAllowed.Remove(path);
        _sketches.TryRemove(path, out _);
        if (_pendingReloads.Remove(path, out var pending)) pending.Cancel();
        if (HashOf(path) is { } saved) _savedByMapiah[path] = saved;
        if (wasDirty) RaiseStateChanged();
        FindOpen(path)?.NotifyExternalChange(DateTime.Now, deleted: false, autoReload: true);
        try
        {
            if (_session.Covers(path)) await _session.ReloadFilesFromDiskAsync([path]).ConfigureAwait(true);
        }
        catch (Exception ex) { _log?.Warning("Mapiah link: could not re-read " + Path.GetFileName(path) + ": " + ex.Message); }
        await RefreshOverlaysAsync(path, MapiahOverlayLayers.All).ConfigureAwait(true);
    }

    /// <summary>A selection made in Mapiah: show it in the text editor without taking focus from Mapiah.</summary>
    internal async Task OnSelectionChangedAsync(SelectionChangedParams e)
    {
        if (!string.IsNullOrEmpty(e.File) && e.Elements.Count > 0)
        {
            // Where Mapiah is, for moving between git changes. A reveal's echo says where ThIDE sent it, not
            // where the user is.
            _shownFile = Norm(e.File);
            if (!e.IsEcho) _lastLine[_shownFile] = e.Elements[0].FirstLine;
        }
        if (!Settings.MapiahFollowSelection || e.IsEcho || e.Elements.Count == 0 || string.IsNullOrEmpty(e.File)) return;
        var file = Norm(e.File);
        var el = e.Elements[0];
        var selection = new SketchSelection(el.Kind, el.Type, el.Id, el.Name, el.Scrap, el.FirstLine, el.LastLine);
        var target = SketchLinks.Resolve(_session.Model, file, Sketch(file).Objects, selection, e.Dirty,
            Settings.MapiahStationShowsDefinition);
        if (target is null) return;

        if (target.StationDefinition is { } def)
            await RevealInEditorAsync(def.FilePath, def, LineRange.Of(def), selectLines: false).ConfigureAwait(true);
        else if (target.SketchLines is { } lines)
            await RevealInEditorAsync(file, LinesSpan(file, lines), lines, selectLines: true).ConfigureAwait(true);
    }

    private async Task RevealInEditorAsync(string file, SourceSpan span, LineRange lines, bool selectLines)
    {
        // The caret move this causes must not be sent back to Mapiah as a new selection. It can come while the
        // file opens, however long that takes, or shortly after.
        var echo = _echo = new Echo(Norm(file), lines, DateTimeOffset.MaxValue);
        try { await _documents.RevealSpanAsync(span, selectLines).ConfigureAwait(true); }
        finally { if (ReferenceEquals(_echo, echo)) _echo = echo with { Until = _options.Time.GetUtcNow() + EchoAfterReveal }; }
    }

    /// <summary>How long after a reveal a caret on its lines still counts as the reveal's.</summary>
    internal static readonly TimeSpan EchoAfterReveal = TimeSpan.FromSeconds(1.5);

    /// <summary>True when the caret is where the last selection made in Mapiah just put it.</summary>
    private bool IsEchoOfReveal(string file, int line) =>
        _echo is { } echo && _options.Time.GetUtcNow() < echo.Until
        && FilePaths.Comparer.Equals(echo.File, file) && echo.Lines.Contains(line);

    private static SourceSpan LinesSpan(string file, LineRange lines) =>
        new(file, new SourceLocation(lines.First, 1), new SourceLocation(lines.Last, 1), 0, 1);

    // ------------------------------------------------------------------ ThIDE → Mapiah

    private void OnCaretMoved(SourceSpan caret)
    {
        if (!IsLinked || !Settings.MapiahFollowSelection || _open.Count == 0 || string.IsNullOrEmpty(caret.FilePath)) return;
        _followCts?.Cancel();
        var cts = _followCts = new CancellationTokenSource();
        _ = FollowLaterAsync(caret, cts.Token);
    }

    private async Task FollowLaterAsync(SourceSpan caret, CancellationToken ct)
    {
        try { await Task.Delay(_options.FollowDelay, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        _post(() => { if (!ct.IsCancellationRequested) _ = FollowCaretAsync(caret); });
    }

    internal async Task FollowCaretAsync(SourceSpan caret)
    {
        if (!IsLinked || !Settings.MapiahFollowSelection) return;
        var targets = CaretTargets(caret.FilePath, caret.StartOffset, caret.Start.Line, explicitShow: false);
        if (targets.Count == 0) return;
        if (_lastReveal is { } last && last.SequenceEqual(targets)) return;
        _lastReveal = targets;
        NoteRevealed(targets);
        await _server!.RevealAsync(targets).ConfigureAwait(true);
    }

    public bool CanShowInMapiah(string filePath) => Kind(filePath) switch
    {
        ".th2" => true,
        ".th" => IsLinked,
        _ => false,
    };

    public async Task<bool> ShowInMapiahAsync(string filePath, int offset, int line)
    {
        var file = Norm(filePath);
        if (!IsLinked)
        {
            if (Kind(file) != ".th2") return false;
            var launched = await EditAsync(file).ConfigureAwait(true);
            return launched.Outcome is MapiahEditOutcome.Launched or MapiahEditOutcome.OpenedInLinkedMapiah;
        }
        var targets = CaretTargets(file, offset, line, explicitShow: true);
        if (targets.Count == 0)
        {
            if (Kind(file) == ".th2") await _server!.OpenDocumentAsync(file, focus: true).ConfigureAwait(true);
            return false;
        }
        _lastReveal = targets;
        NoteRevealed(targets);
        return await _server!.RevealAsync(targets, open: true, focus: true).ConfigureAwait(true) is not null;
    }

    private void NoteRevealed(IReadOnlyList<RevealTarget> targets)
    {
        _shownFile = Norm(targets[0].File);
        _lastLine[_shownFile] = targets[0].FirstLine;
    }

    // ------------------------------------------------------------------ moving between git changes

    public event EventHandler<string>? ChangeNavigated;

    public Task<string?> GoToGitChangeAsync(bool forward) => GoToGitChangeAsync(CurrentSketch(), forward);

    /// <summary>The sketch Mapiah shows: the last one opened, revealed or selected in, else one it has open.</summary>
    private string? CurrentSketch() => _shownFile is { } f && _open.Contains(f) ? f : _open.FirstOrDefault();

    private async Task<string?> GoToGitChangeAsync(string? file, bool forward)
    {
        if (!IsLinked) return null;
        string message;
        if (!Settings.MapiahShowGitChanges) message = Tr.Get("MapiahLink_ChangesOff");
        else if (file is null || !_gitSpans.TryGetValue(file, out var spans)
                 || GitChangeNavigator.Step(spans, _lastLine.TryGetValue(file, out var line) ? line : null, forward) is not { } step)
            message = Tr.Get("MapiahLink_NoChanges");
        else
        {
            var targets = new[] { new RevealTarget(file, step.Span.First, step.Span.Last) };
            _lastReveal = targets;
            NoteRevealed(targets);
            // Opens the sketch if Mapiah shows another one; ThIDE keeps the focus so the key can be pressed again.
            await _server!.RevealAsync(targets, open: true).ConfigureAwait(true);
            message = string.Format(Tr.Get("MapiahLink_ChangeAt"), step.Position);
        }
        ChangeNavigated?.Invoke(this, message);
        return message;
    }

    public async Task<bool> ShowGitChangesAsync(string th2Path)
    {
        var file = Norm(th2Path);
        if (Kind(file) != ".th2") return false;
        bool linked = IsLinked;
        // Turning the layer on makes the link send it for the sketches Mapiah has open; the first change is
        // shown only after the sketch was opened (below), not by that earlier send.
        if (!Settings.MapiahShowGitChanges) _settings.Update(s => s with { MapiahShowGitChanges = true });
        if (!linked) _revealFirstOf = file;   // a Mapiah that is only starting sends the layer once it opens the sketch
        var result = await EditAsync(file).ConfigureAwait(true);
        if (result.Outcome is not (MapiahEditOutcome.Launched or MapiahEditOutcome.OpenedInLinkedMapiah))
        {
            _revealFirstOf = null;
            return false;
        }
        // A linked Mapiah that already had the sketch open does not send its layers again: send the git layer now.
        if (result.Outcome == MapiahEditOutcome.OpenedInLinkedMapiah)
        {
            _revealFirstOf = file;
            await RefreshOverlaysAsync(file, MapiahOverlayLayers.Git).ConfigureAwait(true);
        }
        return true;
    }

    /// <summary>
    /// What a caret position points at in Mapiah's terms. Follow selection only looks at sketches Mapiah
    /// has open; the explicit "Show in Mapiah" looks at every sketch of the project.
    /// </summary>
    internal IReadOnlyList<RevealTarget> CaretTargets(string filePath, int offset, int line, bool explicitShow)
    {
        var file = Norm(filePath);
        switch (Kind(file))
        {
            case ".th2":
            {
                if (!explicitShow && !_open.Contains(file)) return [];
                // A buffer with unsaved edits has lines that are not the ones on disk.
                if (FindOpen(file) is { IsDirty: true }) return [];
                if (!explicitShow && IsEchoOfReveal(file, line)) return [];
                var lines = SketchLinks.CaretLines(Sketch(file).Objects, line);
                return [new RevealTarget(file, lines.First, lines.Last)];
            }
            case ".th":
            {
                var ws = _session.Model;
                var fileModel = FindOpen(file)?.Semantics
                                ?? (ws is not null && ws.PerFile.TryGetValue(file, out var m) ? m : null);
                if (SketchLinks.StationAt(ws, fileModel, file, offset) is not { } station || ws is null) return [];
                if (!explicitShow && IsEchoOfReveal(file, line)) return [];

                IEnumerable<string> sketches = explicitShow
                    ? ws.Th2Objects.Select(o => o.Span.FilePath).Distinct(FilePaths.Comparer).Select(Norm)
                    : _open.Where(p => Kind(p) == ".th2").ToList();
                var targets = new List<RevealTarget>();
                foreach (var sketch in sketches)
                    foreach (var r in SketchLinks.PointsReferencing(ws, sketch, Sketch(sketch).Objects, station.Name))
                        targets.Add(new RevealTarget(sketch, r.First, r.Last));
                // Sketches Mapiah already shows come first, so it need not switch tabs.
                return targets.OrderBy(t => _open.Contains(t.File) ? 0 : 1).ToList();
            }
            default:
                return [];
        }
    }

    // ------------------------------------------------------------------ overlays

    /// <summary>Sends the chosen highlight layers of one file (an empty layer clears what was there).</summary>
    internal async Task RefreshOverlaysAsync(string file, MapiahOverlayLayers layers)
    {
        if (!IsLinked || _server!.Peer is { } peer && !peer.Supports("overlay")) return;
        var s = Settings;
        if ((layers & MapiahOverlayLayers.Stations) != 0 && s.MapiahShowStationChecks)
            await _server.SetOverlayAsync(file, BridgeProtocol.LayerStations, StationItems(file)).ConfigureAwait(true);
        if ((layers & MapiahOverlayLayers.Diagnostics) != 0 && s.MapiahShowDiagnostics)
            await _server.SetOverlayAsync(file, BridgeProtocol.LayerDiagnostics, DiagnosticItems(file)).ConfigureAwait(true);
        if ((layers & (MapiahOverlayLayers.Stations | MapiahOverlayLayers.Diagnostics)) != 0) _overlayModel = _session.Model;
        if ((layers & MapiahOverlayLayers.Git) != 0 && s.MapiahShowGitChanges)
        {
            IReadOnlyList<GitLineChange>? changes;
            if (s.MapiahGitBase == GitDiffBase.Ref)
            {
                // The named ref may have moved or be gone: remember where it points (the layer's refresh key)
                // and say so when it is gone.
                var oid = await ResolveGitRefAsync(s.MapiahGitBaseRef, file).ConfigureAwait(true);
                _gitRefOid = oid;
                if (_gitService is not null) _gitKey = GitKey(_gitService.Current, oid);
                SetGitNote(oid is null ? string.Format(Tr.Get("MapiahLink_GitRefGone"), s.MapiahGitBaseRef) : null);
                changes = oid is null ? null : await _git.ReadSketchAsync(file, s.MapiahGitBase, s.MapiahGitBaseRef).ConfigureAwait(true);
            }
            else
            {
                SetGitNote(null);
                changes = await _git.ReadSketchAsync(file, s.MapiahGitBase).ConfigureAwait(true);
            }
            var text = changes is { Count: > 0 } ? await ReadTextAsync(file).ConfigureAwait(true) : null;
            if (!IsLinked) return;
            var items = GitItems(changes, s.MapiahGitBase, s.MapiahGitBaseRef, text);
            _gitSpans[file] = items.Select(i => new ChangeSpan(i.FirstLine, i.LastLine)).ToList();
            await _server.SetOverlayAsync(file, BridgeProtocol.LayerGit, items).ConfigureAwait(true);
            if (FilePaths.Comparer.Equals(_revealFirstOf, file))
            {
                _revealFirstOf = null;
                _lastLine.Remove(file);
                await GoToGitChangeAsync(file, forward: true).ConfigureAwait(true);
            }
        }
        if ((layers & MapiahOverlayLayers.GitStations) != 0 && s.MapiahShowGitChanges && _survey is not null)
        {
            var items = await GitStationItemsAsync(file, s).ConfigureAwait(true);
            // Null: a newer base or model came in meanwhile, and its own refresh sends the layer.
            if (items is null || !IsLinked || !Settings.MapiahShowGitChanges) return;
            await _server.SetOverlayAsync(file, BridgeProtocol.LayerGitStations, items).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The station points of <paramref name="file"/> whose station the survey data moved against the git
    /// layer's base; empty without a base or a project, null when superseded.
    /// </summary>
    private async Task<IReadOnlyList<OverlayItem>?> GitStationItemsAsync(string file, AppSettings s)
    {
        var dir = _gitService?.Current.Repository?.TopLevel ?? Path.GetDirectoryName(file);
        var oid = dir is null ? null : await _git.ResolveBaseAsync(dir, s.MapiahGitBase, s.MapiahGitBaseRef).ConfigureAwait(true);
        if (oid is null || _session.Model is null) return [];
        var moved = await MovedStationsAsync(oid, s.GitMovedStationTolerance).ConfigureAwait(true);
        if (moved is null) return null;
        if (moved.Count == 0 || _session.Model is not { } ws) return [];
        var since = GitSince(s.MapiahGitBase, s.MapiahGitBaseRef);
        return SketchStationMoves.Points(ws, file, Sketch(file).Objects, moved).Select(p => GitStationItem(p, since)).ToList();
    }

    /// <summary>The moved stations for <paramref name="baseOid"/> and the workspace model now, computed once and shared.</summary>
    private async Task<IReadOnlyDictionary<string, double>?> MovedStationsAsync(string baseOid, double tolerance)
    {
        var key = baseOid + "|" + _modelVersion.ToString(CultureInfo.InvariantCulture) + "|" + tolerance.ToString("R", CultureInfo.InvariantCulture);
        if (_moved is null || key != _movedKey)
        {
            _movedCts?.Cancel();
            var cts = _movedCts = new CancellationTokenSource();
            _movedKey = key;
            _moved = ComputeMovedAsync(baseOid, cts.Token);
        }
        var task = _moved;
        var result = await task.ConfigureAwait(true);
        return ReferenceEquals(task, _moved) ? result : null;
    }

    private async Task<IReadOnlyDictionary<string, double>?> ComputeMovedAsync(string baseOid, CancellationToken ct)
    {
        try
        {
            return await _survey!.MovedStationsAsync(baseOid, ct).ConfigureAwait(false) ?? new Dictionary<string, double>();
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            // No repository, a git error, a survey that does not read: no moved stations, and no dialog.
            _log?.Info("Mapiah link: moved stations not computed: " + ex.Message);
            return new Dictionary<string, double>();
        }
    }

    /// <summary>"1.12 moved 0.42 m since the last commit — this scrap will morph".</summary>
    internal static OverlayItem GitStationItem(MovedStationPoint p, string since) =>
        new(p.Lines.First, p.Lines.Last, OverlayStyle.Warning, string.Format(Tr.Get("MapiahLink_GitStationMoved"),
            p.Name, p.Distance.ToString("0.00", CultureInfo.InvariantCulture), since));

    /// <summary>What the git layer's tooltips say the changes are since: the named ref, the last commit or the branch point.</summary>
    internal static string GitSince(GitDiffBase diffBase, string? baseRef) =>
        diffBase == GitDiffBase.Ref && !string.IsNullOrEmpty(baseRef) ? baseRef
            : Tr.Get(diffBase == GitDiffBase.MergeBase ? "MapiahLink_GitSinceBranch" : "MapiahLink_GitSinceCommit");

    /// <summary>
    /// A commit, pull, branch switch or fetch (in ThIDE or outside it) changes what the git layer compares
    /// with while the sketch itself stays as it is: read the layer again for every sketch Mapiah has open.
    /// </summary>
    private void OnGitChanged() => _ = CheckGitKeyAsync();

    private async Task CheckGitKeyAsync()
    {
        var s = Settings;
        string? oid = null;
        if (s.MapiahGitBase == GitDiffBase.Ref && IsLinked)
            oid = await ResolveGitRefAsync(s.MapiahGitBaseRef, _open.FirstOrDefault()).ConfigureAwait(true);
        var key = GitKey(_gitService!.Current, oid);
        if (key == _gitKey) return;
        _gitKey = key;
        _gitRefOid = oid;
        if (!IsLinked || !Settings.MapiahShowGitChanges || _open.Count == 0) return;
        _gitCts?.Cancel();
        var cts = _gitCts = new CancellationTokenSource();
        _ = Task.Delay(_options.GitRefreshDelay, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _post(() => { if (!cts.IsCancellationRequested) _ = RefreshAllAsync(MapiahOverlayLayers.Git | MapiahOverlayLayers.GitStations); });
        }, TaskScheduler.Default);
    }

    /// <summary>What the git layer depends on besides the file: the repository's state, HEAD, the branch,
    /// and where it stands against its upstream (a fetch can move the branch point).</summary>
    /// <param name="refOid">Where the user's named base ref points now (null: no named ref, or it is gone), so
    /// the layer is read again when that branch moves.</param>
    internal static string GitKey(GitSnapshot s, string? refOid = null) =>
        $"{s.State}|{s.Repository?.TopLevel}|{s.Status.Branch.Head}|{s.Status.Branch.Oid}|{s.Status.Branch.Upstream}|{s.Status.Branch.Ahead}|{s.Status.Branch.Behind}|{refOid}";

    private string? _gitRefOid;

    public string? GitNote { get; private set; }

    private void SetGitNote(string? note)
    {
        if (GitNote == note) return;
        GitNote = note;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<string?> ResolveGitRefAsync(string? gitRef, string? nearFile = null)
    {
        var dir = _gitService?.Current.Repository?.TopLevel
                  ?? (nearFile is null ? null : Path.GetDirectoryName(Norm(nearFile)))
                  ?? _open.Select(Path.GetDirectoryName).FirstOrDefault(d => d is not null);
        return dir is null ? null : await _git.ResolveCommitAsync(dir, gitRef).ConfigureAwait(true);
    }

    private async Task RefreshAllAsync(MapiahOverlayLayers layers)
    {
        foreach (var file in _open.ToList()) await RefreshOverlaysAsync(file, layers).ConfigureAwait(true);
    }

    /// <summary>
    /// The git layer's items. Each tooltip says what kind of change it is and since when, then — when
    /// the diff came with its text — what changed (<paramref name="currentText"/> is the file on disk the
    /// diff was taken of, for the element a hunk lies in).
    /// </summary>
    internal static IReadOnlyList<OverlayItem> GitItems(IReadOnlyList<GitLineChange>? changes, GitDiffBase diffBase, string? baseRef = null, string? currentText = null)
    {
        if (changes is null) return [];
        var since = GitSince(diffBase, baseRef);
        var describer = changes.Any(c => c.OldText is not null || c.NewText is not null) ? new GitHunkDescriber(currentText) : null;
        return changes.Select(c =>
        {
            var (style, text) = c.Kind switch
            {
                GitLineChangeKind.Added => (OverlayStyle.Added, string.Format(Tr.Get("MapiahLink_GitAdded"), since)),
                GitLineChangeKind.Modified => (OverlayStyle.Modified, string.Format(Tr.Get("MapiahLink_GitModified"), since)),
                // Mapiah has no colour of its own for a moved element: "info".
                GitLineChangeKind.Reordered => (OverlayStyle.Info, string.Format(Tr.Get("MapiahLink_GitReordered"), since)),
                _ => (OverlayStyle.Removed, string.Format(Tr.Get("MapiahLink_GitRemoved"), c.RemovedLines, since)),
            };
            if (describer?.Describe(c) is { } d) text += "\n" + GitDescription(d);
            return new OverlayItem(c.FirstLine, c.LastLine, style, text);
        }).ToList();
    }

    /// <summary>A hunk's description in words: changed options, a changed shape, a removed line, or the first removed (-) and added (+) lines.</summary>
    internal static string GitDescription(GitHunkDescription d) => d.Kind switch
    {
        GitHunkDescriptionKind.Options => string.Format(Tr.Get("MapiahLink_GitOptions"), Quoted(d.OldOptions), Quoted(d.NewOptions)),
        GitHunkDescriptionKind.Shape => string.Format(Tr.Get(d.Points == 1 ? "MapiahLink_GitShapeOne" : "MapiahLink_GitShape"), d.Points),
        GitHunkDescriptionKind.Removed when d.Points > 0 =>
            string.Format(Tr.Get(d.Points == 1 ? "MapiahLink_GitRemovedLineOne" : "MapiahLink_GitRemovedLine"), d.OldLines[0], d.Points),
        GitHunkDescriptionKind.Removed => string.Format(Tr.Get("MapiahLink_GitRemovedText"), d.OldLines[0]),
        _ => string.Join("\n", d.OldLines.Select(l => "- " + l).Concat(d.NewLines.Select(l => "+ " + l))),
    };

    private static string Quoted(string options) => options.Length == 0 ? "—" : "`" + options + "`";

    private static async Task<string?> ReadTextAsync(string file)
    {
        try { return await File.ReadAllTextAsync(file).ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal IReadOnlyList<OverlayItem> StationItems(string file)
    {
        if (_session.Model is not { } ws) return [];
        return SketchLinks.CheckStations(ws, file, Sketch(file).Objects).Select(StationItem).ToList();
    }

    internal static OverlayItem StationItem(SketchStationCheck c)
    {
        var (style, text) = c.Status switch
        {
            SketchStationStatus.Unresolved => (OverlayStyle.Error, string.Format(Tr.Get("MapiahLink_StationUnresolved"), c.StationName)),
            SketchStationStatus.Ambiguous => (OverlayStyle.Warning, string.Format(Tr.Get("MapiahLink_StationAmbiguous"), c.StationName, c.Candidates)),
            SketchStationStatus.Equated => (OverlayStyle.Equated, "= " + string.Join(", ", c.EquatedWith)
                + (c.IsFixed ? " · " + string.Format(Tr.Get("MapiahLink_StationFixed"), c.StationName) : "")),
            _ => (OverlayStyle.Info, string.Format(Tr.Get("MapiahLink_StationFixed"), c.StationName)),
        };
        return new OverlayItem(c.Lines.First, c.Lines.Last, style, text);
    }

    internal IReadOnlyList<OverlayItem> DiagnosticItems(string file)
    {
        var all = new List<Diagnostic>();
        if (_session.Model is { } ws) all.AddRange(ws.Diagnostics);
        // An open tab's diagnostics are only on-disk lines while it has no unsaved edits.
        if (FindOpen(file) is { IsDirty: false, IsLoaded: true } doc) all.AddRange(doc.Diagnostics);
        else all.AddRange(Sketch(file).ParseDiagnostics);

        var seen = new HashSet<(string, int, string)>();
        var items = new List<OverlayItem>();
        foreach (var d in all)
        {
            if (d.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning)) continue;
            if (string.IsNullOrEmpty(d.Span.FilePath) || !FilePaths.Comparer.Equals(Norm(d.Span.FilePath), file)) continue;
            var lines = LineRange.Of(d.Span);
            if (!seen.Add((d.Code.Value, lines.First, d.Message))) continue;
            items.Add(new OverlayItem(lines.First, lines.Last,
                d.Severity == DiagnosticSeverity.Error ? OverlayStyle.Error : OverlayStyle.Warning,
                d.Code.Value + ": " + d.Message));
        }
        return items;
    }

    private void ScheduleModelRefresh()
    {
        if (!IsLinked || _open.Count == 0) return;
        _modelCts?.Cancel();
        var cts = _modelCts = new CancellationTokenSource();
        _ = RefreshAfterModelChangeAsync(cts.Token);
    }

    private async Task RefreshAfterModelChangeAsync(CancellationToken ct)
    {
        try { await Task.Delay(_options.ModelRefreshDelay, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        _post(() =>
        {
            if (ct.IsCancellationRequested || ReferenceEquals(_overlayModel, _session.Model)) return;
            _ = RefreshAllAsync(MapiahOverlayLayers.Stations | MapiahOverlayLayers.Diagnostics | MapiahOverlayLayers.GitStations);
        });
    }

    private void OnSettingsChanged()
    {
        var now = LinkSettings.Of(Settings);
        var before = _last;
        _last = now;
        if (now == before) return;
        if (before.Enabled && !now.Enabled) { _ = DisconnectAsync(); return; }
        if (!IsLinked) return;
        _ = ApplyLayerChangesAsync(before, now);
    }

    private async Task ApplyLayerChangesAsync(LinkSettings before, LinkSettings now)
    {
        var refresh = MapiahOverlayLayers.None;
        async Task Toggle(bool was, bool isOn, string layer, MapiahOverlayLayers flag)
        {
            if (was == isOn) return;
            if (isOn) refresh |= flag;
            else
            {
                if (layer == BridgeProtocol.LayerGit) _gitSpans.Clear();
                await _server!.ClearOverlayAsync(layer).ConfigureAwait(true);
            }
        }
        await Toggle(before.Git, now.Git, BridgeProtocol.LayerGit, MapiahOverlayLayers.Git).ConfigureAwait(true);
        // The moved stations go with Show git changes.
        if (_survey is not null)
            await Toggle(before.Git, now.Git, BridgeProtocol.LayerGitStations, MapiahOverlayLayers.GitStations).ConfigureAwait(true);
        await Toggle(before.Stations, now.Stations, BridgeProtocol.LayerStations, MapiahOverlayLayers.Stations).ConfigureAwait(true);
        await Toggle(before.Diagnostics, now.Diagnostics, BridgeProtocol.LayerDiagnostics, MapiahOverlayLayers.Diagnostics).ConfigureAwait(true);
        if (now.Git && (before.GitBase != now.GitBase || before.GitRef != now.GitRef)) refresh |= MapiahOverlayLayers.Git | MapiahOverlayLayers.GitStations;
        if (now.Git && before.MovedTolerance != now.MovedTolerance) refresh |= MapiahOverlayLayers.GitStations;
        if (refresh != MapiahOverlayLayers.None) await RefreshAllAsync(refresh).ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ ThIDE writes a sketch

    /// <summary>
    /// ThIDE is about to write <paramref name="paths"/>: a sketch Mapiah holds unsaved edits for is only
    /// written when the user agrees (once per round of Mapiah edits).
    /// </summary>
    public async Task<bool> ConfirmWriteAsync(IReadOnlyCollection<string> paths)
    {
        if (_dirty.Count == 0 || AskOverwrite is null) return true;
        var hits = paths.Select(Norm).Where(p => _dirty.Contains(p) && !_overwriteAllowed.Contains(p))
            .Distinct(FilePaths.Comparer).ToList();
        if (hits.Count == 0) return true;
        bool ok = await AskOverwrite(hits).ConfigureAwait(true);
        if (ok) foreach (var p in hits) _overwriteAllowed.Add(p);
        return ok;
    }

    /// <summary>After ThIDE wrote a file Mapiah has open, tell Mapiah to reload it (once the write is done).</summary>
    private void OnSelfWrite(string path) => ScheduleReload(Norm(path));

    /// <summary>
    /// Another program (a git pull or checkout, an editor) changed a sketch Mapiah has open: tell Mapiah to
    /// reload it. Mapiah itself asks the user when the sketch has unsaved changes there.
    /// </summary>
    internal void OnChangedOutside(string path)
    {
        var file = Norm(path);
        if (_savedByMapiah.TryGetValue(file, out var saved) && HashOf(file) is { } now && now.AsSpan().SequenceEqual(saved)) return;
        _savedByMapiah.Remove(file);
        ScheduleReload(file);
    }

    /// <summary>The handling of Mapiah's last save, ended once the project has re-read the file (tests).</summary>
    internal Task? LastSave { get; private set; }

    /// <summary>A reload of this sketch is on its way to Mapiah (tests).</summary>
    internal bool IsReloadPending(string path) => _pendingReloads.ContainsKey(Norm(path));

    private static byte[]? HashOf(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return System.Security.Cryptography.SHA256.HashData(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void ScheduleReload(string file)
    {
        _sketches.TryRemove(file, out _);
        if (!IsLinked || !_open.Contains(file)) return;
        if (_pendingReloads.Remove(file, out var old)) old.Cancel();
        var cts = new CancellationTokenSource();
        _pendingReloads[file] = cts;
        _ = ReloadLaterAsync(file, cts.Token);
    }

    private async Task ReloadLaterAsync(string file, CancellationToken ct)
    {
        try { await Task.Delay(_options.ReloadDelay, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        _post(() =>
        {
            if (ct.IsCancellationRequested) return;
            _pendingReloads.Remove(file);
            _sketches.TryRemove(file, out _);
            _ = ReloadAndRefreshAsync(file);
        });
    }

    private async Task ReloadAndRefreshAsync(string file)
    {
        if (!IsLinked) return;
        await _server!.ReloadDocumentAsync(file).ConfigureAwait(true);
        await RefreshOverlaysAsync(file, MapiahOverlayLayers.All).ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ helpers

    private FileDocumentViewModel? FindOpen(string path)
    {
        var full = Norm(path);
        return _documents.Documents.FirstOrDefault(d => !string.IsNullOrEmpty(d.FilePath) && FilePaths.Comparer.Equals(Norm(d.FilePath), full));
    }

    private static string Norm(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    private static string Kind(string path) => Path.GetExtension(path).ToLowerInvariant();

    /// <summary>The sketch as it is on disk (lines in Mapiah's terms), cached until the file changes.</summary>
    private SketchCacheEntry Sketch(string file)
    {
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(file); }
        catch (Exception) { return SketchCacheEntry.Empty; }
        if (_sketches.TryGetValue(file, out var cached) && cached.Stamp == stamp) return cached;
        try
        {
            var text = SourceFileIo.Read(file).Text;
            var parsed = new Th2Parser().Parse(file, text);
            var entry = new SketchCacheEntry(stamp, SketchLinks.Objects(parsed.Value), parsed.Diagnostics);
            _sketches[file] = entry;
            return entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnrepresentableCharacterException)
        {
            return SketchCacheEntry.Empty;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _followCts?.Cancel();
        _modelCts?.Cancel();
        _gitCts?.Cancel();
        _movedCts?.Cancel();
        if (_server is not null) await _server.DisposeAsync().ConfigureAwait(false);
    }

    private sealed record SketchCacheEntry(DateTime Stamp, ImmutableArray<SketchObject> Objects, ImmutableArray<Diagnostic> ParseDiagnostics)
    {
        public static readonly SketchCacheEntry Empty = new(DateTime.MinValue, ImmutableArray<SketchObject>.Empty, ImmutableArray<Diagnostic>.Empty);
    }

    private sealed record Echo(string File, LineRange Lines, DateTimeOffset Until);

    private readonly record struct LinkSettings(bool Enabled, bool Git, bool Stations, bool Diagnostics, GitDiffBase GitBase, string? GitRef,
        double MovedTolerance)
    {
        public static LinkSettings Of(AppSettings s) =>
            new(s.MapiahLinkEnabled, s.MapiahShowGitChanges, s.MapiahShowStationChecks, s.MapiahShowDiagnostics, s.MapiahGitBase, s.MapiahGitBaseRef,
                s.GitMovedStationTolerance);
    }
}
