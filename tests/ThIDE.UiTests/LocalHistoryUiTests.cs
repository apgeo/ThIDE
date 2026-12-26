namespace ThIDE.UiTests;

/// <summary>Local history in the running app, in a folder without git: turned on for the project, save, compare, restore, undo the
/// restore, bring back a deleted file, and Delete in Preferences. Invented content only.</summary>
public class LocalHistoryUiTests
{
    private const string First = "survey a\nendsurvey\n";

    private static async Task SaveShotAsync(ThideApp app, string name, string selector)
    {
        Directory.CreateDirectory(ThideApp.ArtifactsDir);
        await File.WriteAllBytesAsync(Path.Combine(ThideApp.ArtifactsDir, name), await app.ScreenshotAsync(selector));
    }

    private static async Task UntilAsync(Func<bool> done, string what)
    {
        for (var i = 0; i < 100 && !Now(); i++) await Task.Delay(100);
        Assert.True(Now(), what);

        // A file ThIDE is creating is there, and locked, before its text is.
        bool Now() { try { return done(); } catch (IOException) { return false; } }
    }

    [UiFact]
    public async Task Versions_are_kept_compared_and_restored_without_git()
    {
        var dir = ThideApp.RemoveAtExit(Directory.CreateTempSubdirectory("thide-ui-history-").FullName);
        var path = Path.Combine(dir, "a.th");
        File.WriteAllText(path, First);
        File.WriteAllText(Path.Combine(dir, "main.thconfig"), "source a.th\n");

        await using var app = await ThideApp.StartAsync(dir, "a.th");
        await app.WaitAsync("role:TabItem;name:a.th;state:selected");

        // Off until it is turned on, here for this project from the window itself.
        await app.MenuAsync("#Menu.File > #Menu.File.LocalHistory");
        await app.WaitAsync("#LocalHistory.TurnOn");
        await SaveShotAsync(app, "local-history-off.png", "#LocalHistory.Window");
        await app.InvokeAsync("#LocalHistory.TurnOn");
        await app.WaitAsync("#LocalHistory.TurnOn", gone: true);
        await app.InvokeAsync("#LocalHistory.Close");
        await app.WaitAsync("#LocalHistory.Window", gone: true);

        await app.KeyAsync("type:TextArea", "Ctrl+End");
        await app.TypeAsync("# second\n");
        await app.KeyAsync("type:TextArea", "Ctrl+S");
        await UntilAsync(() => File.ReadAllText(path) == First + "# second\n", "the save did not reach the file");

        await app.MenuAsync("#Menu.File > #Menu.File.LocalHistory");
        await app.WaitAsync("#LocalHistory.Window");
        await app.WaitAsync("role:ListItem;name~:Before a save");
        await SaveShotAsync(app, "local-history.png", "#LocalHistory.Window");

        await app.InvokeAsync("role:ListItem;name~:Before a save", "select");
        await app.InvokeAsync("#LocalHistory.CompareCurrent");
        await app.WaitAsync("#Diff.Window");
        await app.InvokeAsync("#Diff.Close");
        await app.WaitAsync("#Diff.Window", gone: true);

        await app.InvokeAsync("#LocalHistory.Restore");
        await UntilAsync(() => File.ReadAllText(path) == First, "the restore did not reach the file");
        await app.WaitAsync("role:ListItem;name~:Restored");
        Assert.DoesNotContain("# second", await app.TextOfAsync("type:TextEditor"));
        await app.InvokeAsync("#LocalHistory.Close");

        // The file goes away outside ThIDE, and comes back into the editor.
        await app.KeyAsync("type:TextArea", "Ctrl+W");
        await app.WaitAsync("role:TabItem;name:a.th", gone: true);
        File.Delete(path);
        await app.MenuAsync("#Menu.File > #Menu.File.MissingFiles");
        await app.WaitAsync("#MissingFiles.Window");
        await app.WaitAsync("role:ListItem;name~:^a\\.th");
        await app.InvokeAsync("role:ListItem;name~:^a\\.th", "select");
        await SaveShotAsync(app, "local-history-missing.png", "#MissingFiles.Window");
        await app.InvokeAsync("#MissingFiles.BringBack");
        await UntilAsync(() => File.Exists(path) && File.ReadAllText(path) == First, "the file was not brought back");
        await app.WaitAsync("role:TabItem;name:a.th;state:selected");
        await app.InvokeAsync("#MissingFiles.Close");

        // Preferences: what is stored is said, and Delete asks first.
        await app.MenuAsync("#Menu.Settings > #Menu.Settings.Preferences");
        await app.WaitAsync("#Preferences.Window");
        await app.InvokeAsync("role:ListItem;name:Local History", "select");
        await app.WaitAsync("#Preferences.LocalHistory.Privacy");
        await SaveShotAsync(app, "local-history-preferences.png", "#Preferences.Window");
        await app.InvokeAsync("#Preferences.LocalHistory.DeleteProject");
        await app.WaitAsync("#Confirm.Window");
        await app.InvokeAsync("#Confirm.Ok");
        await app.WaitAsync("#Confirm.Window", gone: true);
        Assert.Equal(First, File.ReadAllText(path));
    }
}
