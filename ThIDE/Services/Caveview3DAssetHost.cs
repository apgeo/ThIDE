// asset host for the embedded 3D viewer (CaveView.js in a NativeWebView).
//
// CaveView fetch()es its model from `surveyDirectory` over a *real* HTTP origin, so a
// file:// page is CORS-blocked (plan risk R1). This service serves the host viewer.html (an
// avares: resource), the CaveView.js runtime and the shared page scripts (embedded in
// Therion.CaveView, the one copy the web-page export uses too) and the currently-staged model
// file (from a folder of the user's own) over a loopback HttpListener bound to 127.0.0.1 on a random free port.
//
// Mirrors the IMapRenderService contract shape: a small clean interface, fully defensive
// (never throws into the UI), IDisposable. The 3D view degrades to a friendly message +
// the loch/aven fallback when IsAvailable is false (engine or assets missing).

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using Microsoft.Extensions.Logging;
using Therion.CaveView;

namespace ThIDE.Services;

public interface ICaveview3DAssetHost : IDisposable
{
    /// <summary>True when the CaveView.js runtime + host page are present as resources.</summary>
    bool IsAvailable { get; }

    /// <summary>True once the loopback server is listening.</summary>
    bool IsListening { get; }

    /// <summary>Starts the loopback server if possible (idempotent). Returns <see cref="IsListening"/>.</summary>
    bool TryStart();

    /// <summary>Absolute URL of the host page (e.g. <c>http://127.0.0.1:49xxx/viewer.html</c>), or null until started.</summary>
    string? ViewerUrl { get; }

    /// <summary>True when the host page of <paramref name="engine"/> (a <see cref="Model3DEngines"/> name) and
    /// what it loads are present.</summary>
    bool IsEngineAvailable(string engine) => engine == Model3DEngines.CaveView && IsAvailable;

    /// <summary>The host page of <paramref name="engine"/>: <c>viewer.html</c> (CaveView) or
    /// <c>lochviewer.html</c> (LochViewer), or null until started.</summary>
    string? ViewerUrlFor(string engine) => engine == Model3DEngines.CaveView ? ViewerUrl : null;

    /// <summary>
    /// Stages <paramref name="modelPath"/> (a .lox/.3d) into the served model directory and returns the
    /// bare filename to pass to <c>cvLoadModel()</c> (served under <c>/model/</c>). Null on failure.
    /// </summary>
    string? StageModel(string modelPath);
}

/// <summary>The 3D viewer engines the panel can show a model with (Preferences ▸ 3D viewer engine).</summary>
public static class Model3DEngines
{
    /// <summary>CaveView.js (the apgeo fork, from Therion.CaveView): the default.</summary>
    public const string CaveView = "caveview";

    /// <summary>LochViewer (dankez-caveview), vendored under Vendor/lochviewer.</summary>
    public const string LochViewer = "lochviewer";

    /// <summary>A setting's value as an engine name; anything unknown is CaveView.</summary>
    public static string Normalize(string? value) =>
        string.Equals(value, LochViewer, StringComparison.OrdinalIgnoreCase) ? LochViewer : CaveView;
}

public sealed class Caveview3DAssetHost : ICaveview3DAssetHost
{
    // The host page (covered by the Assets/** AvaloniaResource glob). The runtime it loads is
    // served from Therion.CaveView under /CaveView/, the shared page scripts under /assets/.
    private const string ViewerAsset = "avares://ThIDE/Assets/caveview/viewer.html";

    // LochViewer's host page and its script and stylesheet (Assets/lochviewer/); the library they load
    // is the vendored folder (LochViewerLibrary), served unchanged under /lochviewer/lib/.
    private const string LochViewerPageFolder = "avares://ThIDE/Assets/lochviewer/";
    internal const string LochViewerPage = "lochviewer.html";
    internal const string LochViewerFullPage = "lochviewer-full.html";
    internal static readonly string[] LochViewerPageFiles =
        { LochViewerPage, "lochviewer-host.js", "lochviewer-host.css", LochViewerFullPage, "lochviewer-full.js" };

    /// <summary>The policy LochViewer is tested under (its release notes): no inline script or style.</summary>
    internal const string LochViewerContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self' blob: data:; "
        + "worker-src 'self'; connect-src 'self' blob:";

    private readonly ILogger? _logger;
    private readonly string _modelDir;
    private readonly Func<Uri, bool> _assetExists;
    private readonly Func<Uri, Stream> _assetOpen;

    private HttpListener? _listener;
    private int _port;
    private int _modelSeq;
    private string? _currentModelName;
    private volatile bool _disposed;

    public Caveview3DAssetHost(ILogger<Caveview3DAssetHost>? logger = null)
        : this(logger, modelDir: null, assetExists: null, assetOpen: null) { }

    // Test/seam ctor: a custom model dir and asset accessors keep the pure logic testable
    // without the Avalonia asset system or a real HTTP listener.
    internal Caveview3DAssetHost(ILogger? logger, string? modelDir,
        Func<Uri, bool>? assetExists, Func<Uri, Stream>? assetOpen)
    {
        _logger = logger;
        _assetExists = assetExists ?? (uri => AssetLoader.Exists(uri));
        _assetOpen = assetOpen ?? (uri => AssetLoader.Open(uri));
        // The staged models live in a folder of the user's alone (~/.cache/ThIDE/viewer3d on
        // Linux), never under a fixed name in the temp folder every user shares, where another
        // user could make the folder first and swap the model the viewer shows.
        _ownModelRoot = modelDir is null;
        _modelDir = modelDir ?? Path.Combine(Therion.Blender.Execution.PrivateFolders.Of(ModelRootName),
            Guid.NewGuid().ToString("N"));
    }

    /// <summary>The folder under the user's private ThIDE folder that holds each viewer's models.</summary>
    internal const string ModelRootName = "viewer3d";

    private readonly bool _ownModelRoot;

    /// <summary>Where the models are staged (for tests).</summary>
    internal string ModelDirectory => _modelDir;

    /// <summary>Makes the model folder: under the private root, which is made (or checked to be)
    /// the user's alone first, and whose folders left by a viewer that did not close (a crash) a
    /// day ago or more are removed.</summary>
    private void EnsureModelDir()
    {
        if (_ownModelRoot && Path.GetDirectoryName(_modelDir) is { } root && !Directory.Exists(_modelDir))
        {
            Therion.Blender.Execution.PrivateFolders.Ensure(root, tighten: true);
            RemoveStale(root, _modelDir);
        }
        Directory.CreateDirectory(_modelDir);
    }

    private static void RemoveStale(string root, string own)
    {
        try
        {
            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (string.Equals(folder.FullName, own, StringComparison.Ordinal) || folder.Name.Length != 32
                    || DateTime.UtcNow - folder.LastWriteTimeUtc < TimeSpan.FromDays(1)) continue;
                try { folder.Delete(recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public bool IsAvailable
    {
        get
        {
            try { return CaveViewRuntime.IsAvailable && _assetExists(new Uri(ViewerAsset)); }
            catch { return false; }
        }
    }

    /// <summary>True when LochViewer's host page and the vendored library are present.</summary>
    public bool IsLochViewerAvailable
    {
        get
        {
            try { return LochViewerLibrary.IsAvailable && _assetExists(new Uri(LochViewerPageFolder + LochViewerPage)); }
            catch { return false; }
        }
    }

    public bool IsEngineAvailable(string engine) =>
        engine == Model3DEngines.LochViewer ? IsLochViewerAvailable : IsAvailable;

    public bool IsListening => _listener?.IsListening ?? false;

    public string? ViewerUrl => IsListening ? $"http://127.0.0.1:{_port}/viewer.html" : null;

    public string? ViewerUrlFor(string engine) =>
        !IsListening ? null
        : engine == Model3DEngines.LochViewer ? $"http://127.0.0.1:{_port}/{LochViewerPage}"
        : ViewerUrl;

    public bool TryStart()
    {
        if (_disposed) return false;
        if (IsListening) return true;
        if (!IsAvailable && !IsLochViewerAvailable) { _logger?.LogWarning("3D viewer assets missing; not starting asset host."); return false; }
        try
        {
            EnsureModelDir();
            _port = FindFreeLoopbackPort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            listener.Start();
            _listener = listener;
            _ = Task.Run(AcceptLoopAsync);
            _logger?.LogInformation("3D viewer asset host listening on {Url}.", ViewerUrl);
            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not start the 3D viewer asset host.");
            _listener = null;
            return false;
        }
    }

    public string? StageModel(string modelPath)
    {
        if (_disposed) return null;
        try
        {
            if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath)) return null;
            EnsureModelDir();

            // Stage under a fresh, URL-safe name each call: avoids spaces/unicode in the
            // request path and sidesteps the web engine caching a previous model under the
            // same URL. The extension is preserved so CaveView picks the right loader.
            var ext = Path.GetExtension(modelPath).ToLowerInvariant();
            if (ext is not (".lox" or ".3d")) return null;
            var name = $"m{Interlocked.Increment(ref _modelSeq)}{ext}";
            var dest = Path.Combine(_modelDir, name);
            File.Copy(modelPath, dest, overwrite: true);

            // Drop the previous staged model so the temp dir doesn't accumulate.
            if (_currentModelName is { } prev && !string.Equals(prev, name, StringComparison.Ordinal))
                TryDelete(Path.Combine(_modelDir, prev));
            _currentModelName = name;
            return name;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to stage 3D model {Path}.", modelPath);
            return null;
        }
    }

    // ---- request handling ---------------------------------------------------

    private async Task AcceptLoopAsync()
    {
        var listener = _listener;
        if (listener is null) return;
        while (!_disposed && listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch { break; } // listener stopped/disposed
            try { Serve(ctx); }
            catch (Exception ex) { _logger?.LogDebug(ex, "3D asset request failed."); }
        }
    }

    private void Serve(HttpListenerContext ctx)
    {
        var res = ctx.Response;
        try
        {
            res.Headers["Cache-Control"] = "no-store";
            var path = ctx.Request.Url?.AbsolutePath ?? "/";

            // Model file: served from the staged temp dir on disk.
            if (path.StartsWith("/model/", StringComparison.Ordinal))
            {
                var name = Path.GetFileName(path);
                var file = Path.Combine(_modelDir, name);
                if (string.Equals(name, _currentModelName, StringComparison.Ordinal) && File.Exists(file))
                {
                    res.ContentType = "application/octet-stream";
                    using var fs = File.OpenRead(file);
                    res.ContentLength64 = fs.Length;
                    fs.CopyTo(res.OutputStream);
                    return;
                }
                res.StatusCode = 404;
                return;
            }

            // Everything else: a host page, the CaveView runtime, a shared page script or the
            // LochViewer library.
            if (MapRequestToAsset(path) is { } asset && OpenAsset(asset) is { } src)
            {
                using (src)
                {
                    res.ContentType = MimeTypeFor(asset.Path);
                    if (asset.Kind is AssetKind.LochViewerPage or AssetKind.LochViewerLib)
                    {
                        // Module scripts and workers refuse a script of any other type; never guess one.
                        res.Headers["X-Content-Type-Options"] = "nosniff";
                        if (asset.Path.EndsWith(".html", StringComparison.Ordinal))
                            res.Headers["Content-Security-Policy"] = LochViewerContentSecurityPolicy;
                    }
                    if (src.CanSeek) res.ContentLength64 = src.Length;
                    src.CopyTo(res.OutputStream);
                }
                return;
            }

            res.StatusCode = 404;
        }
        finally
        {
            try { res.OutputStream.Close(); } catch { }
        }
    }

    // ---- pure helpers (unit-tested) -----------------------------------------

    internal enum AssetKind { Viewer, Runtime, Page, LochViewerPage, LochViewerLib }

    /// <summary>A served file: the host page, a runtime file (path under the runtime's home), a page file,
    /// a file of LochViewer's host page, or a file of the LochViewer library (path under its folder).</summary>
    internal readonly record struct AssetRef(AssetKind Kind, string Path);

    /// <summary>Maps an HTTP request path to the file it serves, or null if out of bounds.</summary>
    internal static AssetRef? MapRequestToAsset(string absolutePath)
    {
        var rel = (absolutePath ?? "/").TrimStart('/');
        if (rel.Length == 0) rel = "viewer.html";
        // Reject traversal / absolute escapes.
        if (rel.Contains("..", StringComparison.Ordinal) || rel.Contains(':') || rel.Contains('\\')) return null;
        if (rel == "viewer.html") return new AssetRef(AssetKind.Viewer, rel);
        if (rel.StartsWith("CaveView/", StringComparison.Ordinal)) return new AssetRef(AssetKind.Runtime, rel["CaveView/".Length..]);
        if (rel.StartsWith("assets/", StringComparison.Ordinal)) return new AssetRef(AssetKind.Page, rel);
        if (Array.IndexOf(LochViewerPageFiles, rel) >= 0) return new AssetRef(AssetKind.LochViewerPage, rel);
        if (rel.StartsWith("lochviewer/lib/", StringComparison.Ordinal) && rel.Length > "lochviewer/lib/".Length)
            return new AssetRef(AssetKind.LochViewerLib, rel["lochviewer/lib/".Length..]);
        return null;
    }

    private Stream? OpenAsset(AssetRef asset) => asset.Kind switch
    {
        AssetKind.Viewer => _assetExists(new Uri(ViewerAsset)) ? _assetOpen(new Uri(ViewerAsset)) : null,
        AssetKind.Runtime => CaveViewRuntime.Open(asset.Path),
        AssetKind.LochViewerPage => _assetExists(new Uri(LochViewerPageFolder + asset.Path))
            ? _assetOpen(new Uri(LochViewerPageFolder + asset.Path)) : null,
        AssetKind.LochViewerLib => LochViewerLibrary.Open(asset.Path),
        _ => CaveViewRuntime.OpenPageFile(asset.Path),
    };

    /// <summary>Content-type for the small set of file kinds the viewer serves.</summary>
    internal static string MimeTypeFor(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".js" or ".mjs"   => "text/javascript; charset=utf-8",
            ".css"            => "text/css; charset=utf-8",
            ".json"           => "application/json; charset=utf-8",
            ".svg"            => "image/svg+xml",
            ".png"            => "image/png",
            ".webp"           => "image/webp",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".wasm"           => "application/wasm",
            ".woff2"          => "font/woff2",
            ".woff"           => "font/woff",
            ".ttf"            => "font/ttf",
            ".txt"            => "text/plain; charset=utf-8",
            ".lox" or ".3d"   => "application/octet-stream",
            _                  => "application/octet-stream",
        };

    /// <summary>Reserves a free TCP port on the loopback interface (then releases it for HttpListener).</summary>
    internal static int FindFreeLoopbackPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; }
        finally { l.Stop(); }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;
        try { if (Directory.Exists(_modelDir)) Directory.Delete(_modelDir, recursive: true); } catch { }
    }
}
