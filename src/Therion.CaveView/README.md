# Therion.CaveView

The [CaveView.js](https://github.com/apgeo/CaveView.js) 3D survey viewer for .NET hosts, and a
stand-alone web page written around it.

- **`CaveViewRuntime`** — the viewer runtime (bundle, workers, stylesheet, logo, WebGL detector,
  interface catalogues) as embedded resources, by relative path. Serve them as the viewer's `home`
  directory. ThIDE's 3D viewer serves them from its loopback host.
- **`ModelPageExporter`** — writes a folder that shows one model on any static web server:
  `index.html`, `assets/` (the page's script and stylesheet),
  `caveview/<version>/` (the runtime) and `model/`. `Plan()` lists the files without writing,
  `WriteToDirectory()` and `WriteZip()` write them.
- **`ModelPlaces`** — the entrances and commented stations of a `.lox` / `.3d` file, named by the
  path CaveView gives them, as the places a page lists.

```csharp
var model = ModelPageModel.FromFile("cave.lox");
var options = new ModelPageOptions
{
    Title = "Peștera Mare",
    Description = "Survey 2019–2026",
    Language = "ro",
    Places = ModelPlaces.FromFile("cave.lox"),
};
ModelPageExporter.WriteToDirectory(model, options, "out/pestera-mare");   // or WriteZip(model, options, stream)
```

A page links to a station with `index.html#station=<full name>`; other links on a page holding the
model can fly it with `<a href="#" data-station="<full name>">`. A page opened straight from a disk
(`file://`) cannot fetch its model: serve the folder, or export with `EmbedModel = true`.

## The vendored runtime

`Runtime/` is a subset of the fork's build: `js/CaveView2.min.js`, `js/workers/*.js` (without their
`.min` twins, which nothing asks for), `css/caveview.css`, `images/logo.svg`, `lib/Detector.js`,
`lib/lang-{ro,it,sl}.json` and the MIT `LICENSE`.

| | |
|---|---|
| version | **2.9.0-slx.29** (`CaveViewRuntime.Version`, and `CV2.VERSION` in the bundle) |
| source | `apgeo/CaveView.js`, branch `silexgis`, commit `09acf7bc` |
| `js/CaveView2.min.js` | SHA-256 `1f0e865df90c821cb7fc5e731e97fa1d6a69f2e74714e4b21889fe627e45dcf7` |

slx.22 added over slx.21: `focusStation(ref, { span })` — a close-up of a station;
`getStationScreenPosition(ref, offset)` and `getStationSplays(ref)` — where to draw a host's own mark;
and the side panel's information page no longer throws for a model loaded through `loadCave()`.
slx.23 adds a live marker placed at a splay's far end (`{ station, offset }`, flagged by
`CV2.LIVE_MARKER_OFFSETS`), and on touch a station is selected as the tap ends rather than as it begins,
so turning the model from a station selects nothing (`CV2.STATION_SELECTED_ON_TAP`).
slx.24 takes in the crosshair this library used to draw itself (`station-mark.js`, now removed):
`markStation()` / `clearStationMark()`, and `showStation()`, which resolves a name written against a
parent or child survey, matches a splay to its measured direction, flies there and marks it
(`CV2.STATION_MARK`). The mark draws itself inside the viewer's container, styled by the
`--cv-station-mark-*` CSS properties. slx.25 translates the toolbar's titles (from the catalogues) and
covers the window when the browser refuses fullscreen; slx.26 spells the Romanian height shading
*înălțime* and keeps the dial read-outs inside the view at any `hudScale`. slx.27 reports the point of
the walls a reader clicks: `pickSurface(x, y)`, the `surfacePicking` switch and its `surface` event, and a
live marker placed at a point given by its coordinates (`{ position: [x, y, z] }`), all flagged by
`CV2.SURFACE_PICKING`. slx.28 draws single legs in colours the application gives, `setLegColors()`
(`CV2.LEG_COLORS`); slx.29 keeps the camera usable on a model with no size in plan, such as a single
vertical shaft. Only the bundle differs from slx.26.

To update: build the fork (`npm ci && npm run build`, then `npm test`), copy the subset above from its
`build/CaveView/` into `Runtime/`, set `CaveViewRuntime.Version` to the new distribution version (a test
checks the bundle names it), and update the table above. Do not edit the vendored files in place: a
change belongs in the fork, under a new version.
