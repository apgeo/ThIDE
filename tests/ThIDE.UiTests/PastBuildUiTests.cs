using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace ThIDE.UiTests;

/// <summary>
/// "Build the project as it was" in the running app, over a throw-away repository of the invented demo
/// cave with two trips: from a commit in History, and from a tag chosen in the Git menu's dialog. A stub
/// Therion (tests/StubTherion) stands in for the real one, so the flow runs wherever .NET does.
/// </summary>
public class PastBuildUiTests
{
    private static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=Test Caver", "-c", "user.email=caver@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false" })
            psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("git " + string.Join(' ', args) + ": " + error);
        return output.Result;
    }

    private static bool HaveGit()
    {
        try { Git(Path.GetTempPath(), "--version"); return true; }
        catch (Exception) { return false; }
    }

    private static string StubTherion()
    {
        // THIDE_UI_TEST_THERION runs the scenario with a real Therion instead.
        if (Environment.GetEnvironmentVariable("THIDE_UI_TEST_THERION") is { Length: > 0 } real) return real;
        var dir = Path.GetFullPath(typeof(PastBuildUiTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(a => a.Key == "StubTherionDir").Value!);
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "therion.exe" : "therion");
        Assert.True(File.Exists(exe), "The stub Therion is not built: " + exe);
        return exe;
    }

    private static async Task SaveShotAsync(ThideApp app, string name, string? selector = null)
    {
        Directory.CreateDirectory(ThideApp.ArtifactsDir);
        await File.WriteAllBytesAsync(Path.Combine(ThideApp.ArtifactsDir, name), await app.ScreenshotAsync(selector));
    }

    [UiFact]
    public async Task An_old_version_is_built_from_history_and_from_a_tag_and_shown_beside_today()
    {
        if (!HaveGit()) return;
        var dir = ThideApp.CopyFixture("demo-cave");
        var config = Path.Combine(dir, "demo.thconfig");
        var data = Path.Combine(dir, "demo.th");
        File.WriteAllText(config, "encoding utf-8\nsource demo.th\nexport model -o demo.lox\nexport map -o demo.pdf\n");
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "config", "core.autocrlf", "false");
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", "First survey trip");
        Git(dir, "tag", "season-1");
        File.WriteAllText(data, File.ReadAllText(data).Replace("    2 5 9.0 300 -30", "    2 5 9.0 300 -30\n    5 6 4.0 270 -5"));
        Git(dir, "commit", "-q", "-am", "Second survey trip");
        // Today's model, from before the second trip.
        var model = Path.Combine(dir, "demo.lox");
        File.WriteAllText(model, "today's model");
        File.SetLastWriteTimeUtc(model, File.GetLastWriteTimeUtc(data).AddDays(-1));

        await using var app = await ThideApp.StartWithProfileAsync(
            new Dictionary<string, string> { ["external-tools.json"] = JsonSerializer.Serialize(new Dictionary<string, string> { ["therion"] = StubTherion() }) },
            dir, "demo.thconfig");
        await app.WaitAsync("role:TabItem;name:demo.thconfig;state:selected");
        await app.InvokeAsync("#StatusBar.Git");
        await app.WaitAsync("#Confirm.Ok");
        await app.InvokeAsync("#Confirm.Ok");
        await app.WaitAsync("#StatusBar.Git;name~:^main", timeoutMs: 60_000);

        try
        {
            // From the first commit in History.
            await app.MenuAsync("#Menu.Git > #Menu.Git.History");
            await app.WaitAsync("role:ListItem;name~:First survey trip");
            await app.InvokeAsync("role:ListItem;name~:First survey trip", "select");
            await app.WaitAsync("#History.BuildAsItWas;state:showing");
            await app.InvokeAsync("#History.BuildAsItWas");
            await app.WaitAsync("#PastBuild.Outputs >> #PastBuild.Output.OpenThen", timeoutMs: 60_000);
            await app.WaitAsync("#PastBuild.Message;name~:Therion [0-9]", timeoutMs: 60_000);
            Assert.Contains("First survey trip", await app.TextOfAsync("#PastBuild.Title"));
            Assert.Contains("45.0", await app.TextOfAsync("#PastBuild.Total.Then"));
            Assert.Contains("49.0", await app.TextOfAsync("#PastBuild.Total.Today"));
            Assert.Contains("+4.0", await app.TextOfAsync("#PastBuild.Total.Difference"));
            Assert.True(await app.ExistsAsync("#PastBuild.Survey.Name;name:demo"));
            await SaveShotAsync(app, "past-build.png");
            await SaveShotAsync(app, "past-build-view.png", "#PastBuild.View");

            // Its log, and the old map in the map viewer.
            await app.InvokeAsync("#PastBuild.Tab.Log", "select");
            await app.WaitAsync("#PastBuild.Log >> role:ListItem;name~:configuration file");
            await app.InvokeAsync("#PastBuild.Tab.Result", "select");
            await app.InvokeAsync("name:Open the old demo.pdf");
            await Task.Delay(2000);
            await SaveShotAsync(app, "past-build-map.png");

            // From a tag, chosen in the dialog of the Git menu.
            await app.MenuAsync("#Menu.Git > #Menu.Git.BuildAsItWas");
            await app.WaitAsync("#PastBuild.Pick.Window");
            await app.InvokeAsync("#PastBuild.Pick.Items >> role:ListItem;name~:season-1", "select");
            await SaveShotAsync(app, "past-build-pick.png", "#PastBuild.Pick.Window");
            await app.InvokeAsync("#PastBuild.Pick.Ok");
            await app.WaitAsync("#PastBuild.Title;name~:season-1", timeoutMs: 60_000);
            await app.WaitAsync("#PastBuild.Outputs >> #PastBuild.Output.OpenThen", timeoutMs: 60_000);

            // Today's files are as they were, and nothing was written beside them.
            Assert.Equal("today's model", File.ReadAllText(model));
            Assert.False(File.Exists(Path.Combine(dir, "demo.pdf")));
            Assert.False(File.Exists(Path.Combine(dir, "therion.log")));
            Assert.Equal("", Git(dir, "status", "--porcelain", "--untracked-files=no").Trim());

            await app.WaitAsync("#PastBuild.Remove;state:enabled");
            await app.InvokeAsync("#PastBuild.Remove");
            await app.WaitAsync("#PastBuild.Outputs >> #PastBuild.Output.OpenThen", gone: true);
        }
        catch (Exception)
        {
            try { await SaveShotAsync(app, "past-build-failed.png"); } catch (Exception) { /* best effort */ }
            try { await File.WriteAllTextAsync(Path.Combine(ThideApp.ArtifactsDir, "past-build-failed-tree.txt"), await app.TreeAsync()); }
            catch (Exception) { /* best effort */ }
            await File.WriteAllTextAsync(Path.Combine(ThideApp.ArtifactsDir, "past-build-failed-log.txt"), app.Output);
            throw;
        }
    }
}
