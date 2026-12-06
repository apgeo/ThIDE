# Therion.CaveView — changes for consumers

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
