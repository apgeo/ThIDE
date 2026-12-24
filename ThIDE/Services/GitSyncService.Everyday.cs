// The everyday git commands around Sync: put work aside and bring it back (also from Sync, when local
// changes are in the way of a merge), undo or amend the last commit while no remote has it, revert a
// commit, tags (create, push, delete, open the project as it was at one, read-only), "Add to
// .gitignore" (with `rm --cached` for files git already tracks), and the opt-in periodic fetch with a
// notice when teammates' commits came in. The commands are Therion.Vcs's GitStash, GitHistory,
// GitTags and GitIgnoreEditor; here they get the user (IGitDialogs), the editors and the project.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Vcs;
using Therion.Workspace.Editing;
using ThIDE.Resources;

namespace ThIDE.Services;

public sealed partial class GitSyncService
{
    // ---- put work aside -----------------------------------------------------------------------

    public Task PutWorkAsideAsync() => RunCoreAsync(GitOperationNames.PutWorkAside, quiet: false, async ctx =>
    {
        // Unsaved edits are part of the work: they go aside with the rest.
        if (!await new Interaction(this).SaveAllAsync(Token).ConfigureAwait(true)) return;
        var message = await _dialogs.AskStashMessageAsync(DefaultStashMessage()).ConfigureAwait(true);
        if (message is null) return;
        SetStageText(Tr.Get("Git_Stage_Stashing"));
        var result = await new GitStash(ctx.Runner, ctx.Repository).SaveAsync(message, Token).ConfigureAwait(true);
        await HandleStashAsync(result, Tr.Get("Git_Done_Stashed")).ConfigureAwait(true);
    });

    public Task ShowWorkAsideAsync() => RunCoreAsync(GitOperationNames.WorkPutAside, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Stash_ListTitle");
        var stash = new GitStash(ctx.Runner, ctx.Repository);
        var entries = await stash.ListAsync(Token).ConfigureAwait(true);
        if (entries.Count == 0)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Stash_None")).ConfigureAwait(true);
            return;
        }
        if (await _dialogs.ChooseStashAsync(entries).ConfigureAwait(true) is not { } choice) return;
        StashResult result;
        string done;
        if (choice.Action == StashAction.Drop)
        {
            if (!await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Stash_DropConfirmFmt"), choice.Entry.Message), Tr.Get("Git_Stash_Drop"))
                    .ConfigureAwait(true))
                return;
            result = await stash.DropAsync(choice.Entry, Token).ConfigureAwait(true);
            done = Tr.Get("Git_Done_StashDropped");
        }
        else
        {
            if (!await new Interaction(this).SaveAllAsync(Token).ConfigureAwait(true)) return;
            SetStageText(Tr.Get("Git_Stage_Restoring"));
            var remove = choice.Action == StashAction.Restore;
            result = await stash.ApplyAsync(choice.Entry, remove, Token).ConfigureAwait(true);
            done = Tr.Get(remove ? "Git_Done_StashRestored" : "Git_Done_StashApplied");
        }
        await HandleStashAsync(result, done).ConfigureAwait(true);
    });

    private static string DefaultStashMessage() =>
        string.Format(Tr.Get("Git_Stash_DefaultFmt"), DateTime.Now.ToString("g", CultureInfo.CurrentCulture));

    private async Task HandleStashAsync(StashResult result, string doneText)
    {
        var title = Tr.Get("Git_Stash_Title");
        if (result.ChangedPaths.Count > 0)
        {
            await ReloadOpenAsync(result.ChangedPaths, includingUnsaved: false).ConfigureAwait(true);
            await ReindexAsync().ConfigureAwait(true);
        }
        switch (result.Outcome)
        {
            case StashOutcome.Done:
                SetLastMessage(doneText);
                break;
            case StashOutcome.NothingToSave:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Stash_NothingToSave")).ConfigureAwait(true);
                break;
            case StashOutcome.Blocked:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Stash_Blocked")).ConfigureAwait(true);
                break;
            case StashOutcome.Gone:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Stash_Gone")).ConfigureAwait(true);
                break;
            case StashOutcome.Conflicts:
                // The Merge Conflicts view shows itself for the files in conflict.
                SetLastMessage(Tr.Get("Git_Stash_ConflictsShort"));
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_Stash_ConflictsFmt"), FileList(result.Files))).ConfigureAwait(true);
                break;
            case StashOutcome.Failed:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>
    /// Sync or Pull stopped because a merge would overwrite uncommitted files, and the user chose to
    /// put them aside: everything goes aside, the step runs again, and once it is done the work can
    /// come back.
    /// </summary>
    private async Task PutAsideAndContinueAsync(GitOp op, EngineContext ctx, bool quiet)
    {
        var stash = new GitStash(ctx.Runner, ctx.Repository);
        SetStageText(Tr.Get("Git_Stage_Stashing"));
        var saved = await stash.SaveAsync(Tr.Get("Git_Stash_BeforeSync"), Token).ConfigureAwait(true);
        if (saved.Outcome != StashOutcome.Done)
        {
            await HandleStashAsync(saved, "").ConfigureAwait(true);
            return;
        }
        if (saved.ChangedPaths.Count > 0) await ReloadOpenAsync(saved.ChangedPaths, includingUnsaved: false).ConfigureAwait(true);
        var entry = (await stash.ListAsync(Token).ConfigureAwait(true)).FirstOrDefault();

        var again = await RepeatMergeAsync(op, ctx).ConfigureAwait(true);
        await HandleAsync(op, ctx, again, quiet, retried: true).ConfigureAwait(true);
        if (entry is null) return;
        await OfferBringBackAsync(stash, entry, again.Outcome == SyncOutcome.Done).ConfigureAwait(true);
    }

    /// <summary>After a step that needed the work put aside: offer to bring it back (only when the step
    /// went through); otherwise say where it is.</summary>
    private async Task OfferBringBackAsync(GitStash stash, StashEntry entry, bool stepDone)
    {
        if (!stepDone
            || !await _dialogs.ConfirmAsync(Tr.Get("Git_Stash_Title"), Tr.Get("Git_Stash_BringBackNow"), Tr.Get("Git_Stash_Restore")).ConfigureAwait(true))
        {
            SetLastMessage(Tr.Get("Git_Stash_KeptAside"));
            return;
        }
        SetStageText(Tr.Get("Git_Stage_Restoring"));
        var back = await stash.ApplyAsync(entry, removeAfter: true, Token).ConfigureAwait(true);
        await HandleStashAsync(back, Tr.Get("Git_Done_StashRestored")).ConfigureAwait(true);
    }

    // ---- undo and amend the last commit ---------------------------------------------------------

    public Task UndoLastCommitAsync() => RunCoreAsync(GitOperationNames.UndoLastCommit, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Undo_Title");
        var history = new GitHistory(ctx.Runner, ctx.Repository);
        var (block, last) = await history.CheckLastCommitAsync(Token).ConfigureAwait(true);
        if (block != LastCommitBlock.None)
        {
            await _dialogs.ShowMessageAsync(title, LastCommitBlockText(block)).ConfigureAwait(true);
            return;
        }
        if (!await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Undo_ConfirmFmt"), last!.Subject), Tr.Get("Git_Undo")).ConfigureAwait(true)) return;
        var result = await history.UndoLastCommitAsync(last.Oid, Token).ConfigureAwait(true);
        if (await ReportLastCommitAsync(title, result).ConfigureAwait(true))
            SetLastMessage(string.Format(Tr.Get("Git_Done_UndoneFmt"), last.Subject));
    });

    public Task AmendLastCommitAsync() => RunCoreAsync(GitOperationNames.AmendLastCommit, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Amend_Title");
        var history = new GitHistory(ctx.Runner, ctx.Repository);
        var (block, last) = await history.CheckLastCommitAsync(Token).ConfigureAwait(true);
        if (block != LastCommitBlock.None)
        {
            await _dialogs.ShowMessageAsync(title, LastCommitBlockText(block)).ConfigureAwait(true);
            return;
        }
        if (await ctx.Engine.EnsureIdentityAsync(Token).ConfigureAwait(true) is { } stop)
        {
            await HandleAsync(GitOp.Commit, ctx, stop, quiet: false).ConfigureAwait(true);
            return;
        }
        if (!await new Interaction(this).SaveAllAsync(Token).ConfigureAwait(true)) return;
        var status = await ctx.Ops.StatusAsync(Token).ConfigureAwait(true);
        var changes = GitChangeGroups.Split(status, ctx.Repository.TopLevel, ctx.Root).InProject;
        // Nothing ticked: amending is often only about the message.
        var sheet = new CommitSheet(ctx.Engine.Candidates(changes), await history.MessageAsync(last!.Oid, Token).ConfigureAwait(true),
            new HashSet<string>(StringComparer.Ordinal))
        {
            IsAmend = true,
            UsesLfs = GitLfs.UsesLfs(ctx.Repository.TopLevel),
        };
        if (await _dialogs.ShowCommitSheetAsync(new ViewModels.CommitSheetViewModel(sheet)).ConfigureAwait(true) is not { } answer || string.IsNullOrWhiteSpace(answer.Message)) return;
        SetStage(SyncStage.Committing);
        var result = await history.AmendAsync(answer.Files, answer.Message, last.Oid, Token).ConfigureAwait(true);
        if (await ReportLastCommitAsync(title, result).ConfigureAwait(true)) SetLastMessage(Tr.Get("Git_Done_Amended"));
    });

    /// <summary>Shows why undo or amend did not happen; true when it did.</summary>
    private async Task<bool> ReportLastCommitAsync(string title, LastCommitResult result)
    {
        if (result.Block != LastCommitBlock.None)
        {
            await _dialogs.ShowMessageAsync(title, LastCommitBlockText(result.Block)).ConfigureAwait(true);
            return false;
        }
        if (result.Run.Succeeded) return true;
        await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Run.Message.Trim())).ConfigureAwait(true);
        return false;
    }

    internal static string LastCommitBlockText(LastCommitBlock block) => Tr.Get("Git_LastCommit_" + block);

    // ---- revert ------------------------------------------------------------------------------

    public Task RevertCommitAsync(CommitInfo pick) => RunCoreAsync(GitOperationNames.RevertCommit, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Revert_Title");
        var history = new GitHistory(ctx.Runner, ctx.Repository);
        if (pick.IsMerge)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Revert_Merge")).ConfigureAwait(true);
            return;
        }
        if (await ctx.Engine.EnsureIdentityAsync(Token).ConfigureAwait(true) is { } stop)
        {
            await HandleAsync(GitOp.Commit, ctx, stop, quiet: false).ConfigureAwait(true);
            return;
        }
        if (!await new Interaction(this).SaveAllAsync(Token).ConfigureAwait(true)) return;

        SetStageText(Tr.Get("Git_Stage_Reverting"));
        var result = await history.RevertAsync(pick.Oid, Token).ConfigureAwait(true);
        GitStash? stash = null;
        StashEntry? aside = null;
        if (result.Outcome == RevertOutcome.LocalChanges)
        {
            // Changed files would be mixed into the revert: put them aside first, if the user agrees.
            if (!await _dialogs.ConfirmAsync(title, Tr.Get("Git_Revert_LocalChanges"), Tr.Get("Git_Stash_PutAside")).ConfigureAwait(true)) return;
            stash = new GitStash(ctx.Runner, ctx.Repository);
            var saved = await stash.SaveAsync(string.Format(Tr.Get("Git_Stash_BeforeRevertFmt"), pick.ShortOid), Token).ConfigureAwait(true);
            if (saved.Outcome != StashOutcome.Done)
            {
                await HandleStashAsync(saved, "").ConfigureAwait(true);
                return;
            }
            if (saved.ChangedPaths.Count > 0) await ReloadOpenAsync(saved.ChangedPaths, includingUnsaved: false).ConfigureAwait(true);
            aside = (await stash.ListAsync(Token).ConfigureAwait(true)).FirstOrDefault();
            SetStageText(Tr.Get("Git_Stage_Reverting"));
            result = await history.RevertAsync(pick.Oid, Token).ConfigureAwait(true);
        }

        if (result.ChangedPaths.Count > 0)
        {
            await ReloadOpenAsync(result.ChangedPaths, includingUnsaved: false).ConfigureAwait(true);
            await ReindexAsync().ConfigureAwait(true);
        }
        switch (result.Outcome)
        {
            case RevertOutcome.Done:
                SetLastMessage(string.Format(Tr.Get("Git_Done_RevertedFmt"), pick.Subject));
                break;
            case RevertOutcome.Conflicts:
                // Resolved in Merge Conflicts (it shows itself), then Finish Revert or Abort Revert.
                SetLastMessage(Tr.Get("Git_Revert_ConflictsLeft"));
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_Revert_ConflictsFmt"), FileList(result.Files))).ConfigureAwait(true);
                break;
            case RevertOutcome.Failed:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
                break;
            default:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Revert_" + result.Outcome)).ConfigureAwait(true);
                break;
        }
        if (stash is not null && aside is not null)
            await OfferBringBackAsync(stash, aside, result.Outcome == RevertOutcome.Done).ConfigureAwait(true);
    });

    // ---- tags ----------------------------------------------------------------------------------

    public event EventHandler<PastVersionChoice>? PastBuildRequested;

    public Task ShowTagsAsync() => RunCoreAsync(GitOperationNames.Tags, quiet: false, async ctx =>
    {
        var tags = new GitTags(ctx.Runner, ctx.Repository);
        var list = await tags.ListAsync(Token).ConfigureAwait(true);
        if (await _dialogs.ChooseTagAsync(list).ConfigureAwait(true) is not { } choice) return;
        switch (choice.Action)
        {
            case TagAction.Create:
                await CreateTagCoreAsync(ctx, tags).ConfigureAwait(true);
                break;
            case TagAction.PushAll:
                await PushTagsCoreAsync(ctx, tags, null).ConfigureAwait(true);
                break;
            case TagAction.Push when choice.Tag is { } tag:
                await PushTagsCoreAsync(ctx, tags, [tag.Name]).ConfigureAwait(true);
                break;
            case TagAction.Delete when choice.Tag is { } tag:
                var title = Tr.Get("Git_Tag_DeleteTitle");
                if (!await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Tag_DeleteConfirmFmt"), tag.Name), Tr.Get("Git_Tag_Delete")).ConfigureAwait(true))
                    return;
                var deleted = await tags.DeleteAsync(tag.Name, Token).ConfigureAwait(true);
                if (deleted.Succeeded) SetLastMessage(string.Format(Tr.Get("Git_Done_TagDeletedFmt"), tag.Name));
                else await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), deleted.Message.Trim())).ConfigureAwait(true);
                break;
            case TagAction.OpenReadOnly when choice.Tag is { } tag:
                await OpenAtTagCoreAsync(ctx, tags, tag).ConfigureAwait(true);
                break;
            case TagAction.BuildAsItWas when choice.Tag is { } tag:
                // Runs on its own: this git operation ends now.
                PastBuildRequested?.Invoke(this, new PastVersionChoice("refs/tags/" + tag.Name, tag.Name, tag.Subject, true));
                break;
        }
    });

    public Task CreateTagAsync() => RunCoreAsync(GitOperationNames.CreateTag, quiet: false, ctx => CreateTagCoreAsync(ctx, new GitTags(ctx.Runner, ctx.Repository)));

    public Task CreateTagAtAsync(CommitInfo commit) =>
        RunCoreAsync(GitOperationNames.CreateTag, quiet: false, ctx => CreateTagCoreAsync(ctx, new GitTags(ctx.Runner, ctx.Repository), commit));

    /// <summary>A new tag on <paramref name="target"/>, or on the last commit.</summary>
    private async Task CreateTagCoreAsync(EngineContext ctx, GitTags tags, CommitInfo? target = null)
    {
        var title = Tr.Get("Git_Tag_CreateTitle");
        var last = target ?? await new GitHistory(ctx.Runner, ctx.Repository).LastCommitAsync(Token).ConfigureAwait(true);
        if (last is null)
        {
            await _dialogs.ShowMessageAsync(title, BlockText(SyncBlock.NoCommit)).ConfigureAwait(true);
            return;
        }
        var existing = (await tags.ListAsync(Token).ConfigureAwait(true)).Select(t => t.Name).ToList();
        if (await _dialogs.AskCreateTagAsync(existing, last.ShortOid + "  " + last.Subject).ConfigureAwait(true) is not { } answer) return;
        if (await tags.CheckNameAsync(answer.Name, Token).ConfigureAwait(true) is { } problem)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Tag_Name" + problem)).ConfigureAwait(true);
            return;
        }
        // An annotated tag records who made it, like a commit.
        if (await ctx.Engine.EnsureIdentityAsync(Token).ConfigureAwait(true) is { } stop)
        {
            await HandleAsync(GitOp.Commit, ctx, stop, quiet: false).ConfigureAwait(true);
            return;
        }
        var made = await tags.CreateAsync(answer.Name, answer.Message, last.Oid, Token).ConfigureAwait(true);
        if (made.Succeeded) SetLastMessage(string.Format(Tr.Get("Git_Done_TagCreatedFmt"), answer.Name.Trim()));
        else await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), made.Message.Trim())).ConfigureAwait(true);
    }

    /// <summary>Pushes tags (the ones named, or all) to the upstream's remote (else origin, or the only remote).</summary>
    private async Task PushTagsCoreAsync(EngineContext ctx, GitTags tags, IReadOnlyList<string>? names)
    {
        var title = Tr.Get("Git_Tag_PushTitle");
        var remote = (await ctx.Ops.UpstreamAsync(Token).ConfigureAwait(true))?.Remote;
        if (remote is null or ".")
        {
            var remotes = await ctx.Ops.RemotesAsync(Token).ConfigureAwait(true);
            remote = remotes.Contains("origin") ? "origin" : remotes.Count == 1 ? remotes[0] : null;
        }
        if (remote is null)
        {
            await _dialogs.ShowMessageAsync(title, BlockText(SyncBlock.NoRemote)).ConfigureAwait(true);
            return;
        }
        // Tags can carry commits the remote does not have yet: the same check as before any first push,
        // and the coordinates guard over what those commits would publish.
        var url = await ctx.Ops.RemoteUrlAsync(remote, Token).ConfigureAwait(true);
        if (await ctx.Engine.CheckRemoteBeforePushAsync(url, Token).ConfigureAwait(true) is not null)
            return;
        var pushed = names is null ? await tags.ListAsync(Token).ConfigureAwait(true)
            : (await tags.ListAsync(Token).ConfigureAwait(true)).Where(t => names.Contains(t.Name, StringComparer.Ordinal)).ToList();
        if (!await GuardTagPushAsync(ctx, remote, url, pushed, Token).ConfigureAwait(true))
            return;
        SetStage(SyncStage.Pushing);
        var push = await tags.PushAsync(remote, names, new SyncProgressAdapter(SetProgress), Token).ConfigureAwait(true);
        switch (push.Kind)
        {
            case PushKind.Pushed:
                SetOffline(false, "");
                SetLastMessage(string.Format(Tr.Get("Git_Done_TagsPushedFmt"), remote));
                break;
            case PushKind.Rejected:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Tag_PushRejected") + "\n\n" + push.Run.Message.Trim()).ConfigureAwait(true);
                break;
            default:
                if (push.Run.Cancelled) break;
                if (push.Run.SignInCancelled) { SetLastMessage(Tr.Get("Git_SignInCancelled")); break; }
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), push.Run.Message.Trim())).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>
    /// Writes the project as it was at <paramref name="tag"/> into a read-only folder of ThIDE's own and
    /// opens it; a notice offers the way back. The copy is removed when ThIDE leaves it.
    /// </summary>
    private async Task OpenAtTagCoreAsync(EngineContext ctx, GitTags tags, TagInfo tag)
    {
        var title = Tr.Get("Git_Tag_OpenTitle");
        var project = Path.GetFileName(Path.TrimEndingDirectorySeparator(ctx.Root));
        var folder = ReadOnlySnapshot.NewFolder(project, tag.Name);
        SetStageText(Tr.Get("Git_Stage_Exporting"));
        GitResult result;
        try { result = await tags.ExportAsync(tag.Name, folder, Token).ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReadOnlySnapshot.Remove(folder);
            await _dialogs.ShowMessageAsync(title, ex.Message).ConfigureAwait(true);
            return;
        }
        if (!result.Succeeded)
        {
            ReadOnlySnapshot.Remove(folder);
            if (!result.Cancelled) await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
            return;
        }
        // The opened folder's place in the repository, inside the copy.
        var rel = GitStatusIndex.RelativePath(ctx.Repository.TopLevel, ctx.Root);
        var open = string.IsNullOrEmpty(rel) ? folder : Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(open)) open = folder;
        var back = ctx.Root;
        if (_documents is { } docs) await _onUi(() => docs.OpenFolderAsync(open)).ConfigureAwait(true);
        var text = string.Format(Tr.Get("Git_Tag_OpenedFmt"), tag.Name, back);
        SetLastMessage(text);
        _notifications?.Info(title, text, Tr.Get("Git_Tag_BackToProject"), () =>
        {
            if (_documents is { } d) _ = d.OpenFolderAsync(back);
        });
    }

    /// <summary>ThIDE left a read-only copy: remove it, unless an editor still shows one of its files
    /// (then it goes at a later start).</summary>
    private void LeaveSnapshot(string root)
    {
        if (!ReadOnlySnapshot.IsSnapshot(root)) return;
        _ = _onUi(() =>
        {
            var inUse = _documents?.Documents.Any(d => !string.IsNullOrEmpty(d.FilePath) && ReadOnlySnapshot.IsSnapshot(d.FilePath)
                && GitStatusIndex.RelativePath(root, d.FilePath) is not null) ?? false;
            if (!inUse) ReadOnlySnapshot.Remove(root);
            return Task.CompletedTask;
        });
    }

    // ---- .gitignore ----------------------------------------------------------------------------

    public async Task AddToGitIgnoreAsync(string fullPath, IgnoreKind kind)
    {
        var title = Tr.Get("Git_Ignore_Title");
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo || snap.Root is not { } root)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_NotReady")).ConfigureAwait(true);
            return;
        }
        var full = Path.GetFullPath(fullPath);
        // The opened folder's .gitignore for its own files; the repository's for files elsewhere in it.
        var inProject = GitStatusIndex.RelativePath(root, full);
        var fromTop = string.IsNullOrEmpty(inProject);
        var ignoreFolder = fromTop ? repo.TopLevel : root;
        var rel = fromTop ? GitStatusIndex.RelativePath(repo.TopLevel, full) : inProject;
        if (string.IsNullOrEmpty(rel))
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Ignore_Outside")).ConfigureAwait(true);
            return;
        }
        if (GitIgnoreEditor.PatternFor(kind, rel) is not { } pattern)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Ignore_NoExtension")).ConfigureAwait(true);
            return;
        }
        var ignoreFile = Path.Combine(ignoreFolder, ".gitignore");
        bool added;
        try
        {
            var existing = File.Exists(ignoreFile) ? await File.ReadAllTextAsync(ignoreFile).ConfigureAwait(true) : null;
            var text = GitIgnoreEditor.Append(existing, pattern, out added);
            if (added)
                using (FileChanges.Track(ignoreFile)) await File.WriteAllTextAsync(ignoreFile, text).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(title, ex.Message).ConfigureAwait(true);
            return;
        }

        await RunCoreAsync(GitOperationNames.AddToGitIgnore, quiet: false, async ctx =>
        {
            var tracked = await GitIgnoreEditor.TrackedAsync(ctx.Runner, ctx.Repository, GitIgnoreEditor.PathspecFor(kind, rel, fromTop), Token)
                .ConfigureAwait(true);
            if (tracked.Count == 0)
            {
                SetLastMessage(string.Format(Tr.Get(added ? "Git_Done_IgnoredFmt" : "Git_Ignore_AlreadyFmt"), pattern));
                return;
            }
            // An ignore rule does not stop git tracking files it already has: offer to take them out.
            if (!await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Ignore_TrackedFmt"), pattern, FileList(tracked)), Tr.Get("Git_Ignore_Untrack"))
                    .ConfigureAwait(true))
            {
                SetLastMessage(string.Format(Tr.Get("Git_Ignore_KeptTrackedFmt"), pattern));
                return;
            }
            var untracked = await GitIgnoreEditor.UntrackAsync(ctx.Runner, ctx.Repository, tracked, Token).ConfigureAwait(true);
            if (untracked.Succeeded) SetLastMessage(Tr.Plural("Git_Done_Untracked", tracked.Count, pattern));
            else await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), untracked.Message.Trim())).ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    /// <summary>A list of repository paths for a message: up to 12, then how many more.</summary>
    internal static string FileList(IReadOnlyList<string> files)
    {
        var shown = files.Take(12).Select(f => "  • " + f);
        var text = string.Join("\n", shown);
        return files.Count > 12 ? text + "\n" + Tr.Plural("Git_AndMore", files.Count - 12) : text;
    }

    // ---- periodic fetch -------------------------------------------------------------------------

    private Timer? _periodic;
    private int _periodicMinutes;
    private string? _notifiedUpstream;

    private void StartPeriodicFetch()
    {
        _settings.Changed += (_, _) => ConfigurePeriodicFetch();
        ConfigurePeriodicFetch();
    }

    /// <summary>The periodic fetch follows its setting: off, or every N minutes (1 to 1440).</summary>
    private void ConfigurePeriodicFetch()
    {
        var s = _settings.Current;
        var minutes = Math.Clamp(s.GitPeriodicFetchMinutes, 1, 24 * 60);
        lock (_gate)
        {
            if (!s.GitPeriodicFetch)
            {
                _periodic?.Dispose();
                _periodic = null;
                _periodicMinutes = 0;
                return;
            }
            if (_periodic is not null && _periodicMinutes == minutes) return;
            _periodic?.Dispose();
            _periodicMinutes = minutes;
            var every = TimeSpan.FromMinutes(minutes);
            _periodic = new Timer(_ => _ = PeriodicFetchOnceAsync(), null, every, every);
        }
    }

    /// <summary>
    /// One periodic fetch: quiet (no sign-in question, no error window; "offline" or "needs sign-in"
    /// show in the status bar as after the fetch on open), and a notice when commits came in on the
    /// upstream branch that were not announced yet. Returns how many were announced.
    /// </summary>
    internal async Task<int> PeriodicFetchOnceAsync()
    {
        if (!_settings.Current.GitPeriodicFetch || IsBusy) return 0;
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Status.Branch.Upstream is null || snap.Status.Branch.UpstreamGone) return 0;
        var announced = 0;
        await RunCoreAsync(GitOperationNames.PeriodicFetch, quiet: true, async ctx =>
        {
            var news = await new GitHistory(ctx.Runner, ctx.Repository).FetchAndCountAsync(ctx.Ops, Token).ConfigureAwait(true);
            if (!news.Run.Succeeded)
            {
                if (news.Run.Cancelled) return;
                if (news.Run.SignInNeeded) SignInNeeded = true;
                else SetOffline(true, news.Run.Message);
                Changed();
                return;
            }
            SetOffline(false, "");
            SignInNeeded = false;
            Changed();
            if (news.NewCommits <= 0 || news.UpstreamOid == _notifiedUpstream) return;
            _notifiedUpstream = news.UpstreamOid;
            announced = news.NewCommits;
            _notifications?.Info(Tr.Get("Git_Title"), Tr.Plural("Git_Fetch_NewCommits", announced), Tr.Get("Git_Sync"), () => _ = SyncAsync());
        }).ConfigureAwait(true);
        return announced;
    }
}
