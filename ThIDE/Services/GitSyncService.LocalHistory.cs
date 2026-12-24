// Before git changes files of the project, local history keeps the files with changes git does not have;
// afterwards it records what changed. Operations that leave the working files alone are left out.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ThIDE.Services;

public sealed partial class GitSyncService
{
    /// <summary>Records what git is about to change in the project's files (null: nothing is recorded).</summary>
    internal ILocalHistoryService? LocalHistory { get; set; }

    private static readonly HashSet<string> LeavesFilesAlone =
    [
        GitOperationNames.Commit, GitOperationNames.Fetch, GitOperationNames.FetchOnOpen, GitOperationNames.PeriodicFetch,
        GitOperationNames.Push, GitOperationNames.Publish, GitOperationNames.MarkResolved, GitOperationNames.CreateTag,
        GitOperationNames.DeleteBranch, GitOperationNames.UndoLastCommit, GitOperationNames.AmendLastCommit,
        GitOperationNames.ExportBundle, GitOperationNames.RawImport, GitOperationNames.AddToGitIgnore,
    ];

    private async Task<IAsyncDisposable> WatchForLocalHistoryAsync(string operation, EngineContext engine)
    {
        if (LocalHistory is not { } history || LeavesFilesAlone.Contains(operation)) return NothingWatched.Instance;
        try
        {
            var changed = _git.Current.Status.Changes
                .Select(e => Path.Combine(engine.Repository.TopLevel, e.Path.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar)))
                .ToList();
            return await history.WatchGitAsync(changed).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Warning("local history: " + ex.Message);
            return NothingWatched.Instance;
        }
    }

    private sealed class NothingWatched : IAsyncDisposable
    {
        public static readonly NothingWatched Instance = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
