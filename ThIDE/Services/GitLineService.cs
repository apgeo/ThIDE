// The editor's git decorations for every open document: change markers (lines added, changed or deleted
// since the last commit) and, where the user turned it on, blame (who last changed each line, and
// when). Both follow the text as the user types: work is debounced and the comparison runs off the UI
// thread; only the result is set on the document. The last commit's text is read again when HEAD
// moves (a commit, pull or switch); blame is read again when the file is saved or HEAD moves, and is
// carried over to unsaved edits in between (edited lines show as unsaved).

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Vcs;
using Therion.Workspace.Editing;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Services;

public interface IGitLineService
{
    /// <summary>Shows or hides blame beside a document's text.</summary>
    Task ToggleBlameAsync(FileDocumentViewModel document);

    /// <summary>Raised with git's words when blame could not be read (a new file, git failed).</summary>
    event EventHandler<string>? BlameFailed;
}

public sealed class GitLineService : IGitLineService, IDisposable
{
    private readonly IGitService _git;
    private readonly IDocumentService _documents;
    private readonly Action<Action> _post;
    private readonly TimeSpan _debounce;
    private readonly Dictionary<FileDocumentViewModel, Tracked> _tracked = new();
    private readonly object _gate = new();

    private sealed class Tracked(FileDocumentViewModel doc)
    {
        public FileDocumentViewModel Doc { get; } = doc;
        public string? HeadKey;
        public string? Head;
        public IReadOnlyList<BlameLine>? Blame;
        public string? BlameSaved;
        public string? BlameKey;
        public CancellationTokenSource? Pending;
        public int Version;
    }

    public GitLineService(IGitService git, IDocumentService documents)
        : this(git, documents, post: null, TimeSpan.FromMilliseconds(300)) { }

    /// <param name="post">Runs an update on the UI thread (tests run it directly).</param>
    internal GitLineService(IGitService git, IDocumentService documents, Action<Action>? post, TimeSpan debounce)
    {
        _git = git;
        _documents = documents;
        _post = post ?? (a =>
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) a();
            else Avalonia.Threading.Dispatcher.UIThread.Post(a);
        });
        _debounce = debounce;
        _documents.Documents.CollectionChanged += OnDocumentsChanged;
        _documents.DocumentSaved += OnSaved;
        _git.Changed += OnGitChanged;
        foreach (var d in _documents.Documents.ToList()) Attach(d);
    }

    public event EventHandler<string>? BlameFailed;

    // ---- which documents ----------------------------------------------------------------------

    private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            List<FileDocumentViewModel> gone;
            lock (_gate) gone = _tracked.Keys.Where(d => !_documents.Documents.Contains(d)).ToList();
            foreach (var d in gone) Detach(d);
            foreach (var d in _documents.Documents.ToList()) Attach(d);
            return;
        }
        if (e.OldItems is { } old) foreach (FileDocumentViewModel d in old) Detach(d);
        if (e.NewItems is { } added) foreach (FileDocumentViewModel d in added) Attach(d);
    }

    private void Attach(FileDocumentViewModel doc)
    {
        lock (_gate)
        {
            if (_tracked.ContainsKey(doc)) return;
            _tracked[doc] = new Tracked(doc);
        }
        doc.PropertyChanged += OnDocumentPropertyChanged;
        ApplyMarkerSize(doc);
        // A restored tab not loaded yet shows no markers: they are worked out when it loads.
        if (doc.IsLoaded) Schedule(doc, reloadHead: true, reblame: false, immediate: true);
    }

    private void Detach(FileDocumentViewModel doc)
    {
        Tracked? t;
        lock (_gate)
        {
            if (!_tracked.Remove(doc, out t)) return;
            t.Pending?.Cancel();
        }
        doc.PropertyChanged -= OnDocumentPropertyChanged;
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not FileDocumentViewModel { IsLoaded: true } doc) return;
        if (e.PropertyName == nameof(FileDocumentViewModel.IsLoaded))
            Schedule(doc, reloadHead: true, reblame: false, immediate: true);
        else if (e.PropertyName == nameof(FileDocumentViewModel.DocumentText))
            Schedule(doc, reloadHead: false, reblame: false);
    }

    private void OnSaved(object? sender, string path)
    {
        foreach (var t in Snapshot())
            if (t.Doc.IsBlameShown && FilePaths.Comparer.Equals(t.Doc.FilePath ?? "", path))
                Schedule(t.Doc, reloadHead: false, reblame: true);
    }

    private void OnGitChanged(object? sender, EventArgs e)
    {
        // HEAD moved, or the repository appeared or went: read the last commit's text again.
        foreach (var t in Snapshot())
        {
            ApplyMarkerSize(t.Doc);
            if (t.Doc.IsLoaded && KeyOf(t.Doc) != t.HeadKey)
                Schedule(t.Doc, reloadHead: true, reblame: t.Doc.IsBlameShown);
        }
    }

    /// <summary>The conflict marker size git uses for the document's file (it differs from the default
    /// only for a file in conflict whose conflict-marker-size attribute says so).</summary>
    private void ApplyMarkerSize(FileDocumentViewModel doc)
    {
        var size = _git.Current.MarkerSizeOf(doc.FilePath);
        if (doc.ConflictMarkerSize != size) _post(() => doc.ConflictMarkerSize = size);
    }

    private List<Tracked> Snapshot()
    {
        lock (_gate) return _tracked.Values.ToList();
    }

    /// <summary>What the last commit's text depends on: the repository's HEAD and the file's path in it.</summary>
    private string? KeyOf(FileDocumentViewModel doc)
    {
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || string.IsNullOrEmpty(doc.FilePath)) return null;
        var state = snap.Index.StateOf(doc.FilePath);
        if (!SourceControlHasHead(state)) return "none:" + snap.Status.Branch.Oid;
        return snap.Status.Branch.Oid + "|" + snap.Index.Relative(Path.GetFullPath(doc.FilePath));
    }

    /// <summary>The last commit has this file (unchanged files too).</summary>
    private static bool SourceControlHasHead(GitFileState s) =>
        s is GitFileState.Unchanged or GitFileState.Modified or GitFileState.Deleted or GitFileState.Renamed or GitFileState.Conflicted;

    // ---- the work -------------------------------------------------------------------------------

    private void Schedule(FileDocumentViewModel doc, bool reloadHead, bool reblame, bool immediate = false)
    {
        Tracked? t;
        CancellationTokenSource cts;
        int version;
        lock (_gate)
        {
            if (!_tracked.TryGetValue(doc, out t)) return;
            t.Pending?.Cancel();
            cts = t.Pending = new CancellationTokenSource();
            version = ++t.Version;
            if (reloadHead) t.HeadKey = null;
            if (reblame) t.BlameKey = null;
        }
        _ = RunAsync(t, version, cts.Token, immediate);
    }

    private async Task RunAsync(Tracked t, int version, CancellationToken ct, bool immediate)
    {
        try
        {
            if (!immediate) await Task.Delay(_debounce, ct).ConfigureAwait(false);
            await UpdateAsync(t, version, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitCommandException or GitNotAllowedException) { }
    }

    /// <summary>Brings one document's markers (and blame, when shown) up to date with its text.</summary>
    internal async Task UpdateAsync(FileDocumentViewModel doc)
    {
        Tracked? t;
        int version;
        lock (_gate)
        {
            if (!_tracked.TryGetValue(doc, out t)) return;
            version = t.Version;
        }
        await UpdateAsync(t, version, CancellationToken.None).ConfigureAwait(false);
    }

    private bool Current(Tracked t, int version)
    {
        lock (_gate) return t.Version == version && _tracked.ContainsKey(t.Doc);
    }

    private async Task UpdateAsync(Tracked t, int version, CancellationToken ct)
    {
        var doc = t.Doc;
        var text = doc.DocumentText ?? "";
        var key = KeyOf(doc);
        string? head;
        bool readHead;
        lock (_gate) { readHead = t.HeadKey != key || key is null; head = t.Head; }
        if (readHead)
        {
            head = null;
            if (key is not null && !key.StartsWith("none:", StringComparison.Ordinal))
            {
                var v = await _git.ReadHeadVersionAsync(doc.FilePath, ct).ConfigureAwait(false);
                if (v.Found) head = v.Text;
            }
            lock (_gate) { t.Head = head; t.HeadKey = key; }
        }
        ct.ThrowIfCancellationRequested();
        var changes = head is null ? null : await Task.Run(() => LineChanges.Compute(head, text), ct).ConfigureAwait(false);
        if (!Current(t, version)) return;
        _post(() => { if (Current(t, version)) doc.GitLineChanges = changes; });

        if (!doc.IsBlameShown) return;
        await UpdateBlameAsync(t, version, text, ct).ConfigureAwait(false);
    }

    private async Task UpdateBlameAsync(Tracked t, int version, string text, CancellationToken ct)
    {
        var doc = t.Doc;
        var key = KeyOf(doc);
        IReadOnlyList<BlameLine>? blame;
        string? saved;
        bool read;
        lock (_gate) { read = t.BlameKey is null || t.BlameKey != key; blame = t.Blame; saved = t.BlameSaved; }
        if (read)
        {
            var snap = _git.Current;
            var rel = snap.Index.Relative(Path.GetFullPath(doc.FilePath));
            if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo || string.IsNullOrEmpty(rel)
                || await _git.GetRunnerAsync().ConfigureAwait(false) is not { } runner)
            {
                Fail(t, version, ThIDE.Resources.Tr.Get("Git_NotReady"));
                return;
            }
            try
            {
                blame = await new GitBlame(runner, repo).BlameAsync(rel, ct).ConfigureAwait(false);
                saved = File.Exists(doc.FilePath) ? SourceFileIo.Read(doc.FilePath).Text : "";
            }
            catch (GitCommandException ex)
            {
                Fail(t, version, ex.Message);
                return;
            }
            lock (_gate) { t.Blame = blame; t.BlameSaved = saved; t.BlameKey = key ?? ""; }
        }
        if (blame is null) return;
        var lines = await Task.Run(() => BlameMap.ToShown(blame, saved, text), ct).ConfigureAwait(false);
        if (!Current(t, version)) return;
        _post(() => { if (Current(t, version) && doc.IsBlameShown) doc.BlameLines = lines; });
    }

    private void Fail(Tracked t, int version, string message)
    {
        if (!Current(t, version)) return;
        _post(() =>
        {
            t.Doc.IsBlameShown = false;
            t.Doc.BlameLines = null;
            BlameFailed?.Invoke(this, message);
        });
    }

    public async Task ToggleBlameAsync(FileDocumentViewModel document)
    {
        if (!_documents.Documents.Contains(document)) return;
        Attach(document);
        if (document.IsBlameShown)
        {
            document.IsBlameShown = false;
            document.BlameLines = null;
            return;
        }
        document.IsBlameShown = true;
        int version;
        Tracked? t;
        lock (_gate)
        {
            if (!_tracked.TryGetValue(document, out t)) return;
            t.Pending?.Cancel();
            t.Pending = null;
            t.BlameKey = null;
            version = ++t.Version;
        }
        try { await UpdateAsync(t, version, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitNotAllowedException)
        {
            Fail(t, version, ex.Message);
        }
    }

    public void Dispose()
    {
        _documents.Documents.CollectionChanged -= OnDocumentsChanged;
        _documents.DocumentSaved -= OnSaved;
        _git.Changed -= OnGitChanged;
        foreach (var d in Snapshot().Select(t => t.Doc)) Detach(d);
    }
}
