// "Build the project as it was", over a throw-away repository with invented surveys: the copy, the
// comparison with today, the outputs beside today's, what is refused or asked, and that today's files
// stay as they are. Therion is a stand-in that writes what the applied configuration names; the last
// tests run the real one where it is installed.

using System.Collections.Immutable;
using System.Text;
using Therion.Build;
using Therion.Build.Isolation;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    private string PastRoot => Path.Combine(_dir, "past-builds");

    private static string PastCave(params string[] shots) =>
        "survey cave -title \"Invented Cave\"\n  centreline\n    units length meters\n    data normal from to length compass clino\n"
        + string.Concat(shots.Select(s => "    " + s + "\n")) + "    fix 1 0 0 0\n  endcentreline\nendsurvey\n";

    /// <summary>Stands in for Therion: writes a file for every output of the configuration, and a log.</summary>
    private sealed class StandInTherion(double length = 10) : ITherionCompiler
    {
        public readonly List<string> Entries = [];
        public Func<CancellationToken, Task>? During;
        public int ExitCode;
        public bool NotInstalled;

        public async ValueTask<CompileResult> CompileAsync(string entryPointPath, IProgress<CompilerOutputLine>? progress = null, CancellationToken cancellationToken = default)
        {
            Entries.Add(entryPointPath);
            if (NotInstalled)
                return new CompileResult(-1, [Diagnostic.Create("TH_BUILD_001", DiagnosticSeverity.Error, "not found", SourceSpan.None)], []);
            progress?.Report(new CompilerOutputLine("therion 6.4.1 (2026-01-01)", DiagnosticSeverity.Info, null));
            if (During is { } d) await d(cancellationToken);
            var folder = Path.GetDirectoryName(entryPointPath)!;
            foreach (var line in File.ReadAllLines(entryPointPath))
            {
                var args = TherionCommandLines.SplitArguments(line);
                if (args.Count > 0 && args[0] == "export")
                    for (int i = 0; i + 1 < args.Count; i++)
                        if (args[i] == "-o") File.WriteAllText(Path.Combine(folder, args[i + 1]), "old map");
            }
            var log = Path.Combine(folder, "therion.log");
            File.WriteAllText(log, Log(entryPointPath, length));
            return new CompileResult(ExitCode, [], []) { LogPath = log };
        }

        public static string Log(string entry, double length) =>
            $"therion 6.4.1 (2026-01-01)\nconfiguration file: {entry}\n####################### cavern log file ########################\n" +
            $" 1> Survey contains 3 survey stations, joined by 2 legs.\n 2> Total length of survey legs =   {length:0.00}m ( {length:0.00}m adjusted)\n" +
            "#################### end of cavern log file ####################\ncompilation time: 1 sec\n";
    }

    private sealed class PastAnswers : IPastBuildDialogs
    {
        public readonly List<string> Asked = [];
        public Func<IReadOnlyList<PastVersionChoice>, PastVersionChoice?> Version = v => v[0];
        public Func<IReadOnlyList<string>, string?, string?> Configuration = (_, preferred) => preferred;
        public PastCommandsAnswer Commands = PastCommandsAnswer.BuildWithout;
        public Task<PastVersionChoice?> PickVersionAsync(IReadOnlyList<PastVersionChoice> versions)
        {
            Asked.Add("versions:" + string.Join(",", versions.Select(v => v.Label)));
            return Task.FromResult(Version(versions));
        }
        public Task<string?> PickConfigurationAsync(string version, IReadOnlyList<string> configurations, string? preferred)
        {
            Asked.Add("configurations:" + string.Join(",", configurations) + "|" + preferred);
            return Task.FromResult(Configuration(configurations, preferred));
        }
        public Task<PastCommandsAnswer> AskCommandsAsync(string version, IReadOnlyList<ProjectCommand> commands)
        {
            Asked.Add("commands:" + string.Join(",", commands.Select(c => c.Text)));
            return Task.FromResult(Commands);
        }
    }

    private (PastBuildViewModel Vm, PastAnswers Answers) Past(IGitService git, ITherionCompiler therion, string? active,
        Func<string, string, Task<bool>>? trust = null, Func<string, bool>? isTrusted = null)
    {
        var survey = new GitSurveyService(git, _settings, () => active, () => null, null);
        var answers = new PastAnswers();
        return (new PastBuildViewModel(new PastBuildService(survey.ContextAsync, _settings, () => active, therion, PastRoot), answers, trust, isTrusted: isTrusted), answers);
    }

    private static Dictionary<string, string> FilesOf(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar))
            .ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f).Ticks + "|" + Convert.ToHexString(File.ReadAllBytes(f)));

    private string[] Copies() => Directory.Exists(PastRoot) ? Directory.GetDirectories(PastRoot) : [];

    private static async Task GoneAsync(Func<bool> gone)
    {
        for (int i = 0; i < 200 && !gone(); i++) await Task.Delay(25);
        Assert.True(gone());
    }

    [GitFactHere]
    public async Task An_old_version_is_built_apart_and_compared_with_today()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        var today = Path.Combine(_dir, "maps", "cave.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(today)!);
        Write(root, "cave.th", PastCave("1 2 10 0 0"));
        Write(root, "thconfig", $"source cave.th\nexport model -o cave.lox\nexport map -o \"{today.Replace('\\', '/')}\"\n");
        Commit(root, "First trip");
        Git(root, "tag", "v1");
        Write(root, "cave.th", PastCave("1 2 10 0 0", "2 3 5.5 90 0", "3 - 2 0 0"));
        Commit(root, "Second trip");
        await git.RefreshAsync();
        // Today's outputs: a model from before the second trip, a map from after it, and a log.
        File.WriteAllText(today, "today's map");
        File.WriteAllText(Path.Combine(root, "cave.lox"), "today's model");
        var entry = Path.Combine(root, "thconfig");
        File.WriteAllText(Path.Combine(root, "therion.log"), StandInTherion.Log(entry, 15.5));
        var written = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(root, "cave.th"), written);
        File.SetLastWriteTimeUtc(entry, written);
        File.SetLastWriteTimeUtc(Path.Combine(root, "cave.lox"), written.AddDays(-1));
        File.SetLastWriteTimeUtc(today, written.AddDays(1));
        File.SetLastWriteTimeUtc(Path.Combine(root, "therion.log"), written.AddDays(1));
        var before = FilesOf(root);
        var mapBefore = FilesOf(Path.GetDirectoryName(today)!);

        var therion = new StandInTherion();
        var (vm, answers) = Past(git, therion, entry);
        var shown = 0;
        vm.ShowRequested += (_, _) => shown++;
        await vm.StartAsync("refs/tags/v1", "v1");

        Assert.Equal(1, shown);
        Assert.False(vm.IsProblem, vm.Message);
        Assert.Empty(answers.Asked);   // one thconfig, no commands: nothing to ask
        Assert.Equal(string.Format(Tr.Get("Past_DoneFmt"), "6.4.1"), vm.Message);
        PastTotalItem Row(string key) => vm.Totals.Single(t => t.Name == Tr.Get(key));
        static string M(double m) => string.Format(Tr.Get("Past_MetresFmt"), m.ToString("0.0", Tr.Culture));
        Assert.Equal((M(10), M(15.5), "+" + M(5.5)), (Row("Past_Total_Length").Then, Row("Past_Total_Length").Today, Row("Past_Total_Length").Difference));
        Assert.Equal((M(10), M(15.5)), (Row("Past_Total_LengthTherion").Then, Row("Past_Total_LengthTherion").Today));
        Assert.Equal(("1", "2", "+1"), (Row("Past_Total_Shots").Then, Row("Past_Total_Shots").Today, Row("Past_Total_Shots").Difference));
        Assert.Equal("cave", Assert.Single(vm.Surveys).Survey);

        Assert.Equal(2, vm.Outputs.Count);
        var model = vm.Outputs.Single(o => o.Name == "cave.lox");
        Assert.Equal(Path.Combine(root, "cave.lox"), model.Output.TodayPath);
        Assert.Equal(Tr.Get("Past_Output_TodayOld"), model.TodayText);
        var map = vm.Outputs.Single(o => o != model);
        Assert.Equal(today, map.Output.TodayPath);
        Assert.Equal(Tr.Get("Past_Output_Today"), map.TodayText);
        Assert.StartsWith(PastRoot, map.Output.Path);
        Assert.Equal("old map", File.ReadAllText(map.Output.Path));
        Assert.Contains("therion 6.4.1 (2026-01-01)", vm.Log);
        string? opened = null;
        vm.OpenRequested += (_, p) => opened = p;
        vm.OpenThenCommand.Execute(map);
        Assert.Equal(map.Output.Path, opened);
        vm.OpenTodayCommand.Execute(map);
        Assert.Equal(today, opened);

        // Nothing of today's changed, and the copy goes when it is not needed.
        Assert.Equal(before, FilesOf(root));
        Assert.Equal(mapBefore, FilesOf(Path.GetDirectoryName(today)!));
        Assert.StartsWith(Assert.Single(Copies()), Assert.Single(therion.Entries));
        Assert.True(vm.CanRemove);
        vm.RemoveCommand.Execute(null);
        await GoneAsync(() => Copies().Length == 0);
        Assert.False(vm.HasTotals);
    }

    [GitFactHere]
    public async Task The_configuration_is_asked_for_with_the_active_one_preselected_in_a_project_in_a_subfolder()
    {
        var (root, git) = await RepoAsync();
        git.Dispose();
        Write(root, "caves/one/one.thconfig", "source one.th\nsource ../../common/shared.th\n");
        Write(root, "caves/one/two.thconfig", "source one.th\n");
        Write(root, "caves/one/one.th", PastCave("1 2 10 0 0"));
        Write(root, "common/shared.th", PastCave("1 2 3 0 0").Replace("survey cave", "survey shared"));
        Write(root, "other/thconfig", "source nothing.th\n");
        Commit(root, "Start");
        var project = Path.Combine(root, "caves", "one");
        _trust.AllowGit(project);
        using var inFolder = new GitService(_trust, new GitTool());
        inFolder.SetRoot(project);
        await inFolder.RefreshAsync(refreshIndex: true);

        var (vm, answers) = Past(inFolder, new StandInTherion(), Path.Combine(project, "two.thconfig"));
        answers.Configuration = (all, _) => all[0];
        await vm.StartAsync("HEAD", "now");

        Assert.Equal(["configurations:caves/one/one.thconfig,caves/one/two.thconfig|caves/one/two.thconfig"], answers.Asked);
        Assert.False(vm.IsProblem, vm.Message);
        Assert.Empty(vm.Missing);   // the file beside the project is there
        Assert.True(vm.HasNoSurveyChanges);
        Assert.Equal("2", vm.Totals.Single(t => t.Name == Tr.Get("Past_Total_Surveys")).Then);
        vm.Dispose();
        Assert.Empty(Copies());
    }

    [GitFactHere]
    public async Task Commands_todays_trusted_project_runs_too_are_not_asked_about()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "cave.th", PastCave("1 2 10 0 0"));
        Write(root, "thconfig", "source cave.th\nsystem \"sh after.sh cave.lox\"\nexport model -o cave.lox\n");
        Write(root, "after.sh", "echo one\n");
        Commit(root, "Start");
        Write(root, "cave.lox", "today's model, not committed");
        await git.RefreshAsync();

        string? compiled = null;
        var therion = new StandInTherion();
        therion.During = _ => { compiled = File.ReadAllText(therion.Entries[^1]); return Task.CompletedTask; };
        var trusted = true;
        var (vm, answers) = Past(git, therion, Path.Combine(root, "thconfig"), isTrusted: _ => trusted);

        await vm.StartAsync("HEAD", "then");
        Assert.Empty(answers.Asked);
        Assert.Contains("system", compiled);
        Assert.Contains(vm.Notes, n => n.Text == string.Format(Tr.Get("Past_Note_CommandsAsTodayFmt"), 1));

        // Not trusted; another script behind the same line; another line; another line in therion.ini.
        async Task AskedAsync()
        {
            answers.Asked.Clear();
            await vm.StartAsync("HEAD", "then");
            Assert.Single(answers.Asked);
            Assert.DoesNotContain("system", compiled);
        }
        trusted = false;
        await AskedAsync();
        trusted = true;
        Write(root, "after.sh", "echo two\n");
        await AskedAsync();
        // The same script as another computer's git writes it is no change.
        Write(root, "after.sh", "echo one\r\n");
        answers.Asked.Clear();
        await vm.StartAsync("HEAD", "then");
        Assert.Empty(answers.Asked);
        Write(root, "after.sh", "echo one\n");
        Write(root, "thconfig", "source cave.th\nsystem \"sh after.sh\"\nexport model -o cave.lox\n");
        await AskedAsync();
        Write(root, "thconfig", "source cave.th\nsystem \"sh after.sh cave.lox\"\nexport model -o cave.lox\n");
        Write(root, "therion.ini", "pdftex-path \"old-tex\"\n");
        Git(root, "add", "-A");
        Commit(root, "Ini");
        File.Delete(Path.Combine(root, "therion.ini"));
        await git.RefreshAsync();
        await AskedAsync();
        vm.Dispose();

    }

    [GitFactHere]
    public async Task Commands_of_an_old_version_are_asked_about_even_in_a_trusted_project()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        _trust.Trust(root);
        Write(root, "cave.th", PastCave("1 2 10 0 0"));
        Write(root, "thconfig", "source cave.th\nsystem \"touch ran\"\nexport model -o cave.lox\n");
        Commit(root, "Start");
        await git.RefreshAsync();

        string? compiled = null;
        var therion = new StandInTherion();
        therion.During = _ => { compiled = File.ReadAllText(therion.Entries[^1]); return Task.CompletedTask; };
        var trustAsked = 0;
        // Today's project runs another command.
        Write(root, "thconfig", "source cave.th\nsystem \"touch other\"\nexport model -o cave.lox\n");
        var (vm, answers) = Past(git, therion, Path.Combine(root, "thconfig"), (_, _) => { trustAsked++; return Task.FromResult(false); }, _ => true);
        await vm.StartAsync("HEAD", "now");
        Assert.Equal(["commands:touch ran"], answers.Asked);
        Assert.DoesNotContain("system", compiled);
        Assert.Contains(vm.Notes, n => n.Text == string.Format(Tr.Get("Past_Note_CommandsLeftOutFmt"), 1));
        Assert.Equal(0, trustAsked);

        // Running them goes through the trust question as well: refused, they stay out.
        answers.Commands = PastCommandsAnswer.Run;
        await vm.StartAsync("HEAD", "now");
        Assert.Equal(1, trustAsked);
        Assert.DoesNotContain("system", compiled);

        answers.Commands = PastCommandsAnswer.Cancel;
        therion.Entries.Clear();
        await vm.StartAsync("HEAD", "now");
        Assert.Empty(therion.Entries);
        Assert.Equal(Tr.Get("Past_Cancelled"), vm.Message);
        await GoneAsync(() => Copies().Length == 0);

        var (trusted, runs) = Past(git, therion, Path.Combine(root, "thconfig"), (_, _) => Task.FromResult(true));
        runs.Commands = PastCommandsAnswer.Run;
        await trusted.StartAsync("HEAD", "now");
        Assert.Contains("system \"touch ran\"", compiled);
        trusted.Dispose();
    }

    [GitFactHere]
    public async Task Missing_survey_files_are_named_and_Therion_is_not_started()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, ".gitignore", "raw.th\n");
        Write(root, "raw.th", PastCave("1 2 4 0 0").Replace("survey cave", "survey raw"));
        Write(root, "cave.th", PastCave("1 2 10 0 0"));
        Write(root, "thconfig", "source cave.th\nsource raw.th\n");
        Commit(root, "Start");
        await git.RefreshAsync();

        var therion = new StandInTherion();
        var (vm, _) = Past(git, therion, Path.Combine(root, "thconfig"));
        await vm.StartAsync("HEAD", "now");

        Assert.Empty(therion.Entries);
        Assert.True(vm.IsProblem);
        Assert.Equal(Tr.Get("Past_NotStarted"), vm.Message);
        var missing = Assert.Single(vm.Missing).Text;
        Assert.Contains("raw.th", missing);
        Assert.Contains(Tr.Get("Past_MissingButToday"), missing);
        Assert.True(vm.HasTotals);   // what is there is still counted
        Assert.True(vm.CanBuildAnyway);
        await vm.BuildAnywayCommand.ExecuteAsync(null);
        Assert.Single(therion.Entries);
        Assert.False(vm.CanBuildAnyway);
        vm.Dispose();
    }

    [GitFactHere]
    public async Task A_build_can_be_cancelled_or_fail_and_a_closed_project_takes_its_result_away()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "cave.th", PastCave("1 2 10 0 0"));
        Write(root, "thconfig", "source cave.th\n");
        Commit(root, "Start");
        await git.RefreshAsync();
        var therion = new StandInTherion();
        var (vm, _) = Past(git, therion, Path.Combine(root, "thconfig"));

        var started = new TaskCompletionSource();
        therion.During = ct => { started.SetResult(); return Task.Delay(Timeout.Infinite, ct); };
        var run = vm.StartAsync("HEAD", "now");
        await started.Task;
        Assert.True(vm.IsBusy);
        vm.CancelCommand.Execute(null);
        await run;
        Assert.Equal(Tr.Get("Past_Cancelled"), vm.Message);
        Assert.False(vm.IsBusy);
        Assert.True(vm.HasTotals);

        started = new TaskCompletionSource();
        run = vm.StartAsync("HEAD", "now");
        await started.Task;
        vm.OnProjectChanged();
        await run;
        Assert.False(vm.HasTotals);
        await GoneAsync(() => Copies().Length == 0);

        therion.During = null;
        therion.ExitCode = 1;
        await vm.StartAsync("HEAD", "now");
        Assert.Equal(string.Format(Tr.Get("Past_TherionFailedFmt"), 1), vm.Message);
        therion.NotInstalled = true;
        await vm.StartAsync("HEAD", "now");
        Assert.Equal(Tr.Get("Past_NoTherion"), vm.Message);
        await vm.StartAsync("no-such-tag", "no-such-tag");
        Assert.Equal(string.Format(Tr.Get("Past_NoSuchVersionFmt"), "no-such-tag"), vm.Message);
        Assert.True(vm.IsProblem);
        vm.Dispose();
    }

    [GitFactHere]
    public async Task The_version_is_chosen_from_tags_and_commits_and_can_come_from_History_or_the_tag_list()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "notes.txt", "x\n");
        Commit(root, "No thconfig yet");
        Git(root, "tag", "v0");
        await git.RefreshAsync();
        var (vm, answers) = Past(git, new StandInTherion(), null);
        await vm.PickCommand.ExecuteAsync(null);
        Assert.Equal(["versions:v0,No thconfig yet"], answers.Asked);
        Assert.Equal(Tr.Get("Past_NoConfiguration"), vm.Message);

        var history = new HistoryViewModel(git, null, _ => { });
        PastVersionChoice? asked = null;
        history.PastBuildRequested += (_, v) => asked = v;
        await history.ShowRepositoryAsync();
        history.BuildAsItWasCommand.Execute(null);
        Assert.Null(asked);
        history.SelectedCommit = history.Commits[0];
        history.BuildAsItWasCommand.Execute(null);
        Assert.Equal(history.Commits[0].Oid, asked?.Revision);

        var sync = Service(git);
        sync.PastBuildRequested += (_, v) => asked = v;
        _dialogs.Tag = tags => new TagChoice(TagAction.BuildAsItWas, tags[0]);
        await sync.ShowTagsAsync();
        Assert.Equal(("refs/tags/v0", "v0"), (asked?.Revision, asked?.Label));
        Assert.False(sync.IsBusy);
    }

    [Fact]
    public void Only_folders_no_ThIDE_uses_are_cleaned_up()
    {
        var used = PastBuildFolder.Create(PastRoot);
        Directory.CreateDirectory(used.Copy);
        var left = Path.Combine(PastRoot, "left");
        Directory.CreateDirectory(Path.Combine(left, "copy"));
        File.WriteAllText(Path.Combine(left, ".lock"), "");
        var justMade = Directory.CreateDirectory(Path.Combine(PastRoot, "just-made")).FullName;

        Assert.Equal(1, PastBuildFolder.RemoveLeftovers(PastRoot));
        Assert.False(Directory.Exists(left));
        Assert.True(Directory.Exists(used.Copy));
        Assert.True(Directory.Exists(justMade));
        used.Dispose();
        Assert.False(Directory.Exists(used.Copy));
    }

    // ---- with the real Therion ------------------------------------------------------------------

    /// <summary>The installed Therion, or the one THIDE_TEST_THERION names (a script that runs another release, say).</summary>
    private static ExternalToolLocator RealTherion() =>
        new(null, id => id == ExternalToolLocator.Therion ? Environment.GetEnvironmentVariable("THIDE_TEST_THERION") : null);

    private static bool CavernOnPath => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Any(d => d.Length > 0 && File.Exists(Path.Combine(d, OperatingSystem.IsWindows() ? "cavern.exe" : "cavern")));

    public sealed class RealTherionFactAttribute : FactAttribute
    {
        public RealTherionFactAttribute()
        {
            if (GitBin.Executable is null || RealTherion().FindAsync(ExternalToolLocator.Therion).AsTask().GetAwaiter().GetResult() is null)
                Skip = "git or Therion is not installed on this machine.";
        }
    }

    [RealTherionFact]
    public async Task The_real_Therion_builds_an_old_version_beside_todays_and_leaves_today_alone()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        var maps = Path.Combine(_dir, "maps");
        Directory.CreateDirectory(maps);
        Write(root, "cave/thconfig", $"source cave.th\ninput ../shared/exports.thconfig\nexport model -fmt survex -o \"{maps.Replace('\\', '/')}/cave.3d\"\nexport model -o ../../model.lox\nsystem \"touch {maps.Replace('\\', '/')}/ran\"\n");
        Write(root, "cave/therion.ini", $"tmp-remove \"touch {maps.Replace('\\', '/')}/ran-by-ini\"\n");
        Write(root, "shared/exports.thconfig", "export survey-list -o surveys.html\n");
        Write(root, "cave/cave.th", PastCave("1 2 10 0 0", "2 3 7.5 90 0"));
        Commit(root, "First trip");
        Git(root, "tag", "v1");
        Write(root, "cave/cave.th", PastCave("1 2 10 0 0", "2 3 7.5 90 0", "3 4 12.25 180 -5"));
        Commit(root, "Second trip");
        await git.RefreshAsync();
        File.WriteAllText(Path.Combine(maps, "cave.3d"), "today's model");
        var before = FilesOf(root);
        var mapsBefore = FilesOf(maps);

        var (vm, answers) = Past(git, new TherionCompiler(RealTherion()), Path.Combine(root, "cave", "thconfig"));
        await vm.StartAsync("refs/tags/v1", "v1");

        Assert.False(vm.IsProblem, vm.Message + "\n" + string.Join("\n", vm.Log));
        Assert.Equal(2, answers.Asked[^1]["commands:".Length..].Split(',').Length);
        var length = string.Format(Tr.Get("Past_MetresFmt"), 17.5.ToString("0.0", Tr.Culture));
        Assert.Equal(length, vm.Totals.Single(t => t.Name == Tr.Get("Past_Total_Length")).Then);
        // Therion has the length from Survex's cavern: without Survex its log names none, and the row is left out.
        var byTherion = vm.Totals.SingleOrDefault(t => t.Name == Tr.Get("Past_Total_LengthTherion"));
        if (CavernOnPath || byTherion is not null) Assert.Equal(length, byTherion?.Then);
        Assert.Equal(3, vm.Outputs.Count);
        Assert.All(vm.Outputs, o => Assert.True(new FileInfo(o.Output.Path).Length > 0));
        Assert.Equal(before, FilesOf(root));
        Assert.Equal(mapsBefore, FilesOf(maps));
        Assert.False(File.Exists(Path.Combine(_dir, "model.lox")));
        vm.Dispose();
        Assert.Empty(Copies());
    }
}
