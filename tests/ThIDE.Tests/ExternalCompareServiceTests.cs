// Open in external compare: the older side is written to a private temporary folder (read-only, the
// project folder untouched), the program gets both paths as separate arguments (no shell), a custom
// command line is checked, a program inside the project folder is refused, and the temporary files are
// deleted when the service ends.

using System.Diagnostics;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class ExternalCompareServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-compare-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _project;
    private readonly string _tools;
    private readonly string _temp;

    public ExternalCompareServiceTests()
    {
        _project = Directory.CreateDirectory(Path.Combine(_dir, "cave")).FullName;
        _tools = Directory.CreateDirectory(Path.Combine(_dir, "tools")).FullName;
        _temp = Directory.CreateDirectory(Path.Combine(_dir, "temp")).FullName;
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class Settings(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    private sealed class Started : IDisposable { public void Dispose() { } }

    private (ExternalCompareService Service, List<ProcessStartInfo> Runs) Service(string tool, string command)
    {
        var runs = new List<ProcessStartInfo>();
        var settings = new Settings(AppSettings.Default with { GitCompareTool = tool, GitCompareCommand = command });
        var service = new ExternalCompareService(settings, new SourceControlViewModelTests.FakeGit(), () => _project, null,
            psi => { runs.Add(psi); return new Started(); }, _temp);
        return (service, runs);
    }

    private string Tool(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "#!/bin/sh\n");
        return path;
    }

    [Fact]
    public async Task A_custom_command_gets_both_files_as_separate_arguments_and_the_old_side_is_temporary()
    {
        var program = Tool(_tools, "compare-tool");
        var working = Path.Combine(_project, "north passage.th");
        File.WriteAllText(working, "survey north\nendsurvey\n");
        var (service, runs) = Service("custom", $"\"{program}\" --title {{leftTitle}} {{left}} {{right}}");

        var error = await service.OpenAsync("north passage.th", "HEAD", "survey north\n  1 2 5.0\nendsurvey\n", "working copy", "",
            new ExternalCompareSource("north passage.th", null, null, null, null, working));

        Assert.Null(error);
        var run = Assert.Single(runs);
        Assert.Equal(program, run.FileName);
        Assert.False(run.UseShellExecute);
        var args = run.ArgumentList.ToList();
        Assert.Equal(["--title", "HEAD"], args.Take(2));
        var left = args[2];
        Assert.Equal(working, args[3]);
        Assert.StartsWith(_temp, left);
        Assert.False(left.StartsWith(_project, StringComparison.Ordinal));
        Assert.EndsWith(".th", left);
        Assert.Equal("survey north\n  1 2 5.0\nendsurvey\n", File.ReadAllText(left));
        Assert.True(new FileInfo(left).IsReadOnly);
        Assert.False(run.WorkingDirectory.StartsWith(_project, StringComparison.Ordinal));

        service.Dispose();
        Assert.False(File.Exists(left));
        Assert.True(File.Exists(working));
    }

    [Fact]
    public async Task A_program_inside_the_project_folder_is_never_run()
    {
        var planted = Tool(_project, "meld");
        var (service, runs) = Service("custom", $"\"{planted}\" {{left}} {{right}}");
        var error = await service.OpenAsync("a.th", "old", "a\n", "new", "b\n", new ExternalCompareSource("a.th", null, null, null, null));
        Assert.NotNull(error);
        Assert.Empty(runs);
        service.Dispose();
    }

    [Fact]
    public async Task A_command_without_both_placeholders_is_refused()
    {
        var program = Tool(_tools, "compare-tool");
        var (service, runs) = Service("custom", $"\"{program}\" {{left}}");
        var error = await service.OpenAsync("a.th", "old", "a\n", "new", "b\n", new ExternalCompareSource("a.th", null, null, null, null));
        Assert.NotNull(error);
        Assert.Empty(runs);
        service.Dispose();
    }

    [Fact]
    public async Task Without_a_working_file_both_sides_are_temporary_files()
    {
        var program = Tool(_tools, "compare-tool");
        var (service, runs) = Service("custom", $"\"{program}\" {{left}} {{right}}");
        var error = await service.OpenAsync("a.th", "old", "one\n", "new", "two\n", new ExternalCompareSource("a.th", null, null, null, null));
        Assert.Null(error);
        var args = Assert.Single(runs).ArgumentList.ToList();
        Assert.All(args, a => Assert.StartsWith(_temp, a));
        Assert.NotEqual(args[0], args[1]);
        Assert.Equal("one\n", File.ReadAllText(args[0]));
        Assert.Equal("two\n", File.ReadAllText(args[1]));
        service.Dispose();
        Assert.All(args, a => Assert.False(File.Exists(a)));
    }
}
