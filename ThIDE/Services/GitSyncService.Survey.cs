// GitSyncService and the survey data (Therion.Workspace.History through IGitSurveyService):
//  - the commit sheet's message from the survey content and its check before the commit;
//  - before a push to a remote anyone can read: the fixed points in real coordinates (and the
//    entrances they locate) the push would publish for the first time. The user may push anyway, or
//    turn on the project's rule "never push coordinates publicly" (in project.json, shared with
//    everyone who has the project), which then stops such pushes;
//  - after a Sync or Pull that merged teammates' work: "See what changed".

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Vcs;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.ViewModels;

namespace ThIDE.Services;

/// <summary>What the push guard shows: the remote, what the push would publish, and whether the project's rule forbids it.</summary>
public sealed record PushGuardInfo(string Url, SensitiveScan Scan, bool RuleForbids);

/// <summary>The answer to the push guard.</summary>
/// <param name="Push">Push anyway.</param>
/// <param name="NeverPushCoordinates">Turn on the project's rule (the push does not happen).</param>
public sealed record PushGuardAnswer(bool Push, bool NeverPushCoordinates);

public sealed partial class GitSyncService
{
    private ChangeRange? _lastIncoming;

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
        return new CommitSheetAssist(
            SurveyMessage: (files, ct) => survey.SuggestCommitMessageAsync(ctx, files, ct),
            FileMessage: FileMessage,
            Check: (paths, ct) => survey.CheckBeforeCommitAsync(paths, ct),
            GoTo: _documents is { } docs ? (path, line) => _onUi(() => RevealAsync(docs, path, line)) : null);
    }

    /// <summary>Opens <paramref name="path"/> with line <paramref name="line"/> selected (the file only when 0),
    /// leaving the keyboard focus where it is (in the commit sheet).</summary>
    private static Task RevealAsync(IDocumentService docs, string path, int line)
    {
        var at = new Therion.Core.SourceLocation(Math.Max(1, line), 1);
        return docs.RevealSpanAsync(new Therion.Core.SourceSpan(path, at, at, 0, 0), selectLines: line > 0);
    }

    /// <summary>
    /// Before a push: when the remote can be read without signing in and the push would publish where a
    /// cave is for the first time, the user is shown what and asked. True to push.
    /// </summary>
    internal async Task<bool> GuardPushAsync(GitSurveyContext ctx, PushPlan plan, CancellationToken ct)
    {
        if (_survey is null || string.IsNullOrEmpty(plan.Url)) return true;
        var location = _settings.Current.ProjectConfigLocation;
        bool rule = ProjectGitRules.NeverPushCoordinatesPublicly(ctx.ProjectFolder, location);
        if (!_settings.Current.GitCheckPublicRemotes && !rule) return true;

        var isPublic = _remotes.IsPublic(plan.Url);
        if (isPublic is null)
        {
            SetStage(SyncStage.CheckingRemote);
            isPublic = await _probe.IsReadableAnonymouslyAsync(plan.Url, ct).ConfigureAwait(true);
            if (isPublic is { } known) _remotes.RememberPublic(plan.Url, known);
        }
        if (isPublic != true) return true;   // private, or could not tell (as the first-push check)

        StageText = Tr.Get("Git_Stage_CheckingCoordinates");
        Changed();
        SensitiveScan scan;
        try { scan = await _survey.ScanPushAsync(ctx, plan.Before, ct).ConfigureAwait(true); }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            _log?.Warning("git: coordinates check: " + ex.Message);
            return !rule;   // could not look: the rule still stands
        }
        if (!scan.RevealsLocation) return true;

        var answer = await _dialogs.ConfirmPushGuardAsync(new PushGuardInfo(plan.Url, scan, rule)).ConfigureAwait(true);
        if (answer.NeverPushCoordinates && !rule)
        {
            if (ProjectGitRules.SetNeverPushCoordinatesPublicly(ctx.ProjectFolder, location, true) is { } error)
                await _dialogs.ShowMessageAsync(Tr.Get("Git_Guard_Title"), error).ConfigureAwait(true);
            return false;
        }
        return answer.Push && !rule;
    }

    /// <summary>A Sync, Pull or import from a file merged teammates' work: remember the range and offer the report.</summary>
    private async Task OnIncomingAsync(EngineContext ctx, string from, string title)
    {
        if (await ctx.Ops.HeadAsync(Token).ConfigureAwait(true) is not { } head || head == from) return;
        var range = new ChangeRange(from, head, title);
        _lastIncoming = range;
        _notifications?.Success(Tr.Get("Git_Title"), Tr.Get("Git_Report_Arrived"), Tr.Get("Git_Report_SeeWhatChanged"),
            () => WhatChangedRequested?.Invoke(this, range));
    }
}
