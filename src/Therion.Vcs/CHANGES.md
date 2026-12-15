# Therion.Vcs — changes for consumers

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
