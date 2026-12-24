// `therion-cli blender`: the options of a reveal by date (--reveal-counter, --reveal-pacing), a
// tour's --branch-order and its table and notes in Romanian, and the warning that the script
// generator is deprecated. On invented caves; nothing here runs Blender.

using System.IO.Compression;
using Therion.Blender;
using Therion.Blender.Plan;
using Therion.Blender.Tests;
using Therion.Blender.Tests.SceneProbe;
using Therion.Cave3D.Parsing;
using Therion.Cli;

namespace Therion.Cli.Tests;

public class BlenderDefaultsBatchVerbTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-cli-batch-" + Guid.NewGuid().ToString("N"));

    public BlenderDefaultsBatchVerbTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        var so = new StringWriter();
        var se = new StringWriter();
        int code = await BlenderVerb.RunAsync(args, so, se);
        return (code, so.ToString(), se.ToString());
    }

    /// <summary>A cave of three legs, each surveyed on a day of its own, years apart, as a
    /// Survex .3d. Invented.</summary>
    private string Dated3d()
    {
        int Days(int year, int month, int day) => new DateOnly(year, month, day).DayNumber - new DateOnly(1900, 1, 1).DayNumber;
        var file = Survex3dFixtureBuilder.V8("Invented").V8Style(0x00)
            .V8SingleDate(Days(1987, 7, 2)).V8Move(0, 0, 0).V8Line(0, (0, "cave"), 10, 0, 0)
            .V8SingleDate(Days(1988, 2, 10)).V8Line(0, null, 20, 0, 0)
            .V8SingleDate(Days(2003, 1, 1)).V8Line(0, null, 30, 0, 0)
            .V8Label(0x02 | 0x04, 4, "in", 0, 0, 0)
            .V8Label(0x02, 2, "end", 30, 0, 0)
            .V8Stop();
        string path = Path.Combine(_dir, "dated.3d");
        File.WriteAllBytes(path, file.Build());
        return path;
    }

    private static ScenePlan Bundled(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        using var plan = new StreamReader(archive.GetEntry(Path.GetFileNameWithoutExtension(zip) + "/scene-plan.json")!.Open());
        return ScenePlanSerializer.Read(plan.ReadToEnd());
    }

    // ---- a reveal by date ----

    [Fact]
    public async Task RevealCounterMonth_AndRevealPacingPerDate_ReachThePlan()
    {
        string dated = Dated3d();
        string even = Path.Combine(_dir, "even.zip"), paced = Path.Combine(_dir, "paced.zip");

        var (code, _, stderr) = await Run("blender", dated, "--bundle", even, "--reveal", "date", "--reveal-seconds", "1-9");
        Assert.True(code == 0, stderr);
        var plain = Bundled(even);
        Assert.Equal(2, plain.Changes!.Single().Reveal!.Count);
        Assert.Equal(PlanCounterUnit.Number, plain.Texts!.Items.Single(i => i.Counter is not null).Counter!.Unit);

        (code, _, stderr) = await Run("blender", dated, "--bundle", paced, "--reveal", "date", "--reveal-seconds", "1-9",
            "--reveal-counter", "MONTH", "--reveal-pacing", "per-date");
        Assert.True(code == 0, stderr);
        var plan = Bundled(paced);
        // Three dates: three stretches of equal time, and the end past the last.
        var keys = plan.Changes!.Single().Reveal!;
        Assert.Equal(4, keys.Count);
        Assert.Equal(new[] { 1987, 1988, 2003 }, keys.Take(3).Select(k => (int)Math.Floor(k.Value)));
        Assert.Equal(keys[1].T - keys[0].T, keys[2].T - keys[1].T, 1);
        Assert.Equal(PlanCounterUnit.Month, plan.Texts!.Items.Single(i => i.Counter is not null).Counter!.Unit);
    }

    [Theory]
    [InlineData(new[] { "--reveal", "date", "--reveal-counter", "week" }, "--reveal-counter takes year or month, not 'week'")]
    [InlineData(new[] { "--reveal", "date", "--reveal-pacing", "fast" }, "--reveal-pacing takes even or per-date, not 'fast'")]
    [InlineData(new[] { "--reveal-counter" }, "--reveal-counter takes year or month.")]
    [InlineData(new[] { "--reveal", "distance", "--reveal-counter", "month" }, "--reveal-counter says what the counter of a reveal by date shows")]
    [InlineData(new[] { "--reveal", "order", "--reveal-pacing", "per-date" }, "--reveal-pacing shares out the time of a reveal by date")]
    [InlineData(new[] { "--reveal-pacing", "per-date" }, "go with a reveal (--reveal date|order|distance)")]
    public async Task TheRevealOptions_AreRefusedWhereTheyDoNotFit(string[] options, string error)
    {
        string lox = Path.Combine(_dir, "invented.lox");
        LoxWriter.WriteFile(InventedCave.Build(InventedCaveSize.Small), lox);
        var (code, _, stderr) = await Run(["blender", lox, "--bundle", Path.Combine(_dir, "x.zip"), .. options]);
        Assert.Equal(2, code);
        Assert.Contains(error, stderr);
    }

    // ---- a tour ----

    private async Task<(Storyboard Storyboard, string Err)> Toured(params string[] options)
    {
        string lox = Path.Combine(_dir, "tour.lox");
        LoxWriter.WriteFile(TourCave.Build(), lox);
        string file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + Storyboard.FileExtension);
        var (code, _, stderr) = await Run(["blender", lox, "--tour", "--write-storyboard", file, .. options]);
        Assert.True(code == 0, stderr);
        return (StoryboardSerializer.ReadFile(file), stderr);
    }

    [Fact]
    public async Task BranchOrder_DecidesWhichSidePassagesTheCountTakes()
    {
        var (byRank, _) = await Toured("--max-branches", "2");
        Assert.Equal(["B1", "B3"], byRank.Shots.Where(s => s.Name.StartsWith('B')).Select(s => s.Name));

        var (ordered, stderr) = await Toured("--max-branches", "2", "--branch-order", "B5, B4");
        Assert.Equal(["B4", "B5"], ordered.Shots.Where(s => s.Name.StartsWith('B')).Select(s => s.Name));
        Assert.DoesNotContain("names no side passage", stderr);

        var (_, unknown) = await Toured("--branch-order", "B5,B9");
        Assert.Contains("note: 'B9' (priority) names no side passage of this tour.", unknown);
    }

    [Fact]
    public async Task BranchOrder_IsRefusedEmpty_AndWithoutATour()
    {
        string lox = Path.Combine(_dir, "tour.lox");
        LoxWriter.WriteFile(TourCave.Build(), lox);
        var (code, _, stderr) = await Run("blender", lox, "--tour", "--branch-order", " , ");
        Assert.Equal(2, code);
        Assert.Contains("--branch-order takes branch ids", stderr);
        (code, _, stderr) = await Run("blender", lox, "--bundle", Path.Combine(_dir, "x.zip"), "--branch-order", "B1");
        Assert.Equal(2, code);
        Assert.Contains("--branch-order goes with a tour", stderr);
    }

    [Fact]
    public async Task ATourInRomanian_PrintsItsTableSummaryAndNotesInRomanian()
    {
        var (storyboard, stderr) = await Toured("--tour-language", "ro", "--tour-seconds", "40");
        string[] lines = stderr.Split('\n', StringSplitOptions.TrimEntries);
        Assert.StartsWith("Ramură", lines[0]);
        Assert.Contains(lines, l => l.StartsWith("un parcurs de ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("note: Parcursul rămâne în partea peșterii", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("note: The ", StringComparison.Ordinal));
        Assert.Equal("{cave}: parcurs", storyboard.Name);
    }

    // ---- the script generator ----

    [Fact]
    public async Task TheScriptGenerator_IsSaidToBeDeprecated_Once()
    {
        string lox = Path.Combine(_dir, "invented.lox");
        LoxWriter.WriteFile(InventedCave.Build(InventedCaveSize.Small), lox);
        var (code, _, stderr) = await Run("blender", lox, "--preset", "Orbit showcase", "--export", Path.Combine(_dir, "export"), "--builder", "generator");
        Assert.True(code == 0, stderr);
        Assert.Equal(1, stderr.ReplaceLineEndings("\n").Split('\n').Count(l => l == $"warning: {SceneBuilders.GeneratorDeprecation}"));
        Assert.Contains("only into the player", SceneBuilders.GeneratorDeprecation);
        Assert.DoesNotContain("removed", SceneBuilders.GeneratorDeprecation);

        // The player is not.
        (code, _, stderr) = await Run("blender", lox, "--preset", "Orbit showcase", "--export", Path.Combine(_dir, "player"), "--builder", "player");
        Assert.True(code == 0, stderr);
        Assert.DoesNotContain("deprecated", stderr);
    }
}
