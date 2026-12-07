# LochViewer (dankez-caveview), vendored

The second 3D viewer of the 3D Viewer panel (Preferences ▸ Visualization ▸ 3D viewer engine). ThIDE's host
page is `ThIDE/Assets/lochviewer/`; the asset host serves this `lib/` folder under `/lochviewer/lib/`.

| | |
|---|---|
| release | **v2.5.15-slx.6** (the viewer reports `2.5.15+d6df9d15`) |
| source | fork `apgeo/CaveView.js`, branch `modernized/component`, commit `d6df9d15`, tag `v2.5.15-slx.6` |
| taken from | the component desk on the development machine, `releases/v2.5.15-slx.6/` |
| `lib/` | 27 files, 4,301,682 bytes, copied whole and unchanged; `lib.SHA256SUMS` beside it |
| licence | `lib/licenses/` — LochViewer itself, its fonts, and `THIRD-PARTY-NOTICES.txt` for the bundled packages (one of them, `lerc`, Apache-2.0: `LICENSE-Apache-2.0.txt`) |

Rules (from the component desk):

- **Copy the folder whole, never edit it.** A change the viewer needs is asked of the component, not patched here.
  `LochViewerLibraryTests` fails on a changed, missing or extra file.
- **No end-of-line conversion.** Two licence files have CRLF line endings; `.gitattributes` marks this folder
  `-text` so a checkout on any system keeps the checksums.
- The library is imported by address as a native ES module (`/lochviewer/lib/lochviewer.js`), never bundled.
  The asset host serves `.js` as JavaScript and `.woff2` as `font/woff2`; the page runs under
  `default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self' blob: data:;
  worker-src 'self'; connect-src 'self' blob:`.

To update: replace `lib/` and `lib.SHA256SUMS` with the new release's, run `sha256sum -c lib.SHA256SUMS` inside
`lib/`, update the table above and `LochViewerLibrary.Version`, and read the release's CHANGELOG for what the host
page has to change.
