// The two options of a reveal by date, without Blender: a counter of months (the year and the
// month, 2019-03) in place of the year, and time shared out per survey date in place of running
// the years evenly. How a spec says them, how the plan has them, what the schema and the
// validator hold them to, and the player's own reading of a decimal year as a month.

using System.Text;
using System.Text.Json;
using Therion.Blender.Emit;
using Therion.Blender.Plan;
using Therion.Blender.Player;
using Therion.Blender.Tests.SceneProbe;
using Therion.Cave3D;
using Therion.CaveGeometry;

namespace Therion.Blender.Tests.Player;

public class RevealMonthsAndPacingTests
{
    private static SceneSpec Orbit(RevealSpec? reveal) => PlanFixtures.Preset("Orbit showcase") with
    {
        Labels = PlanFixtures.Preset("Orbit showcase").Labels with { Overlays = new OverlaySpec() },
        Reveal = reveal,
    };

    private static (ScenePlan Plan, SceneMeta Meta) Planned(SceneSpec spec, CaveModel? model = null)
    {
        var geometry = GeometryStage.Build(model ?? RevealFixtures.MediumByExpedition(), RevealPlanner.GeometryFor(spec));
        var meta = SceneMeta.Build(geometry);
        return (ScenePlanBuilder.FromSpec(PlanFixtures.WithPaths(spec), CameraFraming.FromGeometry(geometry), meta), meta);
    }

    private static readonly RevealSpec ByDate = new() { By = RevealBy.Date, Start = 1, End = 9 };

    private static double Year(DateOnly day) => Math.Round(RevealField.DecimalYear(day), 6);

    // ---- the defaults ----

    [Fact]
    public void ByDefault_TheYearsRunEvenly_AndTheCounterCountsYears_AsBefore()
    {
        var (plan, meta) = Planned(Orbit(ByDate));

        // The dates are there for whoever wants them; the plan does not use them.
        Assert.Equal(
            [Year(RevealFixtures.UpperDay), Year(RevealFixtures.PitchDay), Year(RevealFixtures.LowerDay)],
            meta.Reveal!.Dates);
        var change = Assert.Single(plan.Changes!);
        Assert.Equal(2, change.Reveal!.Count);
        var counter = Assert.Single(plan.Texts!.Items).Counter!;
        Assert.Equal((PlanCounterUnit.Number, 1987.0, 2003.0), (counter.Unit, counter.Min, counter.Max));
        string json = ScenePlanSerializer.Write(plan);
        Assert.DoesNotContain("\"unit\"", json, StringComparison.Ordinal);

        // A spec that says neither is written as before: the same JSON, the same hash.
        string spec = SceneSpecSerializer.Write(Orbit(ByDate));
        Assert.DoesNotContain("counterUnit", spec, StringComparison.Ordinal);
        Assert.DoesNotContain("pacing", spec, StringComparison.Ordinal);
        Assert.Equal(SceneSpecSerializer.ComputeHash(Orbit(ByDate)),
            SceneSpecSerializer.ComputeHash(Orbit(ByDate with { CounterUnit = RevealCounterUnit.Year, Pacing = RevealPacing.Even })));
        Assert.NotEqual(SceneSpecSerializer.ComputeHash(Orbit(ByDate)), SceneSpecSerializer.ComputeHash(Orbit(ByDate with { Pacing = RevealPacing.PerDate })));

        // Other reveals keep no dates.
        Assert.Null(Planned(Orbit(new RevealSpec { By = RevealBy.Distance }), InventedCave.Build(InventedCaveSize.Small)).Meta.Reveal!.Dates);
    }

    // ---- months ----

    [Fact]
    public void ACounterOfMonths_ReadsTheThresholdAsADecimalYear_FromTheFirstDayToTheLast()
    {
        var spec = Orbit(ByDate with { CounterUnit = RevealCounterUnit.Month });
        var (plan, meta) = Planned(spec);

        var counter = Assert.Single(plan.Texts!.Items).Counter!;
        // The limits are the days themselves, not the years they fall in.
        Assert.Equal((PlanCounterUnit.Month, 0, Math.Round(meta.Reveal!.Min, 6), Math.Round(meta.Reveal.Max, 6)), (counter.Unit, counter.Decimals, counter.Min, counter.Max));
        Assert.Equal(Year(RevealFixtures.UpperDay), counter.Min);
        Assert.Empty(ScenePlanValidator.Validate(plan));

        string json = ScenePlanSerializer.Write(plan);
        Assert.Contains("\"counter\": { \"target\": { \"id\": \"" + ScenePlanBuilder.ModelId + "\" }, \"unit\": \"month\", ", json, StringComparison.Ordinal);
        Assert.Empty(JsonSchemaSubset.Validate(ScenePlanSchema.Text, json));
        var read = ScenePlanSerializer.Read(json);
        Assert.Equal(PlanCounterUnit.Month, read.Texts!.Items.Single().Counter!.Unit);
        Assert.Equal(json, ScenePlanSerializer.Write(read));

        // The spec says it, and reads it back.
        string written = SceneSpecSerializer.Write(spec);
        Assert.Contains("\"counterUnit\": \"Month\"", written, StringComparison.Ordinal);
        Assert.Equal(RevealCounterUnit.Month, SceneSpecSerializer.Read(written).Reveal!.CounterUnit);
    }

    [Fact]
    public void ACounterOfMonths_GoesWithARevealByDate_AndHasNoDecimals()
    {
        static IEnumerable<string> Bad(RevealSpec reveal) => SceneSpecValidator.Validate(PlanFixtures.WithPaths(Orbit(reveal))).Select(e => e.Path);

        Assert.Empty(Bad(ByDate with { CounterUnit = RevealCounterUnit.Month }));
        Assert.Equal(["reveal.counterUnit"], Bad(new RevealSpec { By = RevealBy.Distance, CounterFormat = "{} m", CounterUnit = RevealCounterUnit.Month }));
        Assert.Equal(["reveal.counterDecimals"], Bad(ByDate with { CounterUnit = RevealCounterUnit.Month, CounterDecimals = 1 }));
        Assert.Equal(["reveal.counterUnit"], Bad(ByDate with { CounterUnit = (RevealCounterUnit)7 }));

        // In a plan: a counter of months has no decimals, and a unit is one of two words.
        var plan = Planned(Orbit(ByDate with { CounterUnit = RevealCounterUnit.Month })).Plan;
        ScenePlan With(Func<PlanCounter, PlanCounter> change)
            => plan with { Texts = plan.Texts! with { Items = [plan.Texts.Items[0] with { Counter = change(plan.Texts.Items[0].Counter!) }] } };
        Assert.Equal(["texts.items[0].counter.decimals"], ScenePlanValidator.Validate(With(c => c with { Decimals = 2 })).Select(e => e.Path));
        Assert.Equal(["texts.items[0].counter.unit"], ScenePlanValidator.Validate(With(c => c with { Unit = (PlanCounterUnit)5 })).Select(e => e.Path));
        string bad = ScenePlanSerializer.Write(plan).Replace("\"unit\": \"month\"", "\"unit\": \"week\"", StringComparison.Ordinal);
        Assert.NotEmpty(JsonSchemaSubset.Validate(ScenePlanSchema.Text, bad));

        // The library's own counter refuses decimals with months.
        Assert.Throws<ArgumentException>(() => RevealPlanner.Counter(new PlanChangeTarget { Id = "m" }, 1990, 2000, decimals: 1, unit: PlanCounterUnit.Month));
    }

    /// <summary>What the player writes for a decimal year in a counter of months, worked out the
    /// way <c>texts.year_and_month</c> does.</summary>
    internal static string YearAndMonth(double value)
    {
        int year = (int)Math.Floor(value);
        int days = DateTime.IsLeapYear(Math.Clamp(year, 1, 9999)) ? 366 : 365;
        int day = (int)Math.Floor((value - year) * days + 1e-3);
        if (day >= days) (year, day) = (year + 1, 0);
        return new DateOnly(year, 1, 1).AddDays(day).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void ThePlayer_ShowsADecimalYear_AsTheYearAndTheMonthOfItsDay()
    {
        string? python = PlayerWriterTests.FindPython();
        if (python is null) return;   // documented no-op without a Python, as for the other player checks
        string dir = Path.Combine(Path.GetTempPath(), $"thide-player-months-{Guid.NewGuid():N}");
        try
        {
            foreach (var file in PlayerFiles.JobFiles)
            {
                string path = Path.Combine(dir, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, file.Text, new UTF8Encoding(false));
            }
            // Every first and last day of a month over a leap year and the years round it, a day
            // that is one but for the rounding of six decimals, and the last moment of a year.
            var days = new List<DateOnly>();
            for (var day = new DateOnly(1999, 12, 1); day <= new DateOnly(2001, 1, 31); day = day.AddDays(1))
                if (day.Day == 1 || day.AddDays(1).Day == 1) days.Add(day);
            var values = days.Select(d => RevealField.DecimalYear(d)).Concat(days.Select(Year))
                .Concat([2019.9999995, 2020.0 - 1e-9, 1987.5, RevealField.DecimalYear(new DateOnly(2000, 2, 29)) - 1e-7]).ToList();
            string script = Path.Combine(dir, "months.py");
            File.WriteAllText(script, $$"""
                import json, sys, types
                sys.dont_write_bytecode = True
                sys.path.insert(0, {{JsonSerializer.Serialize(dir)}})
                for name in ("bpy", "bmesh", "mathutils"):
                    sys.modules[name] = types.ModuleType(name)
                from thide_player.modules import texts
                print(json.dumps([texts.year_and_month(v) for v in {{JsonSerializer.Serialize(values)}}]))
                """.Replace("                ", ""), new UTF8Encoding(false));
            var (exitCode, output) = PlayerWriterTests.Run(python, [script]);
            Assert.True(exitCode == 0, output);
            var shown = JsonSerializer.Deserialize<List<string>>(output.Trim().Split('\n')[^1])!;
            Assert.Equal(values.Select(YearAndMonth), shown);
            // Spot checks by hand: a day is its own month, even rounded; a leap day is February's.
            Assert.Equal("2000-02", shown[values.IndexOf(RevealField.DecimalYear(new DateOnly(2000, 2, 29)) - 1e-7)]);
            Assert.Equal("2020-01", shown[values.IndexOf(2019.9999995)]);
            Assert.Equal("1987-07", shown[values.IndexOf(1987.5)]);
            Assert.All(days.Select((d, i) => (d, shown[i], shown[days.Count + i])),
                t => Assert.Equal((t.d.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), t.Item2), (t.Item3, t.Item3)));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    // ---- time per date ----

    [Fact]
    public void TimePerDate_GivesEveryDateAsLong_HoweverFarItIsFromTheOneBefore()
    {
        var spec = Orbit(ByDate with { Pacing = RevealPacing.PerDate });
        var (plan, _) = Planned(spec);
        var even = Assert.Single(Planned(Orbit(ByDate)).Plan.Changes!);

        var change = Assert.Single(plan.Changes!);
        var keys = change.Reveal!;
        // Three dates, three equal stretches of the 8 s: 1987, 1994 and 2003 each start one, and
        // the last runs past 2003 as the even reveal does. The front is the even reveal's.
        Assert.Equal(
            [
                new PlanNumberKey(1, Year(RevealFixtures.UpperDay)),
                new PlanNumberKey(Math.Round(110 / 30.0, 6), Year(RevealFixtures.PitchDay)),
                new PlanNumberKey(Math.Round(190 / 30.0, 6), Year(RevealFixtures.LowerDay)),
                even.Reveal![^1],
            ],
            keys);
        Assert.Equal(even.RevealFront, change.RevealFront);
        Assert.Empty(ScenePlanValidator.Validate(plan));
        Assert.Empty(JsonSchemaSubset.Validate(ScenePlanSchema.Text, ScenePlanSerializer.Write(plan)));
        // The counter is the same counter: it reads the threshold of the change.
        Assert.Equal(Assert.Single(Planned(Orbit(ByDate)).Plan.Texts!.Items), Assert.Single(plan.Texts!.Items));

        string written = SceneSpecSerializer.Write(spec);
        Assert.Contains("\"pacing\": \"PerDate\"", written, StringComparison.Ordinal);
        Assert.Equal(RevealPacing.PerDate, SceneSpecSerializer.Read(written).Reveal!.Pacing);
        Assert.Equal(RevealPacing.PerDate, SceneSpecSerializer.Read(written.Replace("PerDate", "perDate", StringComparison.Ordinal)).Reveal!.Pacing);
    }

    [Fact]
    public void TimePerDate_GoesWithARevealByDate()
    {
        static IEnumerable<string> Bad(RevealSpec reveal) => SceneSpecValidator.Validate(PlanFixtures.WithPaths(Orbit(reveal))).Select(e => e.Path);
        Assert.Empty(Bad(ByDate with { Pacing = RevealPacing.PerDate, CounterUnit = RevealCounterUnit.Month }));
        Assert.Equal(["reveal.pacing"], Bad(new RevealSpec { By = RevealBy.Order, Pacing = RevealPacing.PerDate }));
        Assert.Equal(["reveal.pacing"], Bad(ByDate with { Pacing = (RevealPacing)3 }));

        // A model of one date has nothing to share out: it is revealed as the even reveal is.
        var day = new DateOnly(1999, 1, 1);
        var cave = RevealFixtures.Cave([new(0, 0, 0), new(10, 0, 0), new(20, 0, 0)], [(0, 1, CaveShotFlags.None, day), (1, 2, CaveShotFlags.None, day)]);
        var one = Orbit(new RevealSpec { By = RevealBy.Date, Start = 2, End = 4, Pacing = RevealPacing.PerDate });
        Assert.Equal(Planned(one with { Reveal = one.Reveal! with { Pacing = RevealPacing.Even } }, cave).Plan.Changes, Planned(one, cave).Plan.Changes,
            new ChangeComparer());
    }

    private sealed class ChangeComparer : IEqualityComparer<IReadOnlyList<PlanChange>?>
    {
        public bool Equals(IReadOnlyList<PlanChange>? x, IReadOnlyList<PlanChange>? y)
            => x is not null && y is not null && x.Count == y.Count
               && x.Zip(y).All(p => p.First.Reveal!.SequenceEqual(p.Second.Reveal!) && Equals(p.First.RevealFront, p.Second.RevealFront));

        public int GetHashCode(IReadOnlyList<PlanChange>? obj) => 0;
    }

    [Fact]
    public void ChangePerValue_PutsItsKeysOnFramesOfTheirOwn_AndThinsTheValuesEvenlyWhenTheyAreMore()
    {
        var target = new PlanChangeTarget { Id = "cave" };
        // Ten values over 1 s at 10 fps: ten frames, one a value; repeats count once, the order
        // does not matter.
        double[] ten = [2000, 2001, 2002, 2003, 2004, 2005, 2006, 2007, 2008, 2050];
        var change = RevealPlanner.ChangePerValue(target, [.. Enumerable.Reverse(ten), 2003, 2050], 0, 1, fps: 10);
        var keys = change.Reveal!;
        Assert.Equal(ten, keys.Take(10).Select(k => k.Value));
        Assert.Equal(Enumerable.Range(0, 10).Select(i => i / 10.0), keys.Take(10).Select(k => k.T));
        Assert.Equal(RevealPlanner.Change(target, 2000, 2050, 0, 1, fps: 10).Reveal![^1], keys[^1]);

        // Forty values over the same ten frames: ten of them, the first and the last kept, evenly.
        var forty = Enumerable.Range(0, 40).Select(i => 1980.0 + i).ToList();
        var thinned = RevealPlanner.ChangePerValue(target, forty, 0, 1, fps: 10).Reveal!;
        Assert.Equal(11, thinned.Count);
        Assert.Equal(1980, thinned[0].Value);
        Assert.Equal(2019, thinned[9].Value);
        var frames = thinned.Select(k => ScenePlanValidator.FrameAt(k.T, 10)).ToList();
        Assert.Equal(frames.Distinct().Count(), frames.Count);
        Assert.True(thinned.Zip(thinned.Skip(1)).All(p => p.Second.Value > p.First.Value && p.Second.T > p.First.T));

        // Fewer than two values, or a window of one frame: the even reveal.
        Assert.Equal(RevealPlanner.Change(target, 1999, 1999, 0, 1, fps: 10).Reveal, RevealPlanner.ChangePerValue(target, [1999, 1999], 0, 1, fps: 10).Reveal);
        Assert.Equal(RevealPlanner.Change(target, 1990, 2000, 0, 0.1, fps: 10).Reveal, RevealPlanner.ChangePerValue(target, [1990, 1995, 2000], 0, 0.1, fps: 10).Reveal);
        Assert.Throws<ArgumentException>(() => RevealPlanner.ChangePerValue(target, [double.NaN], 0, 1));
    }
}
