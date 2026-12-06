// The askpass client: what the thide-askpass helper does when git or ssh runs it to ask the user
// something (a user name, a token, a key passphrase, "continue connecting (yes/no)?").
//
// ThIDE opens a local endpoint with a random name for the length of its run (a Unix socket in a
// folder only this user can open, or a named pipe limited to this user on Windows) and hands its
// name and a random token only to its own git processes, through the environment. The helper sends
// the token and the prompt there; the app shows the prompt word for word and sends back the answer,
// which the helper prints for git. Nothing is stored.
//
// This file is compiled into Therion.Vcs and, as a linked source file, into the helper itself, so
// both sides of the protocol are one piece of code. It uses only the base class library: the
// helper is published with Native AOT, so it starts in milliseconds.
//
// Protocol (UTF-8 lines, "\n"):
//   helper → app:  THIDE-ASKPASS 1 / token / base64(prompt) / ssh prompt kind ("confirm", "none" or "")
//   app → helper:  "OK " + base64(answer)  |  "CANCEL"  |  "DENY" (wrong token)
// Exit codes: 0 answered; 1 cancelled, refused or failed; 2 not started by ThIDE.

using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;

namespace Therion.Vcs;

public static class AskpassClient
{
    /// <summary>The endpoint to connect to: a Unix socket path, or a pipe name on Windows.</summary>
    public const string EndpointVariable = "THIDE_ASKPASS_ENDPOINT";
    /// <summary>The token that proves the request comes from a git ThIDE started.</summary>
    public const string TokenVariable = "THIDE_ASKPASS_TOKEN";
    /// <summary>Set by OpenSSH 8.9 and later: <c>confirm</c> for a yes/no question, <c>none</c> for a notice.</summary>
    public const string SshPromptVariable = "SSH_ASKPASS_PROMPT";

    internal const string Magic = "THIDE-ASKPASS 1";
    internal const string Ok = "OK ";
    internal const string Cancel = "CANCEL";
    internal const string Deny = "DENY";

    public const int ExitAnswered = 0;
    public const int ExitCancelled = 1;
    public const int ExitNotStartedByThide = 2;

    /// <summary>
    /// Runs the helper: asks the app for an answer to <paramref name="args"/>[0] and writes it, with a
    /// newline, to <paramref name="stdout"/>.
    /// </summary>
    public static int Run(string[] args, Func<string, string?> getEnvironment, Stream stdout, TextWriter stderr, TimeSpan? connectTimeout = null)
    {
        var endpoint = getEnvironment(EndpointVariable);
        var token = getEnvironment(TokenVariable);
        if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(token))
        {
            stderr.WriteLine("thide-askpass: not started by ThIDE, or ThIDE did not allow a question here.");
            return ExitNotStartedByThide;
        }
        var prompt = args.Length > 0 ? args[0] : "";
        try
        {
            using var stream = Connect(endpoint, connectTimeout ?? TimeSpan.FromSeconds(5));
            var answer = Exchange(stream, token, prompt, getEnvironment(SshPromptVariable) ?? "");
            if (answer is null) return ExitCancelled;
            var bytes = new UTF8Encoding(false).GetBytes(answer + "\n");
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
            return ExitAnswered;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or UnauthorizedAccessException or FormatException)
        {
            stderr.WriteLine("thide-askpass: " + ex.Message);
            return ExitCancelled;
        }
    }

    /// <summary>Sends one question over <paramref name="stream"/>; the answer, or null when cancelled or refused.</summary>
    internal static string? Exchange(Stream stream, string token, string prompt, string sshPromptKind)
    {
        var utf8 = new UTF8Encoding(false);
        var writer = new StreamWriter(stream, utf8, leaveOpen: true) { NewLine = "\n", AutoFlush = false };
        writer.WriteLine(Magic);
        writer.WriteLine(token);
        writer.WriteLine(Convert.ToBase64String(utf8.GetBytes(prompt)));
        writer.WriteLine(sshPromptKind);
        writer.Flush();
        var reader = new StreamReader(stream, utf8, false, 1024, leaveOpen: true);
        var reply = reader.ReadLine();
        if (reply is null || !reply.StartsWith(Ok, StringComparison.Ordinal)) return null;
        return utf8.GetString(Convert.FromBase64String(reply[Ok.Length..]));
    }

    private static Stream Connect(string endpoint, TimeSpan timeout)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.None);
            try { pipe.Connect((int)timeout.TotalMilliseconds); }
            catch { pipe.Dispose(); throw; }
            return pipe;
        }
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { socket.Connect(new UnixDomainSocketEndPoint(endpoint)); }
        catch { socket.Dispose(); throw; }
        return new NetworkStream(socket, ownsSocket: true);
    }
}
