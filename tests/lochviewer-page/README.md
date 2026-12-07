# LochViewer host page spec

Checks ThIDE's LochViewer page (`ThIDE/Assets/lochviewer/`) against the vendored library
(`ThIDE/Vendor/lochviewer/lib/`) in Chromium and WebKit, with Playwright. `server.mjs` serves the same paths as
ThIDE's asset host; a stub `invokeCSharpAction` records the messages the page sends to ThIDE, and the tests call
the `cv*` functions the way ThIDE's `InvokeScript` does.

```sh
cd tests/lochviewer-page
npm ci
npx playwright install chromium webkit   # once
npx playwright test
```

Covered: the twelve `cv*` functions exist before `ready`; `ready` carries the capabilities, colorings and option
keys; a sample opens and is drawn; a clicked station is forwarded; Show in 3D (station, survey, `name@survey`,
missing name, splay end); the toolbar calls; the view kept across a projection change and a resize; failed loads
(unreadable, unsupported, missing); a newer load superseding an older one; `destroy()` and a second mount;
Esc forwarding; no WebGL. With a model open and a station pressed, no request leaves the page's origin (router
and resource record) and the policy refuses nothing; the toolbar test allows only WebKit's `<select>` report.

The real web view (WebKitGTK) is driven by `tests/ThIDE.UiTests/LochViewerTests.cs`. Fixtures are invented models
only (`fixtures/README.md`).
