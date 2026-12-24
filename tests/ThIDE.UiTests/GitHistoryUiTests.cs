using System.Diagnostics;

namespace ThIDE.UiTests;

/// <summary>Git in the running app over a throw-away repository: the diff editor from Source Control,
/// History from the Git menu, change markers and blame in the editor. Invented content only.</summary>
public class GitHistoryUiTests
{
    private static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=Test Caver", "-c", "user.email=caver@example.invalid", "-c", "commit.gpgsign=false" })
            psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("git " + string.Join(' ', args) + ": " + p.StandardError.ReadToEnd());
        return output;
    }

    private static bool HaveGit()
    {
        try { Git(Path.GetTempPath(), "--version"); return true; }
        catch (Exception) { return false; }
    }

    private static async Task SaveShotAsync(ThideApp app, string name, string? selector = null)
    {
        Directory.CreateDirectory(ThideApp.ArtifactsDir);
        await File.WriteAllBytesAsync(Path.Combine(ThideApp.ArtifactsDir, name), await app.ScreenshotAsync(selector));
    }

    [UiFact]
    public async Task Compare_opens_the_diff_editor_and_history_lists_the_commits()
    {
        if (!HaveGit()) return;
        var dir = ThideApp.RemoveAtExit(Directory.CreateTempSubdirectory("thide-ui-git-").FullName);
        var lines = Enumerable.Range(1, 40).Select(i => $"    {i} {i + 1} 5.{i:00} {i * 7 % 360} -{i % 9}").ToList();
        string Cave(IEnumerable<string> l) => "survey cave -title \"Peştera de test\"\n  centreline\n" + string.Join("\n", l) + "\n  endcentreline\nendsurvey\n";
        File.WriteAllText(Path.Combine(dir, "cave.th"), Cave(lines));
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", "First survey trip");
        lines[0] = "    1 2 5.01 7 -1   # checked";
        File.WriteAllText(Path.Combine(dir, "cave.th"), Cave(lines));
        Git(dir, "commit", "-q", "-am", "Second survey trip");
        // Uncommitted: a changed word, two lines added, three removed (the sides need gaps to stay level).
        lines[3] = "    4 5 5.40 31 -4";
        lines.InsertRange(10, ["    11a 11b 2.00 10 0", "    11b 11c 3.00 20 0"]);
        lines.RemoveRange(20, 3);
        File.WriteAllText(Path.Combine(dir, "cave.th"), Cave(lines));

        await using var app = await ThideApp.StartAsync(dir, "cave.th");
        await app.WaitAsync("role:TabItem;name:cave.th;state:selected");

        // Allow git in the folder.
        await app.InvokeAsync("#StatusBar.Git");
        await app.WaitAsync("#Confirm.Ok");
        await app.InvokeAsync("#Confirm.Ok");

        // Source Control ▸ Compare: the diff editor with the uncommitted change.
        await app.MenuAsync("#Menu.Git > #Menu.Git.SourceControl");
        await app.WaitAsync("#SourceControl.Row.Compare");
        await app.InvokeAsync("#SourceControl.Row.Compare");
        await app.WaitAsync("#Diff.Window");
        await app.WaitAsync("#Diff.Summary");
        await Task.Delay(500);
        await SaveShotAsync(app, "git-diff-editor.png", "#Diff.Window");
        await app.InvokeAsync("#Diff.InlineToggle");
        await Task.Delay(300);
        await SaveShotAsync(app, "git-diff-inline.png", "#Diff.Window");
        await app.InvokeAsync("#Diff.Close");
        await app.WaitAsync("#Diff.Window", gone: true);

        // Git ▸ History: both commits, newest first.
        await app.MenuAsync("#Menu.Git > #Menu.Git.History");
        await app.WaitAsync("#History.Commits");
        await app.WaitAsync("role:ListItem;name~:Second survey trip");
        Assert.True(await app.ExistsAsync("role:ListItem;name~:First survey trip"));
        await SaveShotAsync(app, "git-history.png");

        // Blame on, beside the editor's change markers.
        await app.MenuAsync("#Menu.Git > #Menu.Git.Blame");
        await Task.Delay(1500);
        await SaveShotAsync(app, "git-blame-gutter.png");
    }

    [UiFact]
    public async Task The_history_graph_shows_branches_and_merges_and_filters_by_author()
    {
        if (!HaveGit()) return;
        var dir = ThideApp.RemoveAtExit(Directory.CreateTempSubdirectory("thide-ui-graph-").FullName);
        var server = ThideApp.RemoveAtExit(Directory.CreateTempSubdirectory("thide-ui-graph-server-").FullName);
        void Commit(string message, string file, string author)
        {
            File.AppendAllText(Path.Combine(dir, file), $"# {message}\n");
            Git(dir, "add", "-A");
            Git(dir, "commit", "-q", "-m", message, "--author", $"{author} <{author.Split(' ')[0].ToLowerInvariant()}@example.invalid>");
        }
        Git(dir, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(dir, "cave.th"), "survey cave\nendsurvey\n");
        Commit("First survey trip", "cave.th", "Ana Pop");
        Git(dir, "tag", "season-2025");
        Git(dir, "checkout", "-q", "-b", "lower-passage");
        Commit("Lower passage, day 1", "lower.th", "Dan Vasile");
        Git(dir, "checkout", "-q", "main");
        Commit("North passage", "north.th", "Ana Pop");
        Git(dir, "checkout", "-q", "lower-passage");
        Commit("Lower passage, day 2", "lower.th", "Dan Vasile");
        Git(dir, "checkout", "-q", "main");
        Git(dir, "merge", "-q", "--no-ff", "-m", "Merge branch 'lower-passage' into main", "lower-passage");
        Git(dir, "init", "-q", "--bare", server);
        Git(dir, "remote", "add", "origin", server);
        Git(dir, "push", "-q", "-u", "origin", "main");
        Git(dir, "checkout", "-q", "-b", "sump-dive");
        Commit("Beyond the sump", "sump.th", "Ioana Rusu");
        Git(dir, "checkout", "-q", "main");
        Commit("Corrected compass", "north.th", "Ana Pop");

        await using var app = await ThideApp.StartAsync(dir, "cave.th");
        await app.WaitAsync("role:TabItem;name:cave.th;state:selected");
        await app.InvokeAsync("#StatusBar.Git");
        await app.WaitAsync("#Confirm.Ok");
        await app.InvokeAsync("#Confirm.Ok");

        await app.MenuAsync("#Menu.Git > #Menu.Git.History");
        await app.WaitAsync("role:ListItem;name~:^Corrected compass.*current branch main.*not pushed yet");
        await app.WaitAsync("role:ListItem;name~:merge of lower-passage into main");
        Assert.False(await app.ExistsAsync("role:ListItem;name~:Beyond the sump"));

        // Every branch: the one that is not merged comes in.
        await app.KeyAsync("#History.Branches", "Down");
        await app.WaitAsync("role:ListItem;name~:^Beyond the sump.*branch sump-dive.*not on the current branch");
        await Task.Delay(500);
        await SaveShotAsync(app, "git-history-graph.png");

        // One caver's commits: the merge is left out, and the count says so.
        await app.InvokeAsync("#History.Filter");
        await app.WaitAsync("#History.Filter.Author");
        await app.SetTextAsync("#History.Filter.Author", "ana pop");
        await app.WaitAsync("#History.FilterStatus;text~:3 of 7");
        await app.WaitAsync("role:ListItem;name~:merge of", gone: true);
        await Task.Delay(300);
        await SaveShotAsync(app, "git-history-graph-filtered.png");
        await app.InvokeAsync("#History.Filter.Clear");
        await app.WaitAsync("role:ListItem;name~:Beyond the sump");
    }
}
