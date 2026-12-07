// The full LochViewer interface in a ThIDE window of its own (the 3D panel's "Full viewer" button).
//
// ThIDE opens this page as   lochviewer-full.html?model=<staged file>&lang=<xx>#<state>
// where <state> is the URI-encoded JSON the panel's page reported for the button (cvRequestFullViewer):
// { camera, mark, options, shading } — the same as the library's own fullInterface event. The page mounts
// the whole interface (chrome 'full', its own fullscreen), opens the same model from the asset host and
// continues from the panel's view (contract amendment 51): options and mark once loaded, the camera once
// drawn. A station clicked here is reported to ThIDE as in the panel, so its line opens in the source.
(function () {
    "use strict";

    var LIBRARY = "lochviewer/lib/lochviewer.js";
    var viewer = null;

    function post(obj) {
        try {
            var json = JSON.stringify(obj);
            if (typeof window.invokeCSharpAction === "function") window.invokeCSharpAction(json);
            else if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) window.chrome.webview.postMessage(json);
        } catch (e) { /* never throw from the bridge */ }
    }

    (function hookConsole() {
        var c = window.console || (window.console = {});
        ["log", "info", "warn", "error"].forEach(function (m) {
            var orig = (typeof c[m] === "function") ? c[m].bind(c) : function () { };
            c[m] = function () {
                try {
                    var parts = [];
                    for (var i = 0; i < arguments.length; i++) {
                        var a = arguments[i];
                        parts.push(typeof a === "string" ? a : (a instanceof Error ? a.name + ": " + a.message : JSON.stringify(a)));
                    }
                    post({ type: "console", level: m, message: parts.join(" ") });
                } catch (e) { /* never throw from logging */ }
                orig.apply(c, arguments);
            };
        });
        window.addEventListener("error", function (e) { post({ type: "console", level: "error", message: (e && e.message) || "script error" }); });
    })();

    function el(id) { return document.getElementById(id); }
    function showOverlay(msg) { var o = el("overlay"); if (o) { o.textContent = msg; o.classList.remove("hidden"); } }
    function hideOverlay() { var o = el("overlay"); if (o) o.classList.add("hidden"); }

    function param(name) {
        var m = new RegExp("[?&]" + name + "=([^&]*)").exec(window.location.search);
        return m ? decodeURIComponent(m[1]) : null;
    }

    /** The panel's state from the address's fragment; an unreadable one is no state (the opening view). */
    function stateFromAddress() {
        try {
            var raw = window.location.hash.replace(/^#/, "");
            var s = raw ? JSON.parse(decodeURIComponent(raw)) : null;
            return s && typeof s === "object" ? s : {};
        } catch (e) { return {}; }
    }

    function fail(code, detail) {
        showOverlay(code === "webgl_unavailable"
            ? "WebGL is not available in this web engine, so the 3D model can't be shown."
            : "The 3D viewer could not show the model.");
        post({ type: "fullFailed", code: code || "internal", detail: String(detail || "") });
    }

    function start(mod) {
        var name = param("model");
        var lang = (param("lang") || "en").slice(0, 2).toLowerCase();
        var state = stateFromAddress();
        if (!name) { fail("no_model", "no model named"); return; }

        viewer = mod.mount(el("viewer"), { chrome: "full", language: lang, theme: "dark", fullscreen: "self" });
        function picked(e) {
            if (e && e.ref) post({ type: "station", station: e.ref, name: e.name || null, x: e.x, y: e.y, z: e.z });
        }
        viewer.on("station", picked);
        viewer.on("entrance", picked);
        viewer.on("error", function (e) { if (e && !e.openId) post({ type: "error", code: e.code, message: e.detail || e.code }); });
        // The options and the mark go on as soon as the model is in; the camera once it is drawn.
        viewer.on("loaded", function () {
            try {
                if (state.options && typeof state.options === "object") viewer.setOptions(state.options);
                if (typeof state.mark === "string" && state.mark) viewer.markStation(state.mark);
            } catch (e) { post({ type: "error", code: (e && e.code) || "internal", message: String(e && (e.detail || e.message)) }); }
        });

        fetch("model/" + encodeURIComponent(name), { cache: "no-store" })
            .then(function (r) {
                if (!r.ok) { var err = new Error("HTTP " + r.status); err.code = "unreadable"; throw err; }
                return r.arrayBuffer();
            })
            .then(function (bytes) { return viewer.open({ name: name, bytes: bytes }); })
            .then(function () { return viewer.whenDrawn(); })
            .then(function () {
                if (state.camera && typeof state.camera === "object") viewer.setCamera(state.camera);
                hideOverlay();
                post({ type: "fullLoaded", name: name });
            })
            .catch(function (e) { fail(e && e.code, e && (e.detail || e.message)); });
    }

    // Keep the layers the size of the window (as lochviewer.html does for a web view moved between windows).
    function fitToWindow() {
        var w = window.innerWidth, h = window.innerHeight;
        if (!w || !h) return;
        ["viewer", "overlay"].forEach(function (id) { var e = el(id); if (e) { e.style.width = w + "px"; e.style.height = h + "px"; } });
    }
    window.addEventListener("resize", fitToWindow);

    // For tests and the DevTools console.
    window.lvFull = { get controller() { return viewer; } };

    function boot() {
        fitToWindow();
        import("./" + LIBRARY).then(start, function (e) { fail("library_missing", e && e.message); });
    }
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot);
    else boot();
})();
