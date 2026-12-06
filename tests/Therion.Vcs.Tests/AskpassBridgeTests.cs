// The askpass bridge: the helper's code talking to the app's server over the real endpoint (a Unix
// socket, or a named pipe on Windows), and once through the built helper program run by real git.

using System.Diagnostics;
using System.Text;

namespace Therion.Vcs.Tests;

public sealed class AskpassBridgeTests : IAsyncDisposable
{
    private readonly string _dir = ShortTemp.Directory();
    private readonly List<AskpassPrompt> _shown = [];
    private Func<AskpassPrompt, string?> _user = _ => "s3cret-ț";
    private readonly AskpassServer _server;

    public AskpassBridgeTests()
    {
        _server = AskpassServer.Start((p, _) =>
        {
            lock (_shown) _shown.Add(p);
            return Task.FromResult(_user(p));
        }, _dir);
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private (int Code, string Out, string Err) Ask(string prompt, string? token = null, string? endpoint = null, string sshKind = "")
    {
        var env = new Dictionary<string, string?>
        {
            [AskpassClient.EndpointVariable] = endpoint ?? _server.Endpoint,
            [AskpassClient.TokenVariable] = token ?? _server.Token,
            [AskpassClient.SshPromptVariable] = sshKind,
        };
        using var stdout = new MemoryStream();
        var stderr = new StringWriter();
        var code = AskpassClient.Run([prompt], k => env.GetValueOrDefault(k), stdout, stderr);
        return (code, Encoding.UTF8.GetString(stdout.ToArray()), stderr.ToString());
    }

    [Fact]
    public void The_prompt_reaches_the_app_word_for_word_and_the_answer_comes_back()
    {
        var prompt = "The authenticity of host 'club.example.invalid' can't be established.\nED25519 key fingerprint is SHA256:abc.\nAre you sure you want to continue connecting (yes/no/[fingerprint])? ";
        _user = _ => "yes";

        var (code, output, _) = Ask(prompt, sshKind: "confirm");

        Assert.Equal(AskpassClient.ExitAnswered, code);
        Assert.Equal("yes\n", output);
        var shown = Assert.Single(_shown);
        Assert.Equal(prompt, shown.Text);
        Assert.True(shown.IsConfirmation);
    }

    [Fact]
    public void Non_ascii_answers_survive()
    {
        var (code, output, _) = Ask("Password for 'https://ana@example.invalid': ");
        Assert.Equal(0, code);
        Assert.Equal("s3cret-ț\n", output);
    }

    [Fact]
    public void A_wrong_token_is_refused_and_never_shown()
    {
        var (code, output, _) = Ask("Password: ", token: new string('0', 64));

        Assert.Equal(AskpassClient.ExitCancelled, code);
        Assert.Equal("", output);
        Assert.Empty(_shown);
        Assert.Equal(1, _server.RefusedCount);
        Assert.Equal(0, _server.CancelCount);
    }

    [Fact]
    public void A_run_that_may_not_ask_is_declined_without_showing_anything_and_counted()
    {
        var (code, _, _) = Ask("Password: ", token: _server.QuietToken);

        Assert.Equal(AskpassClient.ExitCancelled, code);
        Assert.Empty(_shown);
        Assert.Equal(1, _server.QuietCount);
        Assert.Equal(0, _server.CancelCount);
    }

    [Fact]
    public void A_token_that_is_not_even_hex_is_refused()
    {
        Assert.Equal(AskpassClient.ExitCancelled, Ask("Password: ", token: "not-a-token").Code);
        Assert.Empty(_shown);
    }

    [Fact]
    public void Cancel_makes_the_helper_fail_and_is_counted()
    {
        _user = _ => null;

        var (code, output, _) = Ask("Enter passphrase for key '/home/ana/.ssh/id_ed25519': ");

        Assert.Equal(AskpassClient.ExitCancelled, code);
        Assert.Equal("", output);
        Assert.Equal(1, _server.CancelCount);
    }

    [Fact]
    public void Without_the_variables_the_helper_asks_nobody()
    {
        using var stdout = new MemoryStream();
        var code = AskpassClient.Run(["Password: "], _ => null, stdout, TextWriter.Null);
        Assert.Equal(AskpassClient.ExitNotStartedByThide, code);
        Assert.Empty(_shown);
    }

    [Fact]
    public void An_endpoint_nobody_listens_on_fails_cleanly()
    {
        var missing = OperatingSystem.IsWindows() ? "thide-askpass-nobody-" + Guid.NewGuid().ToString("N") : Path.Combine(_dir, "nobody.sock");
        using var stdout = new MemoryStream();
        var env = new Dictionary<string, string?> { [AskpassClient.EndpointVariable] = missing, [AskpassClient.TokenVariable] = _server.Token };
        var code = AskpassClient.Run(["Password: "], k => env.GetValueOrDefault(k), stdout, TextWriter.Null, TimeSpan.FromMilliseconds(300));
        Assert.Equal(AskpassClient.ExitCancelled, code);
    }

    [Fact]
    public void Questions_from_several_helpers_are_answered_one_at_a_time()
    {
        var inside = 0;
        var most = 0;
        _user = p =>
        {
            var now = Interlocked.Increment(ref inside);
            lock (_shown) most = Math.Max(most, now);
            Thread.Sleep(30);
            Interlocked.Decrement(ref inside);
            return p.Text;
        };
        var results = Enumerable.Range(0, 4).AsParallel().Select(i => Ask("Username for 'h" + i + "': ")).ToList();
        Assert.All(results, r => Assert.Equal(0, r.Code));
        Assert.Equal(1, most);
    }

    [Fact]
    public void The_socket_is_private_to_this_user()
    {
        if (OperatingSystem.IsWindows()) return;   // a named pipe limited with PipeOptions.CurrentUserOnly
        var folder = Path.GetDirectoryName(_server.Endpoint)!;
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
    }

    [Theory]
    [InlineData("Username for 'https://example.invalid': ", "", false, false)]
    [InlineData("Password for 'https://ana@example.invalid': ", "", true, false)]
    [InlineData("Enter passphrase for key '/k': ", "", true, false)]
    [InlineData("Passwort für 'https://example.invalid': ", "", true, false)]
    [InlineData("Are you sure you want to continue connecting (yes/no)? ", "", false, true)]
    [InlineData("Allow use of key?", "confirm", false, true)]
    public void Prompts_are_classified_for_masking(string text, string kind, bool secret, bool confirm)
    {
        var p = new AskpassPrompt(text, kind);
        Assert.Equal(secret, p.IsSecret);
        Assert.Equal(confirm, p.IsConfirmation);
    }

    // ---- the built helper, run by real git ---------------------------------------------------

    [GitFact]
    public void Git_asks_through_the_shipped_helper()
    {
        var helper = HelperProgram.Path;
        Assert.True(helper is not null, "thide-askpass was not built (the test project references it, so it should be).");
        _user = p => p.Text.StartsWith("Username", StringComparison.Ordinal) ? "ana" : "pa55";

        // `git credential fill` with no credential helper asks for a user name and a password, the
        // same way a clone over https does, without any network.
        var psi = new ProcessStartInfo(RealGit.Executable!)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-c", "credential.helper=", "credential", "fill" }) psi.ArgumentList.Add(a);
        foreach (var (k, v) in _server.Environment(helper)) psi.Environment[k] = v;
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        using var p = Process.Start(psi)!;
        p.StandardInput.Write("protocol=https\nhost=example.invalid\n\n");
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();

        Assert.True(p.ExitCode == 0, error);
        Assert.Contains("username=ana\n", output.Replace("\r\n", "\n"));
        Assert.Contains("password=pa55\n", output.Replace("\r\n", "\n"));
        Assert.Equal(2, _shown.Count);
        Assert.False(_shown[0].IsSecret);
        Assert.True(_shown[1].IsSecret);
    }
}

/// <summary>The thide-askpass program built beside these tests' sources, if there is one.</summary>
internal static class HelperProgram
{
    public static string? Path
    {
        get
        {
            var name = AskpassSetup.HelperFileName;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var project = System.IO.Path.Combine(dir.FullName, "src", "ThIDE.Askpass", "bin");
                if (!Directory.Exists(project)) continue;
                return Directory.EnumerateFiles(project, name, SearchOption.AllDirectories)
                    .Where(f => !f.Contains(System.IO.Path.DirectorySeparatorChar + "publish" + System.IO.Path.DirectorySeparatorChar))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            }
            return null;
        }
    }
}
