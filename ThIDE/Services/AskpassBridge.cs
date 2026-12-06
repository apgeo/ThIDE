// The app's end of the askpass bridge: when git or ssh needs to ask the user something (a user name,
// a token, a key passphrase, an unknown host key), the thide-askpass helper beside ThIDE forwards the
// question here and the answer goes back the same way. ThIDE stores none of it; git's credential
// helpers and the SSH agent remember what the user wants remembered.
//
// The endpoint opens on first use, for the rest of the run. Without the helper (a build that did
// not copy it), git runs without a bridge: a question then fails cleanly instead of waiting.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Therion.Vcs;

namespace ThIDE.Services;

public interface IAskpassBridge
{
    /// <summary>The bridge for git runs, or null when the helper is missing or the endpoint could not open.</summary>
    AskpassSetup? Setup { get; }
}

public sealed class AskpassBridge : IAskpassBridge, IDisposable
{
    private readonly Func<AskpassPrompt, CancellationToken, Task<string?>> _ask;
    private readonly string _helperPath;
    private readonly ILogService? _log;
    private readonly object _gate = new();
    private AskpassServer? _server;
    private bool _tried;

    public AskpassBridge(ILogService? log = null) : this(null, null, log) { }

    /// <param name="ask">Shows a question (default: the askpass dialog over the main window).</param>
    /// <param name="helperPath">The helper program (default: thide-askpass beside ThIDE).</param>
    internal AskpassBridge(Func<AskpassPrompt, CancellationToken, Task<string?>>? ask, string? helperPath, ILogService? log)
    {
        _ask = ask ?? Views.AskpassDialog.AskOverMainAsync;
        _helperPath = helperPath ?? Path.Combine(AppContext.BaseDirectory, AskpassSetup.HelperFileName);
        _log = log;
    }

    public AskpassSetup? Setup
    {
        get
        {
            lock (_gate)
            {
                if (_server is not null) return new AskpassSetup(_server, _helperPath);
                if (_tried) return null;
                _tried = true;
                if (!File.Exists(_helperPath))
                {
                    _log?.Warning($"git: the sign-in helper '{_helperPath}' is missing; git cannot ask for passwords or passphrases.");
                    return null;
                }
                try { _server = AskpassServer.Start(_ask); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException or PlatformNotSupportedException)
                {
                    _log?.Warning("git: the sign-in bridge could not open: " + ex.Message);
                    return null;
                }
                return new AskpassSetup(_server, _helperPath);
            }
        }
    }

    public void Dispose()
    {
        AskpassServer? server;
        lock (_gate) { server = _server; _server = null; }
        if (server is not null)
            try { server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch { /* exiting */ }
    }
}
