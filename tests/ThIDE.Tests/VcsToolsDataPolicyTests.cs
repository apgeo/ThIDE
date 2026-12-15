// The git tools' answers carry survey data and coordinates, so the assistant's data policy applies to
// them as to every other tool that reads the project: under "keep project data from the model" they are
// not offered and a call is refused, and under "blank out values" the coordinates, names and diff text
// of a real vcs_diff answer are gone while counts and states stay. Inside ThIDE, git runs only where the
// user allowed it. Real git on a throw-away repository with an invented cave.

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using Therion.Assistant;
using Therion.Mcp;
using Therion.Mcp.Tools;
using Therion.Processing.Abstractions;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed class VcsToolsDataPolicyTests : IDisposable
{
    private readonly string _dir = Therion.Mcp.WorkspacePaths.Canonicalize(Directory.CreateTempSubdirectory("thide-vcs-policy-").FullName);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch { /* best effort */ }
    }

    private const string Main = "survey main -title \"Invented cave\"\n  centreline\n    team \"Ana Exemplu\"\n    date 2026.01.02\n"
        + "    cs UTM34N\n    fix 1 412345.6 5123456.7 800\n    data normal from to length compass clino\n"
        + "    1 2 10.0 90 0\n    2 3 12.5 100 -5\n  endcentreline\nendsurvey\n";

    private static void Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(GitBin.Executable!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
                     "-c", "init.defaultBranch=main", "-c", "core.autocrlf=false" }.Concat(args))
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        using var p = Process.Start(psi)!;
        _ = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
    }

    private sealed class GitLocator : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ToolInfo?>(new ToolInfo(toolId, GitBin.Executable!, null, "test"));
    }

    /// <summary>A committed invented cave, then one shot more and the fixed entrance moved.</summary>
    private string ChangedProject()
    {
        Git(_dir, "init", "-q");
        File.WriteAllText(Path.Combine(_dir, "cave.thconfig"), "source main.th\n");
        File.WriteAllText(Path.Combine(_dir, "main.th"), Main);
        Git(_dir, "add", "-A");
        Git(_dir, "commit", "-q", "-m", "Start");
        File.WriteAllText(Path.Combine(_dir, "main.th"), Main
            .Replace("412345.6", "412399.9")
            .Replace("2 3 12.5 100 -5\n", "2 3 12.5 100 -5\n    3 4 7.25 120 -10\n"));
        return Path.Combine(_dir, "cave.thconfig");
    }

    private static string Wire<T>(ToolResult<T> result) => JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions);

    [Fact]
    public void The_git_tools_are_not_among_the_tools_offered_when_project_data_is_kept_from_the_model()
    {
        Assert.DoesNotContain("vcs_status", FilteredToolCatalog.DataFree);
        Assert.DoesNotContain("vcs_diff", FilteredToolCatalog.DataFree);
    }

    [Fact]
    public async Task A_call_to_a_git_tool_is_refused_when_project_data_is_kept_from_the_model()
    {
        var inner = new OneToolCatalog("vcs_diff");
        var filtered = new FilteredToolCatalog(inner);

        Assert.Empty(filtered.Tools);
        var refused = await filtered.CallAsync("vcs_diff", new Dictionary<string, object?>(), default);
        Assert.False(refused.Ok);
        Assert.Equal(0, inner.Calls);
    }

    private sealed class OneToolCatalog(string name) : IToolCatalog
    {
        public int Calls;
        public IReadOnlyList<Therion.Assistant.ToolDescriptor> Tools { get; } = [new(name, "t", """{"type":"object"}""", ReadOnly: true)];
        public Task<ToolOutcome> CallAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ToolOutcome("{}", true));
        }
    }

    [GitFactHere]
    public async Task Blanking_out_values_removes_coordinates_names_and_the_diff_text_and_keeps_counts_and_states()
    {
        var thconfig = ChangedProject();
        var tools = new VcsTools(new WorkspaceHost(thconfig), new GitLocator(), Therion.Mcp.AllowGitAccess.Instance);

        var diff = Wire(await tools.Diff());
        var status = Wire(await tools.Status());

        // Everything (a model on this computer): the answer is whole.
        Assert.Contains("412399.9", AssistantService.ForModel(AssistantDataPolicy.SendAll, AssistantDataPolicy.SendAll, diff));

        var redacted = AssistantService.ForModel(AssistantDataPolicy.Redact, AssistantDataPolicy.Redact, diff);
        foreach (var secret in new[] { "412399.9", "412345.6", "5123456.7", "Ana Exemplu", "Invented cave", "3@main", "main.th", "7.25", "UTM34N", "@@" })
            Assert.DoesNotContain(secret, redacted);
        var node = JsonNode.Parse(redacted)!;
        Assert.True(node["ok"]!.GetValue<bool>());
        Assert.Equal(1, node["data"]!["survey"]!["addedShotCount"]!.GetValue<int>());
        Assert.Equal("modified", node["data"]!["files"]![0]!["status"]!.GetValue<string>());
        Assert.Equal("changed", node["data"]!["survey"]!["fixes"]![0]!["kind"]!.GetValue<string>());

        var redactedStatus = AssistantService.ForModel(AssistantDataPolicy.Redact, AssistantDataPolicy.Redact, status);
        Assert.DoesNotContain("main.th", redactedStatus);
        Assert.Equal("modified", JsonNode.Parse(redactedStatus)!["data"]!["files"]![0]!["status"]!.GetValue<string>());

        // Narrowed to "keep project data from the model" while the model was still calling tools: withheld.
        Assert.DoesNotContain("412399.9", AssistantService.ForModel(AssistantDataPolicy.SendAll, AssistantDataPolicy.HideContent, diff));
    }

    [Fact]
    public void Inside_ThIDE_git_runs_only_in_a_folder_where_the_user_allowed_it()
    {
        var trust = new WorkspaceTrustService(Path.Combine(_dir, "trust.json"));
        var access = new PermissionGitAccess(trust);
        var project = Path.Combine(_dir, "cave");

        Assert.False(access.IsGitAllowed(project));
        trust.AllowGit(project);
        Assert.True(access.IsGitAllowed(project));
        Assert.False(access.IsGitAllowed(Path.Combine(project, "sub")));
        Assert.Contains("git", access.DeclinedReason, StringComparison.OrdinalIgnoreCase);
    }
}
