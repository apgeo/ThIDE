// The Mainline Preview's scene on a synthetic project written to a temporary folder (invented
// surveys, fixes, splays, leads, comments and cross-file equates).

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

/// <summary>An invented project on disk: <c>files</c> surveys chained by equates in a master file.</summary>
internal sealed class SyntheticPreviewProject : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "thide-preview-" + Guid.NewGuid().ToString("N"));
    public WorkspaceSemanticModel Workspace { get; }

    public SyntheticPreviewProject(int files, int legsPerFile)
    {
        Directory.CreateDirectory(Dir);
        var perFile = new Dictionary<string, SemanticModel>(StringComparer.OrdinalIgnoreCase);
        var master = new StringBuilder("# Synthetic master\n");
        for (int f = 0; f < files; f++)
        {
            var path = Path.Combine(Dir, $"s{f}.th");
            var text = FileText(f, legsPerFile);
            File.WriteAllText(path, text);
            perFile[path] = Bind(path, text);
            // Every 50th survey stays unconnected, so the scene has several components.
            if (f > 0 && f % 50 != 49)
                master.Append("# joins s").Append(f - 1).Append('\n')
                      .Append("equate ").Append(legsPerFile).Append("@s").Append(f - 1).Append(" 0@s").Append(f).Append('\n');
        }
        var masterPath = Path.Combine(Dir, "master.th");
        File.WriteAllText(masterPath, master.ToString());
        perFile[masterPath] = Bind(masterPath, master.ToString());
        Workspace = new WorkspaceSemanticModel(perFile.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), XviIndex.Empty,
            ImmutableArray<FileGraphEdge>.Empty, ImmutableArray<Diagnostic>.Empty);
    }

    private static SemanticModel Bind(string path, string text) => new SemanticBinder().Bind(new ThParser().Parse(path, text).Value!);

    private static string FileText(int f, int legs)
    {
        var sb = new StringBuilder();
        sb.Append("# Synthetic file ").Append(f).Append("\n# invented for tests\n\n");
        sb.Append("# survey ").Append(f).Append(" comment\n");
        sb.Append("survey s").Append(f).Append(" -title \"Synthetic ").Append(f).Append("\"\n  centreline\n");
        sb.Append("    date 2001.02.").Append((f % 28 + 1).ToString("00", CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("    team \"Tester ").Append(f % 3).Append("\"\n");
        if (f == 0) sb.Append("    cs UTM35N\n    fix 0 500000 5000000 300\n");
        if (f == 50) sb.Append("    cs UTM35N\n    fix 0 500400 5000100 280\n");
        sb.Append("    data normal from to length compass clino\n");
        for (int i = 0; i < legs; i++)
        {
            if (i % 40 == 0) sb.Append("    # leg block ").Append(i).Append('\n');
            int compass = (f * 37 + i * 13) % 360;
            sb.Append("    ").Append(i).Append(' ').Append(i + 1).Append(" 5.2 ").Append(compass).Append(" -4\n");
            if (i % 4 == 0)
                sb.Append("    ").Append(i).Append(" - 2.1 ").Append((compass + 90) % 360).Append(" 10\n");
        }
        sb.Append("    station ").Append(legs / 2).Append(" \"passage continues ?\" continuation\n");
        sb.Append("  endcentreline\nendsurvey\n");
        return sb.ToString();
    }

    /// <summary>
    /// A document service over the project; <paramref name="changed"/> raises DocumentChanged. With
    /// <paramref name="opened"/> the project is only there once that returns true.
    /// </summary>
    public IDocumentService Documents(out Action changed, Func<bool>? opened = null)
    {
        EventHandler? handler = null;
        var ws = Workspace;
        var docs = WorkspaceEditServiceTests.Stub<IDocumentService>.Create(
            m => m.Name == "get_Workspace" && (opened?.Invoke() ?? true) ? ws : null,
            (m, args) => { if (m.Name == "add_DocumentChanged") handler += (EventHandler)args[0]!; });
        changed = () => handler?.Invoke(docs, EventArgs.Empty);
        return docs;
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public sealed class LivePreviewSceneTests
{
    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Everything the sketch shows, as text: geometry, hover lines, legend and status.</summary>
    internal static string Dump(LivePreviewViewModel vm, string dir)
    {
        var sb = new StringBuilder();
        foreach (var s in vm.FullSegments)
            sb.Append("L ").Append(F(s.X1)).Append(' ').Append(F(s.Y1)).Append(' ').Append(F(s.X2)).Append(' ').Append(F(s.Y2))
              .Append(' ').Append(s.FromName).Append(' ').Append(s.ToName).Append(' ').Append(s.Survey).Append(' ').Append(s.File)
              .Append(' ').Append(s.Component).Append(' ').Append(s.Span.Start.Line).Append('\n');
        foreach (var s in vm.FullSplays)
            sb.Append("S ").Append(F(s.X1)).Append(' ').Append(F(s.Y1)).Append(' ').Append(F(s.X2)).Append(' ').Append(F(s.Y2))
              .Append(' ').Append(s.Station).Append(' ').Append(s.Survey).Append(' ').Append(s.Component).Append(' ').Append(s.Info).Append('\n');
        foreach (var p in vm.StationPoints)
            sb.Append("P ").Append(F(p.X)).Append(' ').Append(F(p.Y)).Append(' ').Append(p.Name).Append(' ').Append(p.Kind)
              .Append(' ').Append(p.Component).Append(' ').Append(p.Info).Append(" | ").Append(p.Detail).Append('\n');
        foreach (var m in vm.LeadMarkers)
            sb.Append("M ").Append(F(m.X)).Append(' ').Append(F(m.Y)).Append(' ').Append(m.Location).Append(' ').Append(m.Kind).Append(' ').Append(m.Component).Append('\n');
        foreach (var e in vm.EquateMarkers)
            sb.Append("E ").Append(F(e.X)).Append(' ').Append(F(e.Y)).Append(' ').Append(e.Label).Append(' ').Append(e.Component)
              .Append(' ').Append(e.Info).Append(" | ").Append(e.Detail).Append(" | ").Append(string.Join(",", e.Surveys)).Append(' ').Append(e.File).Append('\n');
        foreach (var g in vm.Groups)
            sb.Append("G ").Append(g.Key).Append(' ').Append(g.Label).Append(' ').Append(g.Dimension).Append(' ').Append(g.Info)
              .Append(' ').Append(F(g.MinX)).Append(' ').Append(F(g.MinY)).Append(' ').Append(F(g.MaxX)).Append(' ').Append(F(g.MaxY))
              .Append(' ').Append(g.IsVisible).Append('\n');
        foreach (var l in vm.PlaneLines)
            sb.Append("D ").Append(F(l.X1)).Append(' ').Append(F(l.Y1)).Append(' ').Append(F(l.X2)).Append(' ').Append(F(l.Y2)).Append(' ').Append(l.Name).Append('\n');
        foreach (var h in vm.HighlightedStations)
            sb.Append("H ").Append(F(h.X)).Append(' ').Append(F(h.Y)).Append(' ').Append(h.Name).Append('\n');
        sb.Append("T ").Append(vm.Status).Append('\n');
        return sb.ToString().Replace(dir, "<dir>");
    }

    [Fact]
    public void The_scene_built_on_a_pool_thread_equals_the_one_built_at_once() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(60, 60);
        var sync = new LivePreviewViewModel(project.Documents(out _));
        var pooled = new LivePreviewViewModel(project.Documents(out var changed));
        pooled.Gate.ShowNow();
        changed();                      // a project change while shown: built on a pool thread
        pooled.Gate.Settle();
        sync.Gate.RefreshNow();         // built inline, as the synchronous rebuild did
        var dump = Dump(sync, project.Dir);
        Assert.Equal(dump, Dump(pooled, project.Dir));

        // The scene is the full one: every leg, splay, lead and junction, the fixes anchored.
        Assert.Equal(60 * 60, sync.FullSegments.Count);
        Assert.Equal(60 * 15, sync.FullSplays.Count);
        Assert.Equal(60, sync.LeadMarkers.Count);
        Assert.Equal(58, sync.EquateMarkers.Count);              // s49 is left unconnected
        Assert.Contains("· survey 3 comment", sync.Groups.Single(g => g.Key == "s3").Info);
        var fix = sync.StationPoints.Single(p => p.Name == "s50.0");
        Assert.Equal(StationPointKind.Fix, fix.Kind);
        Assert.Equal((400.0, -100.0), (Math.Round(fix.X, 6), Math.Round(fix.Y, 6)));   // 400 m east, 100 m north of s0.0's fix
        Assert.Contains("leg block 0", sync.StationPoints.Single(p => p.Name == "s7.0").Detail);

        // The same in a tiled profile.
        foreach (var vm in new[] { sync, pooled })
        {
            vm.ViewMode = "custom";
            vm.CustomAzimuth = 30;
            vm.SeparateComponents = true;
        }
        pooled.Gate.Settle();
        sync.Gate.RefreshNow();
        Assert.Equal(Dump(sync, project.Dir), Dump(pooled, project.Dir));
        Assert.NotEqual(dump, Dump(sync, project.Dir));
        Assert.StartsWith("Profile 30°", sync.Status);
    });

    // A preview whose scene builds the test starts and finishes by hand.
    private sealed class HeldBuilds
    {
        public readonly List<Func<LivePreviewScene>> Jobs = new();
        public readonly List<TaskCompletionSource<LivePreviewScene>> Results = new();

        public Task<LivePreviewScene> Run(Func<LivePreviewScene> job)
        {
            var tcs = new TaskCompletionSource<LivePreviewScene>(TaskCreationOptions.RunContinuationsAsynchronously);
            Jobs.Add(job); Results.Add(tcs);
            return tcs.Task;
        }

        public void Finish(int i) => Results[i].SetResult(Jobs[i]());
    }

    private static void PumpUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline) { RefreshGateTestExtensions.Pump(); System.Threading.Thread.Sleep(2); }
        Assert.True(done(), "timed out");
    }

    [Fact]
    public void The_scene_is_built_in_the_job_not_on_the_ui_thread() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(3, 10);
        bool open = false;
        var vm = new LivePreviewViewModel(project.Documents(out var changed, () => open));
        bool? builtOnUi = null;
        var held = new HeldBuilds();
        vm.RunBuild = job => held.Run(() =>
        {
            builtOnUi = Avalonia.Threading.Dispatcher.UIThread.CheckAccess();
            return job();
        });
        vm.Gate.SetShown(true);
        open = true;
        changed();
        RefreshGateTestExtensions.Pump();
        Assert.Single(held.Jobs);
        Assert.Empty(vm.FullSegments);           // captured, not built: nothing ran on the UI thread yet

        Task.Run(() => held.Finish(0)).Wait();
        PumpUntil(() => vm.FullSegments.Count > 0);
        Assert.False(builtOnUi);
        Assert.Equal(30, vm.FullSegments.Count);
    });

    [Fact]
    public void A_superseded_build_is_dropped() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(3, 10);
        bool open = false;
        var vm = new LivePreviewViewModel(project.Documents(out var changed, () => open));
        var held = new HeldBuilds();
        vm.RunBuild = held.Run;
        vm.Gate.SetShown(true);
        open = true;
        changed();
        RefreshGateTestExtensions.Pump();         // build 0: plan
        vm.ViewMode = "north";
        RefreshGateTestExtensions.Pump();         // build 1: north profile, cancels build 0
        Assert.Equal(2, held.Jobs.Count);

        held.Finish(1);
        PumpUntil(() => vm.FullSegments.Count > 0);
        var profile = Dump(vm, project.Dir);
        Assert.Throws<OperationCanceledException>(() => held.Jobs[0]());   // it checks its token between phases
        held.Results[0].SetResult(LivePreviewScene.Empty);                 // and had it finished anyway…
        RefreshGateTestExtensions.Pump();
        System.Threading.Thread.Sleep(20);
        RefreshGateTestExtensions.Pump();                                  // …its scene is not shown
        Assert.Equal(profile, Dump(vm, project.Dir));
        Assert.StartsWith("Profile 0°", vm.Status);
        Assert.Equal(2, held.Jobs.Count);
    });

    [Fact]
    public void An_angle_drag_while_a_build_runs_builds_once_more_for_the_last_angle() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(3, 10);
        var vm = new LivePreviewViewModel(project.Documents(out _));
        var held = new HeldBuilds();
        vm.RunBuild = held.Run;
        vm.Gate.SetShown(true);
        vm.ViewMode = "custom";
        RefreshGateTestExtensions.Pump();
        Assert.Single(held.Jobs);                 // building the 90° profile

        for (int a = 91; a <= 120; a++) { vm.CustomAzimuth = a; RefreshGateTestExtensions.Pump(); }
        Assert.Single(held.Jobs);                 // the drag did not cancel it

        held.Finish(0);
        PumpUntil(() => held.Jobs.Count == 2);    // the finished build saw the angle move
        Assert.StartsWith("Profile 90°", vm.Status);
        held.Finish(1);
        PumpUntil(() => vm.Status.StartsWith("Profile 120°", StringComparison.Ordinal));
        RefreshGateTestExtensions.Pump();
        Assert.Equal(2, held.Jobs.Count);
    });

    [Fact]
    public void An_angle_drag_during_a_build_that_fails_still_builds_the_last_angle() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(3, 10);
        var vm = new LivePreviewViewModel(project.Documents(out _));
        var held = new HeldBuilds();
        vm.RunBuild = held.Run;
        vm.Gate.SetShown(true);
        vm.ViewMode = "custom";
        RefreshGateTestExtensions.Pump();
        Assert.Single(held.Jobs);                 // building the 90° profile

        for (int a = 91; a <= 120; a++) { vm.CustomAzimuth = a; RefreshGateTestExtensions.Pump(); }
        held.Results[0].SetException(new InvalidOperationException("invented failure"));
        PumpUntil(() => held.Jobs.Count == 2);    // the failed build is followed by one for the last angle
        held.Finish(1);
        PumpUntil(() => vm.Status.StartsWith("Profile 120°", StringComparison.Ordinal));
        RefreshGateTestExtensions.Pump();
        Assert.Equal(2, held.Jobs.Count);
        Assert.True(vm.Gate.IsIdle);
    });

    [Fact]
    public void An_angle_step_after_a_refresh_while_a_build_is_queued_is_built() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(3, 10);
        var vm = new LivePreviewViewModel(project.Documents(out var changed));
        var held = new HeldBuilds();
        vm.RunBuild = held.Run;
        vm.Gate.SetShown(true);
        vm.ViewMode = "custom";
        RefreshGateTestExtensions.Pump();
        held.Finish(0);
        PumpUntil(() => vm.Status.StartsWith("Profile 90°", StringComparison.Ordinal));

        changed();                                // a rebuild is queued…
        vm.RefreshCommand.Execute(null);          // …the Refresh command builds at once…
        vm.CustomAzimuth = 100;                   // …and the angle moves before the queued run
        RefreshGateTestExtensions.Pump();
        Assert.Equal(2, held.Jobs.Count);
        held.Finish(1);
        PumpUntil(() => vm.Status.StartsWith("Profile 100°", StringComparison.Ordinal));
    });

    [Fact]
    public void A_dialog_preview_keeps_the_models_it_was_given_when_an_older_build_ends() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(3, 10);
        var vm = LivePreviewViewModel.CreateStandalone();
        var held = new HeldBuilds();
        vm.RunBuild = held.Run;
        vm.Gate.SetShown(true);
        vm.ViewMode = "north";
        RefreshGateTestExtensions.Pump();
        Assert.Single(held.Jobs);                 // a build of nothing (no models yet) runs

        vm.SetModels(project.Workspace.PerFile.Values.ToList());
        var dialog = Dump(vm, project.Dir);
        Assert.Equal(30, vm.FullSegments.Count);
        held.Results[0].SetResult(LivePreviewScene.Empty);
        RefreshGateTestExtensions.Pump();
        System.Threading.Thread.Sleep(20);
        RefreshGateTestExtensions.Pump();
        Assert.Equal(dialog, Dump(vm, project.Dir));
        Assert.True(vm.Gate.IsIdle);
    });

    [Fact]
    public void A_hidden_preview_does_not_build_on_project_changes() => UiThread.Run(() =>
    {
        using var project = new SyntheticPreviewProject(2, 5);
        var vm = new LivePreviewViewModel(project.Documents(out var changed));
        var held = new HeldBuilds();
        vm.RunBuild = held.Run;
        for (int i = 0; i < 5; i++) changed();
        vm.SeparateComponents = true;
        RefreshGateTestExtensions.Pump();
        Assert.Empty(held.Jobs);
        Assert.True(vm.Gate.IsStale);
    });
}
