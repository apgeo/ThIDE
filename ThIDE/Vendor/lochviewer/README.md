# LochViewer (dankez-caveview), vendored

The second 3D viewer of the 3D Viewer panel (Preferences ▸ Visualization ▸ 3D viewer engine). ThIDE's host
page is `ThIDE/Assets/lochviewer/`; the asset host serves this `lib/` folder under `/lochviewer/lib/`.

| | |
|---|---|
| release | **v2.5.28-slx.13** (the viewer reports `2.5.28+d4fa6e04`), on upstream LochViewer 2.5.28 (`9e0db9ea`, 2026-12-22) |
| source | fork `apgeo/CaveView.js`, branch `modernized/component`, commit `d4fa6e04`, tag `v2.5.28-slx.13` |
| taken from | the component desk on the development machine, `releases/v2.5.28-slx.13/` |
| `lib/` | 31 files, 3,485,843 bytes, copied whole and unchanged; `lib.SHA256SUMS` beside it |
| licence | `lib/licenses/` — LochViewer itself, its fonts, and `THIRD-PARTY-NOTICES.txt` for the bundled packages (one of them, `lerc`, Apache-2.0: `LICENSE-Apache-2.0.txt`) |

Rules (from the component desk):

- **Copy the folder whole, never edit it.** A change the viewer needs is asked of the component, not patched here.
  `LochViewerLibraryTests` fails on a changed, missing or extra file.
- **No end-of-line conversion.** Two licence files have CRLF line endings; `.gitattributes` marks this folder
  `-text` so a checkout on any system keeps the checksums.
- The library is imported by address as a native ES module (`/lochviewer/lib/lochviewer.js`), never bundled.
  The asset host serves `.js` as JavaScript, `.woff2` as `font/woff2` and `.webp` (the wall texture, since slx.13) as
  `image/webp`; the page runs under
  `default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self' blob: data:;
  worker-src 'self'; connect-src 'self' blob:`.

To update: replace `lib/` and `lib.SHA256SUMS` with the new release's, run `sha256sum -c lib.SHA256SUMS` inside
`lib/`, update the table above, `LochViewerLibrary.Version` and `Commit`, the file count and file names in
`LochViewerHostTests` and the version in `tests/lochviewer-page`, and read the release's CHANGELOG for what the host
page has to change.
