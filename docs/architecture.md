# Architecture

> [Documentation index](README.md) · [Project README](../README.md)

The codebase is split into **fully decoupled** layers. The lower layers have **no UI / no Avalonia / no platform** dependencies and are reusable from a CLI, an LSP server, a web host, or tests. The desktop app depends only on the abstractions layer and wires concrete implementations at its composition root.

```
┌──────────────────────────────────────────────────────────────┐
│  ThIDE                  Avalonia desktop app (UI)            │
│  Views / ViewModels / DI composition root                    │
└───────────────────────────▲──────────────────────────────────┘
                            │ (interfaces only)
┌──────────────────────────────────────────────────────────────┐
│  Therion.Workspace           in-memory project / session     │
│  Therion.Build               drives the Therion toolchain    │
│  Therion.Semantics           cross-file model + indexes      │
│  Therion.Syntax              per-file lexer/parser + AST     │
│  Therion.Core                primitives (SourceSpan, …)      │
│  Therion.Processing.Abstractions   public interfaces         │
└──────────────────────────────────────────────────────────────┘
```

| Project | Kind | Purpose |
|---|---|---|
| [src/Therion.Core](../src/Therion.Core) | library | Primitives: `SourceSpan`, `Diagnostic`, units, identifiers, interners. Zero deps. |
| [src/Therion.Syntax](../src/Therion.Syntax) | library | Lexers + [Superpower](https://github.com/datalust/superpower) parsers for `.th` / `.th2` / `.thconfig` / `.xvi`; ASTs; encoding & coordinate-system handling. |
| [src/Therion.Semantics](../src/Therion.Semantics) | library | Cross-file resolution, symbol tables, validation passes, analytics, GIS export. |
| [src/Therion.Workspace](../src/Therion.Workspace) | library | Project/session model, file watching, caching, importers (Survex / Compass / DEM / GPX). |
| [src/Therion.Build](../src/Therion.Build) | library | Therion toolchain discovery, compilation, output parsing, viewer launching. |
| [src/Therion.Processing.Abstractions](../src/Therion.Processing.Abstractions) | library | Public interfaces consumed by the UI and other hosts. |
| [src/Therion.Cli](../src/Therion.Cli) | tool (`therion-cli`) | Headless validation / lint / format / stats / deps / GIS. |
| [src/Therion.Lsp](../src/Therion.Lsp) | tool (`therion-lsp`) | Language Server (diagnostics over stdio). |
| [ThIDE](../ThIDE) | app | Avalonia 12 desktop UI (MVVM, CommunityToolkit.Mvvm). |
| `tests/**` | tests | xUnit suites, including a corpus of real-world Therion projects. |

**Stack:** .NET 10 (LTS; the reusable libraries also build for .NET 8) · Avalonia 12 · Superpower (parsing) · Dock.Avalonia (docking) · CaveView.js (3D) · Svg.Skia / Docnet (map & PDF rendering). Therion is pinned to **v6.4.1** in [TherionVersion.json](../TherionVersion.json).

## Reusing the libraries

The `src/**` libraries are designed to be reused independently of the desktop app — parse Therion files, build a cross-file model, run analytics, or export GIS from your own .NET program. They are licensed under **MPL-2.0** (file-level copyleft), so they can be embedded in closed-source or differently-licensed tools, and remain compatible with GPL-3.0 / AGPL-3.0 projects. See [LICENSING.md](../LICENSING.md).

The libraries build for **.NET 10** and **.NET 8** (`net10.0`, `net8.0`): a program on .NET 10 gets the `net10.0` build, one on .NET 8 or 9 the `net8.0` build ([Directory.Build.props](../Directory.Build.props)).

## Keeping the UI responsive

Rules the desktop app follows so large projects stay usable; new panels should follow them too.

- **Panels rebuild only while they are on screen.** A panel's view model owns a `RefreshGate`
  (`ThIDE/Services/RefreshGate.cs`); project events call `Gate.Request()`, which only marks the panel
  stale. The view reports when it is on screen with `PanelShownTracker.Track(...)`
  (`ThIDE/Views/Docking/PanelShownTracker.cs`); a stale panel rebuilds when it is shown, and while
  shown once per burst of events, at `Background` priority so input and painting go first.
  Explicit user commands (Refresh) call `Gate.RefreshNow()`.
- **Heavy rebuilds run off the UI thread.** `RefreshGate.Computed(prepare, apply)` splits a rebuild:
  `prepare` runs on the UI thread and captures what the job needs (the immutable
  `WorkspaceSemanticModel` snapshot, filters, view options); the job runs on a pool thread and returns
  an immutable result; `apply` swaps it in on the UI thread. A newer request cancels the older job and
  its result is dropped. Never read view-model state or touch controls inside the job.
- **Services that compute something only a panel needs ask whether it is shown** —
  `PanelPresence.IsShown(key)` (e.g. live leads while typing only when the Leads panel is shown).
- **Measure it.** Wrap a feature's work in `PerfProbe.Measure("Feature")`; named gates do it for
  their builds (`Name` and `Name.build`). `UiResponsivenessMonitor` posts an `Input`-priority beat
  every 100 ms and records how late it ran (stutter > 0.1 s, freeze > 0.5 s, hang > 2 s, the last
  logged) with the probes that overlapped it. Help → Performance shows both. Only feature names and
  times are kept, in memory.
- **Guard the gains with ceilings**: `tests/ThIDE.Tests/PerformanceCeilingTests.cs` times the hot
  paths on synthetic data, alone (a non-parallel collection), with generous limits.

### Settings layers and performance profiles

`AppSettingsService` keeps the user's own settings (`User`, what `settings.json` holds) and serves the
**effective** settings (`Current`) built at read time: built-in defaults → the user's settings → the
default profile (`DefaultPerformanceProfile`; `Auto` = *Large project* for a large project) → the
project's own profile → the project's own changes (`ProjectPerformance`, keyed by project folder).
With no project open only the first two layers apply.
Profiles and the settings they may override (`PerformanceKnob`) are in
`ThIDE/Services/Performance/PerformanceProfiles.cs`. Code reads `Current` as before; writing settings
back goes through `PerformanceProfiles.Split`, so a setting a profile controls that the caller left
unchanged keeps the user's own value, and one the caller changed becomes the project's own change.
Readers never lock: the user's settings, the effective ones and the project they are for are published
together as one immutable set, so a read on the UI thread never waits for a save writing the file.
Project keys go through `ProjectRoots` (file-system comparison, no trailing separator).
`PerformanceAdvisor` follows the open project (`SetActiveProject`) from its `RootChanged`, before the
graph is built, and refines the size on `Changed`; it suggests a lighter profile, judging only the
stalls and typing since the project's first graph. A writer that shows settings for a while
(Preferences) saves a setting a profile controls only when it was edited there, because the profile
in force may change while it is open.
