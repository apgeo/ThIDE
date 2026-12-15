// GitSyncService and the survey data (Therion.Workspace.History through IGitSurveyService):
//  - the commit sheet's message from the survey content and its check before the commit;
//  - before a push to a remote anyone can read (a branch, or tags): the fixed points in real
//    coordinates (and the entrances they locate) the push would publish for the first time. The user
//    may push anyway, or turn on the project's rule "never push coordinates publicly" (in project.json,
//    shared with everyone who has the project), which then stops such pushes. When ThIDE cannot tell
//    whether the remote is public and the project has the rule on, it warns the same way, saying it
//    could not tell, and the user decides;
//  - after a Sync or Pull that merged teammates' work: "See what changed". The range it brought in is
//    kept per project (GitLastSync), so New passages and What changed have it after a restart.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Vcs;
using Therion.Workspace.Editing;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.ViewModels;

namespace ThIDE.Services;

/// <summary>What the push guard shows: the remote, what the push would publish, and whether the project's rule forbids it.</summary>
/// <param name="RemoteUnknown">ThIDE could not tell whether the remote is public or private (the project has the rule on).</param>
/// <param name="Tags">The push sends tags (named, or every tag), not the branch.</param>
public sealed record PushGuardInfo(string Url, SensitiveScan Scan, bool RuleForbids, bool RemoteUnknown = false, bool Tags = false);

/// <summary>The answer to the push guard.</summary>
/// <param name="Push">Push anyway.</param>
/// <param name="NeverPushCoordinates">Turn on the project's rule (the push does not happen).</param>
/// <param name="RemoteIsPrivate">The user says the remote is private (only when ThIDE could not tell): remember it.</param>
public sealed record PushGuardAnswer(bool Push, bool NeverPushCoordinates, bool RemoteIsPrivate = false);

public sealed partial class GitSyncService
{
    private ChangeRange? _lastIncoming;
    /// <summary>The message the user wrote before "Go to" closed the commit sheet, and its repository.</summary>
    private (string Top, string Message)? _commitDraft;
    /// <summary>The project whose stored range was read (or is being read), so it is read once.</summary>
    private string? _lastIncomingRoot;

    public ChangeRange? LastIncoming => _lastIncoming;
    public event EventHandler<ChangeRange>? WhatChangedRequested;

    public void ShowLastIncoming()
    {
        if (_lastIncoming is { } range) WhatChangedRequested?.Invoke(this, range);
    }

    /// <summary>The commit sheet's helpers: the messages and the check, when the survey service is there.</summary>
    internal CommitSheetAssist CommitAssist(GitSurveyContext? ctx)
    {
        var culture = MessageCulture;
        var words = Words(culture);
        string FileMessage(System.Collections.Generic.IReadOnlyList<CommitCandidate> files) =>
            CommitMessageSuggester.Suggest(files.Select(f => f.Entry).ToList(), words);
        if (_survey is not { } survey || ctx is null) return new CommitSheetAssist(FileMessage: FileMessage);
        var top = ctx.Repository.TopLevel;
        string? draft = null;
        lock (_gate)
        {
            // restored once, in the next sheet of the same repository
            if (_commitDraft is { } d && FilePaths.Comparer.Equals(d.Top, top)) draft = d.Message;
            _commitDraft = null;
        }
        return new CommitSheetAssist(
            SurveyMessage: (files, ct) => survey.SuggestCommitMessageAsync(ctx, files, ct),
            FileMessage: FileMessage,
            Check: (paths, ct) => survey.CheckBeforeCommitAsync(paths, ct),
            GoTo: _documents is { } docs ? (path, line) => _onUi(() => OpenAtAsync(docs, path, line)) : null,
            Draft: draft,
            KeepDraft: message => { lock (_gate) _commitDraft = (top, message); });
    }

    /// <summary>Opens <paramref name="path"/> with line <paramref name="line"/> selected (the file only when 0)
    /// in the editor; the commit sheet has closed, so the editor's window is the one in front.</summary>
    private static Task OpenAtAsync(IDocumentService docs, string path, int line)
    {
        // A span of no length is not navigated to: reveal the place, selecting its line.
        var at = new Therion.Core.SourceLocation(Math.Max(1, line), 1);
        return docs.RevealSpanAsync(new Therion.Core.SourceSpan(path, at, at, 0, 0), selectLines: line > 0);
    }

    /// <summary>
    /// Before a push: when the remote can be read without signing in and the push would publish where a
    /// cave is for the first time, the user is shown what and asked. True to push.
    /// </summary>
    internal Task<bool> GuardPushAsync(GitSurveyContext ctx, PushPlan plan, CancellationToken ct) =>
        GuardAsync(ctx, plan.Url, tags: false, () => _survey!.ScanPushAsync(ctx, plan.Before, "HEAD", ct), ct);

    /// <summary>
    /// Before pushing tags to <paramref name="remote"/>: the same guard over what the tags' commits would
    /// publish that the remote's branches do not have (a tag on a commit the remote has already adds nothing).
    /// </summary>
    private Task<bool> GuardTagPushAsync(EngineContext engine, string remote, string? url, IReadOnlyList<TagInfo> tags, CancellationToken ct)
    {
        var ctx = new GitSurveyContext(engine.Runner, engine.Repository, engine.Root);
        return GuardAsync(ctx, url, tags: true, async () =>
        {
            var before = await RemoteBaseAsync(engine, remote, ct).ConfigureAwait(true);
            var items = new List<SensitiveItem>();
            foreach (var commit in tags.Select(t => t.CommitOid).Distinct(StringComparer.Ordinal))
            {
                if (before is not null && await IsAncestorAsync(engine, commit, before, ct).ConfigureAwait(true)) continue;
                var scan = await _survey!.ScanPushAsync(ctx, before, commit, ct).ConfigureAwait(true);
                items.AddRange(scan.Items);
            }
            return new SensitiveScan([.. items.DistinctBy(i => (i.Kind, i.Station, i.File, i.Line))]);
        }, ct);
    }

    /// <summary>What the remote has: the upstream branch when it is on that remote, else the remote's HEAD; null when neither is known.</summary>
    private static async Task<string?> RemoteBaseAsync(EngineContext engine, string remote, CancellationToken ct)
    {
        var upstream = await engine.Ops.UpstreamAsync(ct).ConfigureAwait(true);
        foreach (var candidate in new[] { upstream?.Remote == remote ? "@{upstream}" : null, "refs/remotes/" + remote + "/HEAD" })
        {
            if (candidate is null) continue;
            var r = await engine.Runner.RunAsync(engine.Repository.Folder, ["rev-parse", "-q", "--verify", candidate + "^{commit}"], GitRunOptions.Local, ct).ConfigureAwait(true);
            if (r.Succeeded && r.OutputText.Trim() is { Length: > 0 } oid) return oid;
        }
        return null;
    }

    private static async Task<bool> IsAncestorAsync(EngineContext engine, string commit, string of, CancellationToken ct) =>
        (await engine.Runner.RunAsync(engine.Repository.Folder, ["merge-base", "--is-ancestor", commit, of], GitRunOptions.Local, ct).ConfigureAwait(true)).ExitCode == 0;

    private async Task<bool> GuardAsync(GitSurveyContext ctx, string? url, bool tags, Func<Task<SensitiveScan>> scanAsync, CancellationToken ct)
    {
        if (_survey is null || string.IsNullOrEmpty(url)) return true;
        var location = _settings.Current.ProjectConfigLocation;
        bool rule = ProjectGitRules.NeverPushCoordinatesPublicly(ctx.ProjectFolder, location);
        if (!_settings.Current.GitCheckPublicRemotes && !rule) return true;

        var isPublic = _remotes.IsPublic(url);
        if (isPublic is null)
        {
            SetStage(SyncStage.CheckingRemote);
            isPublic = await _probe.IsReadableAnonymouslyAsync(url, ct).ConfigureAwait(true);
            if (isPublic is { } known) _remotes.RememberPublic(url, known);
        }
        if (isPublic == false) return true;
        // Could not tell: as the first-push check, unless the project's rule asks for care.
        bool unknown = isPublic is null;
        if (unknown && !rule) return true;

        StageText = Tr.Get("Git_Stage_CheckingCoordinates");
        Changed();
        SensitiveScan scan;
        try { scan = await scanAsync().ConfigureAwait(true); }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            _log?.Warning("git: coordinates check: " + ex.Message);
            return unknown || !rule;   // could not look: the rule still stands for a public remote
        }
        if (!scan.RevealsLocation) return true;

        var answer = await _dialogs.ConfirmPushGuardAsync(new PushGuardInfo(url, scan, rule && !unknown, unknown, tags)).ConfigureAwait(true);
        if (unknown)
        {
            if (answer.Push && answer.RemoteIsPrivate) _remotes.RememberPublic(url, false);
            return answer.Push;
        }
        if (answer.NeverPushCoordinates && !rule)
        {
            if (ProjectGitRules.SetNeverPushCoordinatesPublicly(ctx.ProjectFolder, location, true) is { } error)
                await _dialogs.ShowMessageAsync(Tr.Get("Git_Guard_Title"), error).ConfigureAwait(true);
            return false;
        }
        return answer.Push && !rule;
    }

    /// <summary>A Sync, Pull or import from a file merged teammates' work: remember the range and offer the report.</summary>
    private async Task OnIncomingAsync(EngineContext ctx, string from, bool bundle)
    {
        if (await ctx.Ops.HeadAsync(Token).ConfigureAwait(true) is not { } head || head == from) return;
        var range = new ChangeRange(from, head, IncomingTitle(bundle));
        _lastIncoming = range;
        _lastIncomingRoot = ctx.Root;
        var stored = new GitLastSync.Stored(from, head, bundle ? "bundle" : "sync", DateTimeOffset.Now);
        if (GitLastSync.Write(ctx.Root, _settings.Current.ProjectConfigLocation, stored, ctx.Repository) is { } error)
            _log?.Warning("git: could not keep the last sync's range: " + error);
        _notifications?.Success(Tr.Get("Git_Title"), Tr.Get("Git_Report_Arrived"), Tr.Get("Git_Report_SeeWhatChanged"),
            () => WhatChangedRequested?.Invoke(this, range));
    }

    private static string IncomingTitle(bool bundle) => Tr.Get(bundle ? "Git_Report_FromBundle" : "Git_Report_FromSync");

    /// <summary>
    /// Once per project, when git is ready: the range the last sync brought in, as stored. A range whose
    /// commits this repository no longer has, or whose end is not in the current branch any more (history
    /// rewritten, or the project cloned again), is forgotten rather than shown.
    /// </summary>
    internal async Task LoadLastIncomingAsync()
    {
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Root is not { } root || snap.Repository is not { } repo) return;
        lock (_gate)
        {
            if (FilePaths.Comparer.Equals(_lastIncomingRoot ?? "", root)) return;
            _lastIncomingRoot = root;
        }
        var location = _settings.Current.ProjectConfigLocation;
        if (GitLastSync.Read(root, location) is not { } stored) return;
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return;
        bool usable;
        try
        {
            async Task<bool> Ok(params string[] args) =>
                (await runner.RunAsync(repo.Folder, args, GitRunOptions.Local).ConfigureAwait(true)).ExitCode == 0;
            usable = await Ok("cat-file", "-e", stored.From + "^{commit}").ConfigureAwait(true)
                     && await Ok("cat-file", "-e", stored.To + "^{commit}").ConfigureAwait(true)
                     && await Ok("merge-base", "--is-ancestor", stored.To, "HEAD").ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log?.Warning("git: reading the last sync's range: " + ex.Message);
            return;
        }
        if (!FilePaths.Comparer.Equals(_git.Current.Root ?? "", root) || _lastIncoming is not null) return;   // moved on meanwhile
        if (!usable)
        {
            _log?.Info("git: the last sync's range is no longer in this repository's history; forgotten");
            GitLastSync.Forget(root, location);
            return;
        }
        _lastIncoming = new ChangeRange(stored.From, stored.To, IncomingTitle(stored.Source == "bundle"));
        Changed();
    }
}
