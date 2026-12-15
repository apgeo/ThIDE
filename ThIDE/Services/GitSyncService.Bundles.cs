// Work carried in files, and received files kept as they arrived:
//  - Export new work to a file: the commits the other laptop lacks (since the last file exchanged with
//    it, the upstream, a commit or tag, or the whole history) in one bundle file named after the
//    project, the branch and the date. No remote is needed.
//  - Import work from a file: the file is checked first (a bundle, built on commits this project has,
//    accepted by git), then its branch is fetched beside the project's own refs and merged like Sync's
//    merge: files in the way, conflicts (the Merge Conflicts view), reload and reindex, the .thide
//    automation trusted again, "what changed".
//  - Raw imports: in a git project (and unless the project turned it off in its project.json), a
//    received survey file is committed as it arrived before an import edits the survey files; with
//    other changes staged, or for an ignored file, it is skipped with a notice. A file from outside the
//    repository is left where it is, unless the project asks for a copy in its incoming folder first
//    (that copy is then committed).
// The git work is Therion.Vcs's GitBundles, SyncEngine.MergeRevisionAsync and GitRawImport.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Therion.Vcs;
using Therion.Workspace.History;
using Therion.Workspace.Incoming;
using ThIDE.Resources;

namespace ThIDE.Services;

/// <summary>What the export question offers for a branch.</summary>
/// <param name="LastExchange">The last exchange, as shown ("sent up to abc1234"); null when none.</param>
/// <param name="Tags">Tag names to offer as a starting point.</param>
public sealed record BundleExportQuestion(string Branch, string? LastExchange, bool HasUpstream, IReadOnlyList<string> Tags);

/// <param name="Revision">The commit or tag for <see cref="BundleBasis.Revision"/>.</param>
public sealed record BundleExportAnswer(BundleBasis Basis, string? Revision = null);

public sealed partial class GitSyncService
{
    /// <summary>What an import merges (the received branch), for a merge repeated after files in its way were dealt with.</summary>
    private string? _importRevision;

    // ---- export ----------------------------------------------------------------------------------

    public Task ExportBundleAsync() => RunCoreAsync(GitOperationNames.ExportBundle, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Title_ExportBundle");
        var status = await ctx.Ops.StatusAsync(Token).ConfigureAwait(true);
        if (status.Branch.IsInitial || status.Branch.Head is not { } branch)
        {
            await _dialogs.ShowMessageAsync(title, BlockText(status.Branch.IsInitial ? SyncBlock.NoCommit : SyncBlock.Detached)).ConfigureAwait(true);
            return;
        }
        var bundles = new GitBundles(ctx.Runner, ctx.Repository);
        var info = await bundles.ExchangeInfoAsync(branch, Token).ConfigureAwait(true);
        var tags = (await new GitTags(ctx.Runner, ctx.Repository).ListAsync(Token).ConfigureAwait(true)).Select(t => t.Name).ToList();
        var answer = await _dialogs.AskBundleExportAsync(new BundleExportQuestion(branch, ExchangeText(info), info.HasUpstream, tags)).ConfigureAwait(true);
        if (answer is null) return;

        var project = Path.GetFileName(ctx.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var file = await _dialogs.PickBundleToSaveAsync(GitBundles.SuggestedFileName(project, branch, DateTime.Now)).ConfigureAwait(true);
        if (string.IsNullOrEmpty(file)) return;

        SetStageText(Tr.Get("Git_Stage_WritingBundle"));
        var result = await bundles.ExportAsync(branch, answer.Basis, answer.Revision, file, Token).ConfigureAwait(true);
        switch (result.Outcome)
        {
            case BundleExportOutcome.Written:
                SetLastMessage(Tr.Plural("Git_Done_BundleWritten", result.Commits));
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_Bundle_WrittenFmt"), Tr.Plural("Git_Bundle_Commits", result.Commits), file))
                    .ConfigureAwait(true);
                break;
            case BundleExportOutcome.Failed:
                await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
                break;
            default:
                await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Bundle_" + result.Outcome)).ConfigureAwait(true);
                break;
        }
    });

    private static string? ExchangeText(BundleExchangeInfo info)
    {
        static string Short(string oid) => oid.Length > 7 ? oid[..7] : oid;
        var parts = new List<string>();
        if (info.LastSent is { } sent) parts.Add(string.Format(Tr.Get("Git_Bundle_LastSentFmt"), Short(sent)));
        if (info.LastReceived is { } received) parts.Add(string.Format(Tr.Get("Git_Bundle_LastReceivedFmt"), Short(received)));
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    // ---- import ----------------------------------------------------------------------------------

    public Task ImportBundleAsync() => RunCoreAsync(GitOperationNames.ImportBundle, quiet: false, async ctx =>
    {
        var title = Tr.Get("Git_Title_ImportBundle");
        var status = await ctx.Ops.StatusAsync(Token).ConfigureAwait(true);
        var block = SyncEngine.BlockOf(status, needUpstream: false);
        if (block != SyncBlock.None || status.Branch.Head is not { } branch)
        {
            await _dialogs.ShowMessageAsync(title, BlockText(block == SyncBlock.None ? SyncBlock.Detached : block)).ConfigureAwait(true);
            return;
        }
        var file = await _dialogs.PickBundleToOpenAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(file)) return;

        var bundles = new GitBundles(ctx.Runner, ctx.Repository);
        SetStageText(Tr.Get("Git_Stage_CheckingBundle"));
        var check = await bundles.CheckAsync(file, branch, Token).ConfigureAwait(true);
        if (check.Outcome != BundleCheckOutcome.Ok)
        {
            await _dialogs.ShowMessageAsync(title, CheckText(check, branch)).ConfigureAwait(true);
            return;
        }
        SetStageText(Tr.Get("Git_Stage_ReadingBundle"));
        var fetched = await bundles.FetchAsync(file, check.Head!, branch, Token).ConfigureAwait(true);
        if (!fetched.Succeeded)
        {
            await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), fetched.Message.Trim())).ConfigureAwait(true);
            return;
        }
        _importRevision = GitBundles.ReceivedRef(branch);
        var result = await ctx.Engine.MergeRevisionAsync(_importRevision, Token).ConfigureAwait(true);
        await HandleAsync(GitOp.ImportBundle, ctx, result, quiet: false).ConfigureAwait(true);
    });

    /// <summary>Why a file cannot be brought in, in the user's words.</summary>
    internal static string CheckText(BundleCheck check, string branch) => check.Outcome switch
    {
        BundleCheckOutcome.MissingPrerequisites => string.Format(Tr.Get("Git_Bundle_MissingFmt"),
            string.Join("\n", (check.Missing ?? []).Select(m => "  " + m.ShortOid + "  " + m.Comment))),
        BundleCheckOutcome.Invalid => string.Format(Tr.Get("Git_Bundle_InvalidFmt"), check.Message.Trim()),
        BundleCheckOutcome.WhichBranch => string.Format(Tr.Get("Git_Bundle_WhichBranchFmt"), branch,
            string.Join(", ", (check.Header?.Refs ?? []).Where(r => r.IsBranch).Select(r => r.ShortName))),
        _ => Tr.Get("Git_Bundle_" + check.Outcome),
    };

    // ---- raw imports -----------------------------------------------------------------------------

    public async Task CommitRawImportAsync(IReadOnlyList<string> fullPaths)
    {
        if (fullPaths.Count == 0) return;
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Root is not { } root) return;   // not a git project
        var location = _settings.Current.ProjectConfigLocation;
        if (!ProjectGitRules.CommitRawImports(root, location)) return;
        var title = Tr.Get("Git_Raw_Title");
        var names = fullPaths.Select(p => Path.GetFileName(p)).ToList();
        if (IsBusy)
        {
            _notifications?.Warning(title, string.Format(Tr.Get("Git_Raw_BusyFmt"), string.Join(", ", names)));
            return;
        }
        // A file from outside the repository cannot be committed where it is: the project may ask for a
        // copy in its incoming folder first (by default it is left alone, as git cannot keep it).
        List<string>? copied = null;
        if (snap.Repository is { } outsideRepo && ProjectGitRules.CopyOutsideImports(root, location)
            && fullPaths.Any(p => GitStatusIndex.RelativePath(outsideRepo.TopLevel, Path.GetFullPath(p)) is null))
        {
            if (ProjectGitRules.IncomingFolder(root, location) is not { } folder) return;
            var paths = new List<string>();
            copied = [];
            foreach (var p in fullPaths)
            {
                if (GitStatusIndex.RelativePath(outsideRepo.TopLevel, Path.GetFullPath(p)) is not null) { paths.Add(p); continue; }
                try
                {
                    var copy = CopyInto(folder, p);
                    _incoming?.Acknowledge(copy);
                    paths.Add(copy);
                    copied.Add(Path.GetRelativePath(root, copy).Replace('\\', '/'));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _notifications?.Warning(title, string.Format(Tr.Get("Git_Raw_CopyFailedFmt"), Path.GetFileName(p), ex.Message));
                    return;
                }
            }
            fullPaths = paths;
            names = paths.Select(p => Path.GetFileName(p)).ToList();
        }
        // Quiet: where git may not run, or git is missing, the import goes on without a commit.
        await RunCoreAsync(GitOperationNames.RawImport, quiet: true, async ctx =>
        {
            if (await ctx.Engine.EnsureIdentityAsync(Token).ConfigureAwait(true) is not null)
            {
                _notifications?.Warning(title, string.Format(Tr.Get("Git_Raw_NoIdentityFmt"), string.Join(", ", names)));
                return;
            }
            var culture = MessageCulture;
            var tool = RawImportTool.Detect(fullPaths[0], RawImportTool.ReadHead(fullPaths[0]));
            var message = CommitMessageRenderer.Render(SurveyCommitMessage.RawImport(names, tool), key => GitSurveyService.MessageText(key, culture), culture);
            SetStageText(Tr.Get("Git_Stage_RawImport"));
            var result = await new GitRawImport(ctx.Runner, ctx.Repository).CommitAsync(fullPaths, message, Token).ConfigureAwait(true);
            var files = string.Join(", ", result.Files ?? names);
            switch (result.Outcome)
            {
                case RawImportOutcome.Committed:
                    var done = copied is { Count: > 0 }
                        ? string.Format(Tr.Get("Git_Raw_CopiedFmt"), string.Join(", ", copied))
                        : string.Format(Tr.Get("Git_Raw_CommittedFmt"), string.Join(", ", names));
                    SetLastMessage(done);
                    _notifications?.Info(title, done);
                    break;
                case RawImportOutcome.StagedChanges:
                    _notifications?.Warning(title, string.Format(Tr.Get("Git_Raw_StagedFmt"), string.Join(", ", names), files));
                    break;
                case RawImportOutcome.Ignored:
                    _notifications?.Warning(title, string.Format(Tr.Get("Git_Raw_IgnoredFmt"), files));
                    break;
                case RawImportOutcome.Blocked:
                    _notifications?.Warning(title, string.Format(Tr.Get("Git_Raw_BlockedFmt"), string.Join(", ", names)));
                    break;
                case RawImportOutcome.Failed:
                    _notifications?.Warning(title, string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim()));
                    break;
                default:
                    _log?.Info($"Raw import of {string.Join(", ", names)}: {result.Outcome}");
                    break;
            }
        }).ConfigureAwait(true);
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="folder"/> under its own name, or reuses a file
    /// of that name with the same bytes; another file of that name is kept and the copy is "name-2.ext".
    /// </summary>
    internal static string CopyInto(string folder, string source)
    {
        Directory.CreateDirectory(folder);
        var bytes = File.ReadAllBytes(source);
        var stem = Path.GetFileNameWithoutExtension(source);
        var ext = Path.GetExtension(source);
        for (int n = 1; ; n++)
        {
            var target = Path.Combine(folder, n == 1 ? stem + ext : stem + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ext);
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return target;
                continue;
            }
            using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                stream.Write(bytes);
            return target;
        }
    }
}
