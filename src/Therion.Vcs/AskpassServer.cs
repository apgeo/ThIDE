// The app's side of the askpass bridge (see AskpassClient for the protocol). One endpoint per ThIDE
// run, with a random name and a random token; both reach only the git processes ThIDE starts, by
// their environment. A request without the right token is refused and never shown to the user.
// Questions are answered one at a time, in the order they arrive.

using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Therion.Vcs;

/// <summary>One question git or ssh asks, as the user should see it.</summary>
/// <param name="Text">The prompt, word for word (it may span lines: ssh's host-key question does).</param>
/// <param name="SshPromptKind">OpenSSH's <c>SSH_ASKPASS_PROMPT</c>: <c>confirm</c>, <c>none</c> or empty.</param>
public sealed record AskpassPrompt(string Text, string SshPromptKind = "")
{
    /// <summary>A yes/no question (ssh's unknown host key): answered with the literal <c>yes</c> or <c>no</c>.</summary>
    public bool IsConfirmation
    {
        get
        {
            if (SshPromptKind == "confirm") return true;
            var t = Text.TrimEnd();
            return t.EndsWith("(yes/no)?", StringComparison.OrdinalIgnoreCase)
                || t.EndsWith("(yes/no/[fingerprint])?", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The answer should be masked. Everything but a user name is treated as a secret (git translates
    /// its prompts, so "password" cannot be relied on to appear in English).
    /// </summary>
    public bool IsSecret => !IsConfirmation && !Text.Contains("username", StringComparison.OrdinalIgnoreCase)
                                             && !Text.Contains("user name", StringComparison.OrdinalIgnoreCase);
}

public sealed class AskpassServer : IAsyncDisposable
{
    private readonly Func<AskpassPrompt, CancellationToken, Task<string?>> _answer;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly byte[] _token;
    private readonly byte[] _quietToken;
    private readonly string? _socketDirectory;
    private readonly Socket? _listener;
    private Task _loop = Task.CompletedTask;
    private int _cancelled;
    private int _refused;
    private int _quiet;

    /// <summary>The Unix socket path, or the pipe name on Windows.</summary>
    public string Endpoint { get; }
    public string Token { get; }

    /// <summary>
    /// The token of runs that may not ask (fetch on open): their questions are declined at once,
    /// never shown, and counted, so ThIDE can tell "needs sign-in" from "cannot reach the remote".
    /// </summary>
    public string QuietToken { get; }

    /// <summary>How many questions the user cancelled so far (a run compares it before and after).</summary>
    public int CancelCount => Volatile.Read(ref _cancelled);
    /// <summary>How many questions runs that may not ask would have asked.</summary>
    public int QuietCount => Volatile.Read(ref _quiet);
    /// <summary>How many requests came with a wrong token.</summary>
    public int RefusedCount => Volatile.Read(ref _refused);

    private AskpassServer(Func<AskpassPrompt, CancellationToken, Task<string?>> answer, string? baseDirectory)
    {
        _answer = answer;
        _token = RandomNumberGenerator.GetBytes(32);
        Token = Convert.ToHexString(_token).ToLowerInvariant();
        _quietToken = RandomNumberGenerator.GetBytes(32);
        QuietToken = Convert.ToHexString(_quietToken).ToLowerInvariant();
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        if (OperatingSystem.IsWindows())
        {
            Endpoint = "thide-askpass-" + id;
            return;
        }
        // A folder only this user may enter, holding the socket: nobody else can even connect.
        var root = baseDirectory ?? RuntimeDirectory();
        _socketDirectory = Path.Combine(root, "thide-" + id[..8]);
        Directory.CreateDirectory(_socketDirectory);
        File.SetUnixFileMode(_socketDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Endpoint = Path.Combine(_socketDirectory, "askpass.sock");
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(Endpoint));
        File.SetUnixFileMode(Endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        _listener.Listen(4);
    }

    /// <summary>Opens the endpoint and starts answering.</summary>
    /// <param name="answer">Shows the question; returns the answer, or null when the user cancelled.</param>
    /// <param name="baseDirectory">Where the socket's folder goes (default: the per-user runtime folder).</param>
    public static AskpassServer Start(Func<AskpassPrompt, CancellationToken, Task<string?>> answer, string? baseDirectory = null)
    {
        var server = new AskpassServer(answer, baseDirectory);
        server._loop = OperatingSystem.IsWindows() ? server.PipeLoopAsync() : server.SocketLoopAsync();
        return server;
    }

    /// <summary>The per-user runtime folder ($XDG_RUNTIME_DIR), else the (per-user on macOS) temp folder.</summary>
    private static string RuntimeDirectory()
    {
        var xdg = System.Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return !string.IsNullOrEmpty(xdg) && Directory.Exists(xdg) ? xdg : Path.GetTempPath();
    }

    /// <summary>
    /// What a git run gets so its questions reach this server. <paramref name="helperPath"/> is the
    /// thide-askpass program. A run that may not ask gets the quiet token: its questions are declined.
    /// </summary>
    public IReadOnlyDictionary<string, string> Environment(string helperPath, bool interactive = true) => new Dictionary<string, string>
    {
        [AskpassClient.EndpointVariable] = Endpoint,
        [AskpassClient.TokenVariable] = interactive ? Token : QuietToken,
        ["GIT_ASKPASS"] = helperPath,
        ["SSH_ASKPASS"] = helperPath,
        // Use the helper even when ThIDE was started from a terminal (ssh would otherwise ask there).
        ["SSH_ASKPASS_REQUIRE"] = "force",
    };

    private async Task SocketLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try { client = await _listener!.AcceptAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = ServeAsync(new NetworkStream(client, ownsSocket: true));
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task PipeLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(Endpoint, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }
            _ = ServeAsync(pipe);
        }
    }

    private async Task ServeAsync(Stream stream)
    {
        await using var _ = stream.ConfigureAwait(false);
        try
        {
            var utf8 = new UTF8Encoding(false);
            using var reader = new StreamReader(stream, utf8, false, 1024, leaveOpen: true);
            await using var writer = new StreamWriter(stream, utf8, leaveOpen: true) { NewLine = "\n" };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));   // the request itself is a few short lines
            var magic = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            var token = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            var prompt64 = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            var kind = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) ?? "";
            if (magic == AskpassClient.Magic && token is not null && prompt64 is not null && Matches(token, _quietToken))
            {
                Interlocked.Increment(ref _quiet);
                await writer.WriteLineAsync(AskpassClient.Cancel).ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
                return;
            }
            if (magic != AskpassClient.Magic || token is null || prompt64 is null || !Matches(token, _token))
            {
                Interlocked.Increment(ref _refused);
                await writer.WriteLineAsync(AskpassClient.Deny).ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
                return;
            }
            var prompt = new AskpassPrompt(utf8.GetString(Convert.FromBase64String(prompt64)), kind);

            string? answer;
            await _oneAtATime.WaitAsync(_stop.Token).ConfigureAwait(false);
            try { answer = await _answer(prompt, _stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { answer = null; }
            finally { _oneAtATime.Release(); }

            if (answer is null) Interlocked.Increment(ref _cancelled);
            await writer.WriteLineAsync(answer is null ? AskpassClient.Cancel : AskpassClient.Ok + Convert.ToBase64String(utf8.GetBytes(answer)))
                .ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or FormatException or ObjectDisposedException)
        {
            /* the helper went away, or sent nonsense: it reports a failure to git on its own */
        }
    }

    private static bool Matches(string token, byte[] expected)
    {
        byte[] given;
        try { given = Convert.FromHexString(token.Trim()); }
        catch (FormatException) { return false; }
        return given.Length == expected.Length && CryptographicOperations.FixedTimeEquals(given, expected);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener?.Dispose();
        try { await _loop.ConfigureAwait(false); } catch { /* stopping */ }
        if (_socketDirectory is not null)
            try { Directory.Delete(_socketDirectory, recursive: true); } catch { /* best effort */ }
        _stop.Dispose();
    }
}
