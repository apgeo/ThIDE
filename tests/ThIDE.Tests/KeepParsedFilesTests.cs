using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ThIDE.Services;
using Therion.Workspace;

namespace ThIDE.Tests;

/// <summary>"Keep parsed project files": on, an opened project leaves its parsed files; turned off, they go.</summary>
public class KeepParsedFilesTests
{
    [Fact]
    public async Task Turning_it_off_deletes_the_files_and_keeps_no_more()
    {
        var profile = Path.GetDirectoryName(TestProfile.NewPath("settings.json"))!;
        var project = Directory.CreateDirectory(Path.Combine(profile, "project")).FullName;
        var config = Path.Combine(project, "a.thconfig");
        File.WriteAllText(Path.Combine(project, "a.th"), "survey a\nendsurvey\n");
        File.WriteAllText(config, "source a.th\n");
        var folder = Path.Combine(profile, "parsed");
        int Kept() => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.tree").Count() : 0;

        var settings = new AppSettingsService(Path.Combine(profile, "settings.json"));
        Assert.True(settings.Current.KeepParsedFiles);
        await using var session = new WorkspaceSessionService(new ThconfigSniffer(), settings, parsedTrees: new ParsedTreeCache(folder));

        Assert.True(await session.SetActiveThconfigAsync(config));
        await Until(() => Kept() == 2);

        settings.Update(s => s with { KeepParsedFiles = false });
        await Until(() => Kept() == 0);

        Assert.True(await session.SetActiveThconfigAsync(config));
        await Task.Delay(200);
        Assert.Equal(0, Kept());
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition());
    }
}
