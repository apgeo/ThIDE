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

    /// <summary>What the sign-in window shows about git's credential helpers (set by the git service).</summary>
    Func<CancellationToken, Task<(CredentialSetup? Setup, bool HasRepository)>>? CredentialInfo { get; set; }
}

public sealed class AskpassBridge : IAskpassBridge, IDisposable
{
    private readonly Func<AskpassPrompt, CancellationToken, Task<string?>> _ask;
    private readonly Func<SignInRequest, CancellationToken, Task<SignInAnswer?>> _signIn;
    private readonly string _helperPath;
    private readonly ILogService? _log;
    private readonly object _gate = new();
    private AskpassServer? _server;
    private AskpassSession? _session;
    private bool _tried;

    public AskpassBridge(ILogService? log = null) : this(null, null, log) { }

    /// <param name="ask">Shows a question (default: the askpass dialog over the main window).</param>
    /// <param name="helperPath">The helper program (default: thide-askpass beside ThIDE).</param>
    /// <param name="signIn">Shows the sign-in window (default: over the main window).</param>
    internal AskpassBridge(Func<AskpassPrompt, CancellationToken, Task<string?>>? ask, string? helperPath, ILogService? log,
        Func<SignInRequest, CancellationToken, Task<SignInAnswer?>>? signIn = null)
    {
        _ask = ask ?? Views.AskpassDialog.AskOverMainAsync;
        _signIn = signIn ?? ((r, ct) => Views.SignInDialog.AskOverMainAsync(r, CredentialInfo, ct));
        _helperPath = helperPath ?? Path.Combine(AppContext.BaseDirectory, AskpassSetup.HelperFileName);
        _log = log;
    }

    public AskpassSetup? Setup
    {
        get
        {
            lock (_gate)
            {
                if (_server is not null) return new AskpassSetup(_server, _helperPath, _session);
                if (_tried) return null;
                _tried = true;
                if (!File.Exists(_helperPath))
                {
                    _log?.Warning($"git: the sign-in helper '{_helperPath}' is missing; git cannot ask for passwords or passphrases.");
                    return null;
                }
                // The session keeps one operation from asking twice (git forgets a sign-in when each
                // command ends unless a credential helper keeps it).
                _session = new AskpassSession(_ask, _signIn);
                try { _server = AskpassServer.Start(_session.AnswerAsync); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException or PlatformNotSupportedException)
                {
                    _log?.Warning("git: the sign-in bridge could not open: " + ex.Message);
                    return null;
                }
                return new AskpassSetup(_server, _helperPath, _session);
            }
        }
    }

    public Func<CancellationToken, Task<(CredentialSetup? Setup, bool HasRepository)>>? CredentialInfo { get; set; }

    public void Dispose()
    {
        AskpassServer? server;
        lock (_gate) { server = _server; _server = null; }
        if (server is not null)
            try { server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch { /* exiting */ }
    }
}
