# Features

> [Documentation index](README.md) · [Project README](../README.md)

## Language intelligence
- Per-file parsers for `.th`, `.th2`, `.thconfig`, `.xvi` with typed ASTs; **lenient by default**, strict mode opt-in.
- Typed centreline model (`units`, `calibrate`, `declination`, `sd`, `grade`, `cs`, `extend`, `break`, `walls`, `station`, `mark`, …), typed `thconfig` (`select` / `export` / `maps` / `layout`), and a deep `.th2` model (point/line/area types and options).
- `layout … endlayout` parsing (incl. opaque `code … endcode`), symbol-set / legend directives, and EPSG/named coordinate-system validation.
- Cross-file **connectivity graph**, naming-convention lints, and **pluggable semantic rules** (`rules.json` + plugin DLLs).
- A **Diagnostics** panel with stable diagnostic codes — see [diagnostics.md](diagnostics.md) and [layout-and-embedded-code.md](layout-and-embedded-code.md).

## Editing & navigation
- AvaloniaEdit-based editor: bracket/quote auto-pairing, bookmarks, caret back/forward history, comment & case toggles, go-to-definition flash, line operations, insert-date/team.
- **Code folding** of Therion blocks and of collapsible **`#@region … #@endregion`** blocks — an application-directive layer that lives inside Therion comments (invisible to Therion). *Enclose in Region* (`Ctrl+Shift+R`) wraps a selection. See [directives.md](directives.md).
- **Workspace Explorer** (nested source/input tree), **Object Browser** (stations / shots / scraps / maps / XVI references and entity tables), and an **Outline** of centrelines and their stations.
- **Command palette** (`Ctrl+Shift+P`), quick-open, and go-to-symbol.
- **Relational Map** — an interactive diagram of object relationships (surveys, scraps, maps).
- **Local history** — earlier versions of every project file, kept at each save and before ThIDE or git replaces or deletes a file, with or without git: compare, restore, bring back deleted files. Stored outside the project, with limits by age and size. See [user guide 27](user-guide/27-local-history.md).
- Find / replace and find / replace **in files**; drag-and-drop and "open with" file arguments.

## Build & visualization
- **Therion compile pipeline** with live output, cancel, and clickable diagnostics; a **Generated Files** panel with per-output actions and auto-open overrides.
- **Snippets with fields and variables** (date, recent team, last data line, next station), user and per-project `snippets.json`, thconfig fragments (Quick Export ▸ Save as fragment), and **File ▸ New File…** from templates with an optional `input` line. Snippets are also offered over the LSP.
- **New from Template** — a survey folder from a template (single cave, karst area, expedition; import a club's folder or .zip; `therion-cli new`) and **New trip** — a trip file prefilled from the latest trip and tied into the project with `input` + `equate`.
- **Automation**: hooks for workspace open, file open/save and build start/finish/failure (with `THIDE_*` environment and output in an Automation panel), project `.thide/hooks.json` and `.thide/tasks.json` (problem matchers into Diagnostics) gated by workspace trust, **Build multiple** (thconfig × export matrix) and `therion-cli build`.
- **Fix all**: Diagnostics panel *Fix* / *Fix all '<code>'* with a previewed batch; **Add unreferenced scraps to maps**, **Suggest equates** (→ Link survey file), **Format all files**, **Normalise project** (line endings, UTF-8, sorted `input`s) and **Renumber stations** (new prefix or number shift for a whole survey, every reference included).
- **Paste as shot data**: spreadsheet, CSV, PocketTopo or DistoX tables → a Therion `data` block with column and unit detection, named stations for raw dumps (repeated shots → one leg) and checks per line; `.csv`/`.tsv` import as a new survey.
- **Incoming folder** (opt-in): survey exports landing in `incoming/` are offered for import once complete, routed to Link survey file or the Survex/Compass/GPX importers; dropping those files on the window does the same.
- **Macros**: preview-then-apply playbooks of the MCP tools, run without a model — Tools ▸ Macros, tasks, hooks, or `therion-mcp macro run … [--apply]`; one tool from a shell with `therion-mcp call`. The MCP prompts `audit_workspace` and `prepare_release` point to the matching macro first.
- **Headless**: `therion-cli format --check` (CI / pre-commit), `import` (Survex, Compass, GPX, shot tables), `flatten` (the whole project as one `.th`) and `report` (HTML survey report).
- **LM Studio preset** (`docs/assistant/thide.preset.json`, or `therion-mcp skills preset`): the skill pack for local models.
- **Link survey file** — pick a station of a standalone `.th` and the project station it continues from; ThIDE writes `input` + `equate` (names relative to the destination survey) into the suggested file, copies the file and its sketches into the project, checks for duplicates, and previews the result. See [user guide 24](user-guide/24-linking-surveys.md).
- **Live 2D preview** of centrelines — equate-merged and fix-anchored, color-by survey/file/component, with clickable junction markers and per-component visibility.
- **Map Viewer** — an in-app renderer for compiled **PNG / SVG / PDF** maps (zoom, fit-to-window, PDF page navigation, full-screen/float). It lists the active thconfig's `export map` outputs in a picker and can auto-show the first map after a build.
- **Embedded 3D viewer** — renders compiled `.lox` / `.3d` models via [CaveView.js](https://github.com/apgeo/CaveView.js) (the enhanced fork SilexGIS uses) inside a native web view (no bundled Chromium); orientation/camera/feature toggles, color-by overlays, full-screen, **click-a-station → jump to `.th` source**, **Show in 3D** with a crosshair and an optional close-up (splays included), and **export as a stand-alone web page**. See [3d-viewer.md](3d-viewer.md).
- **Loch / Aven** launchers and **thbook** PDF page lookup.
- ⚠️ **Blender animation renders** *(experimental — work in progress)* — turn a compiled model into a fly-around video, helical descent, flythrough, stills, or a map pass: ThIDE meshes the model, describes the scene for Blender, and drives your own Blender install headlessly. A **Preview** shows the camera move in seconds; titles, captions, credits, a scale bar and a north arrow are written over the finished frames. See [user-guide/23-blender-animation.md](user-guide/23-blender-animation.md).

## Survey analytics & notes
- Project statistics: length breakdown (surface / underground / duplicate / splay), vertical range with hi/lo stations, horizontal extent; length by survey and by date; team members & trips; fixed points; data-quality checks.
- Charts, team, entrances, and quality tabs; export to **CSV / Markdown / HTML / LaTeX**; on-demand **HTML survey report** and station/shot **table export**.
- **Exploration leads** register and map overlay (continuation flags, QM / lead / `?` comments, dead-ends) with a per-project lifecycle.
- **TODO / QM aggregator** and a per-project **metadata** sidecar.

> Analytics are computed **in-app** from the semantic model so they work live without a compile. They are *preview-quality* (no loop adjustment) — Therion remains the source of truth for adjusted lengths.

## Import / export & GIS
- **Import:** Survex (`.svx`), Compass (`.dat`), DEM (ESRI ASCII → `surface`), and GPX waypoints (→ `fix`).
- **Survey derived from a 3-D model** (STL, PLY, OBJ, glb, XYZ, LAS/LAZ — a scan or mesh with no survey): a mainline, side galleries up to a coverage target, legs near a preferred length checked never to cut through rock, LRUD and splays; optional start point and some or all legs given by you, each checked against the model. The file says it is derived, not measured. Tools → Derive Survey from 3-D Model…, `therion-cli mesh-survey`, MCP `mesh_survey_*`. See [user guide 25](user-guide/25-survey-from-3d-model.md).
- **Export:** entrances and fixed points to **KML / GeoJSON / GPX / CSV**.
- **The whole project as one `.th`** (**Tools ▸ Export as a Single .th File…**, `therion-cli flatten`): one survey with one centreline, equated stations merged, names kept, prefixed or numbered, each shot's magnetic declination (stated, or IGRF of its date) in its compass reading, splays thinned by share or per station, and optionally the fixed points, entrances, station comments, dates and team so the file stands alone.
- **Scaffold a project** around a bare (e.g. TopoDroid) survey `.th`: folder tree, wrapper survey, optional georeference and layout, and a thconfig with the chosen exports.
- `.th2` scaffolding (new scrap; sketch-from-image / `.xvi`) and coordinate transforms (WGS84 ↔ UTM, lat-long).

## Utilities
- Coordinate converter, unit converter, and a **magnetic declination** calculator (WMM/IGRF spherical-harmonic synthesis).

## IDE shell, performance & reliability
- VS-style **dockable** shell with layout and floating-window persistence; a **Welcome** start page (new/open, recent thconfigs/workspaces/files, external-tool links); toast **notifications** with a history bell; tab pin / close-others / reopen-closed; auto-save; pinned & clearable recents.
- Tree virtualization, background indexing, a **persistent symbol index**, large-file guards, and string interning for big projects.
- **Crash recovery** / safe mode with autosaved dirty buffers; opt-in, **local-only** telemetry (off by default).
- Many heavier features are **toggleable** (Preferences ▸ Performance / Extensions / Visualization) so large projects stay responsive.

## Trust & safety
- Binary / oversized-file open guard, delete confirmation (trash vs. permanent), and an external-change banner with side-by-side diff.

## Extensibility & automation
- **`therion-cli`** — headless `validate` / `lint` / `format` / `stats` / `deps` / `gis` / `dump-ast` / `list-stations`, plus `new` (project from a template) and `build` (thconfig × export matrix). See [Usage](usage.md#command-line-tools).
- **`therion-lsp`** — an editor-agnostic Language Server (diagnostics over stdio). See [lsp.md](lsp.md).
- **Script hooks** (see Automation above) and a **semantic-rule plugin loader** (`ISemanticRule` DLLs). See [plugins.md](plugins.md).
- ⚠️ **AI assistants over MCP** *(experimental — work in progress)* — a built-in **Assistant** panel driven by a local model, plus `therion-mcp`, which exposes ThIDE's parser, semantics, and workspace engines over the [Model Context Protocol](https://modelcontextprotocol.io) so an assistant can answer questions about a project without you pasting files into a chat. Read-only by default, opt-in write tools behind an approval gate (previews run without asking). The assistant's instructions carry a **skill pack** (built-in, your notes, the project's; `therion-mcp skills print` for other hosts), and a **data policy** chosen on first use decides what reaches the model: everything, nothing from the project, or results with values blanked out. See [mcp-host-setup.md](mcp-host-setup.md) and [user-guide/20-extensibility.md](user-guide/20-extensibility.md#ai-assistants-mcp).
