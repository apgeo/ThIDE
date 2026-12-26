# Therion.Build — changes for consumers

## 2026-12 — a project's therion.ini

### Additive API
- `ProjectInitFile.CommandsBeside` (`Therion.Build.Isolation`): the lines of the `therion.ini` beside a
  configuration that name programs or a temporary folder. Migration: none.

## 2026-12 — Therion 6.4.2

### Behaviour
- `TH_BUILD_004` (advice to upgrade, on a failed run) now also appears with Therion 6.4.1, because the
  library follows 6.4.2. Migration: none.

## 2026-12 — Therion updates

### Additive API
- `Therion.Build.TherionUpdates`: `TherionUpdater` finds out how Therion was installed, compares it with
  the latest release on GitHub and with `compat/therion-compat.json`, and on Windows downloads, checks
  and runs Therion's installer, or goes back to the version before. On Linux and macOS it installs
  nothing: `TherionUpdateCheck.Package` has the package manager's command, and
  `TerminalRunner` runs a command in a terminal window. Nothing calls it unless the
  host does. Migration: none.
- `MapiahManagedStore.DefaultRoot` takes the tool's folder name (default `mapiah`), and
  `MapiahStoreState` has `LastNotified`. Migration: none in source (recompile).

### Behaviour
- `ExternalToolLocator` also finds a Therion and Loch installed for the current user alone on Windows
  (`%LOCALAPPDATA%\Programs\Therion`), after the Program Files folders. Migration: none.

## 2026-12 — a copy of a project built apart

### Additive API
- `IsolatedProject` (`Therion.Build.Isolation`): `Read(IsolationSource)` reads a copy of a project the
  way Therion does (configuration, `source`/`input`, `therion.ini`) and lists its `Commands`, the
  outputs that would be written outside the copy, and the inputs that are missing with the reason;
  `Apply(runCommands)` rewrites the copy so that every output stays inside it, and leaves the commands
  out unless asked to keep them. A copy it cannot make sure of is refused. Migration: none.
- `TherionCommandLines`: splits a Therion configuration into command lines and arguments as Therion
  does (continuation lines, quotes, brackets, comments). Migration: none.

## 2026-12 — built for .NET 10 as well as .NET 8

### Build change
- The library now builds for `net10.0` and `net8.0` (it was `net8.0` only). A consumer on .NET 10
  gets the `net10.0` build; one on .NET 8 or 9 still gets the `net8.0` build. The public API, the
  type names and the behaviour are the same in both.
- Migration: none in code. A consumer that builds the library from source (a `ProjectReference`)
  compiles the `net10.0` build from now on, and its restore also covers the `net8.0` one. A
  consumer that audits packages sees the graph of the `net10.0` build: packages that .NET 10
  already contains are left out of it.

## 2026-12 — standard input for a process

### Additive API
- `ProcessSpec.StandardInput` (init): text written to the process's standard input (UTF-8) before it
  is closed; it is left out of the record's `ToString()`. Migration: none (positional construction
  is unchanged).

## 2026-12 — no build with merge conflict markers

### Additive API
- `CompileGate.FindUnresolvedConflicts(files, readBytes)`: the files a build would read that still
  hold merge conflict markers (`<<<<<<<`, `|||||||`, `=======`, `>>>>>>>` at column 0), each with its
  first marker line; `CompileGate.RefusalMessage` says so in English. ThIDE and the MCP `run_build`
  tool refuse to start Therion while there are any. Migration: none.

## 2026-12 — git as an external tool, raw process output

### Additive API
- `ExternalToolLocator.Git` (`"git"`): found by override, then Git for Windows
  (`%ProgramFiles%\Git\cmd`, `%LocalAppData%\Programs\Git\cmd`), Homebrew on macOS, then PATH. On
  macOS `/usr/bin/git` is used only when `xcode-select -p` succeeds: without the command-line tools it
  is a stub that opens Apple's install dialog when run, even for `--version`. Migration: none.
- `ProcessRunner.RunToStreamAsync(spec, stdout, errorLines, ct)`: as `RunAsync`, with standard output
  copied byte for byte into a stream (for NUL-separated records or bytes in an unknown encoding).
  Standard error is still reported line by line. Migration: none.

## 2026-12 — live link with Mapiah, git line changes

### Additive API
- `Therion.Build.Mapiah.Bridge`: the ThIDE end of the Mapiah live link (protocol v1). `MapiahBridgeServer`
  listens on 127.0.0.1 (port chosen by the OS), accepts one client at a time after an `initialize`
  carrying the session token (`BridgeToken`, constant-time check; a wrong token closes the socket
  without an answer), raises `SelectionChanged` / `DocumentOpened|Closed|Saved|DirtyChanged`, and sends
  `document/open` (request), `reveal`, `overlay/set|clear`, `document/reload`, `window/focus`.
  `BridgeFraming` reads and writes LSP-style `Content-Length` frames; `BridgeProtocol` holds the method
  names, the launch argument (`--ide_bridge=127.0.0.1:<port>`) and the token's environment variable.
- `Therion.Build.Git`: `GitDiffParser` (hunk headers of `git diff -U0` → added / modified / removed line
  ranges) and `GitLineChangeReader` (runs git; null when git, the repository or the base is missing;
  base `HEAD` or the merge base with the default branch).

## 2026-12 — Therion 6.4.1

### Behaviour changes
- `TherionCompiler.CompileAsync` adds one `TH_BUILD_004` warning (no source span) to a run that
  **failed** when the located Therion reports a version older than `TherionSyntaxVersion.Default`
  (now 6.4.1): the failure may come from syntax only 6.4.1 knows (`flags artificial`), and the text
  advises installing 6.4.1. A run that succeeds gets nothing, and neither does an unknown version.
  A consumer that compiles with an older Therion on purpose (SilexGIS's container ships Ubuntu's
  6.3.4) can drop the code: `TherionCompiler.OlderTherionCode`.
- It adds one `TH_BUILD_005` warning when Therion stopped on `convert-path` or `identify-path` in
  its initialization file (6.4.1 removed both: ImageMagick is now a library). Migration: none.

### Additive API
- `TherionCompiler.OlderThanTarget(string? installedVersion)`: the installed version when it is older
  than the targeted release, else null. `OlderTherionCode`, `RemovedInitCommandCode`.

## 2026-12 — tool probes in a folder of the user's own

### Behaviour changes
- `ExternalToolLocator` runs a tool's `--version` in `~/.cache/ThIDE/tool-probe` (`$XDG_CACHE_HOME`
  when set; `~/Library/Caches/ThIDE` on macOS, `%LOCALAPPDATA%\ThIDE` on Windows), made readable by
  the user only, instead of `<temp>/ThIDE/tool-probe`: a fixed name in the temp folder every user
  shares could be made first by another user, who would then read or swap what the tool writes
  there. Migration: none; the old folder is left as it is.

## 2026-11 — model export from a temporary folder

### Additive API
- `ModelExportConfig.Create(configPath, readText, outputFileName = "model.lox")`: the text of a
  thconfig that exports only a project's 3-D model (`export model -fmt loch`) and can run from any
  folder. `source`, `input` and `load` paths become absolute; a top-level `input` config is inlined;
  the project's own `export` and `system` commands and its `layout`/`lookup` blocks are left out.
  Texts are read and written as Latin-1 so the original bytes survive. Migration: none.

## 2026-11 (round 5)

### Behaviour changes
- `ProblemMatchers.Match` with the `file-line` matcher no longer throws on a line or column number that
  does not fit an `int` or that is written with non-ASCII digits (it threw `OverflowException` or
  `FormatException`). Only ASCII digits make a position now; a position of 0 or one too large to
  read is reported as line 1 / column 1, as `HeuristicTherionOutputParser` already did. Migration: none.

## 2026-11 (later) — programs started by full path on Windows

### Behaviour changes
- **Windows only:** a program `ProcessSpec` (`UseShell: false`) is started by the full path
  `ExecutableSearch.Resolve` finds. A bare name is looked up in the system folders and then in the
  folders of PATH that are full paths; the host's own folder, its current directory and relative PATH
  entries such as `.` are no longer searched. A relative path with a folder in it (`tools\build.cmd`)
  is taken from the spec's `WorkingDirectory`. A program that is not found is refused:
  `ProcessRunner.RunAsync` returns a `StartError`, and `ProcessRunner.StartInfo` throws
  `FileNotFoundException`. Migration: a task that relied on a program in the current directory names
  it by its full path, or by a path relative to its working directory. Linux and macOS are unchanged.
- `ExternalToolLocator`'s PATH fallback skips relative PATH entries on every platform, so a tool is no
  longer found in the host's current directory through a `.` in PATH. Migration: none.

### Additive API
- `Therion.Build.Automation.ExecutableSearch`: `Resolve(fileName, workingDirectory)` and the
  platform-independent `ResolveOnWindows(fileName, workingDirectory, pathVariable, systemDirectories, fileExists)`.

## 2026-11 — correctness and safety fixes

### Behaviour changes
- **Windows only:** shell specs start `cmd.exe` by its full system path with
  `NoDefaultCurrentDirectoryInExePath=1`, and "reveal in file manager" starts `explorer.exe` from the
  Windows folder, so a same-named program in the working directory is never run. Linux and macOS are
  unchanged. `ICompileGate` is unchanged.
- `ExternalToolLocator` runs its `<tool> --version` probe with its working directory set to
  `<temp>/ThIDE/tool-probe` (created on demand). Before, the probe ran in the host process's current
  directory, so a host started from a project folder had `therion --version` overwrite that
  project's `therion.log`. Migration: none.

### Additive API
- `OutputListState(BuiltUtc, Stale)` and two default interface members on `IOutputArtifactCache`
  (`Save(entry, version, artifacts, state)`, `LoadState(entry, version)`). Existing implementations
  compile unchanged and report `Unknown`. `JsonOutputArtifactCache` writes two optional JSON fields
  (`built`, `stale`); older files read as `Unknown`.
