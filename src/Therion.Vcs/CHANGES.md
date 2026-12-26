# Therion.Vcs — changes for consumers

## 2026-12 — order of a history

### Additive API
- `HistoryQuery.Order` (`HistoryOrder.ByBranch`, `ByDate`).

### Behaviour changes
- A history is listed by branch by default (each line of work together). Migration: set
  `Order = HistoryOrder.ByDate` for the earlier order.
- `GitRefSnapshot.Tips(false)`, and with it a history of the current branch, includes the commits its
  remote branch has and it does not. Migration: leave out `HistoryMarks.NotPulled` if you do not want them.

## 2026-12 — the files of a revision, written to a folder

### Additive API
- `GitRevisionExport`: `ResolveAsync(revision)`, `FilesAsync(oid)` and `WriteAsync(oid, folder)` write
  the whole repository as it was at a commit, without touching the working copy or the index, and
  without downloading Git LFS files. `RevisionExport.Gaps` names what could not be written: LFS
  pointers, submodules, symbolic links that leave the version. Migration: none.

## 2026-12 — the history graph

### Additive API
- `CommitGraphLayout`: puts commits (`GraphCommit`, newest first, each before its parents) in lanes and
  gives the lines of each row (`GraphRow`, `GraphLine`). Pure and deterministic; `Append` lays out a
  history a page at a time without changing earlier rows.
- `CommitGraphFold`: leaves out the commits a filter hides and links the shown ones to their nearest
  shown ancestors; such a link has `SkipsCommits` set, so it is never taken for a parent link.
- `HistoryGraph`: the commits of the current branch or of every branch and tag (`HistoryQuery`: file or
  folder, author, message text; they combine), as a `HistoryIndex` read a page at a time (`PageAsync`);
  where the branches and tags are (`GitRefSnapshot`, `GitRef`); what is not pushed, not pulled or not on
  the current branch (`HistoryMarks`). `MergeSubject` reads the branch names from a merge's subject.
- `GitRunner.RunWithInputAsync` has an overload that takes `GitRunOptions`. Migration: none.

### Fixed
- `GitLog.ReadAsync` for a file repeated commits on its second and later pages when other commits lay in
  between (git's `--skip` counts every commit with `--follow`). Pages now follow each other. Migration:
  none; a consumer that dropped the repeated commits itself no longer has to.

## 2026-12 — built for .NET 10 as well as .NET 8

### Build change
- The library now builds for `net10.0` and `net8.0` (it was `net8.0` only). A consumer on .NET 10
  gets the `net10.0` build; one on .NET 8 or 9 still gets the `net8.0` build. The public API, the
  type names and the behaviour are the same in both.
- Migration: none in code. A consumer that builds the library from source (a `ProjectReference`)
  compiles the `net10.0` build from now on, and its restore also covers the `net8.0` one. A
  consumer that audits packages sees the graph of the `net10.0` build: packages that .NET 10
  already contains are left out of it.

## 2026-12 — sign-in once per operation, credential helpers, command log, external compare

### Additive API
- `AskpassSession` (`AskpassSetup.Session`): within an operation (`BeginOperation()` scope) a
  sign-in is asked once and reused by every git command of it (a Sync is a fetch and a push, each a
  process that forgets credentials at exit when no credential helper is set). A "Username for" prompt
  opens one sign-in window (`SignInRequest` → `SignInAnswer`, user and password together); the
  "Password for" prompt that follows is answered from it. An answer counts only after a command that
  used it succeeded; a refused sign-in is asked again next time. Confirmations are always shown.
  `TakeSignInsToRemember()` returns the accepted sign-ins the user asked to remember
  (`CredentialHelperChoice`); `KnownSecrets()` feeds redaction. Migration: none (without a session
  every prompt is asked as before).
- `GitCommandLog` (`GitRunner.Log`): a ring buffer (500 by default) of every git run as a
  `GitCommandRecord` (time, operation from `GitCommandLog.BeginOperation(name)`, folder, arguments,
  exit code, duration, standard output start, standard error, background flag); `Added` and `Cleared`
  events, `Snapshot()`, `Clear()`, `Format()`. `GitRedaction.Redact` removes known secrets, URL
  passwords, token-like user names, GitHub/GitLab/Bitbucket tokens and Authorization headers before
  anything is kept. Migration: none.
- `GitCredentialHelpers`: read the `credential.*helper` entries with their origin
  (`ReadAsync`, `Parse`, `Effective` with URL-scoped entries and empty resets), what each stores and
  where (`StorageOf`, `CredentialStorage`), the safe helper to suggest per OS (`Suggest`: manager,
  wincred / osxkeychain / libsecret, else `cache`; never `store`), `ConfigureAsync` (global or
  repository config; refuses `store`), `ApproveAsync` / `ForgetAsync` (`git credential approve` /
  `reject`, the secret on standard input). Migration: none.
- `GitRunner.RunWithInputAsync(folder, args, input)`: a local command fed on standard input (never
  logged). Migration: none.
- `ExternalCompare`: known compare tools (`KnownCompareTool`: TortoiseGitMerge, TortoiseMerge,
  WinMerge, Beyond Compare, Meld, KDiff3, VS Code) and their arguments, `Detect` (install folders and
  PATH, never the project folder), `ResolveProgram`, a custom command line with `{left}`, `{right}`,
  `{leftTitle}`, `{rightTitle}` (`SplitCommandLine`, `CheckCustom`, `BuildCustom`; no shell),
  `DifftoolArgs` for `git difftool`. `CompareTempFiles`: a private temporary folder for old versions
  (read-only files, deleted on `Dispose`, `RemoveOld` for leftovers). Migration: none.
- `DiffMarks` (`Glyph`: + − ~, `LineRole`, `WordRole`) and `DiffRole`; `DiffLineDetail.WhitespaceOnly`;
  `UnifiedRow.Edited` (the row is half of an edited line). Migration: none.

## 2026-12 — history, blame, branches, and a real diff

### Additive API
- `TextDiff`: Myers' O(ND) line diff in linear space on lines turned into numbers (`Compare`, `Lines`,
  `Sequences`), giving `DiffBlock`s; lines compare without their endings (`TextDiffResult.LineEndingsDiffer`
  tells when only those differ); a part that needs more than a cost limit is reported as one replaced
  block (`GaveUp`), so unrelated large files compare in bounded time. `TextLines.Split`.
- `DiffModel`: what a side-by-side or inline view draws: changed, removed and added lines, the changed
  words inside paired lines (`WordDiff`), the blank space each side needs to stay level (`DiffSpacer`),
  inline rows (`Unified`), next and previous change.
- `LineChanges`: the editor's change markers against the last commit (`LineChange`: added, modified,
  deleted, with the old lines) and `RevertEdit`, the edit that puts one change back.
- `GitLog`: a page of history for the repository, a folder, or a file (following renames, with the
  file's path at each commit), the files of a commit (`CommitFile`, against the first parent), a file at
  a commit (`ShowAsync`), one commit (`FindAsync`). `GitLogParser` reads `log -z` and
  `diff-tree -z --name-status`. `HistoryEntry`, `HistoryScope`, `HistoryPage`.
- `GitBlame` (`blame --porcelain`, `GitBlameParser`, `BlameLine`, `BlameCommit`) and `BlameMap` (blame
  for an editor text with unsaved edits, and grouping of lines by commit).
- `GitBranches`: list local and remote-tracking branches (`BranchInfo`, with merged flags), check a new
  name, create at HEAD or a commit, switch (a remote branch through a tracking local branch; refused
  with `SwitchOutcome.LocalChanges` or `Busy`; reports the changed paths and any automation change),
  delete a merged local branch (`branch -d`).

### Changed behaviour
- `LineDiff.Changed` uses `TextDiff` (same results for the same inputs where the old matching was
  minimal; no more line-by-line fallback above four million cells). `LineDiff.MaxCells` is gone.

## 2026-12 — everyday git: put work aside, undo and amend, revert, tags, .gitignore, SSH keys

### Additive API
- `GitStash`: put every change aside (`stash push --include-untracked`, with a message), list
  (`StashEntry`), bring back (`stash apply`, optionally removing the entry once it came back without
  conflicts) and remove (`stash drop`). An entry is checked to still be at `stash@{n}` before git acts
  on it (`StashOutcome.Gone` otherwise). Conflicts on the way back are left for `ConflictResolver`.
- `GitHistory`: recent commits (`CommitInfo`), `IsPushedAsync` (any remote-tracking branch or the
  upstream contains it), `CheckLastCommitAsync` / `UndoLastCommitAsync` (`update-ref` with the old
  value, like `reset --soft HEAD~1`) / `AmendAsync` (message only, or with files), all refused with a
  `LastCommitBlock` once the commit is pushed, for a merge or the first commit; `RevertAsync`
  (`revert --no-edit`, refused while tracked files have changes); `FetchAndCountAsync` (a quiet fetch
  and the number of commits it brought, `FetchNews`).
- `GitTags`: list (`TagInfo`), `CheckNameAsync` / `LooksValid`, create (annotated), delete locally,
  push (named tags or all, never forced), `ExportAsync` (the files at a tag through `git archive`,
  read-only). `ReadOnlySnapshot`: where such copies go, extraction (regular files and folders only),
  read-only marking, removal, removal of old copies.
- `GitIgnoreEditor`: the `.gitignore` line for a file, a folder or an extension (escaped, anchored),
  appending without duplicates, the files a rule covers that git tracks, and `rm --cached`.
- `SshKeys`: find ssh-keygen and ssh, create an ed25519 key (the passphrase goes through a one-run
  askpass endpoint, never a command line; never overwrites; a key that came out without the passphrase
  is removed again), read the public key, `IsEncrypted`, parse `[user@]host[:port]` and `ssh -T`.
- `GitLfs.UsesLfs`. `CommitCandidate.LargeAt` (the large-file limit as a setting) and
  `ISyncInteraction.LargeFileBytes` (a default member). `CommitSheet.IsAmend` and `CommitSheet.UsesLfs`.
  `SyncEngine.Candidates` and `SyncEngine.CheckRemoteBeforePushAsync` (the public-remote check for
  pushes that are not a Sync).
- `IGitOperations.AbortRevertAsync`; `IGitConflictOperations.HasStagedChangesAsync` and
  `QuitRevertAsync`; `ConflictResult.NothingToCommit`; `ConflictResolver.CanFinish`.

### Behaviour changes
- A revert in progress blocks Sync with the new `SyncBlock.RevertInProgress` (it was
  `OperationInProgress`). ThIDE now finishes it like a merge: `ConflictResolver.FinishAsync` commits it
  (or, when the resolution changed nothing, ends it with `revert --quit`), and
  `SyncEngine.AbortMergeAsync` aborts it with `revert --abort`. Migration: implementers of
  `IGitOperations` and `IGitConflictOperations` add the new members; callers that treated
  `OperationInProgress` as "not now" treat `RevertInProgress` the same way.

## 2026-12 — resolving merge conflicts

### Additive API
- `ConflictResolver`: the files a merge left in conflict (`ListAsync`, `Describe`: what each side did,
  binary or not, conflict blocks left on disk), Keep mine / Take theirs for a whole file
  (`TakeSideAsync`: `checkout --ours`/`--theirs` then `add`; a side that deleted the file removes it
  with `rm`), `MarkResolvedAsync` (`add`, refused while conflict markers remain unless asked),
  `FinishAsync` (`commit --no-edit`, refused while a file is in conflict) and `ReadVersionsAsync`
  (index stages 1, 2 and 3). `ConflictKind`, `ConflictSide`, `ConflictFile`, `ConflictResult`,
  `ConflictVersions`.
- `IGitConflictOperations`, implemented by `GitOperations`. Paths go to git as `:(top,literal)`
  pathspecs through `--pathspec-from-file`, except for `rm`, which reads them from a file only from
  git 2.26: it gets one literal pathspec on its command line.
- `SyncEngine.BlockOf(status)`: what stops Sync, for a UI that greys the button out.
- `SyncEngine.EnsureIdentityAsync`: the identity check Sync runs, for other steps that commit (finishing
  a merge started in a terminal).

### Behaviour changes
- A merge in progress now blocks Sync, Pull, Push and Publish with the new `SyncBlock.MergeInProgress`
  instead of `SyncBlock.OperationInProgress`, which is left for a rebase, cherry-pick or revert.
  Migration: treat both as "not now"; only the message differs.

## 2026-12 — sync: commit, fetch, merge, push, clone

### Additive API
- `GitRunOptions` (background, network: no time limit and progress, interactive, timeout, progress)
  and `GitRunner.RunAsync(folder, args, options)`. `GitRunner.RunOutsideRepositoryAsync` runs git
  in an empty folder of its own with `GIT_CEILING_DIRECTORIES`, for clone, init and the global
  configuration. `GitRunner.Askpass` and `GitRunner.ExtraEnvironment`. `GitResult.SignInCancelled`.
  `IGitProcessStarter` gains an overload that reports standard-error lines (a default method, so
  existing implementations still compile).
- Askpass bridge: `AskpassServer` (a Unix socket in a folder only this user can enter, or a named
  pipe limited to this user; a random name and a random 256-bit token per run; one question at a
  time) and `AskpassClient`, which the new `thide-askpass` helper (`src/ThIDE.Askpass`) is built
  from. Interactive runs get `GIT_ASKPASS`, `SSH_ASKPASS` and `SSH_ASKPASS_REQUIRE=force`. Runs that
  may not ask (fetch on open) get a second, quiet token: their questions are declined without being
  shown and counted (`GitResult.SignInNeeded`), plus `GCM_INTERACTIVE=never`.
- `IGitOperations` / `GitOperations`: status, identity, commit of exactly the given files (literal
  pathspecs from the top, through `--pathspec-from-file`), fetch, merge `@{upstream}`, merge
  `--abort`, changed paths, diff, upstream and remotes, push and publish (`push --porcelain`, read
  by `PushParser`), discard (tracked files only), add remote. `GitGlobalConfig`,
  `GitRepositorySetup` (clone, init, remote names).
- `SyncEngine`: Sync and its single steps (Commit, Fetch, Pull, Push, Publish branch, Abort merge,
  Discard, and `ContinueSyncAsync` after a separate commit) against `IGitOperations` and
  `ISyncInteraction`, returning a `SyncResult`.
- `IgnoreTemplate` (.gitignore from export targets, .gitattributes), `CommitMessageSuggester`,
  `PublicRemoteProbe` and `GitUrl` (classification and validation of clone sources and remotes;
  `ext::`, `fd::` and option-like addresses are refused), `GitProgress`.

### Behaviour
- `GitRunner.BuildSpec` and `RunAsync` keep their signatures; network runs have no time limit.

## 2026-12 — first version: read-only git

### Additive API
- `GitRunner`: runs the git command-line tool by full path with an argument array, `git -C <folder>`,
  only in folders its `isAllowed` predicate accepts (otherwise `GitNotAllowedException`, and no
  process starts). Every run gets `GIT_TERMINAL_PROMPT=0` and
  `GIT_ALLOW_PROTOCOL=https:http:ssh:git:file`; background runs add `--no-optional-locks`. One command
  per folder at a time; status requests made during a run share one later run. `DiscoverAsync`,
  `StatusAsync` (porcelain v2, with ignored files) and `ShowHeadAsync` (a file's bytes as of HEAD).
- `IGitProcessStarter`: the process seam, for tests.
- `GitStatusParser`, `RepoStatus`, `GitFileEntry`, `GitFileState`, `GitBranchInfo`, `GitOperation`:
  `git status --porcelain=v2 -z --branch` as data.
- `GitRepository`: the paths `rev-parse` reports, the operation in progress from git's marker files,
  and `FindMarker` (a `.git` above a folder, found without running git).
- `GitStatusIndex` (state of a file or folder by full path, with folder roll-up),
  `GitChangeGroups` (conflicts / inside the project / elsewhere in the repository), `LineDiff`
  (changed lines of two texts), `GitVersion` (minimum supported git: 2.25).
