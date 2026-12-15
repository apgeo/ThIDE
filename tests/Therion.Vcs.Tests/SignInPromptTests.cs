// How often the user is asked to sign in. The bug: a Sync over HTTP with no credential helper asked
// for the sign-in twice (fetch asked, then push asked again), each time as two windows (user name,
// then password). These tests count the questions per operation: with the session, one window per
// operation; with a credential helper, none on the next operation.

using System.Diagnostics;

namespace Therion.Vcs.Tests;

public sealed class AskpassSessionTests
{
    private readonly List<string> _asked = [];
    private readonly List<SignInRequest> _signIns = [];
    private Func<SignInRequest, SignInAnswer?> _answer = _ => new SignInAnswer("ana", "pa55");

    private AskpassSession Session(bool withSignIn = true) => new(
        (p, _) => { _asked.Add(p.Text); return Task.FromResult<string?>(p.IsConfirmation ? "yes" : "typed:" + p.Text); },
        withSignIn ? (r, _) => { _signIns.Add(r); return Task.FromResult(_answer(r)); } : null);

    private static async Task<(string? User, string? Password)> GitAsksAsync(AskpassSession s, string url = "https://example.invalid", bool succeeds = true)
    {
        s.RunStarting();
        var user = await s.AnswerAsync(new AskpassPrompt($"Username for '{url}': "), default);
        var password = user is null ? null : await s.AnswerAsync(new AskpassPrompt($"Password for '{AskpassSession.WithUser(url, user)}': "), default);
        s.RunEnded(succeeds && password is not null);
        return (user, password);
    }

    [Fact]
    public async Task One_sign_in_window_answers_both_of_gits_questions()
    {
        var s = Session();
        var (user, password) = await GitAsksAsync(s);
        Assert.Equal("ana", user);
        Assert.Equal("pa55", password);
        Assert.Single(_signIns);
        Assert.Empty(_asked);
        Assert.Equal(1, s.ShownCount);
    }

    [Fact]
    public async Task Within_one_operation_a_second_command_is_answered_without_asking()
    {
        var s = Session();
        using (s.BeginOperation())
        {
            await GitAsksAsync(s);   // fetch
            var (user, password) = await GitAsksAsync(s);   // push
            Assert.Equal(("ana", "pa55"), (user, password));
        }
        Assert.Single(_signIns);
    }

    [Fact]
    public async Task The_next_operation_asks_again_ThIDE_keeps_nothing()
    {
        var s = Session();
        using (s.BeginOperation()) await GitAsksAsync(s);
        using (s.BeginOperation()) await GitAsksAsync(s);
        Assert.Equal(2, _signIns.Count);
        Assert.Empty(s.KnownSecrets());
    }

    [Fact]
    public async Task An_answer_to_a_run_that_failed_is_not_given_again()
    {
        var s = Session();
        using (s.BeginOperation())
        {
            await GitAsksAsync(s, succeeds: false);   // wrong password: fetch failed
            await GitAsksAsync(s);
        }
        Assert.Equal(2, _signIns.Count);
    }

    [Fact]
    public async Task A_wrong_passphrase_is_asked_for_again_in_the_same_run()
    {
        var s = Session();
        using var op = s.BeginOperation();
        s.RunStarting();
        var prompt = new AskpassPrompt("Enter passphrase for key '/home/ana/.ssh/id_ed25519': ");
        await s.AnswerAsync(prompt, default);
        await s.AnswerAsync(prompt, default);   // ssh asks again: the first was wrong
        s.RunEnded(true);
        Assert.Equal(2, _asked.Count);
        s.RunStarting();
        await s.AnswerAsync(prompt, default);   // the push: answered from the run that worked
        s.RunEnded(true);
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public async Task Host_key_questions_are_always_shown()
    {
        var s = Session();
        using var op = s.BeginOperation();
        var q = new AskpassPrompt("Are you sure you want to continue connecting (yes/no/[fingerprint])? ");
        s.RunStarting(); await s.AnswerAsync(q, default); s.RunEnded(true);
        s.RunStarting(); await s.AnswerAsync(q, default); s.RunEnded(true);
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public async Task An_address_with_a_user_name_asks_only_for_the_password()
    {
        var s = Session();
        s.RunStarting();
        var password = await s.AnswerAsync(new AskpassPrompt("Password for 'https://bob@example.invalid/cave.git': "), default);
        s.RunEnded(true);
        Assert.Equal("pa55", password);
        var r = Assert.Single(_signIns);
        Assert.Equal("bob", r.UserName);
        Assert.Equal("https://example.invalid/cave.git", r.Url);
    }

    [Fact]
    public async Task Cancel_in_the_sign_in_window_cancels_the_question()
    {
        _answer = _ => null;
        var s = Session();
        var (user, _) = await GitAsksAsync(s);
        Assert.Null(user);
    }

    [Fact]
    public async Task Without_a_sign_in_window_gits_questions_are_shown_one_by_one()
    {
        var s = Session(withSignIn: false);
        await GitAsksAsync(s);
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public async Task A_sign_in_to_remember_is_handed_over_only_after_it_worked()
    {
        _answer = _ => new SignInAnswer("ana", "pa55", new CredentialHelperChoice("cache --timeout=3600", Global: true));
        var s = Session();
        await GitAsksAsync(s, succeeds: false);
        Assert.Empty(s.TakeSignInsToRemember());
        await GitAsksAsync(s);
        var remembered = Assert.Single(s.TakeSignInsToRemember());
        Assert.Equal(("https://example.invalid", "ana", "pa55"), (remembered.Url, remembered.UserName, remembered.Password));
        Assert.Empty(s.TakeSignInsToRemember());
    }

    [Theory]
    [InlineData("https://example.invalid", "https://example.invalid", null)]
    [InlineData("https://ana@example.invalid/cave.git", "https://example.invalid/cave.git", "ana")]
    [InlineData("http://a.b@c@example.invalid:3300", "http://example.invalid:3300", "a.b@c")]
    public void User_names_come_out_of_addresses(string url, string plain, string? user)
    {
        Assert.Equal((plain, user), AskpassSession.StripUser(url));
        if (user is not null) Assert.Equal(url, AskpassSession.WithUser(plain, user));
    }
}

/// <summary>The same, with real git over HTTP against a local server that wants a sign-in.</summary>
public sealed class SignInCountIntegrationTests : IAsyncDisposable
{
    private readonly string _root = ShortTemp.Directory();
    private readonly string _globalConfig;
    private readonly LocalHttpGitServer? _server;
    private readonly List<string> _shown = [];
    private int _signIns;
    private Func<SignInRequest, SignInAnswer?> _answer = _ => new SignInAnswer("caver", "invented-pw-1");

    public SignInCountIntegrationTests()
    {
        _globalConfig = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_globalConfig,
            "[user]\n\tname = Test Caver\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n" +
            "[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n");
        if (RealGit.Executable is { } git) _server = new LocalHttpGitServer(git, _root, "caver", "invented-pw-1");
    }

    public async ValueTask DisposeAsync()
    {
        _server?.Dispose();
        await Task.Yield();
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

    private Dictionary<string, string> Env => new()
    {
        ["GIT_CONFIG_GLOBAL"] = _globalConfig,
        ["GIT_CONFIG_NOSYSTEM"] = "1",
    };

    private string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(dir);
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout.Result;
    }

    /// <summary>A bare repository served over HTTP and a clone of it whose remote is the HTTP address.</summary>
    private string Clone()
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        File.WriteAllText(Path.Combine(seed, "north.th"), "survey north\n  centreline\n    1 2 5.0 90 0\n  endcentreline\nendsurvey\n");
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "Start");
        Git(_root, "clone", "-q", "--bare", seed, Path.Combine(_root, "cave.git"));
        var work = Path.Combine(_root, "work");
        Git(_root, "clone", "-q", seed, work);
        Git(work, "remote", "set-url", "origin", _server!.Url("cave.git"));
        Git(work, "fetch", "-q", Path.Combine(_root, "cave.git"), "+refs/heads/main:refs/remotes/origin/main");
        Git(work, "branch", "-q", "--set-upstream-to=origin/main", "main");
        return work;
    }

    private async Task<(SyncEngine Engine, GitRunner Runner, GitRepository Repo)> EngineAsync(string folder, AskpassSetup askpass)
    {
        var runner = new GitRunner(RealGit.Executable!, _ => true) { ExtraEnvironment = Env, Askpass = askpass };
        var (repo, error) = await runner.DiscoverAsync(folder);
        Assert.Null(error);
        var engine = new SyncEngine(new GitOperations(runner, repo!), new FakeUser { CheckPublicRemotes = false }, new FakeProbe(false),
            new SyncScope(repo!.TopLevel, folder));
        return (engine, runner, repo!);
    }

    private AskpassSession NewSession() => new(
        (p, _) => { lock (_shown) _shown.Add(p.Text); return Task.FromResult<string?>(null); },
        (r, _) => { Interlocked.Increment(ref _signIns); return Task.FromResult(_answer(r)); });

    private static void Edit(string work, string marker) =>
        File.AppendAllText(Path.Combine(work, "north.th"), "# " + marker + "\n");


    [GitFact]
    public async Task Before_the_fix_a_sync_asked_for_the_sign_in_twice_in_four_windows()
    {
        Assert.True(HelperProgram.Path is not null, "thide-askpass was not built.");
        var work = Clone();
        var prompts = new List<string>();
        await using var server = AskpassServer.Start((p, _) =>
        {
            lock (prompts) prompts.Add(p.Text);
            return Task.FromResult<string?>(p.Text.StartsWith("Username", StringComparison.Ordinal) ? "caver" : "invented-pw-1");
        }, _root);
        var (engine, _, _) = await EngineAsync(work, new AskpassSetup(server, HelperProgram.Path!));
        Edit(work, "one");

        var result = await engine.SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.True(result.Pushed);
        // fetch: user name + password; push: user name + password.
        Assert.Equal(4, prompts.Count);
        Assert.Equal(2, prompts.Count(p => p.StartsWith("Username", StringComparison.Ordinal)));
    }

    [GitFact]
    public async Task A_sync_without_a_credential_helper_asks_once()
    {
        Assert.True(HelperProgram.Path is not null, "thide-askpass was not built.");
        var work = Clone();
        var session = NewSession();
        await using var server = AskpassServer.Start(session.AnswerAsync, _root);
        var (engine, _, _) = await EngineAsync(work, new AskpassSetup(server, HelperProgram.Path!, session));
        Edit(work, "one");

        SyncResult result;
        using (session.BeginOperation()) result = await engine.SyncAsync();

        Assert.Equal(SyncOutcome.Done, result.Outcome);
        Assert.True(result.Pushed);
        Assert.Equal(1, _signIns);
        Assert.Empty(_shown);
        Assert.Equal(1, session.ShownCount);
        Assert.Equal(Git(work, "rev-parse", "HEAD"), Git(Path.Combine(_root, "cave.git"), "rev-parse", "main"));
    }

    [GitFact]
    public async Task A_wrong_password_fails_once_and_the_next_operation_asks_again()
    {
        Assert.True(HelperProgram.Path is not null, "thide-askpass was not built.");
        var work = Clone();
        _answer = _ => new SignInAnswer("caver", "wrong");
        var session = NewSession();
        await using var server = AskpassServer.Start(session.AnswerAsync, _root);
        var (engine, _, _) = await EngineAsync(work, new AskpassSetup(server, HelperProgram.Path!, session));
        Edit(work, "one");

        SyncResult first;
        using (session.BeginOperation()) first = await engine.SyncAsync();
        Assert.Equal(SyncOutcome.Failed, first.Outcome);
        Assert.Equal(1, _signIns);

        _answer = _ => new SignInAnswer("caver", "invented-pw-1");
        SyncResult second;
        using (session.BeginOperation()) second = await engine.ContinueSyncAsync();
        Assert.Equal(SyncOutcome.Done, second.Outcome);
        Assert.Equal(2, _signIns);
    }

    [GitFact]
    public async Task With_a_credential_helper_the_next_operation_does_not_ask()
    {
        Assert.True(HelperProgram.Path is not null, "thide-askpass was not built.");
        var store = Path.Combine(_root, "invented-credentials");
        File.AppendAllText(_globalConfig, "[credential]\n\thelper = store --file=" + store.Replace('\\', '/') + "\n");
        var work = Clone();
        var session = NewSession();
        await using var server = AskpassServer.Start(session.AnswerAsync, _root);
        var (engine, _, _) = await EngineAsync(work, new AskpassSetup(server, HelperProgram.Path!, session));

        Edit(work, "one");
        using (session.BeginOperation()) Assert.Equal(SyncOutcome.Done, (await engine.SyncAsync()).Outcome);
        Edit(work, "two");
        using (session.BeginOperation()) Assert.Equal(SyncOutcome.Done, (await engine.SyncAsync()).Outcome);

        Assert.Equal(1, _signIns);
    }

    [GitFact]
    public async Task Remember_hands_the_sign_in_to_the_helper_the_user_chose()
    {
        Assert.True(HelperProgram.Path is not null, "thide-askpass was not built.");
        var store = Path.Combine(_root, "invented-credentials");
        var helper = "store --file=" + store.Replace('\\', '/');
        _answer = _ => new SignInAnswer("caver", "invented-pw-1", new CredentialHelperChoice(helper, Global: true));
        var work = Clone();
        var session = NewSession();
        await using var server = AskpassServer.Start(session.AnswerAsync, _root);
        var (engine, runner, repo) = await EngineAsync(work, new AskpassSetup(server, HelperProgram.Path!, session));

        Assert.Empty((await GitCredentialHelpers.ReadAsync(runner, repo)).For(_server!.Url("cave.git")));
        using (session.BeginOperation()) Assert.Equal(SyncOutcome.Done, (await engine.FetchAsync()).Outcome);
        foreach (var s in session.TakeSignInsToRemember())
        {
            // ThIDE sets up the helper the user picked (store is never suggested; the test uses it to see the file).
            File.AppendAllText(_globalConfig, "[credential]\n\thelper = " + s.Remember.Helper + "\n");
            Assert.True((await GitCredentialHelpers.ApproveAsync(runner, repo, s.Url, s.UserName, s.Password)).Succeeded);
        }
        Assert.Contains("caver:invented-pw-1@127.0.0.1", File.ReadAllText(store));

        Edit(work, "two");
        using (session.BeginOperation()) Assert.Equal(SyncOutcome.Done, (await engine.SyncAsync()).Outcome);
        Assert.Equal(1, _signIns);

        Assert.True((await GitCredentialHelpers.ForgetAsync(runner, repo, _server.Url("cave.git"))).Succeeded);
        Assert.DoesNotContain("invented-pw-1", File.ReadAllText(store));
    }
}
