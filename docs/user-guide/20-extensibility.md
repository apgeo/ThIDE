# 20. Extensibility (CLI, LSP, AI assistants, plugins, hooks)

> [← Back to the User Guide home](README.md)

For power users, ThIDE's understanding of Therion is available *outside* the GUI and can be extended.
None of this is needed for everyday use — but it's there when you want to automate or integrate.

## The command-line tool (`therion-cli`)

A **headless** tool that runs the same parsing/analysis as the app — perfect for scripts, CI, or a
quick check without opening the GUI:

```sh
therion-cli validate path/to/project.thconfig   # report diagnostics
therion-cli lint     path/to/file.th             # style / convention lints
therion-cli format   path/to/file.th --write     # re-indent in place
therion-cli format   caves --check               # list files that would change; exit 1 if any (CI, pre-commit)
therion-cli import   raw/trip.csv --out caves/trip.th   # Survex, Compass, GPX or a shot table → new .th
therion-cli report   path/to/project.thconfig --out output/report.html
therion-cli stats    path/to/project.thconfig    # length/depth/etc.
therion-cli deps     path/to/project.thconfig --dot   # include graph (Graphviz)
therion-cli gis      path/to/project.thconfig --format kml --out entrances.kml
therion-cli flatten  path/to/project.thconfig --out cave-single.th --standalone   # the whole project as one survey, one centreline
therion-cli new      --list                      # project templates (built-in and imported)
therion-cli new      single-cave --out ~/caves/pit --var project=pit
```

Also `dump-ast` and `list-stations`. Full command list and examples:
[docs/usage.md → Command-line tools](../usage.md#command-line-tools).

## The language server (`therion-lsp`)

An **editor-agnostic Language Server** that provides Therion diagnostics over stdio — point any
LSP-capable editor (VS Code, Neovim, …) at it to get ThIDE's checks in your editor of choice. Setup
and client configuration: **[docs/lsp.md](../lsp.md)**.

## AI assistants (MCP)

> **Experimental — work in progress.** The MCP integration and the Assistant panel are young and
> still changing. Expect rough edges, and settings or behaviour that move between releases.

ThIDE can let a **local AI assistant** answer questions about your project — *"what's wrong with this
cave?"*, *"is it all one connected piece?"*, *"where is station 12 declared?"* — without you pasting
files into a chat window. It does this by speaking the **Model Context Protocol (MCP)**, the same way
tools like Claude or a local model in **LM Studio** talk to their tools.

Three ways to use it:

- **The built-in Assistant panel (no setup beyond a local model).** **View → Assistant** opens a
  chat inside ThIDE that talks to a local model served by **LM Studio** (or any OpenAI-compatible
  endpoint — set it under **Settings → Extensions**). It answers from the live project, and every
  change it proposes stops on an **Allow / Deny** card first — nothing is written until you allow it.
  Before the first question it asks what it may send to the model: everything (the default, for a
  model on your own computer), nothing from the project, or results with the values blanked out.
- **Against files on disk (no ThIDE needed).** A small program, `therion-mcp`, runs ThIDE's engines
  headlessly. Your AI host (LM Studio, Claude Code, …) launches it and can then ask about a project
  folder. It reads your files; it can also format, scaffold, import/export, and run Therion — or, if
  you prefer, be limited to **read-only** with a single switch.
- **Against the app you have open.** Turn on **Settings → Extensions → Enable the in-app AI tools server (MCP)** and the *running* ThIDE offers the same abilities plus live ones: the assistant can see the
  file you're editing (including unsaved changes), open a file, focus a panel, or reveal a station in
  the 3D view. Whether it may *touch* the window — not just read it — is governed by the **"Follow the
  agent"** checkbox next to that setting; turn it off to keep the assistant's hands off your layout
  while still letting it answer questions.

**Is it safe?** The in-app server listens only on your own machine (loopback), behind a random
password, and is **off by default**. An assistant can never reach outside your project folder, and an
edit to a file you're currently editing (with unsaved changes) is refused rather than allowed to clobber
your work. If you're cautious, start it read-only.

**Git.** In a project under git the assistant can also read what changed: `vcs_status` (branch, ahead
and behind, changed files) and `vcs_diff` (the changes against the last commit or between two versions,
with a survey summary — shots, length, stations, fixed points — before the text). Both only read; they
run git only in a folder where you chose **Allow git here** (see [Git](26-git.md#the-assistant-and-git)).
A diff carries survey data and coordinates, so the choice of what the assistant may send to the model
applies to it like any other answer about the project: kept from the model, the two tools are not
offered; with values blanked out, coordinates, names and the diff text are removed.

Setting up a specific AI host (LM Studio, Claude Code) is a few lines of configuration — see the
step-by-step in **[docs/mcp-host-setup.md](../mcp-host-setup.md)**.

## Semantic-rule plugins

You can add your **own validation rules** without rebuilding ThIDE:

1. Write a small .NET type implementing **`ISemanticRule`**.
2. Drop the compiled `.dll` in the `plugins` folder of ThIDE's settings folder (see [Installation](02-installation-and-setup.md#6-where-thide-stores-your-settings)).
3. Enable **Load plugins** in [Settings → Extensions](19-settings-and-preferences.md#extensions) and
   restart.

Your rule then contributes diagnostics like the built-in ones. The API and examples:
**[docs/plugins.md](../plugins.md)**. Rules can also be configured via a `rules.json`.

## Script hooks

Run an external command at key moments:

1. Enable **script hooks** in [Settings → Extensions](19-settings-and-preferences.md#extensions).
2. The three single commands (**On open**, **On save**, **On compile**) work as before — started and
   forgotten. `{file}` is the file path (for compile, the thconfig being compiled), now quoted so a
   path with spaces stays one argument; *on save* now also follows **Save All** and auto-save.
3. **More hooks** adds as many as you like, each for one event — *WorkspaceOpened*, *FileOpened*,
   *FileSaved*, *BuildStarted*, *BuildFinished*, *BuildFailed*, *SyncFinished* — with a timeout. Their
   output goes to the **Automation** panel (**View → Automation**) unless marked *detached*.
   *SyncFinished* runs when a git **Sync**, **Pull** or **Push** (publishing a branch included) has
   ended, whether it worked or not — see [Git](26-git.md#hooks-after-a-sync).


Commands may use `{file}`, `${file}`, `${fileDirname}`, `${fileBasename}`, `${workspaceRoot}`,
`${activeThconfig}`, `${entry}`, `${gitOperation}`, `${gitFrom}`, `${gitTo}` and `${env:NAME}`. Every
hook also gets environment variables: `THIDE_EVENT`, `THIDE_FILE`, `THIDE_WORKSPACE`, `THIDE_THCONFIG`,
`THIDE_ENTRY`, and after a build `THIDE_BUILD_EXIT`, `THIDE_BUILD_ERRORS`, `THIDE_BUILD_WARNINGS`,
`THIDE_BUILD_LOG`, `THIDE_OUTPUTS` (separated like `PATH`) and `THIDE_ELAPSED_MS` — so *BuildFinished*
can publish the PDF, *BuildFailed* can notify you. After a git operation (*SyncFinished*):
`THIDE_GIT_OPERATION` (`sync`, `pull` or `push`), `THIDE_GIT_SUCCEEDED` (`1` or `0`),
`THIDE_GIT_OUTCOME` (`done`, `failed`, `cancelled`, `conflicts`, `blocked`, `pushRejected`,
`wouldOverwrite`, `signInCancelled`), `THIDE_GIT_FROM` and `THIDE_GIT_TO` (the commit before and
after; empty when there was none) and `THIDE_GIT_CHANGED` (`1` when they differ). Use them for
backups, post-processing, notifications or a version-control commit.

### Project hooks and tasks (`.thide/`)

A project can carry its own automation in its `.thide/` folder (committed with the cave):

```jsonc
// .thide/hooks.json
{ "version": 1, "hooks": [
  { "event": "BuildFinished", "command": "rsync -a output/ server:/caves/${env:USER}/", "timeoutSeconds": 120 },
  { "event": "FileSaved", "task": "lint" }
] }

// .thide/tasks.json
{ "version": 1, "tasks": [
  { "id": "lint", "title": "Check names", "command": "python3 tools/check.py ${file}", "problemMatcher": "file-line" },
  { "id": "all", "title": "Build every cave", "type": "builtin", "builtin": "batch-build", "entries": ["caves/a.thconfig", "caves/b.thconfig"] },
  { "id": "therion-all", "title": "Therion on the master", "command": "therion", "args": ["all.thconfig"], "problemMatcher": "therion" }
] }
```

Tasks run from **Tools → Tasks** or the command palette (*Task: …*). A task's `problemMatcher`
(`therion`, or `file-line` for `path:line[:col]: message`) turns its output into entries in the
Diagnostics panel. A task can be `shell` (the default), `builtin` (`build`, `batch-build`) or
`macro`.

### Macros

A macro is a list of tool calls — the same tools an AI assistant uses through MCP — run without any
model, with variables you fill in. **Tools → Macros** (or the command palette, *Macro: …*) lists the
built-in ones (*Release check*: diagnostics, build, report; *End of trip*: convert a Survex/Compass
export that is in the project — `incoming/`, say — and list the warnings), yours (`macros/*.json` in ThIDE's settings folder) and the
project's (`.thide/macros/*.json`). Every run **previews first** into the Automation panel: steps that
can show their change without making it (`dryRun`, or `write: false`) do so, read-only steps run, and
the rest are listed as waiting; ThIDE then asks before applying (a preview that failed is never
applied). For tools that preview with `dryRun`, a file changed between the preview and the apply is
refused. Paths are relative to the project: a file picked for a `file` variable must be inside it.

```json
{ "title": "Tidy a trip", "description": "Format it and check it",
  "vars": [ { "id": "file", "prompt": "Survey file", "type": "file" } ],
  "steps": [
    { "id": "fmt", "tool": "format_file", "args": { "path": "${file}", "write": true } },
    { "id": "diag", "tool": "get_diagnostics", "args": { "file": "${file}", "minSeverity": "warning" } },
    { "id": "build", "tool": "run_build", "continueOnError": true } ] }
```

Arguments may use `${variable}`, `${steps.<id>.<path>}` (a value from an earlier step's result, e.g.
`${steps.imp.data.target}`), `${file:basename(var)}`, `${file:dir(var)}`, `${date}` and
`${workspaceRoot}`. A step stops the macro when it fails unless it says `continueOnError`. Variable
types: `text`, `number`, `bool`, `choice` (with `choices`), `file`, `folder`. A task can run a macro
(`"type": "macro", "macro": "<name>"`). From a terminal:
`therion-mcp macro run tidy --workspace cave.thconfig --var file=trips/a.th` previews; add `--apply`
to make the changes (`--json` for a report, `therion-mcp macro list` for the names). Built-in macros:
`audit` (diagnostics, survey graph, drawing status), `release-check` (diagnostics, build, HTML report)
and `end-of-trip` (import a Survex/Compass export, then the warnings).

**One tool from a shell.** `therion-mcp call <tool> --workspace cave.thconfig --arg key=value` (or
`--args '{"key": …}'`, `--args-file f.json`) calls a single tool and prints its JSON result; the exit
code is 1 when the tool reports a failure. `therion-mcp call --list` names the tools. Tools that change
files still preview unless you pass `dryRun=false` (or `write=true` for `format_file`). A `run_build`
of a thconfig with `system` lines (shell commands Therion runs) is refused from the terminal unless
you add `--allow-system-commands`, to `call` or to `macro run`; inside ThIDE it asks whether you trust
the folder instead.

**Trust.** Commands from a project only run once you trust its folder: the first time something
would run, ThIDE names the folder and asks. Your answer is remembered; **Settings → Extensions →
Trusted folders** lists them, and you can remove one there. Reading the project's snippets and
templates never asks. The switch *Read hooks, tasks and macros from the project's .thide folder*
turns all of it off.

## Where things live

- Plugins: `plugins/*.dll` in ThIDE's settings folder
- Rule config: `rules.json` (settings folder)
- Snippets: `snippets.json`; file templates: `templates/files/*.json` — in the settings folder for yourself, and
  in the project's `.thide/` folder (or its private twin in the settings folder, per **Settings → General**) for
  the project. See [The editor → Snippets and new files](07-editing.md#snippets-and-new-files).
- The CLI and LSP are **separate executables** shipped alongside the app, not the GUI itself.

See also the developer-facing [docs/architecture.md](../architecture.md) if you want to reuse the
underlying libraries in your own .NET program.

---

Next: [Keyboard shortcuts →](21-keyboard-shortcuts.md)
