using Therion.Build.Automation;

namespace Therion.Build.Tests;

public class HookCatalogTests
{
    private static string Sh(string v) => ShellQuote.ForArgument(v, windows: false);

    [Fact]
    public void Legacy_settings_come_first_detached_then_user_then_project()
    {
        var all = HookCatalog.Merge("open {file}", null, "build", [new HookDefinition(HookEvent.FileSaved, "u")], [new HookDefinition(HookEvent.FileSaved, "p")]);

        Assert.Equal([HookSource.Legacy, HookSource.Legacy, HookSource.User, HookSource.Project], all.Select(h => h.Source));
        Assert.All(all.Where(h => h.Source == HookSource.Legacy), h => Assert.True(h.Detached));
        Assert.Equal([HookEvent.FileOpened, HookEvent.BuildStarted], all.Take(2).Select(h => h.Event));
        Assert.Equal(["u", "p"], HookCatalog.For(all, HookEvent.FileSaved).Select(h => h.Command));
    }

    [Fact]
    public void Project_file_reads_with_comments_and_event_names()
    {
        var (hooks, error) = HookCatalog.LoadProject("""
            { "version": 1, "hooks": [
                // publish after a good build
                { "event": "BuildFinished", "command": "rsync -a output/ server:/caves/", "timeoutSeconds": 120 },
                { "event": "fileSaved", "task": "lint", "enabled": false },
            ] }
            """);

        Assert.Null(error);
        Assert.Equal(2, hooks.Count);
        Assert.Equal(120, hooks[0].TimeoutSeconds);
        Assert.Equal(HookEvent.FileSaved, hooks[1].Event);
        Assert.Empty(HookCatalog.For(hooks, HookEvent.FileSaved));
    }

    [Fact]
    public void A_hook_needs_exactly_one_of_command_and_task()
    {
        var (hooks, error) = HookCatalog.LoadProject("""{ "hooks": [ { "event": "FileSaved" }, { "event": "FileSaved", "command": "ok" } ] }""");
        Assert.NotNull(error);
        Assert.Equal("ok", Assert.Single(hooks).Command);
        Assert.NotNull(HookCatalog.LoadProject("{ broken").Error);
    }

    [Fact]
    public void A_hook_listed_twice_runs_twice()
    {
        var (hooks, error) = HookCatalog.LoadProject("""{ "hooks": [ { "event": "FileSaved", "command": "ok" }, { "event": "FileSaved", "command": "ok" } ] }""");
        Assert.Null(error);
        Assert.Equal(2, hooks.Count);
    }

    [Fact]
    public void Variables_are_quoted_once()
    {
        // Native paths: ${fileDirname} is the platform's own directory name (backslashes on Windows).
        var root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "caves");
        var dir = Path.Combine(root, "My Cave");
        var file = Path.Combine(dir, "it's.th");
        var ctx = new HookContext(HookEvent.FileSaved, file, root, Path.Combine(root, "a.thconfig"));

        Assert.Equal($"lint {Sh(file)}", HookVariables.Expand("lint {file}", ctx, Sh));
        Assert.Equal($"lint {Sh(file)}", HookVariables.Expand("lint \"{file}\"", ctx, Sh));
        Assert.Equal($"cd {Sh(dir)} && x {Sh("it's.th")} {Sh(root)} ${{unknown}}",
            HookVariables.Expand("cd ${fileDirname} && x ${fileBasename} ${workspaceRoot} ${unknown}", ctx, Sh));
        Assert.Equal(Sh("v"), HookVariables.Expand("${env:X}", ctx, Sh, n => n == "X" ? "v" : null));
    }

    [Fact]
    public void Environment_carries_the_build_outcome()
    {
        var outcome = new BuildOutcome("/c/a.thconfig", false, false, 2, 3, 1, ["/c/a.pdf", "/c/a.lox"], "/c/a.log", TimeSpan.FromSeconds(1.5));

        var env = HookVariables.Environment(new HookContext(HookEvent.BuildFailed, Entry: "/c/a.thconfig", Outcome: outcome));

        Assert.Equal("BuildFailed", env["THIDE_EVENT"]);
        Assert.Equal("2", env["THIDE_BUILD_EXIT"]);
        Assert.Equal("3", env["THIDE_BUILD_ERRORS"]);
        Assert.Equal("1500", env["THIDE_ELAPSED_MS"]);
        Assert.Equal($"/c/a.pdf{Path.PathSeparator}/c/a.lox", env["THIDE_OUTPUTS"]);
    }

    [Fact]
    public void A_value_that_looks_like_a_variable_is_not_expanded_again()
    {
        var ctx = new HookContext(HookEvent.FileSaved, "/c/${workspaceRoot}/a.th", "/ws path");

        Assert.Equal("x " + Sh("/c/${workspaceRoot}/a.th"), HookVariables.Expand("x {file}", ctx, Sh));
        Assert.Equal("x " + Sh("/c/${workspaceRoot}/a.th"), HookVariables.Expand("x ${file}", ctx, Sh));
    }

    [Fact]
    public void SyncFinished_reads_from_a_project_file_and_carries_the_git_outcome()
    {
        var (hooks, error) = HookCatalog.LoadProject("""{ "hooks": [ { "event": "SyncFinished", "command": "notify ${gitOperation} ${gitFrom}..${gitTo}" } ] }""");
        Assert.Null(error);
        Assert.Equal(HookEvent.SyncFinished, Assert.Single(hooks).Event);

        var ctx = new HookContext(HookEvent.SyncFinished, WorkspaceRoot: "/c",
            Sync: new GitSyncOutcome("pull", true, "done", "1111111", "2222222"));
        Assert.Equal($"notify {Sh("pull")} {Sh("1111111")}..{Sh("2222222")}", HookVariables.Expand(hooks[0].Command!, ctx, Sh));

        var env = HookVariables.Environment(ctx);
        Assert.Equal("SyncFinished", env["THIDE_EVENT"]);
        Assert.Equal("pull", env["THIDE_GIT_OPERATION"]);
        Assert.Equal("1", env["THIDE_GIT_SUCCEEDED"]);
        Assert.Equal("done", env["THIDE_GIT_OUTCOME"]);
        Assert.Equal("1111111", env["THIDE_GIT_FROM"]);
        Assert.Equal("2222222", env["THIDE_GIT_TO"]);
        Assert.Equal("1", env["THIDE_GIT_CHANGED"]);
    }

    [Fact]
    public void A_failed_push_with_no_commit_known_has_empty_range_and_other_events_have_no_git_variables()
    {
        var env = HookVariables.Environment(new HookContext(HookEvent.SyncFinished, Sync: new GitSyncOutcome("push", false, "pushRejected")));
        Assert.Equal("0", env["THIDE_GIT_SUCCEEDED"]);
        Assert.Equal("", env["THIDE_GIT_FROM"]);
        Assert.Equal("0", env["THIDE_GIT_CHANGED"]);

        var saved = new HookContext(HookEvent.FileSaved, "/c/a.th");
        Assert.DoesNotContain("THIDE_GIT_OPERATION", HookVariables.Environment(saved).Keys);
        Assert.Equal($"x {Sh("")}", HookVariables.Expand("x ${gitTo}", saved, Sh));
    }
}
