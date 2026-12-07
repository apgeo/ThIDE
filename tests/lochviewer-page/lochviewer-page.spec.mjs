// ThIDE's LochViewer host page (ThIDE/Assets/lochviewer/) in Chromium and WebKit, against the vendored
// library and invented sample models. The page talks to ThIDE through window.invokeCSharpAction, which a
// NativeWebView injects; here a stub records each message, and the test calls the cv* functions as ThIDE's
// InvokeScript does. What the component asks of every consumer (its ACCEPTANCE.md) and of ThIDE is checked
// here, apart from the real web view, which the UI tests drive (tests/ThIDE.UiTests).
import { test, expect } from '@playwright/test';
import { startServer } from './server.mjs';

const CV_FUNCTIONS = ['cvClear', 'cvClearMark', 'cvLoadModel', 'cvResetView', 'cvResize', 'cvSetCamera',
  'cvSetFullscreen', 'cvSetShading', 'cvSetSidebar', 'cvSetView', 'cvShow', 'cvToggle'];

let server;
test.beforeAll(async () => { server = await startServer(); });
test.afterAll(async () => { await server?.close(); });

/** Opens the page with the bridge stub, a request watch and a policy-violation record. */
async function openPage(page, { query = '', before } = {}) {
  const offOrigin = [];
  await page.context().route('**/*', (route) => {
    const url = route.request().url();
    if (url.startsWith(server.origin + '/') || url.startsWith('blob:') || url.startsWith('data:')) return route.continue();
    offOrigin.push(url);
    return route.abort();
  });
  await page.addInitScript((names) => {
    window.__msgs = [];
    window.__violations = [];
    window.__early = {};
    window.invokeCSharpAction = (json) => {
      const m = JSON.parse(json);
      // what existed when the page first said 'ready'
      if (m.type === 'ready' && !window.__early.atReady) window.__early.atReady = names.filter((n) => typeof window[n] === 'function');
      window.__msgs.push(m);
    };
    document.addEventListener('securitypolicyviolation', (e) => window.__violations.push(e.violatedDirective + ' ' + (e.blockedURI || '')));
    document.addEventListener('DOMContentLoaded', () => {
      window.__early.atDomContentLoaded = names.filter((n) => typeof window[n] === 'function');
      try { window.cvResize(); window.__early.resizeEarly = 'ok'; } catch (e) { window.__early.resizeEarly = String(e); }
    });
  }, CV_FUNCTIONS);
  if (before) await before(page);
  await page.goto(server.origin + '/lochviewer.html' + query);
  return { offOrigin };
}

const messages = (page, type) => page.evaluate((t) => window.__msgs.filter((m) => !t || m.type === t), type);
const waitFor = (page, type, n = 1) =>
  page.waitForFunction(([t, k]) => window.__msgs.filter((m) => m.type === t).length >= k, [type, n]);
const clearMessages = (page) => page.evaluate(() => { window.__msgs.length = 0; });

async function load(page, file = 'test_simple.lox') {
  const before = (await messages(page, 'loaded')).length + (await messages(page, 'alert')).length;
  await page.evaluate((f) => window.cvLoadModel(f), file);
  await page.waitForFunction((k) => window.__msgs.filter((m) => m.type === 'loaded' || m.type === 'alert').length > k, before);
  const last = (await messages(page)).filter((m) => m.type === 'loaded' || m.type === 'alert').at(-1);
  return last;
}

async function showAndWait(page, name, opts) {
  const n = (await messages(page, 'shown')).length;
  await page.evaluate(([t, o]) => window.cvShow(t, o), [name, opts]);
  await waitFor(page, 'shown', n + 1);
  return (await messages(page, 'shown')).at(-1);
}

test('the twelve cv* functions exist before ready, and ready carries what the viewer can do', async ({ page }) => {
  await openPage(page);
  await waitFor(page, 'ready');
  const early = await page.evaluate(() => window.__early);
  expect(early.atDomContentLoaded).toEqual(CV_FUNCTIONS);
  expect(early.atReady).toEqual(CV_FUNCTIONS);
  expect(early.resizeEarly).toBe('ok');   // ThIDE calls cvResize as soon as the panel is laid out

  const [ready] = await messages(page, 'ready');
  expect(ready.engine).toBe('lochviewer');
  expect(ready.version).toBe('2.5.15+4bb727a0');
  expect(ready.capabilities).toEqual(expect.arrayContaining(['open', 'stationPick', 'views', 'camera', 'focus', 'mark', 'resolveRef', 'close', 'options']));
  expect(ready.shadings).toEqual(expect.arrayContaining(['height', 'survey', 'length', 'inclination', 'single']));
  expect(ready.options).toEqual(expect.arrayContaining(['walls', 'splays', 'surfaceLegs', 'stations', 'stationLabels', 'entrances', 'box', 'autoRotate', 'hud', 'projection']));
  expect(ready.options).not.toContain('light');   // ThIDE greys its "Light" toggle out
});

test('a model opens, is drawn, and a clicked station is forwarded to ThIDE; nothing leaves the origin', async ({ page }) => {
  const { offOrigin } = await openPage(page);
  await waitFor(page, 'ready');
  const loaded = await load(page);
  expect(loaded).toMatchObject({ type: 'loaded', format: '.lox', stations: 4, stationRefs: true });
  await page.evaluate(() => window.lvHost.controller.whenDrawn());

  // focus puts the station in the middle of the view; a click there is the station
  const shown = await showAndWait(page, 'dvojzavrt.1', { zoom: true });
  expect(shown).toMatchObject({ kind: 'station', name: 'dvojzavrt.1', splay: null });
  await clearMessages(page);
  const box = await page.locator('#viewer').boundingBox();
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
  await waitFor(page, 'station');
  const [pick] = await messages(page, 'station');
  expect(pick).toMatchObject({ station: 'dvojzavrt.1', name: '1' });
  expect(typeof pick.x).toBe('number');

  // with the station squares off (ThIDE's default) the same click is still the station (slx.7, amendment 50)
  await page.evaluate(() => window.cvToggle('stations', false));
  expect(await page.evaluate(() => window.lvHost.controller.getOptions().stations)).toBe(false);
  await page.waitForTimeout(800);   // not a double click with the one before
  await clearMessages(page);
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
  await waitFor(page, 'station');
  expect((await messages(page, 'station'))[0]).toMatchObject({ station: 'dvojzavrt.1' });

  // Acceptance 3: no request off the page's origin, in the router or in the page's resource record
  const resources = await page.evaluate(() => performance.getEntriesByType('resource').map((e) => e.name));
  expect(offOrigin).toEqual([]);
  expect(resources.filter((u) => !u.startsWith(server.origin + '/') && !u.startsWith('blob:') && !u.startsWith('data:'))).toEqual([]);
  expect(await page.evaluate(() => window.__violations)).toEqual([]);
  expect(await messages(page, 'error')).toEqual([]);
});

test('Show in 3D: a station, a survey, a name the model lacks, and the end of a splay', async ({ page }) => {
  await openPage(page);
  await waitFor(page, 'ready');
  // asked before the model is there: shown once it arrives
  await page.evaluate(() => { window.cvLoadModel('test_simple.lox'); window.cvShow('dvojzavrt.2', { zoom: false }); });
  await waitFor(page, 'shown');
  expect((await messages(page, 'shown'))[0]).toMatchObject({ target: 'dvojzavrt.2', kind: 'station', name: 'dvojzavrt.2' });

  expect(await showAndWait(page, '2@dvojzavrt', { zoom: true })).toMatchObject({ kind: 'station', name: 'dvojzavrt.2' });
  expect(await showAndWait(page, 'dvojzavrt', {})).toMatchObject({ kind: 'survey', name: 'dvojzavrt' });
  expect(await showAndWait(page, 'nowhere.99', { zoom: true })).toMatchObject({ kind: 'none' });
  // Q18: the station is shown and marked, the answer says the splay end could not be
  expect(await showAndWait(page, 'dvojzavrt.1', { zoom: true, splay: { length: 2, compass: 10, clino: 0 } }))
    .toMatchObject({ kind: 'station', name: 'dvojzavrt.1', splay: 'unsupported' });
  expect(await messages(page, 'error')).toEqual([]);
});

test('the toolbar calls reach the viewer, and a projection change keeps the view', async ({ page }) => {
  await openPage(page);
  await waitFor(page, 'ready');
  await load(page);
  await page.evaluate(() => window.lvHost.controller.whenDrawn());
  const options = () => page.evaluate(() => window.lvHost.controller.getOptions());

  await page.evaluate(() => {
    for (const [f, on] of [['walls', false], ['splays', true], ['surface', true], ['stations', false], ['labels', true],
      ['names', false], ['box', false], ['autorotate', false], ['hud', false], ['light', true], ['nonsense', true]]) window.cvToggle(f, on);
    window.cvSetShading('survey');
    window.cvSetShading('no-such-shading');
  });
  expect(await options()).toMatchObject({
    walls: false, splays: true, surfaceLegs: true, stations: false, stationLabels: true, entrances: false,
    box: false, autoRotate: false, hud: false, shading: 'survey',
  });

  await page.evaluate(() => window.cvSetView('plan'));
  await expect.poll(async () => (await page.evaluate(() => window.lvHost.controller.getCamera()))?.polar ?? 1).toBeLessThan(0.01);
  await page.evaluate(() => window.cvSetView('none'));
  await page.evaluate(() => window.cvResetView());
  await page.waitForTimeout(1000);

  // The viewer reframes on a projection change (Q30); the page puts the reader's view back.
  await page.evaluate(() => window.lvHost.controller.setCamera({ azimuth: 1, polar: 0.8, zoom: 2.5 }));
  await page.evaluate(() => window.cvSetCamera('orthographic'));
  await page.waitForTimeout(800);
  const pose = await page.evaluate(() => window.lvHost.controller.getCamera());
  expect(pose.projection).toBe('orthographic');
  expect(pose.azimuth).toBeCloseTo(1, 3);
  expect(pose.polar).toBeCloseTo(0.8, 3);
  expect(pose.zoom).toBeCloseTo(2.5, 3);
  expect((await options()).projection).toBe('orthographic');

  // a resize keeps it too
  await page.setViewportSize({ width: 820, height: 560 });
  await page.evaluate(() => window.cvResize());
  await page.waitForTimeout(800);
  const after = await page.evaluate(() => window.lvHost.controller.getCamera());
  expect(after.azimuth).toBeCloseTo(1, 3);
  expect(after.zoom).toBeCloseTo(2.5, 3);

  // the full interface and back; a mark cleared
  await page.evaluate(() => { window.cvSetSidebar(true); });
  await page.waitForTimeout(500);
  await page.evaluate(() => { window.cvSetSidebar(false); window.cvClearMark(); });
  expect(await messages(page, 'error')).toEqual([]);
  // WebKit reports one style-src-attr violation per <select> of the full interface (the release's CHANGELOG
  // calls it harmless); nothing else may be refused.
  expect((await page.evaluate(() => window.__violations)).filter((v) => !v.startsWith('style-src-attr'))).toEqual([]);
});

test('a Show in 3D right after a resize is not undone by the view kept across the resize', async ({ page }) => {
  await openPage(page);
  await waitFor(page, 'ready');
  await load(page);
  await page.evaluate(() => window.lvHost.controller.whenDrawn());
  await page.evaluate(() => window.lvHost.controller.setCamera({ azimuth: 1, polar: 0.8, zoom: 0.8 }));
  // ThIDE re-fits the page as a panel settles (several cvResize calls), and may ask for a station meanwhile
  await page.setViewportSize({ width: 860, height: 600 });
  await page.evaluate(() => window.cvResize());
  const shown = await showAndWait(page, 'dvojzavrt.1', { zoom: true });
  expect(shown.kind).toBe('station');
  await page.waitForTimeout(800);
  const [cam, st] = await page.evaluate(() => [window.lvHost.controller.getCamera(), window.lvHost.controller.getStation('dvojzavrt.1')]);
  expect(Math.hypot(cam.target.x - st.x, cam.target.y - st.y, cam.target.z - st.z)).toBeLessThan(0.05);
});

test('the full viewer opens in a page of its own at the same view, with the panel\'s options', async ({ page }) => {
  const { offOrigin } = await openPage(page);
  await waitFor(page, 'ready');
  await load(page);
  await page.evaluate(() => window.lvHost.controller.whenDrawn());
  await showAndWait(page, 'dvojzavrt.1', { zoom: true });
  await page.evaluate(() => { window.cvToggle('stations', false); window.cvSetShading('survey'); });
  await page.evaluate(() => window.cvRequestFullViewer());
  await waitFor(page, 'fullViewer');
  const [state] = await messages(page, 'fullViewer');
  expect(state.mark).toBe('dvojzavrt.1');
  expect(state.options).toMatchObject({ stations: false, shading: 'survey' });
  expect(state.camera).toBeTruthy();

  // what ThIDE opens in its window (Model3DViewerViewModel.FullViewerUrl)
  const { type, ...carried } = state;
  const full = await page.context().newPage();
  await full.addInitScript(() => {
    window.__msgs = []; window.__violations = [];
    window.invokeCSharpAction = (json) => window.__msgs.push(JSON.parse(json));
    document.addEventListener('securitypolicyviolation', (e) => window.__violations.push(e.violatedDirective));
  });
  await full.goto(server.origin + '/lochviewer-full.html?model=test_simple.lox&lang=ro#' + encodeURIComponent(JSON.stringify(carried)));
  await full.waitForFunction(() => window.__msgs.some((m) => m.type === 'fullLoaded' || m.type === 'fullFailed'), null, { timeout: 60_000 });
  expect(await full.evaluate(() => window.__msgs.find((m) => m.type === 'fullLoaded' || m.type === 'fullFailed'))).toMatchObject({ type: 'fullLoaded' });

  const [cam, options] = await full.evaluate(() => [window.lvFull.controller.getCamera(), window.lvFull.controller.getOptions()]);
  expect(cam.azimuth).toBeCloseTo(state.camera.azimuth, 2);
  expect(cam.polar).toBeCloseTo(state.camera.polar, 2);
  expect(Math.abs(cam.zoom / state.camera.zoom - 1)).toBeLessThan(0.02);
  expect(Math.hypot(cam.target.x - state.camera.target.x, cam.target.y - state.camera.target.y, cam.target.z - state.camera.target.z)).toBeLessThan(0.05);
  expect(options).toMatchObject({ stations: false, shading: 'survey' });
  await expect(full.locator('#overlay')).toBeHidden();

  // nothing off the origin from either page; the full interface's <select>s are WebKit's known report only
  expect(offOrigin).toEqual([]);
  expect((await full.evaluate(() => window.__violations)).filter((v) => !v.startsWith('style-src-attr'))).toEqual([]);
  expect(await full.evaluate(() => window.__msgs.filter((m) => m.type === 'error'))).toEqual([]);
});

test('the full viewer without a model to open says so', async ({ page }) => {
  await page.addInitScript(() => { window.__msgs = []; window.invokeCSharpAction = (json) => window.__msgs.push(JSON.parse(json)); });
  await page.goto(server.origin + '/lochviewer-full.html?model=no-such-file.lox#not-json');
  await page.waitForFunction(() => window.__msgs.some((m) => m.type === 'fullFailed'));
  expect(await page.evaluate(() => window.__msgs.find((m) => m.type === 'fullFailed'))).toMatchObject({ code: 'unreadable' });
  await expect(page.locator('#overlay')).toBeVisible();
});

test('a model that cannot be shown ends the load with a code; cvClear takes the model off', async ({ page }) => {
  await openPage(page);
  await waitFor(page, 'ready');
  expect(await load(page, 'not-a-model.lox')).toMatchObject({ type: 'alert', code: expect.stringMatching(/^(unreadable|empty_model)$/) });
  expect(await load(page, 'notes.txt')).toMatchObject({ type: 'alert', code: 'unsupported_format' });
  expect(await load(page, 'no-such-file.lox')).toMatchObject({ type: 'alert', code: 'unreadable' });
  await expect(page.locator('#overlay')).toBeVisible();

  expect(await load(page)).toMatchObject({ type: 'loaded' });
  await expect(page.locator('#overlay')).toBeHidden();
  await page.evaluate(() => window.cvClear());
  expect(await page.evaluate(() => window.lvHost.controller.getStations().length)).toBe(0);
  await expect(page.locator('#overlay')).toHaveText('Build a 3D model (.lox / .3d) to view it here.');
  // a "Show in 3D" with no model waits for the next one instead of failing
  await page.evaluate(() => window.cvShow('dvojzavrt.1', {}));
  expect(await messages(page, 'shown')).toEqual([]);
});

test('a later load supersedes an earlier one', async ({ page }) => {
  await openPage(page);
  await waitFor(page, 'ready');
  await page.evaluate(() => { window.cvLoadModel('test_model2.lox'); window.cvLoadModel('test_simple.lox'); });
  await waitFor(page, 'loaded');
  await page.waitForTimeout(1500);
  const loaded = await messages(page, 'loaded');
  expect(loaded).toHaveLength(1);
  expect(loaded[0].stations).toBe(4);
  expect(await messages(page, 'alert')).toEqual([]);
});

test('destroy leaves no viewer behind and the page mounts again on the same element', async ({ page }) => {
  await openPage(page);
  await waitFor(page, 'ready');
  await load(page);
  await page.evaluate(() => window.lvHost.destroy());
  const left = await page.evaluate(() => {
    const el = document.getElementById('viewer');
    return { shadow: el.shadowRoot ? el.shadowRoot.childNodes.length : 0, canvases: document.querySelectorAll('canvas').length };
  });
  expect(left).toEqual({ shadow: 0, canvases: 0 });
  await page.evaluate(() => window.lvHost.remount());
  await waitFor(page, 'ready', 2);
  expect(await load(page)).toMatchObject({ type: 'loaded', stations: 4 });
  await page.evaluate(() => window.lvHost.controller.whenDrawn());
});

test('Esc is forwarded only while ThIDE is full-screen; the page takes its language from the address', async ({ page }) => {
  await openPage(page, { query: '?lang=ro' });
  await waitFor(page, 'ready');
  await page.keyboard.press('Escape');
  expect(await messages(page, 'esc')).toEqual([]);
  await page.evaluate(() => window.cvSetFullscreen(true));
  await page.keyboard.press('Escape');
  expect(await messages(page, 'esc')).toHaveLength(1);
  await page.evaluate(() => window.cvSetFullscreen(false));
  await page.keyboard.press('Escape');
  expect(await messages(page, 'esc')).toHaveLength(1);
  expect(await load(page)).toMatchObject({ type: 'loaded' });
});

test('without WebGL2 the page says so and tells ThIDE', async ({ page }) => {
  await openPage(page, {
    before: (p) => p.addInitScript(() => {
      const original = HTMLCanvasElement.prototype.getContext;
      HTMLCanvasElement.prototype.getContext = function (kind, ...rest) {
        return kind === 'webgl2' || kind === 'webgl' ? null : original.call(this, kind, ...rest);
      };
    }),
  });
  await waitFor(page, 'error');
  expect((await messages(page, 'error'))[0]).toMatchObject({ code: 'webgl_unavailable' });
  await expect(page.locator('#overlay')).toContainText('WebGL is not available');
  expect(await messages(page, 'ready')).toEqual([]);
});
