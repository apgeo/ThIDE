# ThIDE

A cross-platform desktop **workbench / IDE for [Therion](https://therion.speleo.sk/) cave-survey projects** — modern editor tooling, a cross-file semantic model, survey analytics, syntax checking / highlighting for the `.th` / `.th2` / `.thconfig` / `.xvi` file formats, Therion compile integration, and 3D view of resulted models. Download from [releases page](https://github.com/apgeo/ThIDE/releases). 

![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)
![UI](https://img.shields.io/badge/UI-Avalonia%2012-7B61FF)
![Platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux-informational)
![License](https://img.shields.io/badge/license-MPL--2.0%20(libs)%20%2F%20GPL--3.0--or--later%20(app)-blue)
![Therion](https://img.shields.io/badge/Therion-v6.4.1-2E7D32)

> ThIDE is an independent IDE that *understands* the Therion languages and *drives* the Therion toolchain — it does not replace it. The core libraries are a C# implementation of the Therion file **formats**; the actual cave compilation is delegated to your installed `therion` binary. ThIDE is not affiliated with or endorsed by the Therion project.

---

## Highlights

- **Semantic editor** for `.th`, `.th2`, `.thconfig`, and `.xvi` — syntax highlighting, context-aware autocomplete, hover docs, folding, diagnostic squiggles, and an overview ruler, built on AvaloniaEdit.
- **Cross-file logical model** with **go-to-definition**, **find-references**, and **rename** across an entire project.
- **Project-wide repairs with a preview** — Quick Fix (`Ctrl+.`) and *Fix all* from the Diagnostics panel, **Format all files**, **Normalize project**, **Renumber stations**, **Suggest equates**, and **Add unreferenced scraps to maps**; every multi-file change is listed before it is applied and undone in one step.
- **Templates & snippets** — **New from Template** (single cave, karst area, expedition, or your club's own folder / `.zip`), **New File** from file templates, **New Trip** prefilled from your latest trip, and snippets with tab-stop fields and variables (date, recent team, next station).
- **Build & run** the real Therion toolchain with streaming output, cancellation, and clickable `file:line` diagnostics — then open results in **Loch / Aven** or the built-in viewers.
- **Map / scrap editing** of .th2 files is provided by integration of Mapiah.
- **Live 2D centreline preview** and an **embedded 3D model viewer** ([CaveView.js](docs/3d-viewer.md), an enhanced fork) with station-pick → jump-to-source, **Show in 3D View** from a station in the editor or the station grid, and **export of a model as a stand-alone web page**.
- **Survey analytics** — length breakdowns, vertical/horizontal extents, team rollups, fixed points, data-quality, and exploration **leads**.
- **[Structural geology](docs/user-guide/15-structural-geology.md)** — turn shots taken along a fault, bedding plane, or joint into **strike / dip** measurements: detect them from station names, comments, or flags, fit planes with an RMS quality figure, optionally correct to true north, and plot the planes as discs in 3D.
- **Import / export & GIS** — Survex, Compass, DEM, and GPX import; entrance/fix export to KML / GeoJSON / GPX / CSV.
- **From the field to the project** — **Paste as shot data** (spreadsheet, CSV, PocketTopo or DistoX tables → a Therion `data` block), **[Link survey file](docs/user-guide/24-linking-surveys.md)** (pick the station where a new survey ties in; ThIDE writes the `input` and `equate` lines), an opt-in **incoming folder** that offers phone exports for import as they arrive, and **Scaffold Project** around a bare TopoDroid survey.
- **Automation** — an Automation panel for **project tasks** (with problem matchers), **hooks** on open / save / build events, **macros** of tool calls run with a preview first, and **batch builds** of several thconfigs; commands a project defines run only after you trust its folder.
- **Extensible & scriptable** — a headless CLI (`therion-cli build`, `new`, `import`, `flatten`, `report`, `format --check` and more), an editor-agnostic **LSP** server, and a semantic-rule plugin loader.
- **Reliability** — crash recovery of unsaved buffers, external-change detection, and a confirmation before destructive resets.
- **Cross-platform** (Windows / macOS / Linux), localized in **English and Romanian** — the app, its diagnostics, and the [user guide](docs/ro/user-guide/README.md) (additions are welcome).
- ⚠️ **[Blender animation renders](docs/user-guide/23-blender-animation.md)** *(experimental — work in progress)* — turn a compiled model into a fly-around video, helical descent, flythrough, or documentation stills, rendered headlessly by your own Blender install.
- ⚠️ **[AI assistants over MCP](docs/user-guide/20-extensibility.md#ai-assistants-mcp)** *(experimental — work in progress)* — a built-in Assistant panel driven by a **local** model, and a `therion-mcp` server that lets an assistant answer questions about your project without you pasting files into a chat.

A complete feature reference: **[docs/features.md](docs/features.md)**. A quick view in: **[docs/screenshots.md](docs/screenshots.md)**.

---
The application is in an alpha development stage: there are known bugs to be fixed, UI evolves, features are tested to varying degrees, and testing on Linux and macOS was sparse.

---

## Getting started

### Prerequisites
- **.NET 10 SDK** (`10.0.x`). The libraries still build for .NET 8 as well (see [Reusing the libraries](docs/architecture.md#reusing-the-libraries)).
- A platform web engine for the optional 3D viewer: WebView2 (bundled on Windows 11 / modern Edge), WKWebView (built into macOS), or WebKitGTK on Linux (`apt install libwebkit2gtk-4.1-0`).
- The external **Therion toolchain** for compiling (see [External tools](docs/usage.md#external-tools)).

### Build

```sh
git clone <your-fork-url> ThIDE
cd ThIDE
dotnet restore ThIDE.sln
# -m:1 is required: the full solution OOMs MSBuild under parallel builds.
dotnet build ThIDE.sln -m:1 -c Release
```

### Run the app

```sh
dotnet run --project ThIDE
```

### Test

```sh
dotnet test ThIDE.sln -m:1 -c Release
```

> The CI matrix builds and tests on Windows, Linux, and macOS — see [.github/workflows/ci.yml](.github/workflows/ci.yml).

---

## Documentation

Full documentation hosted in the [`docs/`](docs/README.md) folder:

- **[User Guide](docs/user-guide/README.md)** — task-oriented manual for cavers/end users. Also in Romanian: **[Ghidul utilizatorului](docs/ro/user-guide/README.md)**.
- **[Features](docs/features.md)** — the complete feature reference.
- **[Architecture](docs/architecture.md)** — layer design, project layout, and reusing the libraries.
- **[Usage](docs/usage.md)** — external tools, the command-line tools, and configuration & data locations.

Topic guides: [3D viewer](docs/3d-viewer.md) · [Diagnostics](docs/diagnostics.md) · [LSP](docs/lsp.md) · [Plugins](docs/plugins.md) · [Release](docs/release.md) — full index in [docs/README.md](docs/README.md).

---

## Contributing

Contributions are welcome — just open a pull request. See [CONTRIBUTING.md](CONTRIBUTING.md).

---

## License

ThIDE is dual-licensed: **Reusable libraries** (`src/**`) — **MPL-2.0**;  The IDE **Application** (`ThIDE/**`) — **GPL-3.0-or-later** . Full texts live in each project's `LICENSE` file (libraries) and the repository-root [LICENSE](LICENSE) (app). Further notes on licensing in [LICENSING.md](LICENSING.md).

---

## Acknowledgements

- The **[Therion](https://therion.speleo.sk/)** project — the cave-surveying system this tool targets.
- The **[Survex](https://github.com/ojwb/survex/)** project, [survex.com](https://survex.com/) .
- **[CaveView.js](https://github.com/apgeo/CaveView.js)** (fork of [aardgoose/CaveView.js](https://github.com/aardgoose/CaveView.js)) — the embedded 3D model renderer and the exported web pages.
- **[Mapiah](https://github.com/rsevero/mapiah)** project, [flathub](https://flathub.org/en/apps/io.github.rsevero.mapiah) — the .th2 visual map / scrap editor.
- **[Avalonia](https://avaloniaui.net/)**, **[AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit)**, **[Dock.Avalonia](https://github.com/wieslawsoltes/Dock)**, **[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)**, **Svg.Skia**, and **Docnet** — some of the libraries ThIDE is built on.
