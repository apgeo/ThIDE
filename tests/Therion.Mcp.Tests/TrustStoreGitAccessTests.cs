// The headless server and "Allow git here": a folder the user allowed for git in ThIDE is accepted
// without --allow-git, from ThIDE's own trust.json, for git reads only. Invented projects in a temp folder.

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Therion.Mcp.Dispatch;
using Therion.Workspace;

namespace Therion.Mcp.Tests;

public sealed class TrustStoreGitAccessTests : IDisposable
{
    private readonly string _dir = WorkspacePaths.Canonicalize(Directory.CreateTempSubdirectory("thmcp-trust-").FullName);
    private readonly StringWriter _out = new(), _err = new();

    private string Store => Path.Combine(_dir, "profile", "trust.json");

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch { /* best effort */ }
    }

    private string Folder(string name) => Path.Combine(_dir, name);

    private void WriteStore(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
        File.WriteAllText(Store, text);
    }

    private void Answers(string[]? gitAllowed = null, string[]? trusted = null) =>
        WriteStore(JsonSerializer.Serialize(new { Trusted = trusted ?? [], GitAllowed = gitAllowed ?? [] }));

    [Fact]
    public void Only_the_exact_folder_the_user_allowed_is_accepted()
    {
        Answers(gitAllowed: [Folder("cave")]);
        var access = new TrustStoreGitAccess(Store);

        Assert.True(access.IsGitAllowed(Folder("cave")));
        Assert.True(access.IsGitAllowed(Path.Combine(Folder("other"), "..", "cave")));   // the same path, not yet absolute and plain
        Assert.False(access.IsGitAllowed(Folder("cave-2")));                              // a sibling that starts the same
        Assert.False(access.IsGitAllowed(Folder("cav")));
        Assert.False(access.IsGitAllowed(Path.Combine(Folder("cave"), "sub")));
        Assert.False(access.IsGitAllowed(_dir));
        Assert.False(access.IsGitAllowed(""));
        // Case counts where the file system tells the two apart.
        Assert.Equal(!OperatingSystem.IsLinux(), access.IsGitAllowed(Folder("CAVE")));
    }

    [Fact]
    public void A_link_to_an_allowed_folder_is_not_that_folder()
    {
        if (OperatingSystem.IsWindows()) return;   // symbolic links need a privilege there
        Directory.CreateDirectory(Folder("cave"));
        Directory.CreateSymbolicLink(Folder("link"), Folder("cave"));
        Answers(gitAllowed: [Folder("cave")]);
        Assert.False(new TrustStoreGitAccess(Store).IsGitAllowed(Folder("link")));
    }

    [Fact]
    public void An_answer_given_or_withdrawn_while_the_server_runs_counts_at_once()
    {
        var access = new TrustStoreGitAccess(Store);
        Assert.False(access.IsGitAllowed(Folder("cave")));   // no file yet
        Answers(gitAllowed: [Folder("cave")]);
        Assert.True(access.IsGitAllowed(Folder("cave")));
        Answers(gitAllowed: []);
        Assert.False(access.IsGitAllowed(Folder("cave")));
    }

    [Fact]
    public void Trusting_a_folders_automation_allows_no_git()
    {
        Answers(trusted: [Folder("cave")]);
        Assert.False(new TrustStoreGitAccess(Store).IsGitAllowed(Folder("cave")));
    }

    // PATH stands for the allowed folder, as a JSON string.
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("{ \"GitAllowed\": [ PATH ")]
    [InlineData("[ PATH ]")]
    [InlineData("{ \"GitAllowed\": PATH }")]
    [InlineData("{ \"GitAllowed\": { \"0\": PATH } }")]
    [InlineData("{ \"GitAllowed\": [ { \"path\": PATH } ] }")]
    [InlineData("{ \"Version\": 2, \"Trusted\": [], \"GitAllowed\": [ PATH ] }")]
    public void A_store_that_is_damaged_or_of_an_unknown_format_allows_nothing_and_the_refusal_says_so(string text)
    {
        text = text.Replace("PATH", JsonSerializer.Serialize(Folder("cave")));
        WriteStore(text);
        var access = new TrustStoreGitAccess(Store);

        Assert.False(access.IsGitAllowed(Folder("cave")));
        Assert.Contains("could not be used", access.DeclinedReason);
        Assert.Contains("trust.json", access.DeclinedReason);
        Assert.DoesNotContain(_dir, access.DeclinedReason);
        Assert.Contains(AllowGitAccess.CommandLineFlag, access.DeclinedReason);
        Assert.Equal(text, File.ReadAllText(Store));   // left as it was
    }

    [Fact]
    public void A_missing_store_allows_nothing_and_is_not_created()
    {
        var access = new TrustStoreGitAccess(Store);
        Assert.False(access.IsGitAllowed(Folder("cave")));
        Assert.Contains("Allow git here", access.DeclinedReason);
        Assert.Contains(AllowGitAccess.CommandLineFlag, access.DeclinedReason);
        Assert.False(Directory.Exists(Path.GetDirectoryName(Store)));
    }

    // ---- call and macro run -----------------------------------------------------------------------

    private Task<int> Call(string workspace, params string[] more) =>
        CallVerb.RunAsync(["call", "vcs_status", "--workspace", workspace, .. more], _out, _err, s => s.BuildServiceProvider(), trustStorePath: Store);

    [GitFact]
    public async Task Call_runs_git_in_the_folder_allowed_in_ThIDE_and_is_refused_once_it_is_withdrawn()
    {
        var (_, project, thconfig) = VcsToolsTests.InventedRepository(_dir);
        Answers(gitAllowed: [project]);
        var stored = File.ReadAllText(Store);
        Assert.True(await Call(thconfig) == 0, _err.ToString());
        Assert.Contains("\"branch\": \"main\"", _out.ToString());
        Assert.Equal(stored, File.ReadAllText(Store));

        Answers(gitAllowed: []);
        Assert.Equal(1, await Call(thconfig));
        Assert.Contains("Allow git here", _err.ToString());
        Assert.Equal(0, await Call(thconfig, AllowGitAccess.CommandLineFlag));   // the option still allows it
    }

    [GitFact]
    public async Task Macro_run_runs_git_only_in_the_folder_allowed_in_ThIDE()
    {
        var (repo, project, thconfig) = VcsToolsTests.InventedRepository(_dir);
        var macro = Path.Combine(_dir, "state.json");
        File.WriteAllText(macro, """{ "version": 1, "name": "state", "steps": [ { "id": "git", "tool": "vcs_status" } ] }""");
        Task<int> Run(params string[] more) => MacroVerb.RunAsync(["macro", "run", macro, "--workspace", thconfig, .. more], _out, _err,
            s => s.BuildServiceProvider(), Path.Combine(_dir, "no-user-macros"), trustStorePath: Store);

        Answers(gitAllowed: [repo]);   // the folder above, not the project's
        Assert.Equal(1, await Run());
        Answers(gitAllowed: [project]);
        Assert.True(await Run() == 0, _out.ToString() + _err);
        Answers();
        Assert.Equal(0, await Run(AllowGitAccess.CommandLineFlag));
    }

    [Fact]
    public async Task Allowing_git_in_ThIDE_does_not_let_a_build_run_system_commands()
    {
        var project = Folder("cave");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "main.th"), "survey main\nendsurvey\n");
        var thconfig = Path.Combine(project, "cave.thconfig");
        File.WriteAllText(thconfig, "source main.th\nsystem \"echo invented\"\n");
        Answers(gitAllowed: [project], trusted: [project]);

        Assert.Equal(1, await CallVerb.RunAsync(["call", "run_build", "--workspace", thconfig, "--arg", "confirm=true"], _out, _err,
            s => s.BuildServiceProvider(), trustStorePath: Store));
        Assert.Contains(ToolErrorCodes.NotTrusted, _out.ToString() + _err);
    }

    // ---- the server itself, as a host starts it -----------------------------------------------------

    [GitFact]
    public async Task The_server_reads_the_answer_from_the_ThIDE_profile()
    {
        var (_, project, thconfig) = VcsToolsTests.InventedRepository(_dir);
        var profile = Folder("server-profile");
        var store = Path.Combine(profile, "config", "ThIDE", "trust.json");
        Directory.CreateDirectory(Path.GetDirectoryName(store)!);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var client = await ServerHost.ConnectAsync(new Dictionary<string, string?> { [Therion.Core.UserFolders.ProfileDirVariable] = profile },
            limit.Token, "--workspace", thconfig);

        Task<string> Status() => CallText(client, limit.Token);
        Assert.Contains(ToolErrorCodes.GitNotAllowed, await Status());
        File.WriteAllText(store, JsonSerializer.Serialize(new { GitAllowed = new[] { project } }));
        Assert.Contains("\"main\"", await Status());
        File.WriteAllText(store, JsonSerializer.Serialize(new { GitAllowed = Array.Empty<string>() }));
        Assert.Contains(ToolErrorCodes.GitNotAllowed, await Status());
    }

    private static async Task<string> CallText(ModelContextProtocol.Client.McpClient client, CancellationToken ct)
    {
        var result = await client.CallToolAsync("vcs_status", cancellationToken: ct);
        return string.Concat(result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
    }
}
