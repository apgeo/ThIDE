using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using ThIDE.Resources;
using ThIDE.Services.Performance;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class PerformanceFiguresTests
{
    private static long Ms(double ms) => (long)(ms * Stopwatch.Frequency / 1000.0);

    [Fact]
    public void Percentiles_use_the_nearest_rank()
    {
        var values = Enumerable.Range(1, 100).Select(i => (double)i).ToArray();
        Assert.Equal(50, PerfMath.Percentile(values.ToArray(), 50));
        Assert.Equal(95, PerfMath.Percentile(values.ToArray(), 95));
        Assert.Equal(100, PerfMath.Percentile(values.ToArray(), 100));
        Assert.Equal(0, PerfMath.Percentile(Array.Empty<double>(), 95));
    }

    [Fact]
    public void A_stall_names_the_ui_work_that_overlapped_it_costliest_first()
    {
        long t0 = 1_000_000;
        var samples = new[]
        {
            new PerfSample("ObjectBrowser", t0 + Ms(10), Ms(300), true),
            new PerfSample("Outline", t0 + Ms(320), Ms(40), true),
            new PerfSample("Outline", t0 + Ms(370), Ms(30), true),
            new PerfSample("Editor.Parse", t0 + Ms(0), Ms(500), false),   // background: not a culprit
            new PerfSample("Git.Status", t0 - Ms(900), Ms(100), true),   // ended before the stall
        };
        var busy = UiResponsivenessMonitor.BusyIn(samples, t0, t0 + Ms(450));
        Assert.Equal(new[] { "ObjectBrowser", "Outline" }, busy.Select(b => b.Feature));
        Assert.Equal(2, busy[1].Count);
        Assert.Equal(70, busy[1].Milliseconds, 1);
    }

    [Fact]
    public void Stalls_are_classed_by_length()
    {
        Assert.Equal(StallKind.Stutter, UiResponsivenessMonitor.Classify(150));
        Assert.Equal(StallKind.Freeze, UiResponsivenessMonitor.Classify(600));
        Assert.Equal(StallKind.Hang, UiResponsivenessMonitor.Classify(2500));
    }

    [Fact]
    public void A_hang_is_logged_with_feature_names_and_times_only()
    {
        var stall = new UiStall(DateTime.UtcNow, 0, 2400, new[] { new FeatureCost("Analytics", 2100, 1, true) });
        Assert.Equal("The UI did not respond for 2.4 s; busy in: Analytics 2100 ms.", UiResponsivenessMonitor.HangMessage(stall));
    }

    [Fact]
    public void The_report_lists_stalls_costs_typing_and_project_size() =>
        UiLanguageCollection.In(CultureInfo.InvariantCulture, () =>
        {
            var stalls = new[]
            {
                new UiStall(DateTime.UtcNow, 0, 150, Array.Empty<FeatureCost>()),
                new UiStall(DateTime.UtcNow, 0, 800, new[] { new FeatureCost("ObjectBrowser", 700, 1, true) }),
            };
            var samples = new[]
            {
                new PerfSample("ObjectBrowser", 0, Ms(700), true),
                new PerfSample("Editor.Parse", 0, Ms(120), false),
                new PerfSample("Editor.Parse", 0, Ms(80), false),
            };
            var text = PerfReport.Build(stalls, samples, 200, 4.2, 18.7, new ProjectSize(1500, 90000, 85000, 2300));
            Assert.Contains("1 stutters (over 0.1 s) · 1 freezes (over 0.5 s) · 0 hangs (over 2 s)", text);
            Assert.Contains("800 ms, busy in: ObjectBrowser 700 ms", text);
            Assert.Contains("ObjectBrowser: 700 ms in 1 runs (longest 700 ms)", text);
            Assert.Contains("Editor.Parse: 200 ms in 2 runs (longest 120 ms)", text);
            Assert.Contains("median 4.2 ms · 95 % under 18.7 ms · over the last 200 keys", text);
            Assert.Contains("1500 files · 90000 stations · 85000 legs · 2300 diagnostics", text);
        });

    [Fact]
    public void A_named_gate_times_its_rebuilds()
    {
        PerfProbe.Reset();
        var gate = new ThIDE.Services.RefreshGate(() => System.Threading.Thread.Sleep(5),
            postBackground: a => a(), onUiThread: () => true, postUi: a => a()).Named("TestPanel");
        gate.RefreshNow();
        var s = Assert.Single(PerfProbe.Since(0), x => x.Feature == "TestPanel");
        Assert.True(s.Milliseconds >= 4);
    }
}
