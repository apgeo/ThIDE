// The smaller pieces of sync: addresses, the public-remote probe (fake HTTP only), the generated
// .gitignore, the suggested message, push --porcelain and progress lines, and the run environment.

using System.Net;
using System.Text;
using Therion.Build.Automation;

namespace Therion.Vcs.Tests;

public class GitUrlTests
{
    [Theory]
    [InlineData("https://github.com/club/cave.git", GitUrlKind.Http)]
    [InlineData("http://192.0.2.1/cave", GitUrlKind.Http)]
    [InlineData("ssh://git@club.example.invalid:2222/srv/cave.git", GitUrlKind.Ssh)]
    [InlineData("git@github.com:club/cave.git", GitUrlKind.Ssh)]
    [InlineData("club-server:cave.git", GitUrlKind.Ssh)]
    [InlineData("git://example.invalid/cave.git", GitUrlKind.GitDaemon)]
    [InlineData("file:///media/usb/cave.git", GitUrlKind.Local)]
    [InlineData("/media/usb/cave.git", GitUrlKind.Local)]
    [InlineData("../cave.git", GitUrlKind.Local)]
    [InlineData(@"C:\Peșteri\cave.git", GitUrlKind.Local)]
    [InlineData(@"\\server\share\cave.git", GitUrlKind.Local)]
    [InlineData("folder/with:colon", GitUrlKind.Local)]
    [InlineData("ext::sh -c touch% /tmp/pwned", GitUrlKind.Invalid)]
    [InlineData("fd::3", GitUrlKind.Invalid)]
    [InlineData("--upload-pack=touch /tmp/x", GitUrlKind.Invalid)]
    [InlineData("", GitUrlKind.Invalid)]
    public void Addresses_are_classified(string url, GitUrlKind kind) => Assert.Equal(kind, GitUrl.Classify(url));

    [Theory]
    [InlineData("ext::sh -c x", GitUrlProblem.TransportNotAllowed)]
    [InlineData("FD::0", GitUrlProblem.TransportNotAllowed)]
    [InlineData("-oProxyCommand=x", GitUrlProblem.LooksLikeOption)]
    [InlineData("https://a/b\nc", GitUrlProblem.ControlCharacters)]
    [InlineData("  ", GitUrlProblem.Empty)]
    public void Unusable_addresses_say_why(string url, GitUrlProblem problem) => Assert.Equal(problem, GitUrl.Validate(url));

    [Theory]
    [InlineData("https://github.com/club/Peștera Mare.git", "Peștera Mare")]
    [InlineData("git@github.com:club/cave.git", "cave")]
    [InlineData("/media/usb/cave.git/", "cave")]
    [InlineData(@"D:\backup\survey", "survey")]
    [InlineData("https://example.invalid/", "example.invalid")]
    public void A_clone_folder_is_named_after_the_repository(string url, string name) => Assert.Equal(name, GitUrl.DefaultFolderName(url));

    [Fact]
    public void Plain_http_is_noticed() => Assert.True(GitUrl.IsPlainHttp(" http://x/y"));

    [Theory]
    [InlineData("origin", true)]
    [InlineData("club-server.2", true)]
    [InlineData("-f", false)]
    [InlineData("a b", false)]
    [InlineData("..", false)]
    [InlineData("", false)]
    public void Remote_names_are_checked(string name, bool ok) => Assert.Equal(ok, GitRepositorySetup.IsValidRemoteName(name));
}

public class PublicRemoteProbeTests
{
    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<Uri> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Answer(HttpStatusCode code, string? type = null)
    {
        var r = new HttpResponseMessage(code) { Content = new ByteArrayContent([]) };
        if (type is not null) r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
        return r;
    }

    [Theory]
    [InlineData("https://ana:secret@github.com/club/cave.git", "https://github.com/club/cave.git/info/refs?service=git-upload-pack")]
    [InlineData("git@github.com:club/cave.git", "https://github.com/club/cave.git/info/refs?service=git-upload-pack")]
    [InlineData("ssh://git@GitLab.com/club/cave", "https://gitlab.com/club/cave/info/refs?service=git-upload-pack")]
    public void The_probe_asks_the_https_address_without_credentials(string remote, string expected) =>
        Assert.Equal(expected, PublicRemoteProbe.ProbeUri(remote)!.AbsoluteUri);

    [Theory]
    [InlineData("git@club-server.example.invalid:cave.git")]
    [InlineData("/media/usb/cave.git")]
    public void Unknown_ssh_hosts_and_folders_are_not_asked_over_http(string remote) => Assert.Null(PublicRemoteProbe.ProbeUri(remote));

    [Theory]
    [InlineData(HttpStatusCode.OK, "application/x-git-upload-pack-advertisement", true)]
    [InlineData(HttpStatusCode.OK, "text/plain", true)]
    [InlineData(HttpStatusCode.OK, "text/html", null)]
    [InlineData(HttpStatusCode.Unauthorized, null, false)]
    [InlineData(HttpStatusCode.Forbidden, null, false)]
    [InlineData(HttpStatusCode.NotFound, null, false)]
    [InlineData(HttpStatusCode.InternalServerError, null, null)]
    public async Task The_answer_decides(HttpStatusCode code, string? type, bool? readable)
    {
        var http = new FakeHttp(_ => Answer(code, type));
        using var probe = new PublicRemoteProbe(http);
        Assert.Equal(readable, await probe.IsReadableAnonymouslyAsync("https://example.invalid/club/cave.git", default));
        Assert.Single(http.Asked);
    }

    [Fact]
    public async Task No_network_means_cannot_tell()
    {
        var http = new FakeHttp(_ => throw new HttpRequestException("no route to host"));
        using var probe = new PublicRemoteProbe(http);
        Assert.Null(await probe.IsReadableAnonymouslyAsync("https://example.invalid/cave.git", default));
    }

    [Fact]
    public async Task Local_and_git_daemon_remotes_are_decided_without_asking()
    {
        var http = new FakeHttp(_ => throw new InvalidOperationException("must not ask"));
        using var probe = new PublicRemoteProbe(http);
        Assert.False(await probe.IsReadableAnonymouslyAsync("/media/usb/cave.git", default));
        Assert.True(await probe.IsReadableAnonymouslyAsync("git://example.invalid/cave.git", default));
        Assert.Null(await probe.IsReadableAnonymouslyAsync("git@club-server.example.invalid:cave.git", default));
        Assert.Empty(http.Asked);
    }
}

public class IgnoreTemplateTests
{
    private static readonly string Top = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-ignore", "repo"));

    [Fact]
    public void The_gitignore_lists_this_projects_outputs_anchored_and_sorted()
    {
        var text = IgnoreTemplate.GitIgnore(Top,
            [Path.Combine(Top, "outputs", "plan.pdf"), Path.Combine(Top, "cave.lox"), Path.Combine(Top, "outputs", "plan.pdf"),
             Path.Combine(Path.GetDirectoryName(Top)!, "elsewhere.pdf")],
            [Path.Combine(Top, "therion.log")]);

        Assert.Equal(
            "# Therion outputs (from this project's export lines)\n/cave.lox\n/outputs/plan.pdf\n" +
            "# Therion's log\n/therion.log\n" +
            "# ThIDE scratch configs written beside a thconfig\n.thide-*\n", text);
    }

    [Fact]
    public void Without_outputs_it_still_ignores_the_log_and_scratch_configs()
    {
        var text = IgnoreTemplate.GitIgnore(Top, []);
        Assert.DoesNotContain("outputs", text);
        Assert.Contains("therion.log\n", text);
        Assert.Contains(".thide-*\n", text);
    }

    [Theory]
    [InlineData("maps/[draft]*.pdf", @"maps/\[draft\]\*.pdf")]
    [InlineData("!important.pdf", @"\!important.pdf")]
    [InlineData("#1.pdf", @"\#1.pdf")]
    [InlineData("trailing ", @"trailing\ ")]
    public void Output_names_are_escaped_to_mean_only_themselves(string rel, string expected) =>
        Assert.Equal(expected, IgnoreTemplate.Escape(rel));

    [Fact]
    public void The_gitattributes_normalises_text_and_marks_scans_binary_without_lfs()
    {
        var text = IgnoreTemplate.GitAttributes();
        Assert.StartsWith("* text=auto\n", text);
        Assert.Contains("*.th2 text\n", text);
        Assert.Contains("*.tif binary\n", text);
        Assert.DoesNotContain("lfs", text);
    }
}

public class CommitMessageSuggesterTests
{
    private static GitFileEntry E(string path, GitFileState state) => new(path, state, '.', 'M');

    [Fact]
    public void One_file() => Assert.Equal("Update entrance.th", CommitMessageSuggester.Suggest([E("cave/entrance.th", GitFileState.Modified)]));

    [Fact]
    public void Several_kinds_in_a_fixed_order()
    {
        var text = CommitMessageSuggester.Suggest([
            E("cave/old.th", GitFileState.Deleted), E("cave/a.th", GitFileState.Modified),
            E("cave/n.th", GitFileState.Untracked), E("cave/m.th2", GitFileState.Added), E("cave/r.th", GitFileState.Renamed)]);
        Assert.Equal("Add n.th, m.th2; update a.th; delete old.th; rename r.th", text);
    }

    [Fact]
    public void Many_files_are_counted()
    {
        var files = Enumerable.Range(1, 5).Select(i => E($"s/p{i}.th", GitFileState.Modified)).ToList();
        Assert.Equal("Update p1.th, p2.th, p3.th and 2 more", CommitMessageSuggester.Suggest(files));
    }

    [Fact]
    public void The_words_come_from_the_caller()
    {
        var ro = new CommitMessageWords("Adaugă", "Actualizează", "Șterge", "Redenumește", "și încă {0}");
        Assert.Equal("Adaugă peșteră.th; actualizează a.th",
            CommitMessageSuggester.Suggest([E("peșteră.th", GitFileState.Untracked), E("a.th", GitFileState.Modified)], ro));
    }
}

public class PushAndProgressTests
{
    private static GitResult R(int code, string stdout, string stderr = "") => new(code, Encoding.UTF8.GetBytes(stdout), stderr);

    [Fact]
    public void A_pushed_ref() =>
        Assert.Equal(PushKind.Pushed, PushParser.Read(R(0, "To /srv/cave.git\n \tHEAD:refs/heads/main\ta1b2..c3d4\nDone\n")).Kind);

    [Theory]
    [InlineData("!\tHEAD:refs/heads/main\t[rejected] (fetch first)")]
    [InlineData("!\tHEAD:refs/heads/main\t[rejected] (non-fast-forward)")]
    public void A_rejected_ref_can_be_retried(string line) =>
        Assert.Equal(PushKind.Rejected, PushParser.Read(R(1, "To x\n" + line + "\nDone\n", "error: failed to push some refs")).Kind);

    [Fact]
    public void A_server_hook_refusal_is_a_failure_not_a_retry() =>
        Assert.Equal(PushKind.Failed, PushParser.Read(R(1, "!\tHEAD:refs/heads/main\t[remote rejected] (pre-receive hook declined)\n")).Kind);

    [Fact]
    public void No_status_lines_at_all_is_a_failure() =>
        Assert.Equal(PushKind.Failed, PushParser.Read(R(128, "", "fatal: Could not read from remote repository.")).Kind);

    [Theory]
    [InlineData("Receiving objects:  45% (9/20), 1.20 MiB | 2.00 MiB/s", "Receiving objects", 45)]
    [InlineData("remote: Counting objects: 100% (3/3), done.", "Counting objects", 100)]
    [InlineData("Writing objects:   7% (1/14)", "Writing objects", 7)]
    public void Progress_lines_are_read(string line, string stage, int pct)
    {
        var p = GitProgress.TryParse(line)!;
        Assert.Equal((stage, pct), (p.Stage, p.Percent));
    }

    [Fact]
    public void Progress_is_kept_out_of_the_message()
    {
        var text = GitProgress.StripProgress("Receiving objects:  45% (9/20)\rReceiving objects: 100% (20/20), done.\nfatal: unable to access 'x': timeout\n");
        Assert.Equal("fatal: unable to access 'x': timeout" + Environment.NewLine, text);
    }

    [Fact]
    public void Sshs_post_quantum_notice_is_kept_out_of_the_message()
    {
        var text = GitProgress.StripProgress(
            "** WARNING: connection is not using a post-quantum key exchange algorithm.\r\n" +
            "** This session may be vulnerable to \"store now, decrypt later\" attacks.\r\n" +
            "** The server may need to be upgraded. See https://openssh.com/pq.html\r\n" +
            "To example.invalid:club/cave.git\n" +
            " ! [rejected]        main -> main (fetch first)\n" +
            "** a line of the server's own that only looks alike\n");
        Assert.Equal(string.Join(Environment.NewLine, "To example.invalid:club/cave.git", " ! [rejected]        main -> main (fetch first)",
            "** a line of the server's own that only looks alike", ""), text);
    }
}

public class GitRunnerSyncTests
{
    private const string Git = "/opt/test/git";
    private static readonly string Folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-vcs-spy2", "project"));

    private sealed class Spy : IGitProcessStarter
    {
        public readonly List<ProcessSpec> Started = [];
        public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Started.Add(spec);
            return Task.FromResult(new GitResult(0, [], ""));
        }
    }

    [Fact]
    public async Task Network_runs_have_no_time_limit_and_local_ones_do()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => true, spy);
        await runner.RunAsync(Folder, ["fetch"], GitRunOptions.NetworkInteractive);
        await runner.RunAsync(Folder, ["status"], GitRunOptions.Local);
        Assert.Null(spy.Started[0].Timeout);
        Assert.Equal(GitRunner.LocalTimeout, spy.Started[1].Timeout);
    }

    [Fact]
    public async Task Interactive_runs_carry_the_askpass_bridge_and_others_a_token_that_is_never_shown()
    {
        await using var server = AskpassServer.Start((_, _) => Task.FromResult<string?>("x"), ShortTemp.Directory());
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => true, spy) { Askpass = new AskpassSetup(server, "/opt/thide/thide-askpass") };

        await runner.RunAsync(Folder, ["fetch"], GitRunOptions.NetworkInteractive);
        await runner.RunAsync(Folder, ["fetch"], new GitRunOptions { Network = true, Interactive = false });

        var asking = spy.Started[0].Environment!;
        Assert.Equal("/opt/thide/thide-askpass", asking["GIT_ASKPASS"]);
        Assert.Equal("/opt/thide/thide-askpass", asking["SSH_ASKPASS"]);
        Assert.Equal("force", asking["SSH_ASKPASS_REQUIRE"]);
        Assert.Equal(server.Endpoint, asking[AskpassClient.EndpointVariable]);
        Assert.Equal(server.Token, asking[AskpassClient.TokenVariable]);
        Assert.Equal("0", asking["GIT_TERMINAL_PROMPT"]);
        Assert.False(asking.ContainsKey("GCM_INTERACTIVE"));

        var quiet = spy.Started[1].Environment!;
        Assert.Equal(server.Endpoint, quiet[AskpassClient.EndpointVariable]);
        Assert.Equal(server.QuietToken, quiet[AskpassClient.TokenVariable]);
        Assert.NotEqual(server.Token, server.QuietToken);
        Assert.Equal("never", quiet["GCM_INTERACTIVE"]);
    }

    [Fact]
    public async Task Without_a_bridge_nothing_points_at_a_helper()
    {
        var spy = new Spy();
        await new GitRunner(Git, _ => true, spy).RunAsync(Folder, ["fetch"], GitRunOptions.NetworkInteractive);
        Assert.False(spy.Started[0].Environment!.ContainsKey("GIT_ASKPASS"));
    }

    [Fact]
    public async Task Runs_outside_a_repository_start_in_an_empty_folder_and_never_look_above_it()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => false, spy);

        await runner.RunOutsideRepositoryAsync(["config", "--global", "--get", "user.name"], GitRunOptions.Local);

        var spec = spy.Started[0];
        Assert.DoesNotContain("-C", spec.Args);
        Assert.NotNull(spec.WorkingDirectory);
        Assert.Empty(Directory.EnumerateFileSystemEntries(spec.WorkingDirectory!));
        Assert.Equal(Path.GetDirectoryName(spec.WorkingDirectory), spec.Environment!["GIT_CEILING_DIRECTORIES"]);
        Assert.Equal(GitRunner.AllowedProtocols, spec.Environment["GIT_ALLOW_PROTOCOL"]);
    }

    [Fact]
    public async Task Clone_refuses_command_transports_and_option_lookalikes_before_starting_git()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => true, spy) { LongPaths = false };
        var dest = Path.Combine(Folder, "x");

        await Assert.ThrowsAsync<ArgumentException>(() => GitRepositorySetup.CloneAsync(runner, "ext::sh -c 'touch /tmp/x'", dest, null));
        await Assert.ThrowsAsync<ArgumentException>(() => GitRepositorySetup.CloneAsync(runner, "--upload-pack=touch", dest, null));
        Assert.Empty(spy.Started);

        await GitRepositorySetup.CloneAsync(runner, "https://example.invalid/cave.git", dest, null);
        Assert.Equal(["clone", "--progress", "--", "https://example.invalid/cave.git", Path.GetFullPath(dest)], spy.Started[0].Args);
    }

    [Fact]
    public async Task Repository_commands_are_refused_where_git_is_not_allowed()
    {
        var spy = new Spy();
        var runner = new GitRunner(Git, _ => false, spy);
        var repo = new GitRepository(Folder, Folder, Path.Combine(Folder, ".git"), Path.Combine(Folder, ".git"), "MH", "RM", "RA", "CP", "RV");
        var ops = new GitOperations(runner, repo);

        await Assert.ThrowsAsync<GitNotAllowedException>(() => ops.FetchAsync(null, true, default));
        await Assert.ThrowsAsync<GitNotAllowedException>(() => ops.CommitAsync([new GitFileEntry("a.th", GitFileState.Modified, '.', 'M')], "m", default));
        await Assert.ThrowsAsync<GitNotAllowedException>(() => GitRepositorySetup.InitAsync(runner, Folder));
        Assert.Empty(spy.Started);
    }
}

/// <summary>A short temp folder: Unix socket paths are limited to about 100 bytes.</summary>
internal static class ShortTemp
{
    public static string Directory()
    {
        var dir = Path.Combine(OperatingSystem.IsWindows() ? Path.GetTempPath() : "/tmp", "tv-" + Guid.NewGuid().ToString("N")[..8]);
        System.IO.Directory.CreateDirectory(dir);
        return dir;
    }
}
