# Releasing ThIDE

## Release channel

Pushing a `v*` tag (e.g. `v0.3.0`) triggers [`.github/workflows/release.yml`](../.github/workflows/release.yml),
which builds **self-contained, single-file, ReadyToRun** .NET 10 publishes for:

- `win-x64`
- `linux-x64`
- `osx-arm64`

Each is archived (`.zip` on Windows, `.tar.gz` on Unix), uploaded as a workflow artifact, and — for
tag builds — attached to the corresponding GitHub Release.

```bash
git tag v0.3.0
git push origin v0.3.0
```

**ReadyToRun** (set in `ThIDE/ThIDE.csproj` for every publish with a runtime identifier) puts
precompiled code in the package. Measured on Windows (2026-12-19): the main window appears after
1.3 s instead of 2.7 s; the cost is size (`ThIDE.exe` 235 MB instead of 137 MB, the Linux tar.gz
106 MB instead of 68 MB). Hot code is still recompiled by the JIT at run time, so steady-state speed,
debugging and crash stack traces are unchanged. `-p:PublishReadyToRun=false` gives the smaller build.

`workflow_dispatch` lets you produce the artifacts without cutting a release.

## Installers

Alongside the portable archives, the same workflow builds a **native installer** for Windows and
Linux (the tooling and local build scripts live in [`/build`](../build/README.md)):

| Platform | Artifact | Built with |
|----------|----------|------------|
| Windows  | `ThIDE-Setup-<ver>.exe` | Inno Setup (`build/windows/ThIDE.iss`) |
| Linux    | `thide_<ver>_amd64.deb` | `dpkg-deb` (`build/linux/build-deb.sh`) |
| Linux    | `ThIDE-<ver>-x86_64.AppImage` | `appimagetool` (`build/linux/build-appimage.sh`) |
| macOS    | `ThIDE-osx-arm64.tar.gz` (portable — no installer yet) | — |

The installers wrap the self-contained publish (no system .NET needed), create a menu shortcut, and
register the Therion file types (`.th .th2 .thconfig .thc .thl .xvi`). The `.deb` and the Windows
setup uninstall cleanly (Add/Remove Programs; `apt remove thide`); the **AppImage** is a
portable, install-free single executable for users who don't want a system package. The registered
file types are kept in sync with the app's `FileAssociationCatalog` by
`InstallerAssociationConsistencyTests`. Version is derived from the `v*` tag. To build one by hand,
see [build/README.md](../build/README.md).

## Code signing & notarization (manual / secrets-gated)

Signing requires certificates that must live in CI secrets, so it is intentionally **not** wired
into the workflow above. Add it per platform when certs are available:

- **Windows** — Authenticode sign the published `.exe` **and** the generated `ThIDE-Setup-*.exe`
  with `signtool` using a code-signing cert (`AzureSignTool` works well with a cert in Key Vault). Sign
  the app exe before running Inno Setup, then sign the resulting installer.
- **macOS** — sign with a Developer ID Application cert (`codesign --deep --options runtime`), then
  notarize with `xcrun notarytool` and `staple`. Package as a `.dmg`.
- **Linux** — package as an `AppImage` (or `.deb`/`.rpm`); optionally GPG-sign the artifact.

Store the cert/password as repo secrets and add a signing step after *Publish* and before *Archive*.

## Auto-update

The app is distributed as self-contained builds, so an updater only needs to compare versions and
fetch the newer archive:

1. On launch (opt-in), query the GitHub Releases API (`/releases/latest`) and compare its tag to the
   running assembly version.
2. If newer, surface a notification (the UX-07 toast/bell center is the natural surface) linking to
   the release, or download + swap on next restart.

For a turnkey updater, [Velopack](https://github.com/velopack/velopack) (successor to Squirrel)
integrates with this single-file publish model and handles delta updates and the restart dance; it
can be added later without changing the release workflow's artifacts.
