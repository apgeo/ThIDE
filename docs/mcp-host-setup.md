# MCP server (`therion-mcp`)

> ⚠️ **Experimental — work in progress.** The MCP integration is young and still changing. Expect
> rough edges, and settings or behaviour that move between releases.

> **Draft.** The headless server (21 read-only tools + 11 that write) and the connection to the
> *running* IDE (live buffers, opening files, driving panes) are both complete. The final polish of this
> page — the model matrix and the caver-facing guide — lands with a later batch.

`therion-mcp` exposes ThIDE's parser, semantics and workspace engines over the
[Model Context Protocol](https://modelcontextprotocol.io), so an LLM can answer questions about a
Therion project — what is broken, where a station is declared, whether the cave is one connected
piece — without you pasting files into a chat window.

It speaks MCP over **stdio**. The *host* (Claude Code, LM Studio, an Ollama bridge) spawns it as a
child process; running it in a terminal by hand does nothing useful.

ThIDE implements the **server**. The model lives in the host.

## What it can do

**Twenty-six read-only tools.** Nothing here changes anything:

| Area | Tools |
|---|---|
| Project | `server_info`, `workspace_info`, `load_workspace`, `list_files`, `read_file`, `project_metadata_get` |
| Correctness | `get_diagnostics`, `explain_diagnostic` |
| Navigation | `list_symbols`, `goto_definition`, `find_references` |
| Survey | `survey_graph`, `survey_stats`, `deps_graph`, `list_stations` |
| Field notes | `list_todos`, `list_leads` |
| Calculation | `structural_analysis`, `convert_units`, `convert_coordinates`, `get_declination` |
| Reference | `search_thbook` |
| 3-D models | `mesh_survey_inspect`, `mesh_survey_check_leg` |
| Git | `vcs_status`, `vcs_diff` |

**Thirteen that write.** These are withheld entirely by the `data` profile:

| Area | Tools |
|---|---|
| Editing | `rename_symbol`, `format_file`, `edit_file` |
| Creating | `scaffold_th2`, `scaffold_topodroid_project`, `import_survey`, `mesh_survey_run` |
| Exporting | `export_gis`, `export_tables`, `generate_report` |
| Your notes | `project_metadata_set`, `set_lead_status` |
| Compiling | `run_build` |

`rename_symbol`, `format_file` and `edit_file` change survey files — `edit_file` is a find-and-replace
that only touches text you asked for and only when you pass `dryRun:false` (it previews otherwise). The
scaffolds, `import_survey` and `mesh_survey_run` only ever create new files — they refuse rather than overwrite. The exports
replace their own output.
`project_metadata_set` and `set_lead_status` write a sidecar the IDE shares, never a `.th`. `run_build`
runs the real Therion compiler.

## Resources and prompts

Beyond tools, the server offers **resources** (data a host can attach as context by URI) and **prompts**
(ready-made task templates a host lists by name). Both are read-only and available in either profile.

Resources:

| URI | What it is |
|---|---|
| `therion://file/{path}` | a project file's text (jailed, capped at 100 KB) |
| `therion://diagnostics` | every diagnostic, as the `get_diagnostics` JSON |
| `therion://stats` | project totals + per-survey breakdown |
| `therion://graph/survey` | the cave's connectivity (pieces, junctions, dead-ends) |
| `therion://thbook/{topic}` | which Therion Book page covers a term — a citation, not the page text |

Prompts — pick one in your host to kick off a guided task: **`audit_workspace`**, **`fix_diagnostic`**
(takes a diagnostic code), **`summarize_survey`**, **`prepare_release`**. Each just tells the model which
tools to use, in order; they lead with the read-only tools, so they still do useful analysis under the
`data` profile.

> **On `search_thbook` and `therion://thbook`.** The Therion Book ships as a PDF, so these return a
> *citation* — "Therion Book v6.4.2, p.35" — not the page's prose. They point the model (and you) at the
> authoritative page; they don't reproduce it.

## Profiles

```bash
therion-mcp --profile data     # the 21 read-only tools, and nothing else
therion-mcp --profile full     # everything (the default)
```

`--profile data` is a registration boundary, not an instruction. A tool the profile withholds is not in
the server's tool list at all, so no amount of persuasion — or prompt injection inside a `.th` file —
can make a model call it. If you are pointing a local model at a project you care about, start here.

## System commands

A thconfig can contain `system` lines: shell commands Therion runs while it builds. A model with the
write tools can add such a line and then ask for a build, so `run_build` refuses to compile a thconfig
that has one (or that pulls in, with `input`, a config fragment that has one). A `therion.ini` in the
thconfig's folder counts the same when it names programs or their options (`pdftex-path` and the like) or
a `tmp-path`, a folder Therion deletes when it ends: Therion reads that file first. `run_build` answers
`not_trusted` and runs nothing.

```bash
therion-mcp --workspace /caves/pestera/project.thconfig --allow-system-commands
```

`--allow-system-commands` lifts that refusal for the whole session. Add it only for a project you trust,
whose `system` lines and `therion.ini` you have read. `therion-mcp call` and `therion-mcp macro run` accept the same option.
Inside ThIDE there is no option: an agent's build of such a thconfig asks whether you trust the folder,
the same question hooks and tasks ask.

## Git

`vcs_status` answers with the branch, its upstream, commits ahead and behind (as of the last fetch;
nothing is fetched), a merge or rebase in progress, and the project folder's changed files with their
status (`modified`, `added`, `deleted`, `renamed`, `untracked`, `conflicted`), paged with `offset` and
`limit`. `vcs_diff` compares the working tree (files as saved) with the last commit, or `from` and `to`
(a commit, branch or tag), for the whole project folder or one `path`: the changed files, a survey
summary when survey files changed (surveys, shots and length added, removed and changed, stations
added, removed and moved, fixed points with their coordinates, equates, `input` lines), and the unified
diff text cut to `maxBytes` (`survey: false` or `text: false` leave either out). Both run git without
optional locks, with external diff and text-conversion programs off, so neither writes anything, not
even git's index; and both look only at the project folder when the repository is larger. A revision
that is not plainly a name (a leading `-`, a range, `rev:path`) is refused as `revision_not_found`.

A repository's own `.git/config` can name programs git then runs, so git starts only where it is
allowed. Inside ThIDE that is the folder's **Allow git here**. The headless server accepts the same
answer: it runs git in a folder where you chose **Allow git here** in ThIDE, with no option needed. It
must be exactly that folder (not one above or below it, nor a symbolic link to it), under the same user
account and ThIDE profile. The server reads the answer from ThIDE's `trust.json` each time and never
writes it, so taking the folder off the list in ThIDE counts at once. If the file is missing, damaged or
written by another version of ThIDE, git stays off. The answer covers these two read-only tools only: it
does not trust the project's hooks, tasks and macros, nor allow `system` commands in a build.

`--allow-git` allows git in every folder the server opens, whether or not ThIDE knows it. `call` and
`macro run` follow the same rules and take the same option. Otherwise both tools answer
`git_not_allowed`. A project outside git answers `not_a_repository`.

```bash
therion-mcp --workspace /caves/pestera/project.thconfig --allow-git
```

A diff carries survey data and coordinates. In the Assistant panel, **Keep project data from the
model** leaves both tools out and **Blank out values** blanks their file names, coordinates, names and
diff text (counts and states stay), as for every other tool that reads the project; see
[What the model may see](#the-built-in-assistant-panel).

## Building

```bash
dotnet build ThIDE.sln -m:1          # -m:1 is required; parallel MSBuild runs out of memory
```

The executable lands at `src/Therion.Mcp.Server/bin/Debug/net10.0/therion-mcp` (`.exe` on Windows).

```bash
therion-mcp --help
therion-mcp --version
therion-mcp --workspace /caves/pestera/project.thconfig
therion-mcp --workspace /caves/pestera --profile data
```

`--workspace` takes a `.thconfig`, a `.th`, or a project folder containing exactly one entry-point
candidate. Without it the model must call `load_workspace` before anything else works. The path is
checked at startup, so a typo fails loudly instead of producing a server that answers
"no workspace loaded" forever.

## Claude Code

```bash
claude mcp add therion -- /abs/path/to/therion-mcp --workspace /abs/path/to/project.thconfig
```

Add `--profile data` to that command line if you want it read-only.

Then ask it something:

> What's wrong with this project? Use get_diagnostics, and explain any code I won't recognise.

## LM Studio (≥ 0.3.17)

Edit `mcp.json` (**Program ▸ Install ▸ Edit mcp.json**):

```json
{
  "mcpServers": {
    "therion": {
      "command": "/abs/path/to/therion-mcp",
      "args": ["--workspace", "/abs/path/to/project.thconfig", "--profile", "data"]
    }
  }
}
```
LM Studio MCP Server config file path ex.: `C:\Users\Z\.lmstudio\mcp.json`

Use an absolute path to the executable: LM Studio does not spawn it through a shell, so `~` and
`PATH` lookups will not resolve.

### The skill pack as LM Studio's system prompt

A model does better when it knows how a Therion project is laid out and how these tools expect to be
used (preview first, then apply). ThIDE's Assistant panel adds that text to its instructions on its
own; for LM Studio's chat, print it and paste it into the preset's **System Prompt**:

```
therion-mcp skills print                                  # the built-in text
therion-mcp skills print --user my-notes.md --project .thide/assistant.md
```

Each notes file is cut to 8 KB.

A ready preset is in the repository: **`docs/assistant/thide.preset.json`** (system prompt = the skill
pack, temperature 0). Copy it into LM Studio's presets folder (`~/.lmstudio/config-presets/` on Linux
and macOS, `%USERPROFILE%\.lmstudio\config-presets\` on Windows) or import it from LM Studio's preset
menu, then pick **ThIDE — Therion survey** in the chat. To build one with your own and the project's
notes appended:

```
therion-mcp skills preset --user my-notes.md --project .thide/assistant.md --out ~/.lmstudio/config-presets/thide.preset.json
```

The pack and the preset are meant for **local models** (LM Studio, Ollama). They teach the model to
work from computed results and to suggest the built-in macros (`audit`, `release-check`,
`end-of-trip`) rather than chaining tools itself.

## Talking to the *running* ThIDE

Everything above runs a **fresh, headless** copy of the engines against files on disk. If instead you
want the assistant to see and drive the app you have open — the live editor buffers, the panes, the 3D
viewer — point the same binary at the running IDE:

```bash
therion-mcp --connect
```

In this mode `therion-mcp` doesn't serve its own tools; it **bridges** your host's stdio to the server
running *inside* ThIDE. That server is off by default — turn it on in **Preferences ▸ MCP** ("Enable the
in-app AI tools server"). It listens on loopback only, behind a random bearer token, and writes both to a
discovery file (`%AppData%/ThIDE/mcp-endpoint.json`, `~/.config/ThIDE/…` on Linux/macOS) that `--connect`
reads automatically. Point it elsewhere with `therion-mcp --connect /path/to/mcp-endpoint.json`.

Connected this way you get extra tools that only make sense against a live window — `get_ui_state`,
`open_file`, `run_command`, `save_all`, and more — plus the reads now answer about your **unsaved** edits,
not the last save. Whether the assistant may *act* on the UI (not just read it) is governed by the
**"Follow the agent"** toggle next to that setting.

```jsonc
// LM Studio mcp.json — drive the running app instead of a headless copy
{ "mcpServers": { "therion-live": {
  "command": "/abs/path/to/therion-mcp",
  "args": ["--connect"]
} } }
```

If ThIDE isn't running with the server on, `--connect` exits at once with a message saying so, rather
than hanging.

### Blender renders (running ThIDE only)

The running IDE also lends the assistant the **Blender Animation** panel's renderer — the same Blender
(and the path set in Preferences), the same presets, the same model. The headless server has none of
these tools.

| Tool | What it does |
|---|---|
| `list_render_presets` | the built-in presets and your saved ones: camera move, output, size, length, samples |
| `start_render` | starts a render, or a quick draft of it (`draft`), and answers at once with a job id |
| `render_status` | how the job is getting on; `waitSeconds` (up to 60) waits for it and streams progress |
| `cancel_render` | stops the job, Blender included |
| `export_render_script` | writes the scene a render would show into a workspace folder, to render with Blender elsewhere, without running Blender |
| `plan_tour` | works out a tour of the cave's branches and answers with the branch table, the shots and what was left out; writes nothing |
| `write_tour_storyboard` | the same tour, written as a storyboard file in the workspace |

A render takes minutes to hours, longer than a host waits for one tool call, so it runs as a job: start
it, then ask `render_status` until it says `succeeded`, `failed` (with a `failureKind` such as
`blenderNotFound` and the path of Blender's log) or `cancelled`. One render runs at a time, whoever
started it (an agent or ThIDE's Blender panel): a second `start_render` is queued (state `queued`) and
starts when the one before has ended. `render_busy` comes only when 10 renders have not ended yet.
`start_render` takes a preset name and optionally a `.lox`/`.3d` in the workspace, the output kind
(`video`, `frames`, `still`), width, height, length, samples, output folder and file name.
`draft: true` renders only a quick preview instead (seconds, in Blender's solid view): look at it, then
start the long render. `title`, `credits`, `endCard` (with `endCardSeconds`) and `captions` (each
`"<start>-<end>:<text>"`, times in seconds) are written over the picture, and captions also as `.srt` and
`.vtt` beside the movie. `{cave}` in any of them stands for the cave's name, which the built-in presets
write as their title; an empty `title` renders without one. `builder` (`auto`, `player`, `generator`)
chooses what builds the scene: `auto` is the player, which shows everything a scene asks for, and the
script generator is used only when it is asked for. `render_status` says which did (`builder`) and what
the render does not show (`leftOut`). `annotations` names a JSON file of labels, callouts, markers and
photos in the workspace, `reveal` (`date`, `order`, `distance`, with `revealFrom` and `revealDates`) shows
the cave part by part, and `hdri` names an image in the workspace the scene is lit by (a `.hdr` or an
`.exr`; with `builder: generator`, any picture Blender reads), with `hdriStrength` and `hdriRotation`
(degrees). Without a model it renders the project's own: the last build output, or — when that is
missing or older than the sources — a fresh export of the model alone by Therion, on a copy of the
thconfig without its `system` lines. Outputs go to a folder in the workspace, or to a temporary folder
that `render_status` names; paths outside the workspace and the project's config folder are refused.
Stopping the server (or ThIDE) cancels a render still running.

`storyboard` names a storyboard file in the workspace (`*.storyboard.json`, as `write_tour_storyboard`
writes) and renders that film of several shots instead of one scene: every file it names (photos, HDRI
images, survey dates) is relative to it and must be in the workspace, the presets its shots name are the
built-in ones and the user's, and only `model`, `width`, `height`, `baseName`, `outputDirectory`,
`reExport`, `draft` (a draft of every shot) and `language` go with it; a `preset` beside it is refused,
since its shots name their own. A `preset` that is a composite preset renders that film of the cave:
`list_render_presets` lists them under `composites` (Showcase, Grand tour, Exploration history, and the
user's own), each with its shots and length. Such a film renders at its own frame rate and size, as the
panel does. `language` (`en` or `ro`) is the language of the texts a film writes itself (a tour's corner
texts and the notes of its leads); without it they are in the film's own language, else in ThIDE's
interface language, as the panel writes them.

The render tools are offered only while the Blender module is on (`EnableBlenderAnimation` in ThIDE's
`settings.json`, on by default): with it off, the server has none of them, as the panel is gone, and when
the setting changes while ThIDE runs the server restarts with or without them (agents reconnect through
the endpoint file).

`export_render_script` takes what `start_render` takes (preset, model, sizes, texts, `annotations`,
`reveal`, `hdri`) and writes the same scene for someone to render themselves. By default it is the
player's folder: `scene-plan.json`, the player (`thide_player/`), the meshes and images, a `README.txt`
and `render.sh` / `render.cmd`, which start Blender; `oneFile: true` writes one `render.py` that carries
all of it. Either is run with `blender -b --factory-startup --python render.py` and renders into `out/`
beside the script. `builder: "generator"` writes the earlier generated script instead (`render.py`,
`model.ply`, `scene-meta.json`), and the answer's `leftOut` names what that script does not draw.

`plan_tour` reads the model and plans a film that flies the main passage and visits the side passages
worth it (see *Branch tours* in the user guide's Blender chapter). It takes `trunk` (`auto`, `longest`,
`farthest`, `deepest`, `through`, `via`), `start`, `via`, `end`, the budgets `tourSeconds` and
`branchSeconds`, `mode` (`cut`, `return`, `peek`, `skip`) and `modes` (each `"B5=return"`), `peekShort`,
`minLength`, `maxCount`, `withLeads`, `include`, `exclude`, `depth`, `preset` and `language`, and answers
with a row for the main passage and one for every side passage (junction, length, reach, depth change,
mean width, leads, surveys, rank, whether it is chosen and why, mode, seconds, speed, how far it goes on
when cut short), the film shot by shot, and notices. It is read-only: it uses the model's last build
output as it is and says in `staleModel` when that is older than the sources. `write_tour_storyboard`
takes the same and a `storyboard` file name ending in `.storyboard.json`, writes the storyboard there
(an existing file only with `overwrite: true`) and may export the model with Therion first (`reExport`).
The leads a tour counts and marks are the workspace's leads.

`start_render`, `cancel_render`, `export_render_script` and `write_tour_storyboard` change things, so the
Assistant panel asks before each, as it does for `run_build`.

## The built-in Assistant panel

You don't need an external host at all: **View ▸ Assistant** opens a chat panel inside ThIDE.
It talks to a local OpenAI-compatible endpoint — LM Studio's server (`http://127.0.0.1:1234/v1`)
by default; change the endpoint, model id and turn budget under **Preferences ▸ MCP**. Under the
hood the panel is just another host: it connects to the same in-app tools server described above
(it offers to enable it if off), so it sees the live project — unsaved buffers included — through
exactly the same tools, with the same safety rails.

Tools that only read run silently. Any tool that writes (an edit, a scaffold, an export, a build)
pauses the conversation on an **Allow / Deny** card showing the exact call and its arguments —
nothing touches a file until you allow it, and the server still previews before applying. A preview
call (`dryRun: true`, on a tool that has that parameter) changes nothing, so it runs without a card;
the call that applies it asks.

The panel's instructions include the **skill pack**: the built-in text (`therion-mcp skills print`),
then your notes from `assistant-skills.md` next to ThIDE's settings file, then the project's from
`assistant.md` in the project's config folder (`.thide/`, or the per-project folder under the app's
settings when **Preferences ▸ General** says so). The project's notes are used only in a folder you
have trusted and only when everything may be sent. Turn the pack off under **Preferences ▸ MCP**.

**What the model may see.** Before the first question the panel asks, and **Preferences ▸ MCP**
can change it later:

| Choice | What the model gets |
|---|---|
| **Everything** (default) | All tools and their full results. Right for a model on this computer. |
| **Keep project data from the model** | Only the tools that answer about Therion, ThIDE and the program (command help, diagnostics explained, the Therion book, unit and coordinate conversion, settings, layout). No workspace context, no project notes; the conversation is not saved. |
| **Blank out values** | All tools, but names, numbers and text in their results become `…` / `#` placeholders before the model sees them (the cards in the panel still show the full result); counts, diagnostic codes, severities and line numbers stay. Best effort only — what you type, and names the model writes into its own calls, still reach it. |

Changing the choice starts a new conversation; only conversations held under **Everything** are saved
for the next start.

In LM Studio, load the model and turn on **Developer ▸ Local Server** (default port 1234); the
panel needs nothing else.

## What the model sees

Every tool answers with the same envelope, so a model can branch on one field:

```json
{ "ok": true,  "data": { … } }
{ "ok": false, "error": { "code": "workspace_not_loaded", "message": "…" } }
```

Failures are *answers*, not protocol errors — a model that receives an exception ends its turn,
while one that receives `{"ok":false,"error":{"code":"symbol_not_found"}}` can try something else.
List-returning tools page with `offset`/`limit` and report `total` plus `truncated`.

## Safety

- **Profiles.** `--profile data` withholds every writing tool from the tool list. Nothing to confirm,
  nothing to refuse.
- **Dry run by default.** `rename_symbol`, the scaffolds and the exports return a plan and write
  nothing unless you pass `dryRun:false`. `format_file` returns text unless you pass `write:true`.
- **Honest annotations.** Every tool declares `readOnlyHint` and `destructiveHint`, and a test asserts
  they are true — that is how your host decides when to ask you first.
- **Nothing is half-written.** A change that touches several files is validated before any of them is
  written, and rolled back if a later write fails. Files keep their encoding, including a `.th` that
  declares `encoding iso-8859-1`; a character that encoding cannot hold stops the write instead of
  quietly becoming `?`.
- **No shell commands unasked.** A build whose thconfig has `system` lines, or whose `therion.ini` names
  programs, is refused unless the server
  was started with `--allow-system-commands` (see [System commands](#system-commands)).
- **Creates never overwrite.** The scaffolds and `import_survey` refuse an existing target.
- **Path jail.** Every path argument is canonicalized — symlinks and `..` resolved, component by
  component — and refused if it leaves the workspace root. `load_workspace` is the sole exception:
  it *defines* the root.
- **Prompt injection is real.** A `.th` file from a stranger can contain text aimed at the model,
  not at you. The jail is what keeps such a file from being able to read `~/.ssh`; the `data` profile
  is what keeps it from being able to write anything at all.
- **Result caps.** Text payloads default to 100 KB (`maxBytes`, hard ceiling 1 MB); lists default to
  200 entries (`limit`, ceiling 2000). Local models have small context windows.

## Troubleshooting

**The host shows no tools.** Run `therion-mcp --version` by hand first. If that works, check the
host is passing an absolute path to the executable.

**`get_declination` says `model_unavailable`.** ThIDE ships no `WMM.COF` — it is a public-domain
NOAA download. The error message names the three paths the server searches; put the file in one.

**`run_build` says `tool_not_found`.** Therion itself is not installed, or not where the server looks:
the configured override, then the usual install locations, then `PATH`.

**`run_build` says `not_trusted`.** The thconfig, or a fragment it pulls in with `input`, has `system`
lines, or the `therion.ini` beside it names programs or a temporary folder. Build it yourself, or restart the server with `--allow-system-commands` if you trust the project.

**`render_status` says `failed` with `blenderNotFound`.** Blender 4.2 or later is not installed, or
not where ThIDE looks: the path set in Preferences, then the usual install locations, then `PATH`. The
Blender Animation panel finds it the same way.

**A writing tool is missing from the list.** You started the server with `--profile data`. That is the
profile doing its job.

**`--connect` says "no running ThIDE MCP server found".** Either ThIDE isn't running, or the in-app
server is off — turn on **Preferences ▸ MCP**. If the discovery file lives somewhere non-standard, pass
its path: `therion-mcp --connect /path/to/mcp-endpoint.json`.

**An edit tool returns `file_dirty` (in-app).** The file it would change is open in ThIDE with unsaved
edits, so writing it would clobber or fork your work. Save (or close) that file, then retry.

**Everything answers `workspace_not_loaded`.** The server was started without `--workspace`. Either
add it, or have the model call `load_workspace` first.

**Diagnosing a session.** The server logs to stderr at `Warning` and above; the host displays it.
Set `Logging__LogLevel__Default=Information` in the server's environment to see every tool call.

## Design notes

- Architecture, hosting modes and the security model: `.claude/mcp-integration/02-server-architecture.md`
- The live tool contract: `.claude/mcp-integration/TOOL-REGISTRY.md`
