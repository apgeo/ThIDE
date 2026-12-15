// Resolving a merge that stopped on conflicts: Keep mine or Take theirs for a whole file, Mark a file
// resolved after editing it, Finish the merge, and reading the three versions of a file for the
// side-by-side comparison, and Combine both additions in a survey file (by hand from the Merge
// Conflicts view, and as the automatic pass after a merge stops, a setting on by default). The steps are
// Therion.Vcs's ConflictResolver; here they get git, the user and the workspace. A combined file is
// written only when, parsed again, it has no error or warning the two sides did not bring
// (Therion.Workspace.History.MergeCheck). After git wrote a file, open editors reload (through the external-change flow,
// and directly for an editor whose unsaved edits the user agreed to replace) and the project is
// indexed again. Abort is GitSyncService.AbortMergeAsync (merge --abort).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Therion.Vcs;
using Therion.Workspace.Editing;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Services;

/// <summary>The three versions of a file in conflict as text; null where that side has none.</summary>
/// <param name="Error">Set when git could not be asked.</param>
public sealed record ConflictTexts(string? Ancestor, string? Mine, string? Theirs, string? Error = null);

public sealed partial class GitSyncService
{
    public async Task TakeSideAsync(GitFileEntry file, ConflictSide side)
    {
        var title = Tr.Get("Tool_Conflicts");
        var full = FullPathOf(file);
        var name = Path.GetFileName(file.Path.TrimEnd('/'));
        // An editor with unsaved edits of this file would otherwise keep them over the version chosen.
        var replaceUnsaved = full is not null && OpenDocument(full) is { IsDirty: true };
        if (replaceUnsaved
            && !await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Conflict_ReplaceUnsavedFmt"), name), Tr.Get("Git_Conflict_Replace")).ConfigureAwait(true))
            return;

        await RunCoreAsync(side == ConflictSide.Mine ? GitOperationNames.KeepMine : GitOperationNames.TakeTheirs, quiet: false, async ctx =>
        {
            SetStageText(Tr.Get("Git_Stage_Resolving"));
            var kind = ConflictResolver.KindOf(file);
            var result = await new ConflictResolver(ctx.Conflicts, ctx.Scope).TakeSideAsync(file, side, Token).ConfigureAwait(true);
            var done = !ConflictResolver.HasVersion(kind, side) ? "Git_Done_DeletedFmt"
                : side == ConflictSide.Mine ? "Git_Done_KeptMineFmt" : "Git_Done_TookTheirsFmt";
            await HandleConflictAsync(title, result, string.Format(Tr.Get(done), name), replaceUnsaved).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task MarkResolvedAsync(GitFileEntry file)
    {
        var title = Tr.Get("Tool_Conflicts");
        var name = Path.GetFileName(file.Path.TrimEnd('/'));
        // Mark resolved means "this file is done as I see it": unsaved edits in its editor are part of that.
        if (FullPathOf(file) is { } full && OpenDocument(full) is { IsDirty: true } doc && _documents is { } docs)
        {
            var saved = false;
            await _onUi(async () => saved = await docs.SaveDocumentAsync(doc).ConfigureAwait(true)).ConfigureAwait(true);
            if (!saved) return;
        }

        await RunCoreAsync(GitOperationNames.MarkResolved, quiet: false, async ctx =>
        {
            SetStageText(Tr.Get("Git_Stage_Resolving"));
            var resolver = new ConflictResolver(ctx.Conflicts, ctx.Scope);
            var result = await resolver.MarkResolvedAsync(file, evenWithMarkers: false, Token).ConfigureAwait(true);
            if (result.Outcome == ConflictOutcome.MarkersRemain)
            {
                if (!await _dialogs.ConfirmAsync(title, Tr.Plural("Git_Conflict_MarkersRemain", result.MarkerBlocks, name),
                        Tr.Get("Git_Conflict_MarkAnyway")).ConfigureAwait(true))
                    return;
                result = await resolver.MarkResolvedAsync(file, evenWithMarkers: true, Token).ConfigureAwait(true);
            }
            await HandleConflictAsync(title, result, string.Format(Tr.Get("Git_Done_MarkedResolvedFmt"), name), false).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    public async Task CombineAdditionsAsync(GitFileEntry file)
    {
        var title = Tr.Get("Tool_Conflicts");
        var full = FullPathOf(file);
        var name = Path.GetFileName(file.Path.TrimEnd('/'));
        var replaceUnsaved = full is not null && OpenDocument(full) is { IsDirty: true };
        if (replaceUnsaved
            && !await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Conflict_ReplaceUnsavedFmt"), name), Tr.Get("Git_Conflict_Replace")).ConfigureAwait(true))
            return;

        await RunCoreAsync(GitOperationNames.CombineAdditions, quiet: false, async ctx =>
        {
            SetStageText(Tr.Get("Git_Stage_Combining"));
            var result = await new ConflictResolver(ctx.Conflicts, ctx.Scope).CombineAdditionsAsync(file, CheckCombined, Token).ConfigureAwait(true);
            if (result.Outcome == ConflictOutcome.NotCombined)
            {
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_Combine_RefusedFmt"), name, RefusalText(result.Refusal, result.Line)))
                    .ConfigureAwait(true);
                return;
            }
            await HandleConflictAsync(title, result, string.Format(Tr.Get("Git_Done_CombinedFmt"), name), replaceUnsaved).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    /// <summary>The check before a combined survey file is written: no new error or warning.</summary>
    internal static bool CheckCombined(string fullPath, byte[] combined, ConflictVersions versions) =>
        MergeCheck.Accept(fullPath, combined, versions.Ancestor, versions.Mine, versions.Theirs);

    /// <summary>Why both sides' additions were not combined, for the user.</summary>
    internal static string RefusalText(CombineRefusal why, int line)
    {
        var text = Tr.Get("Git_Combine_Why_" + why);
        return line > 0 ? text + " " + string.Format(Tr.Get("Git_Combine_AtLineFmt"), line) : text;
    }

    /// <summary>
    /// The pass after a merge stopped on conflicts (Preferences ▸ Git ▸ Combine both additions): every
    /// survey file where that is provably safe is combined and marked resolved. The paths resolved.
    /// </summary>
    internal async Task<IReadOnlyList<string>> CombineAfterMergeAsync(GitSurveyContext ctx, System.Threading.CancellationToken ct)
    {
        if (!_settings.Current.GitCombineAdditions) return [];
        var ops = _ops(ctx.Runner, ctx.Repository) as IGitConflictOperations ?? new GitOperations(ctx.Runner, ctx.Repository);
        SetStageText(Tr.Get("Git_Stage_Combining"));
        try
        {
            var pass = await new ConflictResolver(ops, new SyncScope(ctx.Repository.TopLevel, ctx.ProjectFolder)).CombineAllAsync(CheckCombined, ct).ConfigureAwait(true);
            foreach (var (path, why, line) in pass.Refused)
                _log?.Info("git: " + path + " left in conflict: " + why + (line > 0 ? " (line " + line + ")" : ""));
            return pass.Resolved;
        }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException or IOException)
        {
            _log?.Warning("git: combining both sides' additions: " + ex.Message);
            return [];
        }
    }

    /// <summary>Says which files the pass after a merge combined (and that others are left, when so).</summary>
    private void ReportCombined(IReadOnlyList<string> paths, bool othersLeft)
    {
        var list = string.Join(", ", paths.Select(p => Path.GetFileName(p.TrimEnd('/'))));
        var text = string.Format(Tr.Get(othersLeft ? "Git_Combine_AutoSomeFmt" : "Git_Combine_AutoFmt"), list);
        _log?.Info("git: combined both sides' additions in " + string.Join(", ", paths));
        SetLastMessage(text);
        _notifications?.Info(Tr.Get("Git_Title"), text);
    }

    public Task FinishMergeAsync() => RunCoreAsync(
        _git.Current.Status.Operation == GitOperation.Revert ? GitOperationNames.FinishRevert : GitOperationNames.FinishMerge, quiet: false, async ctx =>
    {
        var reverting = _git.Current.Status.Operation == GitOperation.Revert;
        // The merge commit needs a name and email (a merge started in a terminal may never have asked).
        if (await ctx.Engine.EnsureIdentityAsync(Token).ConfigureAwait(true) is { } stop)
        {
            await HandleAsync(GitOp.Commit, ctx, stop, quiet: false).ConfigureAwait(true);
            return;
        }
        SetStageText(Tr.Get("Git_Stage_Finishing"));
        var result = await new ConflictResolver(ctx.Conflicts, ctx.Scope).FinishAsync(Token).ConfigureAwait(true);
        var done = result.NothingToCommit ? "Git_Done_RevertEnded" : reverting ? "Git_Done_RevertFinished" : "Git_Done_MergeFinished";
        await HandleConflictAsync(Tr.Get(reverting ? "Git_FinishRevert" : "Git_FinishMerge"), result, Tr.Get(done), false).ConfigureAwait(true);
    });

    private async Task HandleConflictAsync(string title, ConflictResult result, string doneText, bool reloadUnsaved)
    {
        switch (result.Outcome)
        {
            case ConflictOutcome.Done:
                if (result.ChangedPaths.Count > 0)
                {
                    await ReloadOpenAsync(result.ChangedPaths, reloadUnsaved).ConfigureAwait(true);
                    await ReindexAsync().ConfigureAwait(true);
                }
                SetLastMessage(doneText);
                break;
            case ConflictOutcome.ConflictsRemain:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_Conflict_StillInConflictFmt"),
                    string.Join("\n", result.Files.Select(f => "  • " + f)))).ConfigureAwait(true);
                break;
            case ConflictOutcome.NotMerging:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Conflicts_None")).ConfigureAwait(true);
                break;
            case ConflictOutcome.MarkersRemain:
                break;   // the user chose not to mark it
            case ConflictOutcome.Failed:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
                break;
        }
    }

    public async Task<ConflictTexts?> ReadConflictVersionsAsync(string fullPath)
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.CompareVersions);
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo || snap.Root is not { } root) return null;
        var full = Path.GetFullPath(fullPath);
        var rel = snap.Index.Relative(full);
        if (string.IsNullOrEmpty(rel)
            || !snap.Status.Entries.Any(e => e.State == GitFileState.Conflicted && e.Path == rel))
            return null;
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return new ConflictTexts(null, null, null, Tr.Get("Git_Panel_Missing"));

        ConflictVersions versions;
        try
        {
            var ops = _ops(runner, repo) as IGitConflictOperations ?? new GitOperations(runner, repo);
            versions = await new ConflictResolver(ops, new SyncScope(repo.TopLevel, root)).ReadVersionsAsync(rel).ConfigureAwait(true);
        }
        catch (GitNotAllowedException ex) { return new ConflictTexts(null, null, null, ex.Message); }
        catch (GitCommandException ex) { return new ConflictTexts(null, null, null, ex.Message); }
        // The same encoding detection the editor uses: Therion files are often not UTF-8.
        string? Text(byte[]? bytes) => bytes is null ? null : SourceFileIo.Read(full, bytes).Text;
        return new ConflictTexts(Text(versions.Ancestor), Text(versions.Mine), Text(versions.Theirs));
    }

    // ---- helpers -----------------------------------------------------------------------------

    private string? FullPathOf(GitFileEntry file) =>
        _git.Current.Repository is { } repo ? GitChangeGroups.FullPath(repo.TopLevel, file.Path) : null;

    private FileDocumentViewModel? OpenDocument(string fullPath) =>
        _documents?.Documents.FirstOrDefault(d => !string.IsNullOrEmpty(d.FilePath) && FilePaths.Comparer.Equals(d.FilePath, fullPath));

    private void SetStageText(string text)
    {
        StageText = text;
        ProgressPercent = null;
        Changed();
    }

    /// <summary>
    /// Reloads the open editors of <paramref name="paths"/> now (the external-change flow would reload
    /// clean ones as well, but only for files the project loads). One with unsaved edits is reloaded
    /// only when the user agreed to replace them.
    /// </summary>
    private Task ReloadOpenAsync(IReadOnlyList<string> paths, bool includingUnsaved)
    {
        if (_documents is not { } docs) return Task.CompletedTask;
        return _onUi(() =>
        {
            foreach (var doc in docs.Documents.ToList())
            {
                if (string.IsNullOrEmpty(doc.FilePath) || !paths.Any(p => FilePaths.Comparer.Equals(p, doc.FilePath))) continue;
                if (doc.IsDirty && !includingUnsaved) continue;
                if (File.Exists(doc.FilePath)) doc.ConfirmDiscardReloadCommand.Execute(null);
            }
            return Task.CompletedTask;
        });
    }
}
