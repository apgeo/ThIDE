// A reveal by date in a real Blender with both of its options: time shared out per survey date,
// and a counter of months. The scene's threshold follows the plan's keys from date to date, and
// the counter writes the year and the month of the threshold at every frame. Opt-in like the
// other Blender tests (THIDE_BLENDER_SMOKE=1; THIDE_BLENDER_PATH picks the Blender).

using System.Text.Json;
using Therion.Blender.Plan;
using Therion.Blender.Player;
using Therion.Blender.Tests.SceneProbe;

namespace Therion.Blender.Tests.Player;

public partial class PlayerRevealBlenderTests
{
    /// <summary>What a track of linear keys gives at a frame, the way Blender keys them.</summary>
    private static double Along(IReadOnlyList<PlanNumberKey> keys, int frame)
    {
        double F(PlanNumberKey k) => 1 + Math.Round(k.T * Fps);
        if (frame <= F(keys[0])) return keys[0].Value;
        for (int i = 1; i < keys.Count; i++)
            if (frame <= F(keys[i]))
                return keys[i - 1].Value + (keys[i].Value - keys[i - 1].Value) * (frame - F(keys[i - 1])) / (F(keys[i]) - F(keys[i - 1]));
        return keys[^1].Value;
    }

    [BlenderFact]
    public async Task ARevealPerDate_WithACounterOfMonths_ShowsTheMonthTheThresholdHasGotTo_AtEveryFrame()
    {
        const int frames = 24;
        var spec = Clip(frames, new RevealSpec
        {
            By = RevealBy.Date, Start = 0.2, End = 2.0, Edge = 0.05, Glow = true,
            CounterUnit = RevealCounterUnit.Month, Pacing = RevealPacing.PerDate,
        }) with
        {
            Output = new OutputSpec { Kind = OutputKind.FrameSequence, Width = 320, Height = 180, BaseName = "clip" },
        };
        var assets = RevealFixtures.Prepare("reveal-months", RevealFixtures.MediumByExpedition(), spec);
        var full = PlayerRunner.PlanFor(assets, spec);
        var plan = ScenePlanBuilder.Draft(full, scale: 1.0) with { Output = full.Output };
        Assert.Empty(ScenePlanValidator.Validate(plan));
        var counter = Assert.Single(plan.Texts!.Items, i => i.Counter is not null);
        Assert.Equal(PlanCounterUnit.Month, counter.Counter!.Unit);
        var keys = Assert.Single(plan.Changes!).Reveal!;
        // Three survey dates, three stretches of equal time, and the end past the last date.
        Assert.Equal(4, keys.Count);
        var job = PlayerWriter.WriteJob(plan, PlayerRunner.NewCase("reveal-months"), Files(assets, plan));

        var (exitCode, log) = await PlayerRunner.RunAsync(job.ScriptPath, "--stage", "frames");
        Assert.True(exitCode == 0, $"exit code {exitCode}: {PlayerRunner.Reported(log, "error").FirstOrDefault()}\n  logs: {job.Folder}");
        var scene = await PlayerRunner.ProbeAsync(job.ScriptPath, new ProbeOptions { Frames = [.. Enumerable.Range(1, frames)] });

        string path = Path.Combine(job.Folder, "strips.json");
        (exitCode, log) = await BlenderTestProcess.RunAsync(
            SceneProbeRunner.Blender.Path,
            ["--python", job.ScriptPath, "--python", PlayerRunner.RevealStripsScript, "--", "--stage", "compose", "--keep-frames", "--strips", path,
             "--strip-frames", string.Join(",", Enumerable.Range(1, frames))],
            job.Folder, 600);
        await File.WriteAllTextAsync(Path.Combine(job.Folder, "strips.log"), log);
        Assert.True(exitCode == 0 && File.Exists(path),
            $"No strips were reported (exit code {exitCode}): {PlayerRunner.Reported(log, "error").FirstOrDefault() ?? BlenderTestProcess.ExceptionLine(log)}\n  logs: {job.Folder}");
        var strips = JsonSerializer.Deserialize<StripsReport>(await File.ReadAllTextAsync(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        double low = counter.Counter.Min!.Value, high = counter.Counter.Max!.Value;
        var months = new List<string>();
        foreach (int f in Enumerable.Range(1, frames))
        {
            // The threshold the plan's keys give is the scene's, and the month written is its month.
            double threshold = Along(keys, f);
            Near(threshold, scene.Frame(f).Thing(ScenePlanBuilder.ModelId).Reveal, $"the threshold at frame {f}", 1e-5);
            string expected = RevealMonthsAndPacingTests.YearAndMonth(Math.Clamp(threshold, low, high));
            var shown = Assert.Single(strips.Frames.Single(s => s.Frame == f).Texts, t => t.Name.StartsWith(RevealPlanner.CounterId + ".", StringComparison.Ordinal));
            Assert.True(shown.Text == expected, $"frame {f}: the counter says {shown.Text} when the threshold is {threshold:F4}");
            months.Add(shown.Text);
        }
        // From the month of the first survey to the month of the last, never back.
        Assert.Equal("1987-07", months[0]);
        Assert.Equal("2003-10", months[^1]);
        Assert.Equal(months.Order(StringComparer.Ordinal), months);
        // Every date has its stretch: the counter reaches the month of each survey.
        Assert.Contains("1994-03", months);
    }
}
