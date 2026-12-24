// The names of the operations the Git log panel groups git commands under. Each has its name in the
// interface language under "GitLog_Op_<name>" in Strings.resx and Strings.ro.resx (a test checks that
// every one does, and that every operation ThIDE starts uses one of these).

namespace ThIDE.Services;

public static class GitOperationNames
{
    // The engine's steps.
    public const string Sync = nameof(Sync);
    public const string Commit = nameof(Commit);
    public const string Fetch = nameof(Fetch);
    public const string FetchOnOpen = nameof(FetchOnOpen);
    public const string PeriodicFetch = nameof(PeriodicFetch);
    public const string Pull = nameof(Pull);
    public const string Push = nameof(Push);
    public const string Publish = nameof(Publish);
    public const string Discard = nameof(Discard);
    public const string Abort = nameof(Abort);
    public const string AbortRevert = nameof(AbortRevert);

    // Conflicts.
    public const string KeepMine = nameof(KeepMine);
    public const string TakeTheirs = nameof(TakeTheirs);
    public const string MarkResolved = nameof(MarkResolved);
    public const string CombineAdditions = nameof(CombineAdditions);
    public const string FinishMerge = nameof(FinishMerge);
    public const string FinishRevert = nameof(FinishRevert);
    public const string CompareVersions = nameof(CompareVersions);

    // Branches, work put aside, tags, commits.
    public const string SwitchBranch = nameof(SwitchBranch);
    public const string CreateBranch = nameof(CreateBranch);
    public const string DeleteBranch = nameof(DeleteBranch);
    public const string PutWorkAside = nameof(PutWorkAside);
    public const string WorkPutAside = nameof(WorkPutAside);
    public const string Tags = nameof(Tags);
    public const string CreateTag = nameof(CreateTag);
    public const string UndoLastCommit = nameof(UndoLastCommit);
    public const string AmendLastCommit = nameof(AmendLastCommit);
    public const string RevertCommit = nameof(RevertCommit);
    public const string AddToGitIgnore = nameof(AddToGitIgnore);

    // Exchanging work without a server.
    public const string ExportBundle = nameof(ExportBundle);
    public const string ImportBundle = nameof(ImportBundle);
    public const string RawImport = nameof(RawImport);

    // Setting up.
    public const string Clone = nameof(Clone);
    public const string PutUnderGit = nameof(PutUnderGit);
    public const string AddRemote = nameof(AddRemote);
    public const string Settings = nameof(Settings);

    // Looking at changes.
    public const string WhatChanged = nameof(WhatChanged);
    public const string HighlightChanges = nameof(HighlightChanges);
    public const string ExternalCompare = nameof(ExternalCompare);
    public const string PastBuild = nameof(PastBuild);
}
