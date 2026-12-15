// Branches: list, switch, create (at the last commit or any commit from History) and delete a merged
// local branch. Switching never carries unsaved or uncommitted work along silently: with either, the
// user chooses to put the work aside first (saved editors and changes go aside together) or stops.
// After a switch the project is reloaded and reindexed as after a pull, and a trusted project whose
// .thide hooks, tasks or macros differ on the new branch asks for trust again.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Therion.Vcs;
using ThIDE.Resources;

namespace ThIDE.Services;

public sealed partial class GitSyncService
{
    public async Task<IReadOnlyList<BranchInfo>> ListBranchesAsync()
    {
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo) return [];
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return [];
        try { return await new GitBranches(runner, repo).ListAsync().ConfigureAwait(true); }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            _log?.Warning("git: " + ex.Message);
            return [];
        }
    }

    public async Task ShowBranchesAsync()
    {
        var list = await ListBranchesAsync().ConfigureAwait(true);
        if (_git.Current.State != GitRepoState.Ready)
        {
            await _dialogs.ShowMessageAsync(Tr.Get("Git_Branch_Title"), Tr.Get("Git_NotReady")).ConfigureAwait(true);
            return;
        }
        if (await _dialogs.ChooseBranchAsync(list).ConfigureAwait(true) is not { } choice) return;
        switch (choice.Action)
        {
            case BranchAction.Switch when choice.Branch is { } b: await SwitchBranchAsync(b).ConfigureAwait(true); break;
            case BranchAction.Create: await CreateBranchAsync(null).ConfigureAwait(true); break;
            case BranchAction.Delete when choice.Branch is { } b: await DeleteBranchAsync(b).ConfigureAwait(true); break;
        }
    }

    public Task SwitchBranchAsync(BranchInfo branch) => RunCoreAsync(GitOperationNames.SwitchBranch, quiet: false, ctx => SwitchCoreAsync(ctx, branch));

    private async Task SwitchCoreAsync(EngineContext ctx, BranchInfo branch)
    {
        var title = Tr.Get("Git_Branch_SwitchTitle");
        var branches = new GitBranches(ctx.Runner, ctx.Repository);
        var status = await ctx.Ops.StatusAsync(Token).ConfigureAwait(true);
        if (status.Operation != GitOperation.None || status.HasConflicts)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Branch_Busy")).ConfigureAwait(true);
            return;
        }
        if (!branch.IsRemote && (branch.IsCurrent || status.Branch.Head == branch.Name))
        {
            SetLastMessage(string.Format(Tr.Get("Git_Branch_AlreadyFmt"), branch.Name));
            return;
        }

        // Unsaved editors and uncommitted changes: put aside, or stop.
        var unsaved = await UnsavedFilesAsync().ConfigureAwait(true);
        var changed = status.Changes.Where(e => e.State != GitFileState.Untracked).Select(e => e.Path).ToList();
        GitStash? stash = null;
        StashEntry? aside = null;
        if (unsaved.Count > 0 || changed.Count > 0)
        {
            if (!await _dialogs.OfferPutAsideBeforeSwitchAsync(branch.LocalName, changed, unsaved).ConfigureAwait(true)) return;
            if (!await new Interaction(this).SaveAllAsync(Token).ConfigureAwait(true)) return;
            stash = new GitStash(ctx.Runner, ctx.Repository);
            SetStageText(Tr.Get("Git_Stage_Stashing"));
            var saved = await stash.SaveAsync(string.Format(Tr.Get("Git_Stash_BeforeSwitchFmt"), branch.LocalName), Token).ConfigureAwait(true);
            if (saved.Outcome is not (StashOutcome.Done or StashOutcome.NothingToSave))
            {
                await HandleStashAsync(saved, "").ConfigureAwait(true);
                return;
            }
            if (saved.ChangedPaths.Count > 0) await ReloadOpenAsync(saved.ChangedPaths, includingUnsaved: false).ConfigureAwait(true);
            if (saved.Outcome == StashOutcome.Done) aside = (await stash.ListAsync(Token).ConfigureAwait(true)).FirstOrDefault();
        }

        SetStageText(Tr.Get("Git_Stage_Switching"));
        var result = await branches.SwitchAsync(branch, ctx.Scope, Token).ConfigureAwait(true);
        if (result.ChangedPaths.Count > 0)
        {
            await ReloadOpenAsync(result.ChangedPaths, includingUnsaved: false).ConfigureAwait(true);
            await ReindexAsync().ConfigureAwait(true);
        }
        if (result.Automation is { } automation) await RetrustAsync(ctx.Root, automation).ConfigureAwait(true);
        switch (result.Outcome)
        {
            case SwitchOutcome.Done:
                SetLastMessage(string.Format(Tr.Get("Git_Done_SwitchedFmt"), result.Branch));
                break;
            case SwitchOutcome.AlreadyThere:
                SetLastMessage(string.Format(Tr.Get("Git_Branch_AlreadyFmt"), result.Branch));
                break;
            case SwitchOutcome.LocalChanges:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Branch_LocalChanges")).ConfigureAwait(true);
                break;
            case SwitchOutcome.Busy:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Branch_Busy")).ConfigureAwait(true);
                break;
            default:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
                break;
        }
        if (stash is not null && aside is not null)
            await OfferBringBackAsync(stash, aside, result.Outcome == SwitchOutcome.Done).ConfigureAwait(true);
    }

    /// <summary>The names of the editors with unsaved changes.</summary>
    private async Task<IReadOnlyList<string>> UnsavedFilesAsync()
    {
        if (_documents is not { } docs) return [];
        IReadOnlyList<string> names = [];
        await _onUi(() =>
        {
            names = docs.Documents.Where(d => d.IsDirty).Select(d => Path.GetFileName(d.FilePath)).ToList();
            return Task.CompletedTask;
        }).ConfigureAwait(true);
        return names;
    }

    public Task CreateBranchAsync(CommitInfo? start = null) => RunCoreAsync(GitOperationNames.CreateBranch, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Branch_NewTitle");
        var target = start ?? await new GitHistory(ctx.Runner, ctx.Repository).LastCommitAsync(Token).ConfigureAwait(true);
        if (target is null)
        {
            await _dialogs.ShowMessageAsync(title, BlockText(SyncBlock.NoCommit)).ConfigureAwait(true);
            return;
        }
        var branches = new GitBranches(ctx.Runner, ctx.Repository);
        var existing = (await branches.ListAsync(Token).ConfigureAwait(true)).Where(b => !b.IsRemote).Select(b => b.Name).ToList();
        if (await _dialogs.AskNewBranchAsync(existing, target.ShortOid + "  " + target.Subject).ConfigureAwait(true) is not { } answer) return;
        var name = answer.Name.Trim();
        if (await branches.CheckNameAsync(name, Token).ConfigureAwait(true) is var problem && problem != BranchNameProblem.None)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Branch_Name" + problem)).ConfigureAwait(true);
            return;
        }
        var made = await branches.CreateAsync(name, target.Oid, Token).ConfigureAwait(true);
        if (!made.Succeeded)
        {
            await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), made.Message.Trim())).ConfigureAwait(true);
            return;
        }
        SetLastMessage(string.Format(Tr.Get("Git_Done_BranchCreatedFmt"), name));
        if (!answer.SwitchNow) return;
        var created = (await branches.ListAsync(Token).ConfigureAwait(true)).FirstOrDefault(b => !b.IsRemote && b.Name == name);
        if (created is not null) await SwitchCoreAsync(ctx, created).ConfigureAwait(true);
    });

    public Task DeleteBranchAsync(BranchInfo branch) => RunCoreAsync(GitOperationNames.DeleteBranch, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Branch_DeleteTitle");
        if (branch.IsRemote)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Branch_DeleteRemote")).ConfigureAwait(true);
            return;
        }
        if (!await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Branch_DeleteConfirmFmt"), branch.Name), Tr.Get("Git_Branch_Delete")).ConfigureAwait(true))
            return;
        var result = await new GitBranches(ctx.Runner, ctx.Repository).DeleteAsync(branch, Token).ConfigureAwait(true);
        switch (result.Outcome)
        {
            case DeleteBranchOutcome.Done:
                SetLastMessage(string.Format(Tr.Get("Git_Done_BranchDeletedFmt"), branch.Name));
                break;
            case DeleteBranchOutcome.Current:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Branch_DeleteCurrent")).ConfigureAwait(true);
                break;
            case DeleteBranchOutcome.NotMerged:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_Branch_NotMergedFmt"), branch.Name)).ConfigureAwait(true);
                break;
            default:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
                break;
        }
    });
}
