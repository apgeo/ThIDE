// Host page bridging LochViewer (dankez-caveview, vendored under lochviewer/lib/) to the ThIDE C# shell.
//
//   C# -> JS : InvokeScript("cvLoadModel('m1.lox')") etc. — the same twelve functions viewer.html (CaveView)
//              defines, each mapped to a call of the library's controller (its contract, controller-map
//              §3.2). They exist from the moment this script runs, before the page reports 'ready'.
//   JS -> C# : invokeCSharpAction(json) / window.chrome.webview.postMessage(json) — the same messages as
//              viewer.html; 'ready' also carries the controller's capabilities, shadings and option keys,
//              so ThIDE greys out what this viewer lacks and never calls it.
//
// Every entry point is defensive: a JS exception must never reach the C# side as a blank control.
(function () {
    "use strict";

    var LIBRARY = "lochviewer/lib/lochviewer.js";
    var IDLE_TEXT = "Build a 3D model (.lox / .3d) to view it here.";

    var viewer = null;          // the controller, once mounted
    var ready = null;           // its ReadyInfo, once 'ready'
    var modelOpen = false;      // a model is on screen (its open answered, no close since)
    var pendingFile = null;     // a cvLoadModel() asked for before the viewer was ready
    var pendingShow = null;     // a cvShow() asked for while the model was loading
    var loadSeq = 0;            // each cvLoadModel()/cvClear() starts a new one; older answers are dropped
    var flying = 0;             // focus moves under way (a resize then does not put the camera back)
    var fullscreenActive = false;

    // ---- the bridge to C# ----

    function post(obj) {
        try {
            var json = JSON.stringify(obj);
            // WebKitGTK (Linux) has no window.chrome.webview; NativeWebView injects invokeCSharpAction() there.
            if (typeof window.invokeCSharpAction === "function") window.invokeCSharpAction(json);
            else if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) window.chrome.webview.postMessage(json);
            else if (window.parent && window.parent !== window) window.parent.postMessage(json, window.location.origin);
        } catch (e) { /* never throw from the bridge */ }
    }

    // The page's console output and uncaught errors go to ThIDE's Log panel.
    function postConsole(level, args) {
        try {
            var parts = [];
            for (var i = 0; i < args.length; i++) {
                var a = args[i];
                if (typeof a === "string") parts.push(a);
                else if (a instanceof Error) parts.push(a.name + ": " + a.message);
                else { try { parts.push(JSON.stringify(a)); } catch (e) { parts.push(String(a)); } }
            }
            post({ type: "console", level: level, message: parts.join(" ") });
        } catch (e) { /* never throw from logging */ }
    }
    (function hookConsole() {
        var c = window.console || (window.console = {});
        ["log", "info", "warn", "error"].forEach(function (m) {
            var orig = (typeof c[m] === "function") ? c[m].bind(c) : function () { };
            c[m] = function () { postConsole(m, arguments); orig.apply(c, arguments); };
        });
        window.addEventListener("error", function (e) {
            postConsole("error", [(e && e.message) || "script error", (e && e.filename) || "", (e && e.lineno) || ""]);
        });
        window.addEventListener("unhandledrejection", function (e) {
            var r = e && e.reason;
            postConsole("error", ["unhandled promise rejection: " + ((r && (r.code || r.message)) || r || "")]);
        });
    })();

    // Esc closes ThIDE's full screen even when the web view has the keyboard. Capture phase, so it runs
    // before the viewer's own keys; only while ThIDE says the panel is full-screen.
    document.addEventListener("keydown", function (e) {
        if (fullscreenActive && (e.key === "Escape" || e.keyCode === 27)) post({ type: "esc" });
    }, true);

    // ---- helpers ----

    function can(name) { return !!(ready && ready.capabilities && ready.capabilities.indexOf(name) >= 0); }
    function hasOption(key) { return !!(ready && ready.options && ready.options.indexOf(key) >= 0); }
    function hasShading(name) { return !!(ready && ready.shadings && ready.shadings.indexOf(name) >= 0); }

    // A failed call is logged in ThIDE; superseded/cancelled (a newer call, the reader moved the model) and
    // no_model (nothing loaded yet) are not failures.
    function report(e) {
        var code = e && e.code;
        if (code === "superseded" || code === "cancelled" || code === "no_model") return;
        post({ type: "error", code: code || "internal", message: String((e && (e.detail || e.message)) || e) });
    }

    function call(fn) {
        if (!viewer) return;
        try {
            var r = fn();
            if (r && typeof r.then === "function") r.then(null, report);
        } catch (e) { report(e); }
    }

    function el(id) { return document.getElementById(id); }
    function showOverlay(msg) { var o = el("overlay"); if (o) { o.textContent = msg; o.classList.remove("hidden"); } }
    function hideOverlay() { var o = el("overlay"); if (o) o.classList.add("hidden"); }

    // What the page says over the model when a model or the viewer fails (ThIDE's status line says it in
    // the interface language; this is only what covers the empty view meanwhile).
    function failureText(code) {
        switch (code) {
            case "unsupported_format": return "This kind of file cannot be shown in the 3D viewer.";
            case "unreadable":
            case "empty_model": return "The model could not be read.";
            case "webgl_unavailable": return "WebGL is not available in this web engine, so the 3D model can't be shown.";
            case "context_lost": return "The 3D view lost its drawing context. Refresh the model to show it again.";
            default: return "The 3D viewer could not show the model.";
        }
    }

    // Keep the page's layers the size of the window. A web view moved into another window (full screen, a
    // floated panel) goes on laying the page out at the engine's default size (1000x600 on WebKitGTK) while
    // it shows it at the new one; innerWidth/innerHeight follow the real size. (CSSOM, allowed by the policy.)
    function fitToWindow() {
        var w = window.innerWidth, h = window.innerHeight;
        if (!w || !h) return;
        ["viewer", "overlay"].forEach(function (id) {
            var e = el(id);
            if (e) { e.style.width = w + "px"; e.style.height = h + "px"; }
        });
    }
    window.addEventListener("resize", fitToWindow);

    // ---- the camera across a resize ----
    // A hosted LochViewer goes back to its opening view on every resize and on a change of projection
    // (owner question Q30 on the component's side). Until that changes, the pose before the change is put
    // back once the size has settled. Only while a model is shown, the viewer reports a camera, and no
    // focus move is flying (putting the pose back would cancel it).
    var heldPose = null, restoreTimer = 0, lastW = -1, lastH = -1;

    function holdCamera() {
        if (!viewer || !modelOpen || flying > 0 || !can("camera")) return;
        if (!heldPose) {
            try { heldPose = viewer.getCamera(); } catch (e) { heldPose = null; }
            if (!heldPose) return;
        }
        clearTimeout(restoreTimer);
        restoreTimer = setTimeout(putCameraBack, 150);
    }

    function putCameraBack() {
        var pose = heldPose;
        heldPose = null;
        if (!pose || !viewer || !modelOpen || flying > 0) return;
        try { viewer.setCamera(pose); } catch (e) { /* the model went meanwhile */ }
    }

    // A move the host asked for (a focus, a named view, the opening view) wins over a pose held from before
    // a resize: putting that pose back afterwards would undo the move.
    function dropHeldCamera() {
        clearTimeout(restoreTimer);
        heldPose = null;
    }

    // A named view or the opening view: counted as flying while it moves, like a focus.
    function cameraMove(fn) {
        if (!viewer) return;
        dropHeldCamera();
        var p;
        try { p = fn(); } catch (e) { report(e); return; }
        if (!p || typeof p.then !== "function") return;
        flying++;
        p.then(function () { flying--; }, function (e) { flying--; report(e); });
    }

    function sizeChanged() {
        var box = el("viewer");
        if (!box) return false;
        var w = box.clientWidth, h = box.clientHeight;
        if (w === lastW && h === lastH) return false;
        lastW = w; lastH = h;
        return true;
    }

    // ---- C# -> JS: the twelve functions ThIDE calls (controller-map §3.2) ----

    // A file name under model/ (the asset host's staged copy): fetched from this page's own origin and
    // handed to the viewer as bytes. A newer call supersedes an older one.
    window.cvLoadModel = function (file) {
        if (!file) return;
        pendingShow = null;
        if (!viewer || !ready) { pendingFile = String(file); return; }
        var seq = ++loadSeq;
        var name = String(file);
        modelOpen = false;
        showOverlay("Loading " + name + "…");
        fetch("model/" + encodeURIComponent(name), { cache: "no-store" })
            .then(function (r) {
                if (!r.ok) { var err = new Error("HTTP " + r.status); err.code = "unreadable"; throw err; }
                return r.arrayBuffer();
            })
            .then(function (bytes) {
                if (seq !== loadSeq || !viewer) return null;
                return viewer.open({ name: name, bytes: bytes });
            })
            .then(function (info) {
                if (!info || seq !== loadSeq) return;
                modelOpen = true;
                lastW = lastH = -1; sizeChanged();
                hideOverlay();
                post({ type: "loaded", format: info.format, stations: info.stations, stationRefs: info.stationRefs });
                if (pendingShow) { var p = pendingShow; pendingShow = null; window.cvShow(p.name, p.opts); }
            })
            .catch(function (e) {
                if (seq !== loadSeq) return;
                var code = (e && e.code) || "internal";
                if (code === "superseded" || code === "cancelled") return;
                pendingShow = null;
                showOverlay(failureText(code));
                // ends ThIDE's load; the message is the code, the detail is for the log
                post({ type: "alert", code: code, message: code, detail: String((e && (e.detail || e.message)) || "") });
            });
    };

    // Colour by height / survey / length / inclination / depth / single; a name this viewer lacks is
    // greyed out in ThIDE and ignored here.
    window.cvSetShading = function (name) {
        var s = String(name || "").toLowerCase();
        if (!hasShading(s)) return;
        call(function () { return viewer.setOptions({ shading: s }); });
    };

    // "Show in 3D": fly to a station and mark it (zoom = close-up, else centred at the current zoom), or
    // frame a survey. A name written against a parent or child survey, or in Therion's name@survey form,
    // is read by resolveRef. Reports { type: "shown", target, kind, name, splay, angle } as viewer.html does;
    // the end of a splay cannot be marked by this viewer (Q18): the station is shown and splay says so.
    window.cvShow = function (name, opts) {
        if (!name) return;
        opts = opts || {};
        if (!viewer || !modelOpen) { pendingShow = { name: name, opts: opts }; return; }
        var target = String(name);
        var splay = opts.splay ? "unsupported" : null;
        function shown(kind, found) {
            post({ type: "shown", target: target, kind: kind, name: found || null,
                   splay: kind === "station" ? splay : null, angle: null });
        }
        if (!can("resolveRef") || !can("focus")) { shown("none"); return; }
        var r = null;
        try { r = viewer.resolveRef(target); } catch (e) { report(e); }
        if (!r) { shown("none"); return; }
        var move;
        dropHeldCamera();
        try {
            move = r.kind === "survey"
                ? viewer.focusSurvey(r.ref)
                : viewer.focusStation(r.ref, { closeUp: !!opts.zoom, mark: can("mark") });
        } catch (e) { report(e); shown("none"); return; }
        flying++;
        move.then(function (info) {
            flying--;
            shown(r.kind, r.kind === "station" ? ((info && info.ref) || r.ref) : r.ref);
        }, function (e) {
            flying--;
            var code = e && e.code;
            if (code === "cancelled" || code === "superseded") shown("cancelled");
            else { if (code !== "not_found") report(e); shown("none"); }
        });
    };

    window.cvClearMark = function () {
        if (can("mark")) call(function () { viewer.clearMark(); });
    };

    window.cvResetView = function () {
        if (!modelOpen || !can("views")) return;
        cameraMove(function () { return viewer.resetView(); });
    };

    // Orientation: plan and the four elevations; 'none' leaves the camera alone.
    window.cvSetView = function (name) {
        var v = String(name || "").toLowerCase();
        if (v === "none" || !modelOpen || !can("views")) return;
        if (["plan", "north", "south", "east", "west"].indexOf(v) < 0) return;
        cameraMove(function () { return viewer.setView(v); });
    };

    // Camera projection: perspective or orthographic. The view the reader had is kept (see holdCamera).
    window.cvSetCamera = function (name) {
        if (!hasOption("projection")) return;
        var p = String(name || "").toLowerCase() === "orthographic" ? "orthographic" : "perspective";
        call(function () {
            var current = viewer.getOptions && viewer.getOptions().projection;
            if (current === p) return;
            holdCamera();
            if (heldPose) heldPose.projection = p;
            viewer.setOptions({ projection: p });
        });
    };

    // ThIDE's feature toggles, by the controller's option keys. 'light' (the directional light on a
    // terrain) has no counterpart: ThIDE greys it out, since the option list lacks it.
    var TOGGLES = {
        walls: "walls", splays: "splays", surface: "surfaceLegs", stations: "stations", labels: "stationLabels",
        names: "entrances", box: "box", autorotate: "autoRotate", hud: "hud"
    };
    window.cvToggle = function (feature, on) {
        var key = TOGGLES[String(feature || "").toLowerCase()];
        if (!key || !hasOption(key)) return;
        var change = {};
        change[key] = !!on;
        call(function () { viewer.setOptions(change); });
    };

    // The viewer's own full interface (ThIDE's "Menu" toggle), or the 3D view alone.
    window.cvSetSidebar = function (on) {
        var level = on ? "full" : "none";
        if (!can("chrome." + level)) return;
        call(function () { viewer.setChrome(level); });
    };

    // Re-fit to the panel after a layout change ThIDE made (dock splitter, full screen, a floated panel).
    window.cvResize = function () {
        try { fitToWindow(); } catch (e) { /* best effort */ }
        if (!viewer) return;
        if (sizeChanged()) holdCamera();
        call(function () { viewer.resize(); });
    };

    // Take the model off (a workspace or thconfig switch), so no stale cave stays on screen.
    window.cvClear = function () {
        loadSeq++;
        pendingShow = null;
        pendingFile = null;
        modelOpen = false;
        if (can("close")) call(function () { viewer.close(); });
        showOverlay(IDLE_TEXT);
    };

    // ThIDE's full screen is its own window: the page only forwards Esc while it is on.
    window.cvSetFullscreen = function (on) { fullscreenActive = !!on; };

    // ---- the viewer ----

    function languageFromAddress() {
        var m = /[?&]lang=([a-zA-Z]{2})(?:[-_][a-zA-Z]+)?(?:&|$)/.exec(window.location.search);
        return m ? m[1].toLowerCase() : "en";
    }

    function wire(v) {
        // A station clicked: ThIDE opens its line in the source. The ref is CaveView's dotted path, the
        // spelling ThIDE's source resolver reads. A press on an entrance raises only 'entrance', and ThIDE
        // treats it as a station press. A file without station names (ref null) has nothing to look up.
        function picked(e) {
            if (!e || !e.ref) return;
            if (can("mark")) call(function () { viewer.markStation(e.ref); });
            post({ type: "station", station: e.ref, name: e.name || null, x: e.x, y: e.y, z: e.z });
        }
        v.on("station", picked);
        v.on("entrance", picked);
        v.on("closed", function () { modelOpen = false; });
        v.on("error", function (e) {
            if (!e || e.openId) return;   // an open's failure is answered by its promise (cvLoadModel)
            if (e.code === "context_lost") { modelOpen = false; showOverlay(failureText(e.code)); }
            post({ type: "error", code: e.code, message: e.detail || e.code });
        });
        // Under fullscreen: 'host' the full interface's own control only asks; ThIDE does it.
        v.on("fullscreen", function (e) { if (e && e.requested) post({ type: "fullscreen", on: !!e.on }); });
    }

    function mountViewer(mod) {
        var box = el("viewer");
        viewer = mod.mount(box, {
            chrome: "none",
            language: languageFromAddress(),
            theme: "dark",
            fullscreen: "host",
            stationPopup: false,
            // ThIDE sends its own state on 'ready' and after each load; this is only the first look.
            view: { shading: "height", walls: true, box: true, hud: true }
        });
        wire(viewer);
        viewer.whenReady().then(function (info) {
            ready = info;
            post({
                type: "ready", engine: "lochviewer", version: info.version,
                capabilities: info.capabilities, shadings: info.shadings, options: info.options,
                languages: info.languages
            });
            if (pendingFile) { var f = pendingFile; pendingFile = null; window.cvLoadModel(f); }
            else if (!modelOpen) showOverlay(IDLE_TEXT);
        }, function (e) {
            var code = (e && e.code) || "internal";
            if (code === "destroyed") return;
            showOverlay(failureText(code));
            post({ type: "error", code: code, message: String((e && (e.detail || e.message)) || code) });
        });
    }

    var library = null;
    function start() {
        fitToWindow();
        // The viewer reframes when its element changes size; ours is told first (registered before the
        // viewer's own observer), so the pose before the change can be kept.
        try {
            if (typeof ResizeObserver === "function") {
                new ResizeObserver(function () { if (sizeChanged()) holdCamera(); }).observe(el("viewer"));
            }
        } catch (e) { /* best effort */ }
        library = import("./" + LIBRARY);
        library.then(mountViewer, function (e) {
            showOverlay("The 3D engine (LochViewer) could not be loaded.");
            post({ type: "error", code: "library_missing", message: String((e && e.message) || e) });
        });
    }

    // For tests and the DevTools console: the controller, and taking the viewer down and up again on the
    // same element (what a reload does).
    window.lvHost = {
        get controller() { return viewer; },
        get ready() { return ready; },
        destroy: function () {
            if (viewer) { try { viewer.destroy(); } catch (e) { /* already gone */ } }
            viewer = null; ready = null; modelOpen = false; loadSeq++;
        },
        remount: function () {
            window.lvHost.destroy();
            return library ? library.then(mountViewer) : Promise.reject(new Error("not started"));
        }
    };

    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start);
    else start();
})();
