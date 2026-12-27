# 19. Settings & preferences

> [← Back to the User Guide home](README.md)

Open the Settings window with **Settings → Preferences…** (**Ctrl+,**, or *Preferences…* in the
Command Palette); **Settings → Keyboard Shortcuts…** opens it at the shortcut list. The window has a
**search box** (*Search settings…*) — type to jump to any option. Sections (pages) down the side group
the options; this page walks through each, and the rest of the guide writes a page as **Settings →
Visualization** (and **Settings → Visualization → Media file scan** for a control on it). Changes are applied with **OK**;
**Cancel** (or Esc) throws them away.

Most performance-sensitive features have an explicit on/off switch here, so you can tune ThIDE for a
small tidy project or a huge multi-cave system.

## General

| Setting | Notes |
|---|---|
| **Reopen files from last session on startup** | Restore your open tabs. |
| **Show the welcome page on startup** | The [Welcome](03-getting-started.md) start page. |
| **Language** | English / Română (also **View → Language**). Menus, panels and messages switch when you click OK; a few labels in lists that are already open follow after a restart. |
| **Auto-save** | Off · **After a delay** (set seconds) · **On focus loss**. |
| **Record anonymous usage & crash reports** | **Off by default.** When on, events are written under `telemetry` in ThIDE's settings folder and **never leave your machine** — it's local-only. |

## Theme & Colors

- **App theme:** System default · Light · **Dark** (adapts both controls and editor syntax colors).
- **Use custom syntax colors** — override the palette with your own `#RRGGBB` values for keyword,
  identifier, number, string, comment, option, punctuation (each with a live swatch).

## Editor

| Setting | Notes |
|---|---|
| **Font size**, **Indent size** | Editor text and indentation. |
| **Show line numbers**, **Highlight current line** | Display aids. |
| **Convert tabs to spaces** | Indentation style. |
| **Format document on save** | Re-indent to block nesting on every save. |
| **Show a preview before applying a symbol rename** | The F2 rename confirmation list. |
| **Validate on type (file + whole thconfig file-tree)** | Deep re-validation on a typing pause, not just on save. **Off by default** — can be heavy on big workspaces. |
| **Require a double-click to go to definition** | On: single click places the caret, double-click navigates. Off: single click navigates like a hyperlink. Ctrl+click always navigates. |

## Editor Features

Its own section in the sidebar: a checkbox per editor enhancement (completion, signature help,
minimap, sticky headers, breadcrumbs, peek, split/diff, color swatches, whitespace, smart enter,
snippets…). Turn off anything you find noisy. **A feature greyed out here was switched off at build
time** and can't be enabled from this window.

## Performance

Guards that keep large caves responsive:

| Setting | Effect |
|---|---|
| **Max highlight lines / size (KB)** | Above this, syntax highlighting & hover are disabled for the file. |
| **Max parse lines / size (KB)** | Above this, a file isn't parsed and stays out of the object graph. |
| **Max stations in search** | Caps how many stations *Go to Symbol* lists. |
| **Startup load timeout (seconds)** | Budget for reopening last-session files; the rest are skipped (and logged). `0` = no limit. |
| **Keep parsed project files, to open projects faster** | A project you opened before opens faster: only the files that changed are read again. The copies stay in your cache folder on this computer (`%LocalAppData%\ThIDE\cache` on Windows, `~/.cache/thide` on Linux, `~/Library/Caches/ThIDE` on macOS), at most 256 MB in all, and go away after 60 days without use. Turning this off deletes them. |
| **Reload open files changed outside the editor** | Auto-pick-up external edits. |
| **Update the object graph when files change on disk** | Keep analysis current with on-disk changes. |

Individual files that hit a limit show a banner with **Parse anyway / Highlight anyway** so you can
override case by case.

### Performance profiles

A **performance profile** is a named set of switches that turns off the costliest features for one
project, without touching your own settings. Open **Help → Performance…** to choose one.

| Profile | What it turns off |
|---|---|
| **Standard** | Nothing: your own settings apply. |
| **Large project** | Checking the whole project while typing, live leads while typing, project statistics and charts, the Object Browser entity tabs, the TODO scan, the media scan, loading the 3D model after compiling, the editor minimap. |
| **Low resources** | Everything *Large project* turns off, plus: diagnostics for the whole project (only the open file is listed), the mainline preview, the map preview after compiling, indent guides, Git fetch when a project opens; and it lowers the highlight and check limits to 10 000 lines / 512 KB and 10 000 lines / 256 KB. |

**Which settings are in force.** ThIDE puts them together in layers, each one overriding the one
before:

1. the built-in defaults;
2. **your settings** — what you set in this window; kept in your `settings.json`;
3. the **default profile**, chosen once on the Performance page for every project that has no
   profile of its own — *Standard*, *Large project*, *Low resources* or **Auto**: *Auto* uses
   *Large project* for a large project (400 files or more, 50 000 stations or more, or an open that
   took 3 seconds or more) and *Standard* otherwise. ThIDE remembers which projects were large, so
   the next time such a project opens with *Large project* from the start;
4. the **project's own profile**, when you pick one for this project on the Performance page;
5. the **project's own changes**: a switch you change while a profile is in force changes it for this
   project only (the page then shows the profile *with your own changes*).

Layers 3–5 are stored in your `settings.json` too, per project folder; nothing is written into the
project. Switching between projects changes which profile is in force; it never rewrites your own
settings, and with no project open your own settings apply. Changing a marked setting here changes it
for the open project only; **Use my setting** next to it brings back your own value. A setting a profile controls is marked in this window, and the Performance page lists
everything the profile in force changes.

**Suggestions.** When a project opens and is large, or when the interface freezes or typing becomes
slow on it, ThIDE suggests a lighter profile in a notification: **Apply**, **Show details** (opens the
Performance page), **Not now**, or **Don't suggest for this project**. It suggests at most once per
project per session, and only while the project is not already on that profile.

**The Performance page** (**Help → Performance…**) shows, for the last few minutes on this computer,
how often the interface stuttered (over 0.1 s), froze (over 0.5 s) or hung (over 2 s) and what it was
busy with, the features that took the most time on the interface thread and in the background, and
how long typing takes from a key press to the next frame. It records only feature names and times,
never file names or contents, and keeps them in memory; a hang over 2 seconds is also written to the
log. When the interface froze in the last two minutes, the status bar shows **Slow**; click it to
open the page. **Copy to clipboard** puts the report on the clipboard, for a bug report.

## Workspace

- **Go to File (Ctrl+P): search only files connected to the active thconfig** — off by default.
  When off, Ctrl+P lists *every* Therion file in the workspace folder: the files of the active
  thconfig first, the others greyed and marked "(not in *name*.thconfig)". When on, those other
  files are left out, recent and open ones included. See
  [Navigation & search](08-navigation-and-search.md#opening--switching-files).

## Compile & Output

| Setting | Notes |
|---|---|
| **After a successful compilation, open:** `.lox` / `.3d` / `.pdf` | What auto-opens after a compile; **Open every matching output** vs just the first. |
| **Compile on save** | Debounced background compilation of the active thconfig on save. Off by default. |
| **System-wide compile hotkey** | **Windows only**, off by default: Ctrl+Alt+B compiles even when ThIDE is not focused (it takes AltGr+B away from other programs while on). |
| **Create missing output folders before compiling** | Avoids Therion failing on an absent directory. On by default. |
| **Save modified files automatically before compiling** | Skip the save prompt. Off by default. |

## Visualization

One section holding three groups — the preview panels, the analytics, and a diagnostic switch.

**Preview panels.** Enable/disable the read-only previews; disabling one hides its panel *and* its
menu entry (reset the layout or restart to clear an already-open panel):

- **Mainline Preview** (the centerline plan/elevation sketch).
- **In-app map viewer (PNG / SVG / PDF)** — plus **Auto-show the rendered map after compiling** and
  **Auto-show first map on workspace load**.
- **Embedded 3D model viewer** — plus **3D viewer:** *CaveView* (the default) or *LochViewer (new)*, and
  **Auto-show the 3D model after compiling**.
- **Structural Geology module**.
- **Open clicked PDFs in the in-app viewer**.

See [The viewers](11-viewers.md) and [Structural geology](15-structural-geology.md).

**Survey analytics.** Turn off any of these on very large workspaces to skip work on each graph
rebuild:

- **Statistics, charts, team, entrances & data-quality** (the [Overview](13-survey-overview-and-analytics.md) tabs).
- **Object Browser entity tabs** (surveys, fixes, equates, scraps, maps, points, lines, areas).
- **TODO / FIXME / QM comment scan**.
- **Media file scan** (referenced `.xvi` + on-disk orphans).
- **Recompute the Leads register as you type** — live [Leads](14-leads-notes-and-metadata.md) refresh
  from unsaved buffers. On by default; turn off on huge workspaces.

**Diagnostics.**

- **Treat a local fix (no cs) as grounding a disconnected survey** — when **off** (default), a piece
  anchored only by a bare `fix 0 0 0` (no coordinate system) is still warned about (`TH_SEM_015`);
  turn on to treat any fix as grounding and suppress that warning. See
  [Diagnostics](09-diagnostics-and-validation.md).

## External Tools

Where you point ThIDE at Therion, Loch, Aven, Mapiah, Survex. Each row shows **Tool · Detected ·
Version · Source · Override · Result**. Set an **Override** path and **Test** it: the test runs the
override (and says so when that path does not exist), not the detected copy. See
[Installation](02-installation-and-setup.md#4-point-thide-at-your-external-tools).

### Therion updates

ThIDE can tell you when Therion publishes a new version and, on Windows, install it for you.

- **When Therion publishes a new version:** *Do nothing*, *Tell me*, or (on Windows) *Offer to install
  it*, the default there. ThIDE contacts GitHub only after you agree: the first time it starts, a
  notification asks (**Check daily** / **No thanks**). After that it checks at most once a day. It
  sends nothing about you or your projects.
- **Only offer versions tested with ThIDE** (on by default): the tested versions come from a list in
  the ThIDE repository. When the newest Therion is not tested yet, the newest tested one is offered.
- **Install … (untested)** (Windows) installs the newest version anyway, after a warning.
- **Check now**, **Update to …**, **Roll back to …**, **Copy command** and **Release page** do what
  they say. A notification about a new version also offers **Skip this version**.

Therion publishes an installer for Windows only, so what ThIDE does depends on the system:

| Therion installed | What ThIDE does |
|---|---|
| On Windows | Runs Therion's installer the way Therion was installed before: for all users (Windows asks for administrator rights) or for you alone. |
| Not at all, on Windows | Installs it for you alone, without administrator rights. A build that does not find Therion offers this too. |
| From the packages of your Linux distribution, or Homebrew on macOS | Shows the package manager's command, with **Run in a terminal** and **Copy command**. The command runs in a terminal window of your system, which asks for your password; ThIDE never sees it. With `apt`, it also says whether your package sources have the new version yet; they often follow months later. |
| Built or copied there by you (Linux, macOS), or a path you set in **Override** | Nothing: it opens the release page. |

Before an update on Windows, close Loch, XTherion and any running compile: ThIDE does not start the
installer while they run. The installer replaces Therion's `bin`, `lib` and `texmf` folders, so files
you added there are lost; `therion.ini` is kept. If that file still sets `convert-path` or
`identify-path`, delete those lines, because Therion 6.4.1 and later stop on them.

Every download is checked against the SHA-256 in the list (or GitHub's own checksum) before it runs.
**Roll back** downloads the version you had before the last update and installs it again; it is
available for Therion 6.4.0 and later, the first version with a checksum on GitHub.

### Live link with Mapiah

- **Link ThIDE and Mapiah (live selection and highlights)** (on by default): **Edit with Mapiah**
  starts Mapiah linked to ThIDE, so selections follow each other and Mapiah highlights git changes,
  station checks and diagnostics. It needs Mapiah 1.5.0 or later.
- **A station point picked in Mapiah:** *Show the station's definition (.th)* (the default) or *Show
  the point's line in the .th2*.

See [Live link with Mapiah](17-import-export-and-gis.md#live-link-with-mapiah).

### Mapiah updates

ThIDE can keep Mapiah up to date for you, without waiting for a new ThIDE release.

- **When Mapiah publishes a new version:** *Do nothing*, *Tell me*, or *Offer to install it* (the
  default). ThIDE contacts GitHub only after you agree: the first time it starts, a notification
  asks (**Check daily** / **No thanks**). After that it checks at most once a day. It sends nothing
  about you or your projects.
- **Only offer versions tested with ThIDE** (on by default): ThIDE reads a compatibility list kept
  in the ThIDE repository, so new Mapiah versions are offered once they have been checked with
  ThIDE. When the newest Mapiah is not tested yet, the newest tested one is offered instead.
- **Install … (untested)** appears when the newest Mapiah is not tested yet. It installs that
  version anyway, after a warning; the notification about the new version offers the same. Commit
  or back up your project before you edit sketches with an untested Mapiah.
- **Check now**, **Update to …**, **Roll back to …** and **Release page** do what they say. A
  notification about a new version also offers **Skip this version**.

How Mapiah is updated depends on how it was installed:

| Installed as | What ThIDE does |
|---|---|
| Nothing, the old Flathub build, or a copy you installed yourself (Linux, macOS) | Installs its own copy for you alone (Linux: `~/.local/share/ThIDE/tools/mapiah`; macOS: `~/Library/Application Support/ThIDE/tools/mapiah`) and uses it from then on. Your own copy is left as it is. |
| The official Flatpak (`org.mapiah.mapiah`) | Runs `flatpak update`. |
| Windows | Runs Mapiah's installer, which asks for administrator rights. |
| A path you set in **Override** | Nothing: it only opens the release page. Clear the override to let ThIDE manage Mapiah. |

Every download is checked against the SHA-256 in the compatibility list (or GitHub's own checksum)
before anything is installed. ThIDE keeps the previous version, so **Roll back** returns to it.

## Local History

On or off (off by default) for all projects and for the open one, how long versions are kept, how much space they may take, the largest file kept, the space
used, and **Delete Local History** for this project or for all. The versions are full copies of your
survey files, coordinates included, kept outside the project on this computer. See
[Local history](27-local-history.md#settings-and-deleting-it).

## File Associations

Make Therion file types open in ThIDE (per-user, no admin). Each row shows **Type · Description ·
Status**; **Associate** / **Remove** per type, or **Associate all**. Platform notes on the page and
in [docs/file-association.md](../file-association.md).

## Extensions

Power-user hooks (all off by default; see [Extensibility](20-extensibility.md)):

- **Enable script hooks** — run a command **on open / save / compile** (use `{file}` for the path).
- **Load plugins** — custom semantic rules (`ISemanticRule` DLLs) from the `plugins` folder of ThIDE's
  settings folder, loaded at startup.

### AI tools server (MCP) — *experimental*

- **Enable the in-app AI tools server (MCP)** — lets a local AI assistant reach the running project
  over the Model Context Protocol. It serves on **127.0.0.1 only** (loopback), on a random port,
  behind a bearer token; port and token go to `mcp-endpoint.json` in ThIDE's settings folder. **Off by
  default.** See [docs/mcp-host-setup.md](../mcp-host-setup.md).
- **Follow the agent (let AI tools drive the window)** — when on, the assistant may open files, focus
  panels, run commands, save, and change the layout. When off it can still *read* the project and
  answer questions but cannot touch the UI. On by default (once the server itself is enabled).

### Assistant panel — *experimental*

The local, OpenAI-compatible model the built-in [Assistant panel](20-extensibility.md#ai-assistants-mcp)
talks to (LM Studio by default). **The panel also needs the AI tools server above** to reach the
project.

| Setting | Notes |
|---|---|
| **Endpoint** | e.g. `http://127.0.0.1:1234/v1`. |
| **Model id** | e.g. `qwen3-coder-30b-a3b-instruct`. |
| **Tool-turn budget** | How many tool round-trips one question may take (1–50). |
| **Answer in plain language after using tools** | Stops the model pasting raw JSON back at you. |
| **Always produce a written answer** | Synthesises one even when the model returns none. |
| **Stream the answer with a live progress indicator** | |
| **Ask the model to put proposed Therion source in code blocks** | Gives you **Copy / Insert / Replace** buttons on the block. |
| **Workspace context** | How much project digest the model gets to start with: **None (tools only)** · **Card (compact summary)** · **Pack (rich digest)**. Figures are a snapshot, so the model is told to verify with tools. |
| **Add the skill pack to the assistant's instructions** | On by default: how Therion projects and ThIDE work, then your notes (`assistant-skills.md` next to the settings file) and the project's (`assistant.md` in the project's config folder), 8 KB each. |
| **What the assistant may send to the model** | **Everything** (default; for a model on this computer) · **Keep project data from the model** (only tools about Therion and the program, no context, conversation not saved) · **Blank out values in tool results** (best effort; answers get much weaker). The panel asks once before the first question. |

The **CLI** (`therion-cli`) and **LSP** (`therion-lsp`) are separate executables, not settings here.

## Debug

Low-level switches for the **embedded web views** (the [3D viewer](11-viewers.md#3d-viewer) and the
structural plots). **Changes take effect after restarting ThIDE.** You only need this section if a
web panel misbehaves — see [Troubleshooting](22-troubleshooting-and-faq.md).

**Embedded web engine (Linux / WebKitGTK):**

| Setting | Notes |
|---|---|
| **Disable DMA-BUF renderer** | Fixes a **blank (white/black) web panel** on many Linux systems (NVIDIA drivers, Wayland). Linux only; **on by default**. Ignored if `WEBKIT_DISABLE_DMABUF_RENDERER` is already set in your environment. |
| **Disable accelerated compositing (last resort)** | Forces software rendering when the panel is *still* blank. **Disables WebGL, so the 3D viewer cannot render** — it's meant for the 2D structural plots. Linux only; off by default. |
| **Experimental offscreen web view** | Renders web content through the app compositor instead of embedding a native window. May fix embedding problems, may affect input handling. Linux only; off by default. |

**All platforms:**

- **Enable web developer tools** — shows the **DevTools** and *Open a web address* buttons in the
  3D viewer toolbar and allows the engine's inspector via right-click ▸ **Inspect** / F12. For
  developers; off by default.

## Keyboard Shortcuts

Rebind any command: click its **Gesture** field and press the key combination (Esc or Delete clears
it). Columns show **Command · Gesture · Default**; **Reset** a row, or **Reset all to defaults** (it
lists the shortcuts you changed and asks first). Nothing is saved until you press **OK** — **Cancel**
puts every gesture back. A gesture another command already has is not taken silently: the row says
*Already used by …* and asks whether to **Replace** it or **Keep the old one**. Commands that ship
**without** a default gesture are listed here too, so this is where you bind them. The current
defaults are listed in [Keyboard shortcuts](21-keyboard-shortcuts.md).

---

Next: [Extensibility (CLI, LSP, plugins, hooks) →](20-extensibility.md)
