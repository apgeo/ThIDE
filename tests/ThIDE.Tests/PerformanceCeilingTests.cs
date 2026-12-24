// Ceilings for the work that used to block the UI thread, on synthetic data. Generous on purpose
// (five to ten times what a developer VM measures), so they catch a return to the old costs —
// a whole-document pass per key, rows built for every diagnostic on every change, a hidden panel
// rebuilding — without failing on a busy machine.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Therion.Core;
using Therion.Tests.Shared;
using Xunit;
using ThIDE.Editor;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

// Timed alone, after the parallel tests: under a full parallel run a Windows VM measured several times
// the single-run figures.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimedAloneCollection { public const string Name = "Timed alone"; }

[Collection(TimedAloneCollection.Name)]
public sealed class PerformanceCeilingTests
{
    private static string SyntheticTh(int legs)
    {
        var sb = new StringBuilder("survey big\n");
        for (int s = 0; s < legs / 100; s++)
        {
            sb.Append("  survey s").Append(s).Append('\n');
            sb.Append("    centreline\n      data normal from to length compass clino\n");
            for (int i = 0; i < 100; i++)
                sb.Append("      ").Append(i).Append(' ').Append(i + 1).Append(" 5.2 123 -4\n");
            sb.Append("    endcentreline\n  endsurvey\n");
        }
        return sb.Append("endsurvey\n").ToString();
    }

    private static double Time(Action a)
    {
        a();                                   // warm-up (JIT)
        double best = double.MaxValue;
        for (int i = 0; i < 3; i++)            // best of three: a ceiling on the work, not on the machine's load
        {
            best = Math.Min(best, CpuMs(a));
        }
        return best;
    }

    // The timed work runs on this thread alone, so its own processor time is the whole cost.
    private static double CpuMs(Action a) => ThreadCpuClock.Measure(() => { a(); return 0; }).Cpu.TotalMilliseconds;

    [Fact]
    public void The_editors_whole_document_pass_over_100k_lines_stays_under_a_second()
    {
        var text = SyntheticTh(95_000);         // ≈ 100 000 lines
        double ms = Time(() => EditorAnalysis.Compute(text, layoutRegions: true, "/synthetic/big.th", _ => true));
        Assert.True(ms < 1000, $"took {ms:0} ms");
    }

    [Fact]
    public void Diagnostics_rows_for_20k_findings_build_under_two_seconds()
    {
        var all = Enumerable.Range(0, 20_000)
            .Select(i => Diagnostic.Create("TH_SEM_006", i % 3 == 0 ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                "Synthetic finding " + i, new SourceSpan($"/synthetic/f{i % 500}.th", new SourceLocation(i % 900 + 1, 1), new SourceLocation(i % 900 + 1, 5), 0, 4)))
            .ToList();
        double ms = Time(() => DiagnosticsViewModel.BuildRows(all, default));
        Assert.True(ms < 2000, $"took {ms:0} ms");
    }

    [Fact]
    public void The_mainline_preview_of_50k_legs_spends_little_of_its_build_on_the_ui_thread() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(200, 250);
        var vm = new LivePreviewViewModel(project.Documents(out var changed));
        vm.Gate.ShowNow();
        double ui = double.MaxValue, pool = double.MaxValue;
        for (int i = 0; i < 3; i++)            // best of three, as Time does
        {
            long since = Stopwatch.GetTimestamp();
            changed();
            vm.Gate.Settle();
            var samples = ThIDE.Services.Performance.PerfProbe.Since(since);
            ui = Math.Min(ui, samples.Where(s => s.Feature == "LivePreview").Sum(s => s.Milliseconds));
            pool = Math.Min(pool, samples.Where(s => s.Feature == "LivePreview.build").Sum(s => s.Milliseconds));
        }
        Assert.Equal(50_000, vm.FullSegments.Count);
        Console.WriteLine($"Mainline Preview, 50k legs: UI thread {ui:0} ms, pool {pool:0} ms");
        Assert.True(ui < 500, $"UI thread {ui:0} ms (pool {pool:0} ms)");
    });

    [Fact]
    public void A_hidden_panel_costs_nothing_however_often_the_project_changes()
    {
        int builds = 0;
        var queued = new Queue<Action>();
        var gate = new RefreshGate(() => builds++, postBackground: queued.Enqueue, onUiThread: () => true, postUi: a => a());
        double ms = CpuMs(() =>
        {
            for (int i = 0; i < 100_000; i++) gate.Request();
            while (queued.Count > 0) queued.Dequeue()();
        });
        Assert.Equal(0, builds);
        Assert.True(ms < 200, $"took {ms:0} ms");
    }
}
