// The SSH key helper: create an ed25519 key with a passphrase, read its public key to paste into
// GitHub, GitLab or Forgejo, and test a connection with `ssh -T`.
//
// The passphrase never goes on a command line (where other users could read it in the process list)
// nor through standard input: ssh-keygen asks for it through SSH_ASKPASS, as ssh does for a key's
// passphrase. A one-run askpass endpoint (AskpassServer, with its own random token) answers ssh-keygen's
// two questions ("Enter passphrase", "Enter same passphrase again") from memory, so no dialog shows.
// An ssh-keygen that does not use SSH_ASKPASS (OpenSSH before 8.4 without a DISPLAY, some Windows
// builds) would make a key without a passphrase; the private key file is checked afterwards, and such
// a key is deleted again and reported. An existing key file is never overwritten.

using System.Text;
using Therion.Build.Automation;

namespace Therion.Vcs;

public enum SshKeyOutcome
{
    Created,
    /// <summary>A file is already there (the key or its .pub); nothing was written.</summary>
    Exists,
    /// <summary>ssh-keygen was not found.</summary>
    ToolMissing,
    /// <summary>ssh-keygen made the key without taking the passphrase; it was removed again.</summary>
    PassphraseNotTaken,
    /// <summary>ssh-keygen failed; <see cref="SshKeyResult.Message"/> holds its words.</summary>
    Failed,
}

public sealed record SshKeyResult(SshKeyOutcome Outcome, string Message = "", string? PublicKey = null);

/// <summary>How an <c>ssh -T</c> test ended.</summary>
/// <param name="Connected">ssh connected and signed in (exit code other than 255: hosting services answer
/// a shell request with a greeting and a code of their own).</param>
/// <param name="Output">ssh's and the server's words, as they are (the greeting names the account).</param>
public sealed record SshTestResult(bool Connected, int ExitCode, string Output, bool SignInCancelled = false);

public static class SshKeys
{
    /// <summary>The usual key file: ~/.ssh/id_ed25519 (ssh tries it without any configuration).</summary>
    public static string DefaultKeyPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "id_ed25519");

    /// <summary>Where to add a public key on the common hosting services.</summary>
    public static IReadOnlyList<(string Name, string Url)> KeyPages { get; } =
    [
        ("GitHub", "https://github.com/settings/ssh/new"),
        ("GitLab", "https://gitlab.com/-/user_settings/ssh_keys"),
        ("Codeberg (Forgejo)", "https://codeberg.org/user/settings/keys"),
    ];

    /// <summary>The page for SSH keys on a Forgejo or Gitea server at <paramref name="serverUrl"/>.</summary>
    public static string ForgejoKeyPage(string serverUrl) => serverUrl.TrimEnd('/') + "/user/settings/keys";

    /// <summary>
    /// ssh-keygen (or ssh, with <paramref name="program"/>): on PATH, else beside Git for Windows's git
    /// (<c>usr\bin</c>), else Windows's own OpenSSH. Null when none is there.
    /// </summary>
    public static string? FindTool(string program, string? gitPath = null)
    {
        var exe = OperatingSystem.IsWindows() ? program + ".exe" : program;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathFullyQualified(dir)) continue;
            var full = Path.Combine(dir, exe);
            if (File.Exists(full)) return full;
        }
        if (OperatingSystem.IsWindows())
        {
            if (!string.IsNullOrEmpty(gitPath) && Path.GetDirectoryName(Path.GetDirectoryName(gitPath)) is { } gitRoot)
            {
                var bundled = Path.Combine(gitRoot, "usr", "bin", exe);
                if (File.Exists(bundled)) return bundled;
            }
            var system = Path.Combine(Environment.SystemDirectory, "OpenSSH", exe);
            if (File.Exists(system)) return system;
        }
        return null;
    }

    /// <summary>The public key file beside <paramref name="keyPath"/>.</summary>
    public static string PublicKeyPath(string keyPath) => keyPath + ".pub";

    /// <summary>The public key text (one line), or null when there is none.</summary>
    public static string? ReadPublicKey(string keyPath)
    {
        try
        {
            var pub = PublicKeyPath(keyPath);
            return File.Exists(pub) ? File.ReadAllText(pub).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Whether an OpenSSH private key file is protected by a passphrase: its cipher is not "none".
    /// Null when the file is not in the OpenSSH format.
    /// </summary>
    public static bool? IsEncrypted(string privateKeyText)
    {
        const string begin = "-----BEGIN OPENSSH PRIVATE KEY-----", end = "-----END OPENSSH PRIVATE KEY-----";
        var b = privateKeyText.IndexOf(begin, StringComparison.Ordinal);
        var e = privateKeyText.IndexOf(end, StringComparison.Ordinal);
        if (b < 0 || e < b) return null;
        byte[] data;
        try { data = Convert.FromBase64String(new string(privateKeyText[(b + begin.Length)..e].Where(c => !char.IsWhiteSpace(c)).ToArray())); }
        catch (FormatException) { return null; }
        var magic = Encoding.ASCII.GetBytes("openssh-key-v1\0");
        if (data.Length < magic.Length + 4 || !data.AsSpan(0, magic.Length).SequenceEqual(magic)) return null;
        var at = magic.Length;
        var len = (data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3];
        if (len <= 0 || at + 4 + len > data.Length) return null;
        return Encoding.ASCII.GetString(data, at + 4, len) != "none";
    }

    /// <summary>
    /// Creates an ed25519 key at <paramref name="keyPath"/> (and its .pub) protected by
    /// <paramref name="passphrase"/> (empty: no passphrase). Never overwrites a file.
    /// </summary>
    /// <param name="sshKeygen">ssh-keygen, by full path (<see cref="FindTool"/>).</param>
    /// <param name="askpassHelper">The thide-askpass program, which hands ssh-keygen the passphrase.</param>
    /// <param name="comment">The key's comment (shown beside it on the hosting service).</param>
    public static async Task<SshKeyResult> CreateAsync(string? sshKeygen, string askpassHelper, string keyPath, string passphrase,
        string comment, IGitProcessStarter? starter = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(sshKeygen)) return new SshKeyResult(SshKeyOutcome.ToolMissing);
        var key = Path.GetFullPath(keyPath);
        var pub = PublicKeyPath(key);
        if (File.Exists(key) || File.Exists(pub) || Directory.Exists(key)) return new SshKeyResult(SshKeyOutcome.Exists);
        EnsurePrivateFolder(Path.GetDirectoryName(key)!);

        var args = new List<string> { "-q", "-t", "ed25519", "-a", "100", "-C", comment, "-f", key };
        var env = new Dictionary<string, string>();
        AskpassServer? server = null;
        try
        {
            if (passphrase.Length == 0)
            {
                args.Add("-N");
                args.Add("");
            }
            else
            {
                var asked = 0;
                server = AskpassServer.Start((_, _) => Task.FromResult(Interlocked.Increment(ref asked) <= 3 ? passphrase : null));
                foreach (var (k, v) in server.Environment(askpassHelper)) env[k] = v;
                // OpenSSH before 8.4 uses SSH_ASKPASS only when DISPLAY is set.
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) env["DISPLAY"] = ":0";
            }
            var spec = new ProcessSpec(sshKeygen, args, WorkingDirectory: Path.GetDirectoryName(key), Environment: env, Timeout: TimeSpan.FromSeconds(60));
            var r = await (starter ?? ProcessRunnerGitStarter.Instance).StartAsync(spec, ct).ConfigureAwait(false);
            if (!r.Succeeded || !File.Exists(key) || !File.Exists(pub))
                return new SshKeyResult(SshKeyOutcome.Failed, r.Message.Length > 0 ? r.Message : r.OutputText.Trim());
            if (passphrase.Length > 0 && IsEncrypted(await File.ReadAllTextAsync(key, ct).ConfigureAwait(false)) != true)
            {
                TryDelete(key);
                TryDelete(pub);
                return new SshKeyResult(SshKeyOutcome.PassphraseNotTaken);
            }
            return new SshKeyResult(SshKeyOutcome.Created, PublicKey: ReadPublicKey(key));
        }
        finally
        {
            if (server is not null) await server.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static void EnsurePrivateFolder(string dir)
    {
        if (Directory.Exists(dir)) return;
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* reported anyway */ }
    }

    // ---- testing a connection -------------------------------------------------------------------

    /// <summary>
    /// Reads "[user@]host[:port]" (an alias from ~/.ssh/config is a host too). The user defaults to
    /// <c>git</c>, which every hosting service uses. Null when it cannot be a host.
    /// </summary>
    public static (string Target, int? Port)? ParseTarget(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) t = t[6..].TrimEnd('/');
        if (t.Length == 0 || t[0] == '-' || t.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '\\' or '\'' or '"' or ';' or '`' or '$'))
            return null;
        int? port = null;
        var colon = t.LastIndexOf(':');
        if (colon > 0 && t.IndexOf(']') < colon)
        {
            if (!int.TryParse(t[(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p) || p is < 1 or > 65535)
                return null;
            port = p;
            t = t[..colon];
        }
        var at = t.LastIndexOf('@');
        var host = at >= 0 ? t[(at + 1)..] : t;
        var user = at >= 0 ? t[..at] : "git";
        if (host.Length == 0 || user.Length == 0 || host[0] == '-' || user[0] == '-') return null;
        return (user + "@" + host, port);
    }

    /// <summary>The arguments of <c>ssh -T</c> for a parsed target.</summary>
    public static IReadOnlyList<string> TestArgs(string target, int? port)
    {
        var args = new List<string> { "-T", "-o", "ConnectTimeout=15" };
        if (port is { } p) { args.Add("-p"); args.Add(p.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        args.Add("--");
        args.Add(target);
        return args;
    }

    /// <summary>
    /// <c>ssh -T [user@]host</c>, with questions (passphrase, unknown host key) going to the askpass
    /// bridge. Exit code 255 is ssh's own failure; anything else means it connected and signed in.
    /// </summary>
    public static async Task<SshTestResult> TestAsync(string ssh, string target, int? port, AskpassSetup? askpass,
        IGitProcessStarter? starter = null, CancellationToken ct = default)
    {
        var env = new Dictionary<string, string>();
        if (askpass is not null)
        {
            foreach (var (k, v) in askpass.Server.Environment(askpass.HelperPath)) env[k] = v;
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) env["DISPLAY"] = ":0";
        }
        var cancels = askpass?.Server.CancelCount ?? 0;
        var spec = new ProcessSpec(ssh, TestArgs(target, port), Environment: env, Timeout: TimeSpan.FromSeconds(60));
        var r = await (starter ?? ProcessRunnerGitStarter.Instance).StartAsync(spec, ct).ConfigureAwait(false);
        var output = (r.OutputText + "\n" + r.Error).Trim();
        if (r.StartError is not null) output = r.StartError;
        var cancelled = askpass is not null && askpass.Server.CancelCount != cancels;
        return new SshTestResult(r.StartError is null && !r.TimedOut && !r.Cancelled && r.ExitCode != 255, r.ExitCode, output, cancelled);
    }
}
