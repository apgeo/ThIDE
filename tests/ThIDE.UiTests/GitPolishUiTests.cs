using System.Diagnostics;
using System.Text.Json;

namespace ThIDE.UiTests;

/// <summary>
/// Git in the running app, over throw-away repositories built from the invented demo cave: the check
/// before a commit and its Go to, the Git log naming what ran, the coordinates guard before a push,
/// What changed from History, and Combine additions on a conflict.
/// </summary>
public class GitPolishUiTests
{
    private const string Shots = "    2 5 9.0 300 -30\n";

    private static (int Exit, string Output, string Error) Run(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=Test Caver", "-c", "user.email=caver@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false" })
            psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output.Result, error);
    }

    private static string Git(string dir, params string[] args)
    {
        var (exit, output, error) = Run(dir, args);
        if (exit != 0) throw new InvalidOperationException("git " + string.Join(' ', args) + ": " + error);
        return output;
    }

    private static bool HaveGit()
    {
        try { Git(Path.GetTempPath(), "--version"); return true; }
        catch (Exception) { return false; }
    }

    /// <summary>The demo cave in a repository of its own with one commit, the identity set in the repository.</summary>
    private static string DemoRepository()
    {
        var dir = ThideApp.CopyFixture("demo-cave");
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "config", "user.name", "Test Caver");
        Git(dir, "config", "user.email", "caver@example.invalid");
        Git(dir, "config", "commit.gpgsign", "false");
        // Git for Windows turns core.autocrlf on system-wide; the tests read and write LF text.
        Git(dir, "config", "core.autocrlf", "false");
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", "Demo cave");
        return dir;
    }

    private static string Th(string dir) => Path.Combine(dir, "demo.th");

    private static void AfterShots(string dir, string lines)
    {
        var text = File.ReadAllText(Th(dir));
        Assert.Contains(Shots, text);
        File.WriteAllText(Th(dir), text.Replace(Shots, Shots + lines));
    }

    private static async Task AllowGitAsync(ThideApp app)
    {
        await app.InvokeAsync("#StatusBar.Git");
        await app.WaitAsync("#Confirm.Ok");
        await app.InvokeAsync("#Confirm.Ok");
        // The Git menu's Commit and Push are enabled once the repository has been read (the branch shows).
        await app.WaitAsync("#StatusBar.Git;name~:^main", timeoutMs: 60_000);
    }

    private static async Task SaveShotAsync(ThideApp app, string name, string? selector = null)
    {
        Directory.CreateDirectory(ThideApp.ArtifactsDir);
        await File.WriteAllBytesAsync(Path.Combine(ThideApp.ArtifactsDir, name), await app.ScreenshotAsync(selector));
    }

    /// <summary>Runs <paramref name="steps"/>; when one fails, the app's screen, element tree and log go
    /// to the artifacts (<paramref name="name"/>-failed.*) before the failure is passed on.</summary>
    private static async Task WithDiagnosticsAsync(ThideApp app, string name, Func<Task> steps)
    {
        try { await steps(); }
        catch (Exception)
        {
            Directory.CreateDirectory(ThideApp.ArtifactsDir);
            try { await SaveShotAsync(app, name + "-failed.png"); } catch (Exception) { /* best effort */ }
            try { await File.WriteAllTextAsync(Path.Combine(ThideApp.ArtifactsDir, name + "-failed-tree.txt"), await app.TreeAsync()); }
            catch (Exception) { /* best effort */ }
            await File.WriteAllTextAsync(Path.Combine(ThideApp.ArtifactsDir, name + "-failed-log.txt"), app.Output);
            throw;
        }
    }

    [UiFact]
    public async Task The_check_before_a_commit_goes_to_the_line_keeps_the_message_and_the_git_log_names_the_commit()
    {
        if (!HaveGit()) return;
        var dir = DemoRepository();
        // A conflict marker left behind: an error the check lists, with its place.
        AfterShots(dir, "=======\n");

        await using var app = await ThideApp.StartAsync(dir, "demo.thconfig");
        await app.WaitAsync("role:TabItem;name:demo.thconfig;state:selected");
        await AllowGitAsync(app);

        await WithDiagnosticsAsync(app, "git-commit-check", async () =>
        {
            await app.MenuAsync("#Menu.Git > #Menu.Git.Commit");
            await app.WaitAsync("#Git.Commit.Window");
            await app.WaitAsync("#Git.Commit.CheckItem.GoTo", timeoutMs: 60_000);
            await app.SetTextAsync("#Git.Commit.Message", "Survey trip: one more shot");
            await SaveShotAsync(app, "git-commit-check.png");
            await app.InvokeAsync("#Git.Commit.CheckItem.GoTo");
            // The sheet closes (it is modal: the file could not be edited behind it) and the file opens.
            await app.WaitAsync("#Git.Commit.Window", gone: true);
            await app.WaitAsync("role:TabItem;name:demo.th;state:selected");

            // Put right on disk, then commit through the sheet: the message written before Go to is back.
            File.WriteAllText(Th(dir), File.ReadAllText(Th(dir)).Replace("=======\n", "    5 6 4.0 270 -5\n"));
            await app.MenuAsync("#Menu.Git > #Menu.Git.Commit");
            await app.WaitAsync("#Git.Commit.Window");
            await app.WaitAsync("#Git.Commit.Ok;state:enabled", timeoutMs: 60_000);
            Assert.Equal("Survey trip: one more shot", await app.TextOfAsync("#Git.Commit.Message"));
            await app.InvokeAsync("#Git.Commit.Ok");
            await app.WaitAsync("#Git.Commit.Window", gone: true);
            for (var i = 0; i < 100 && !Git(dir, "log", "-1", "--format=%s").Contains("one more shot", StringComparison.Ordinal); i++)
                await Task.Delay(200);
            Assert.Contains("one more shot", Git(dir, "log", "-1", "--format=%s"));

            // The Git log names the operation, not "-".
            await app.MenuAsync("#Menu.Git > #Menu.Git.GitLog");
            await app.WaitAsync("#GitLog.Rows");
            await app.WaitAsync("#GitLog.Row.Operation;name:Commit");
            await SaveShotAsync(app, "git-log-named.png");
        });
    }

    [UiFact]
    public async Task The_push_guard_lists_a_new_entrance_and_cancel_pushes_nothing()
    {
        if (!HaveGit()) return;
        var seed = DemoRepository();
        var root = Path.GetDirectoryName(seed)!;
        var remote = Path.Combine(root, "remote.git");
        Git(root, "clone", "-q", "--bare", seed, remote);
        var dir = Path.Combine(root, "work");
        Git(root, "clone", "-q", remote, dir);
        Git(dir, "config", "core.autocrlf", "false");
        Git(dir, "config", "user.name", "Test Caver");
        Git(dir, "config", "user.email", "caver@example.invalid");
        var text = File.ReadAllText(Th(dir));
        File.WriteAllText(Th(dir), text.Replace("    units length meters\n",
            "    cs UTM34N\n    fix 0 500000 5000000 1200\n    station 0 \"Sample entrance\" entrance\n    units length meters\n"));
        Git(dir, "commit", "-q", "-am", "Entrance located");
        var before = Git(remote, "rev-parse", "main").Trim();

        // The remote is known to be public (no network check), so the guard looks at what would go.
        var url = Git(dir, "remote", "get-url", "origin").Trim();
        var remotes = JsonSerializer.Serialize(new { Checked = new[] { url }, Public = new Dictionary<string, bool> { [url] = true } });
        await using var app = await ThideApp.StartWithProfileAsync(
            new Dictionary<string, string> { ["git-remotes.json"] = remotes }, dir, "demo.thconfig");
        await app.WaitAsync("role:TabItem;name:demo.thconfig;state:selected");
        await AllowGitAsync(app);

        await WithDiagnosticsAsync(app, "git-push-guard", async () =>
        {
            await app.MenuAsync("#Menu.Git > #Menu.Git.Push");
            await app.WaitAsync("#Git.Guard.Window", timeoutMs: 60_000);
            await app.WaitAsync("#Git.Guard.Items");
            await SaveShotAsync(app, "git-push-guard.png");
            await app.InvokeAsync("#Git.Guard.Cancel");
            await app.WaitAsync("#Git.Guard.Window", gone: true);
            await Task.Delay(1000);
            Assert.Equal(before, Git(remote, "rev-parse", "main").Trim());
        });
    }

    [UiFact]
    public async Task What_changed_opens_from_a_commit_in_history()
    {
        if (!HaveGit()) return;
        var dir = DemoRepository();
        AfterShots(dir, "    5 6 4.0 270 -5\n    6 7 3.5 250 0\n");
        Git(dir, "commit", "-q", "-am", "Second survey trip");

        await using var app = await ThideApp.StartAsync(dir, "demo.thconfig");
        await app.WaitAsync("role:TabItem;name:demo.thconfig;state:selected");
        await AllowGitAsync(app);

        await app.MenuAsync("#Menu.Git > #Menu.Git.History");
        await app.WaitAsync("#History.Commits");
        await app.WaitAsync("role:ListItem;name~:Second survey trip");
        await app.InvokeAsync("role:ListItem;name~:Second survey trip", "select");
        await app.WaitAsync("#History.WhatChanged;state:enabled");
        await app.InvokeAsync("#History.WhatChanged");
        await app.WaitAsync("#ChangeReport.View");
        await app.WaitAsync("#ChangeReport.Totals", timeoutMs: 60_000);
        await SaveShotAsync(app, "git-what-changed.png");
    }

    [UiFact]
    public async Task Combine_additions_resolves_a_conflict_where_both_sides_added_shots()
    {
        if (!HaveGit()) return;
        var dir = DemoRepository();
        Git(dir, "switch", "-q", "-c", "theirs");
        AfterShots(dir, "    5 6 4.0 270 -5\n");
        Git(dir, "commit", "-q", "-am", "Their shot");
        Git(dir, "switch", "-q", "main");
        AfterShots(dir, "    5 7 3.0 120 5\n");
        Git(dir, "commit", "-q", "-am", "My shot");
        Assert.NotEqual(0, Run(dir, "merge", "-q", "--no-edit", "theirs").Exit);
        Assert.Contains("=======", File.ReadAllText(Th(dir)));

        await using var app = await ThideApp.StartAsync(dir, "demo.thconfig");
        await app.WaitAsync("role:TabItem;name:demo.thconfig;state:selected");
        await AllowGitAsync(app);

        await app.MenuAsync("#Menu.Git > #Menu.Git.SourceControl");
        await app.WaitAsync("#SourceControl.Conflict.Combine", timeoutMs: 60_000);
        await SaveShotAsync(app, "git-conflict-combine.png");
        await app.InvokeAsync("#SourceControl.Conflict.Combine");
        await app.WaitAsync("#SourceControl.Conflict.Combine", gone: true, timeoutMs: 60_000);

        var text = File.ReadAllText(Th(dir));
        Assert.DoesNotContain("=======", text);
        Assert.Contains("5 6 4.0 270 -5", text);
        Assert.Contains("5 7 3.0 120 5", text);
        Assert.DoesNotContain("UU ", Git(dir, "status", "--porcelain"));   // marked resolved
    }
}
