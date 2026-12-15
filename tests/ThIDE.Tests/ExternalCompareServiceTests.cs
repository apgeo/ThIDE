// Open in external compare: the older side is written to a private temporary folder (read-only, the
// project folder untouched), the program gets both paths as separate arguments (no shell), a custom
// command line is checked, a program inside the project folder is refused, and the temporary files are
// kept while the program runs (also when ThIDE closes first) and deleted when it ends, unless it ended at
// once (handed the files to a copy of itself already open).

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

    /// <summary>The compare programs "started", each ending when the test says so.</summary>
    private readonly List<TaskCompletionSource> _running = [];

    private void EndPrograms()
    {
        foreach (var r in _running) r.TrySetResult();
    }

    private (ExternalCompareService Service, List<ProcessStartInfo> Runs) Service(string tool, string command)
    {
        var runs = new List<ProcessStartInfo>();
        var settings = new Settings(AppSettings.Default with { GitCompareTool = tool, GitCompareCommand = command });
        var service = new ExternalCompareService(settings, new SourceControlViewModelTests.FakeGit(), () => _project, null,
            psi =>
            {
                runs.Add(psi);
                var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _running.Add(end);
                return new StartedCompare(Environment.ProcessId, DateTime.UtcNow, end.Task);
            }, _temp)
        { HandOffTime = TimeSpan.Zero };
        return (service, runs);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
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

        EndPrograms();
        await Eventually(() => !File.Exists(left));
        Assert.True(File.Exists(working));
        service.Dispose();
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
        EndPrograms();
        await Eventually(() => args.All(a => !File.Exists(a)));
        service.Dispose();
    }

    [Fact]
    public async Task The_files_stay_while_the_program_runs_even_when_ThIDE_closes_first()
    {
        var program = Tool(_tools, "compare-tool");
        var (service, runs) = Service("custom", $"\"{program}\" {{left}} {{right}}");
        Assert.Null(await service.OpenAsync("a.th", "old", "one\n", "new", "two\n", new ExternalCompareSource("a.th", null, null, null, null)));
        var args = Assert.Single(runs).ArgumentList.ToList();
        var folder = Assert.Single(service.OpenFolders());

        service.Dispose();   // ThIDE closes
        Assert.All(args, a => Assert.True(File.Exists(a)));
        // The folder names the program, so a later start leaves it alone while that program runs.
        var owner = Therion.Vcs.CompareTempFiles.ReadOwner(folder);
        Assert.Equal(Environment.ProcessId, owner?.ProcessId);
        Assert.Equal(0, Therion.Vcs.CompareTempFiles.RemoveOld(TimeSpan.Zero, _temp, (_, _) => true));
        Assert.All(args, a => Assert.True(File.Exists(a)));

        EndPrograms();
        await Eventually(() => args.All(a => !File.Exists(a)));
    }

    [Fact]
    public async Task Each_comparison_has_its_own_files_that_go_when_its_own_program_ends()
    {
        var program = Tool(_tools, "compare-tool");
        var (service, runs) = Service("custom", $"\"{program}\" {{left}} {{right}}");
        Assert.Null(await service.OpenAsync("a.th", "old", "one\n", "new", "two\n", new ExternalCompareSource("a.th", null, null, null, null)));
        Assert.Null(await service.OpenAsync("b.th", "old", "three\n", "new", "four\n", new ExternalCompareSource("b.th", null, null, null, null)));
        var first = runs[0].ArgumentList.ToList();
        var second = runs[1].ArgumentList.ToList();
        Assert.Equal(2, service.OpenFolders().Count);

        _running[0].SetResult();
        await Eventually(() => first.All(a => !File.Exists(a)));
        Assert.All(second, a => Assert.True(File.Exists(a)));
        Assert.Single(service.OpenFolders());

        _running[1].SetResult();
        await Eventually(() => second.All(a => !File.Exists(a)));
        service.Dispose();
    }

    [Fact]
    public async Task A_program_that_ends_at_once_keeps_its_files_for_a_later_clean_up()
    {
        var program = Tool(_tools, "compare-tool");
        var (service, runs) = Service("custom", $"\"{program}\" {{left}} {{right}}");
        service.HandOffTime = TimeSpan.FromMinutes(5);   // it handed the files to a copy of itself already open
        Assert.Null(await service.OpenAsync("a.th", "old", "one\n", "new", "two\n", new ExternalCompareSource("a.th", null, null, null, null)));
        var args = Assert.Single(runs).ArgumentList.ToList();

        EndPrograms();
        await Eventually(() => service.OpenFolders().Count == 0);
        service.Dispose();
        Assert.All(args, a => Assert.True(File.Exists(a)));
        // Once old enough, and with its program gone, a later start removes it.
        Assert.Equal(1, Therion.Vcs.CompareTempFiles.RemoveOld(TimeSpan.Zero, _temp, (_, _) => false));
        Assert.All(args, a => Assert.False(File.Exists(a)));
    }

    [Fact]
    public async Task Nothing_is_left_behind_when_the_program_is_not_started()
    {
        var program = Tool(_tools, "compare-tool");
        var (service, _) = Service("custom", $"\"{program}\" {{left}}");
        Assert.NotNull(await service.OpenAsync("a.th", "old", "a\n", "new", "b\n", new ExternalCompareSource("a.th", null, null, null, null)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp));
        service.Dispose();
    }
}
