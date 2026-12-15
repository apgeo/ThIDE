// The in-app MCP host (02 §Mode 2, T-03.1). With EnableMcpServer on, ThIDE listens on a loopback
// Kestrel endpoint so a local LLM host can reach the *running* IDE's project tools over streamable
// HTTP. The catalog itself lives in the UI-free Therion.Mcp library (AddTherionMcpTools); this class
// is only the transport + lifecycle + safety shell, and is the one place Kestrel/ASP.NET is touched.
//
// Security (02 §B.6): loopback bind only, a random bearer token required on every request, and a
// discovery file under the app-data dir so a shim/host can find the port+token. Off by default; the
// listener never initializes while the flag is off (perf-toggle precedent). Every tool call the SDK
// narrates is mirrored into the in-app LogService (Log pane = audit trail).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Therion.Build;
using Therion.Mcp;
using Therion.Processing.Abstractions;
using ThIDE.Resources;

namespace ThIDE.Services;

/// <summary>
/// Owns the running IDE's loopback MCP listener. Starts and stops to follow the
/// <c>EnableMcpServer</c> setting, live.
/// </summary>
public interface IMcpHostService : IAsyncDisposable
{
    /// <summary>True while the Kestrel listener is up.</summary>
    bool IsListening { get; }

    /// <summary>The bound loopback port while listening, else null.</summary>
    int? Port { get; }

    /// <summary>
    /// The live endpoint (port, token, URL) while listening, else null. The in-process way for the
    /// Assistant pane to self-connect (D-043) — the discovery file stays what *external* shims read.
    /// </summary>
    McpEndpoint? Endpoint { get; }

    /// <summary>Raised (on an arbitrary thread) whenever <see cref="IsListening"/> changes.</summary>
    event EventHandler? StateChanged;

    /// <summary>Start or stop the listener to match the current <c>EnableMcpServer</c> setting. Idempotent.</summary>
    Task ApplySettingAsync(CancellationToken ct = default);

    /// <summary>Stop the listener and remove the discovery file (idempotent) — for a clean shutdown.</summary>
    Task StopAsync();

    /// <summary>
    /// Non-blocking shutdown for the window's Closing handler: removes the discovery file synchronously
    /// (so no host reconnects to a dying port) and starts the async listener stop without blocking the UI
    /// thread. Blocking here can deadlock the graceful drain against an in-flight UI-marshalling request.
    /// </summary>
    void RequestShutdown();
}

public sealed class McpHostService : IMcpHostService
{
    private readonly IAppSettingsService _settings;
    private readonly ILogService _log;
    private readonly IUiBridge _uiBridge;
    private readonly IExternalToolLocator _toolLocator;
    private readonly ITherionCompiler _compiler;
    private readonly IWorkspaceSession? _session;
    private readonly IUnsavedBufferProvider? _buffers;
    private readonly IWorkspaceTrustService? _trust;
    private readonly IGitPermission? _gitPermission;
    private readonly ICompileGate? _compileGate;
    private readonly IBlenderRenderHost? _blender;

    // Serializes start/stop transitions so a fast toggle or a settings change mid-start can't race.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _discoveryPath;
    private WebApplication? _app;
    private bool _blenderOffered;   // the running server offers the Blender tools
    private int? _port;
    private McpEndpoint? _endpoint;
    private bool _disposed;

    private static readonly string Version =
        (typeof(McpHostService).Assembly.GetName().Version ?? new Version(0, 0, 0)).ToString();

    public McpHostService(
        IAppSettingsService settings,
        ILogService log,
        IUiBridge uiBridge,
        IExternalToolLocator toolLocator,
        ITherionCompiler compiler,
        IWorkspaceSession? session = null,
        IUnsavedBufferProvider? buffers = null,
        IWorkspaceTrustService? trust = null,
        ICompileGate? compileGate = null,
        IBlenderRenderHost? blender = null,
        IGitPermission? gitPermission = null)
        : this(settings, log, uiBridge, toolLocator, compiler, session, buffers, DiscoveryFilePath(), trust, compileGate, blender, gitPermission) { }

    // Test seam (InternalsVisibleTo ThIDE.Tests): a discovery path under a temp dir keeps a test run
    // from writing or deleting the developer's real %AppData%/ThIDE/mcp-endpoint.json. Not seen by DI,
    // which only picks public constructors.
    internal McpHostService(
        IAppSettingsService settings,
        ILogService log,
        IUiBridge uiBridge,
        IExternalToolLocator toolLocator,
        ITherionCompiler compiler,
        IWorkspaceSession? session,
        IUnsavedBufferProvider? buffers,
        string discoveryPath,
        IWorkspaceTrustService? trust = null,
        ICompileGate? compileGate = null,
        IBlenderRenderHost? blender = null,
        IGitPermission? gitPermission = null)
    {
        _settings = settings;
        _log = log;
        _uiBridge = uiBridge;
        _toolLocator = toolLocator;
        _compiler = compiler;
        _session = session;
        _buffers = buffers;
        _compileGate = compileGate;
        _discoveryPath = discoveryPath;
        _trust = trust;
        _blender = blender;
        _gitPermission = gitPermission;
        _settings.Changed += OnSettingsChanged;
    }

    public bool IsListening => _app is not null;

    public int? Port => _port;

    public McpEndpoint? Endpoint => _endpoint;

    public event EventHandler? StateChanged;

    /// <summary>Absolute path of the discovery file a shim/host reads to find the endpoint.</summary>
    public static string DiscoveryFilePath() => McpEndpoint.DefaultPath();

    public async Task ApplySettingAsync(CancellationToken ct = default)
    {
        if (_disposed) return;
        bool wanted = _settings.Current.EnableMcpServer;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (wanted && _app is null) await StartCoreAsync(ct).ConfigureAwait(false);
            else if (!wanted && _app is not null) await StopCoreAsync().ConfigureAwait(false);
            else if (wanted && BlenderWanted != _blenderOffered)
            {
                // The Blender module was turned on or off: the tools agents see follow it, which takes a
                // new server (a tool list is fixed when one starts). Agents reconnect through the endpoint file.
                _log.Info($"MCP server: restarting {(BlenderWanted ? "with" : "without")} the Blender render tools.");
                await StopCoreAsync().ConfigureAwait(false);
                await StartCoreAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_app is not null) await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void RequestShutdown()
    {
        // Remove the endpoint file at once so nothing reconnects to a port that's about to die, then let
        // the async stop drain on the thread pool. The process is exiting, so the OS reclaims the socket
        // even if StopAsync doesn't finish; blocking the UI thread here would risk a drain deadlock.
        TryDeleteDiscoveryFile();
        _ = Task.Run(StopAsync);
    }

    // ---- lifecycle (caller holds the gate) -------------------------------------------------

    private async Task StartCoreAsync(CancellationToken ct)
    {
        // Declared before the try so a failed start can dispose the WebApplication it built: _app is only
        // assigned after StartAsync succeeds, so the catch cannot rely on it (code review, 2026-07-11).
        WebApplication? app = null;
        try
        {
            int port = FindFreeLoopbackPort();
            string token = GenerateToken();

            var builder = CreateLoopbackBuilder();

            // Listen wins over UseUrls/ASPNETCORE_URLS, so the bind is authoritatively loopback-only.
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port));

            // Route only our own narration (tool calls at Information) into the Log pane; keep Kestrel
            // and hosting chatter to warnings so the audit trail stays readable.
            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Information);
            builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
            builder.Logging.AddProvider(new LogServiceLoggerProvider(_log));

            // App-owned singletons: registered as *instances*, which the child container never disposes,
            // so stopping the host cannot tear down services the IDE still uses. The tool locator is the
            // user's configured one, so run_build honours the same Therion path the Build pane does (D-029).
            builder.Services.AddSingleton(_uiBridge);   // presence => the R3 catalog is eligible
            builder.Services.AddSingleton(_toolLocator);
            builder.Services.AddSingleton(_compiler);
            // A build whose thconfig runs `system` commands asks the folder's trust first, like hooks do.
            if (_trust is not null) builder.Services.AddSingleton<IBuildApproval>(new TrustBuildApproval(_trust));
            // The read-only git tools run git only where the user allowed it ("Allow git here").
            if (_gitPermission is not null) builder.Services.AddSingleton<IGitAccess>(new PermissionGitAccess(_gitPermission));
            // The Build pane's gate, so an agent's run_build and the user's F5 / compile-on-save never
            // run Therion on the same project at once.
            if (_compileGate is not null) builder.Services.AddSingleton(_compileGate);
            // The Blender panel's renderer and model sources: its presence adds the render tools. Only while
            // the Blender module is on: turned off, agents cannot render either.
            bool blender = BlenderWanted;
            if (blender) builder.Services.AddSingleton(_blender!);

            // The workspace tools read the running IDE (T-03.2): the live session model with unsaved
            // buffers overlaid, marshalled onto the UI thread. A fresh host per server start, registered as
            // a factory so the child container disposes it (releasing its semaphore) when the host stops.
            // Without a session (a test of the host shell itself) fall back to a disk-backed host.
            var session = _session;
            var buffers = _buffers;
            if (session is not null && buffers is not null)
                builder.Services.AddSingleton<IWorkspaceHost>(_ => new LiveWorkspaceHost(session, buffers, _uiBridge));
            else
                builder.Services.AddSingleton<IWorkspaceHost>(_ => new WorkspaceHost(SeedWorkspacePath()));

            builder.Services
                .AddMcpServer(o => o.ServerInfo = new() { Name = "therion-mcp (in-app)", Version = Version })
                .WithHttpTransport()
                .AddTherionMcpTools(McpProfile.Full);

            app = builder.Build();

            // Loopback is not a trust boundary on a shared machine, so every request must carry the token
            // (02 §B.6.1). This runs before the mapped MCP endpoints.
            app.Use(async (HttpContext context, RequestDelegate next) =>
            {
                if (!IsAuthorized(context.Request, token))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                await next(context).ConfigureAwait(false);
            });
            app.MapMcp();

            await app.StartAsync(ct).ConfigureAwait(false);

            _app = app;
            _blenderOffered = blender;
            _port = port;
            _endpoint = new McpEndpoint(
                port, token, Environment.ProcessId,
                DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                $"http://127.0.0.1:{port}/");
            WriteDiscoveryFile(_endpoint);
            _log.Info($"MCP server listening on http://127.0.0.1:{port}/ (bearer token required). "
                + $"Endpoint written to {_discoveryPath}.");
        }
        catch (Exception ex)
        {
            // A failed start must never crash the IDE; leave the flag on so the user can retry after
            // fixing the cause (e.g. a missing ASP.NET Core runtime, or the port being taken).
            _log.Error($"MCP server failed to start: {ex.Message}");
            if (app is not null)
            {
                try { await app.StopAsync().ConfigureAwait(false); } catch { /* may never have started */ }
                try { await app.DisposeAsync().ConfigureAwait(false); } catch { /* best effort */ }
            }
            _app = null;
            _port = null;
            _endpoint = null;
        }
        RaiseStateChanged();
    }

    private async Task StopCoreAsync()
    {
        var app = _app;
        _app = null;
        _port = null;
        _endpoint = null;
        TryDeleteDiscoveryFile();
        if (app is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await app.StopAsync(timeout.Token).ConfigureAwait(false); } catch { /* shutting down */ }
            try { await app.DisposeAsync().ConfigureAwait(false); } catch { /* shutting down */ }
        }
        _log.Info("MCP server stopped.");
        RaiseStateChanged();
    }

    // ---- helpers ----------------------------------------------------------------------------

    /// <summary>True when the server is to offer the Blender render tools: the host can render and the
    /// Blender module is on (Preferences).</summary>
    private bool BlenderWanted => _blender is not null && _settings.Current.EnableBlenderAnimation;

    private string? SeedWorkspacePath()
    {
        try
        {
            var active = _session?.ActiveThconfig?.FullPath;
            if (!string.IsNullOrEmpty(active)) return active;
            var root = _session?.RootPath;
            return string.IsNullOrEmpty(root) ? null : root;
        }
        catch
        {
            return null;
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // settings.Changed fires synchronously on the UI thread (Preferences ▸ Apply). Task.Run so the
        // start path — which builds Kestrel and binds the socket — never runs inline on the dispatcher.
        _ = Task.Run(ApplyFromEventAsync);
    }

    private async Task ApplyFromEventAsync()
    {
        try { await ApplySettingAsync().ConfigureAwait(false); }
        catch (Exception ex) { _log.Warning($"MCP server: applying the setting failed: {ex.Message}"); }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    internal static bool IsAuthorized(HttpRequest request, string token)
    {
        var header = request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var presented = Encoding.UTF8.GetBytes(header[prefix.Length..].Trim());
        var expected = Encoding.UTF8.GetBytes(token);
        // Length is gated first (it isn't secret); the bytes are compared in constant time.
        return presented.Length == expected.Length
            && CryptographicOperations.FixedTimeEquals(presented, expected);
    }

    internal static string GenerateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// The web host builder both in-app servers start from. Its arguments are fixed, so the Avalonia
    /// command line (opened file paths) can't reconfigure the host, and the explicit content root avoids
    /// surprises from the process working directory. The host's default watch on appsettings.json is off:
    /// there is no such file to reload, and on Linux the watcher takes an inotify instance, whose creation
    /// throws once the per-user limit is reached, so the server would fail to start for want of it.
    /// </summary>
    internal static WebApplicationBuilder CreateLoopbackBuilder() =>
        WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = ["--hostBuilder:reloadConfigOnChange=false"],
            ContentRootPath = AppContext.BaseDirectory,
        });

    /// <summary>Reserves a free loopback TCP port, then releases it for Kestrel to bind.</summary>
    internal static int FindFreeLoopbackPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
        finally { probe.Stop(); }
    }

    /// <summary>
    /// Writes a file only its owner can read: a discovery file holds a bearer token in cleartext.
    /// %AppData% is user-scoped on Windows, but the POSIX ~/.config fallback is created world-readable
    /// under a normal umask, and changing the mode after the write leaves a window in which another
    /// local user can open the file and keep reading the token. So on POSIX the folder is created
    /// 0700, the content goes to a fresh 0600 file, and that file is renamed over the old one.
    /// </summary>
    internal static void WriteOwnerOnly(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (OperatingSystem.IsWindows())
        {
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, text);
            return;
        }

        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temp = path + "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)) + ".tmp";
        try
        {
            // CreateNew: never write into a file someone else put there first.
            using (var stream = new FileStream(temp, new FileStreamOptions
                   {
                       Mode = FileMode.CreateNew,
                       Access = FileAccess.Write,
                       UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                   }))
            using (var writer = new StreamWriter(stream))
                writer.Write(text);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* best effort */ }
            throw;
        }
    }

    private void WriteDiscoveryFile(McpEndpoint info)
    {
        try
        {
            WriteOwnerOnly(_discoveryPath, info.ToJson());
        }
        catch (Exception ex)
        {
            _log.Warning($"MCP server: could not write the discovery file: {ex.Message}");
        }
    }

    private void TryDeleteDiscoveryFile()
    {
        try
        {
            if (File.Exists(_discoveryPath)) File.Delete(_discoveryPath);
        }
        catch { /* best effort */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    // ---- ILogger → LogService bridge --------------------------------------------------------

    /// <summary>Forwards the MCP server's own log output (tool-call narration) into the in-app Log pane.</summary>
    private sealed class LogServiceLoggerProvider(ILogService log) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Forwarder(log);
        public void Dispose() { }

        private sealed class Forwarder(ILogService log) : ILogger
        {
            private static readonly IDisposable Scope = new NullScope();

            public IDisposable BeginScope<TState>(TState state) where TState : notnull => Scope;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                var message = formatter(state, exception);
                if (string.IsNullOrEmpty(message)) return;
                var verbosity = logLevel switch
                {
                    LogLevel.Critical or LogLevel.Error => LogVerbosity.Error,
                    LogLevel.Warning => LogVerbosity.Warning,
                    _ => LogVerbosity.Info,
                };
                log.Log(verbosity, $"[MCP] {message}");
            }

            private sealed class NullScope : IDisposable { public void Dispose() { } }
        }
    }
}

/// <summary>
/// The in-app answer to "may this agent-started build run the thconfig's system commands?": the
/// folder's trust, asked of the user when it is not settled yet — the question hooks and tasks ask.
/// </summary>
internal sealed class TrustBuildApproval(IWorkspaceTrustService trust) : IBuildApproval
{
    public Task<bool> ApproveSystemCommandsAsync(string root, string entryPoint, IReadOnlyList<string> systemCommands,
        CancellationToken ct = default) => trust.EnsureTrustedAsync(root, Tr.Get("Trust_ReasonSystemCommands"));
}

/// <summary>The in-app answer to "may an agent's git tool run git here?": the folder's "Allow git here".</summary>
internal sealed class PermissionGitAccess(IGitPermission permission) : IGitAccess
{
    public bool IsGitAllowed(string folder) => permission.IsGitAllowed(folder);

    public string DeclinedReason =>
        $"The user has not allowed git in this project folder. Ask them to choose '{Tr.Get("Git_Status_AllowHere")}' in ThIDE's Source Control panel.";
}
