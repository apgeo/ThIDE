# Therion.CaveView — changes for consumers

## 2026-12 — CaveView.js 2.9.0-slx.29: a single shaft can be turned and moved

- The runtime moves from slx.27 to slx.29 (`CaveViewRuntime.Version`). Additive only, nothing to migrate.
- Fixed: a model with no size in plan (a single vertical shaft, a single station) went blank at the
  first drag.
- New in the viewer (slx.28): `viewer.setLegColors([{ from, to, color }], { dashed })` draws single legs
  in the colours the application gives; `null` takes them away. `CV2.LEG_COLORS` flags it.

## 2026-12 — built for .NET 10 as well as .NET 8

### Build change
- The library now builds for `net10.0` and `net8.0` (it was `net8.0` only). A consumer on .NET 10
  gets the `net10.0` build; one on .NET 8 or 9 still gets the `net8.0` build. The public API, the
  type names and the behaviour are the same in both.
- Migration: none in code. A consumer that builds the library from source (a `ProjectReference`)
  compiles the `net10.0` build from now on, and its restore also covers the `net8.0` one. A
  consumer that audits packages sees the graph of the `net10.0` build: packages that .NET 10
  already contains are left out of it.

## 2026-12 — CaveView.js 2.9.0-slx.27: picking a point of the walls

- The runtime moves from slx.26 to slx.27 (`CaveViewRuntime.Version`). Additive only, nothing to migrate.
- New in the viewer: `viewer.pickSurface(clientX, clientY)` answers the point of the displayed walls
  (scraps, passage walls, an imported model) under a point of the screen, in the coordinates
  `station.coordinates()` gives, with the surface normal; with `viewer.surfacePicking = true` a click or
  tap on the walls dispatches a `surface` event with that point (a drag that turns the model does not);
  `addLiveMarker(id, { position: [x, y, z] })` places a marker at a point. `CV2.SURFACE_PICKING` flags it.

## 2026-12 — CaveView.js 2.9.0-slx.26; the station mark is the viewer's own

- The runtime moves from slx.23 to slx.26. `CaveViewRuntime.Version` is `2.9.0-slx.26`.
- `Page/assets/station-mark.js` is **removed**: the crosshair it drew is part of CaveView since slx.24.
  Call `viewer.showStation(name, { closeUp, span, splay, label })` in place of `mark.show(name, { zoom,
  span, splay, label })` (it answers the same `{ kind, name, splay, angle }`), `viewer.markStation(name)`
  in place of `mark.mark(name)` and `viewer.clearStationMark()` in place of `mark.clear()`. The mark is
  drawn in the viewer's container, so no overlay element is needed; restyle it with the
  `--cv-station-mark-*` CSS properties.
- The exported page no longer writes `assets/station-mark.js`, and `window.CavePage` no longer has `mark`
  (use `CavePage.viewer`).

## 2026-11 — first version on main

New library: `CaveViewRuntime` (the CaveView.js fork runtime as embedded resources),
`ModelPageExporter` (stand-alone web page for one model), `ModelPlaces` and
`Page/assets/station-mark.js`. See [README.md](README.md). Nothing to migrate.
