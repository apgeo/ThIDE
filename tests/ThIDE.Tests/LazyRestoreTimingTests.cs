// What restoring a session of many tabs costs: every tab opened and loaded (as before) against every
// tab opened and only the front one loaded. Times the restore until the front tab is parsed, and the
// work posted to the UI thread (the per-tab parse results, workspace links, banners). Synthetic text;
// the ceiling is generous, the figures are written to the test output. The suite runs it on small
// files; THIDE_RESTORE_TIMING_SHOTS=3000 measures files of about 3000 lines.

using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using Therion.Workspace;
using ThIDE.Services;
using ThIDE.ViewModels.Docking;
using Xunit.Abstractions;

namespace ThIDE.Tests;

[Collection(TimedAloneCollection.Name)]
public sealed class LazyRestoreTimingTests(ITestOutputHelper output)
{
    private sealed record Run(double RestoreMs, double UiJobsMs, int Loaded, long AllocatedKB, long RetainedKB);

    private static async Task<(WorkspaceSessionService Session, List<string> Files)> ProjectAsync(TempDir dir, int files, int shots)
    {
        var paths = Enumerable.Range(0, files)
            .Select(i => dir.Write($"s{i}.th", LazyRestoreTests.Survey($"s{i}", shots))).ToList();
        var cfg = new StringBuilder();
        foreach (var p in paths) cfg.Append("source ").Append(Path.GetFileName(p)).Append('\n');
        var thconfig = dir.Write("project.thconfig", cfg.ToString());
        var settings = new FakeSettings();
        var session = new WorkspaceSessionService(new StubSniffer(), settings);
        await session.SetRootAsync(dir.Path);
        Assert.True(await session.SetActiveThconfigAsync(thconfig));
        return (session, paths);
    }

    private static async Task<Run> RestoreAsync(WorkspaceSessionService session, IReadOnlyList<string> paths, bool deferred)
    {
        var docs = new DocumentService(new StubResolverForTiming(), session, new FakeSettings());
        Dispatcher.UIThread.RunJobs();
        long retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        using (docs.BeginBatchOpen())
            foreach (var p in paths)
                if (deferred) await docs.OpenFileDeferredAsync(p);
                else await docs.OpenFileAsync(p);

        // Until the front tab (and, opened in full, every tab) is parsed and applied, timing the UI-thread jobs.
        double jobs = 0;
        bool Done() => docs.Documents.Where(d => d.IsLoaded).All(d => d.IsParsed);
        while (true)
        {
            var j = Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs();
            jobs += j.Elapsed.TotalMilliseconds;
            if (Done()) break;
            await Task.Delay(1);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), "the restore did not settle");
        }
        double restore = sw.Elapsed.TotalMilliseconds;
        // Work posted after the parses (workspace links, banners) still counts against the UI thread.
        await Task.Delay(50);
        var tail = Stopwatch.StartNew();
        Dispatcher.UIThread.RunJobs();
        jobs += tail.Elapsed.TotalMilliseconds;
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        long retained = GC.GetTotalMemory(forceFullCollection: true) - retainedBefore;
        var run = new Run(restore, jobs, docs.Documents.Count(d => d.IsLoaded), allocated / 1024, retained / 1024);
        docs.Close();
        Dispatcher.UIThread.RunJobs();
        return run;
    }

    [Fact]
    public Task Restoring_30_tabs_loads_only_the_front_one() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        int shots = int.TryParse(Environment.GetEnvironmentVariable("THIDE_RESTORE_TIMING_SHOTS"), out var n) ? n : 300;
        var (session, paths) = await ProjectAsync(dir, files: 30, shots);   // a line per shot

        await RestoreAsync(session, paths.Take(3).ToList(), deferred: false);   // warm-up (JIT)
        await RestoreAsync(session, paths.Take(3).ToList(), deferred: true);

        Run Best(List<Run> runs) => new(runs.Min(r => r.RestoreMs), runs.Min(r => r.UiJobsMs), runs[0].Loaded,
            runs.Min(r => r.AllocatedKB), runs.Min(r => r.RetainedKB));
        var full = new List<Run>();
        var lazy = new List<Run>();
        for (int i = 0; i < 3; i++)
        {
            full.Add(await RestoreAsync(session, paths, deferred: false));
            lazy.Add(await RestoreAsync(session, paths, deferred: true));
        }
        var f = Best(full);
        var l = Best(lazy);
        output.WriteLine($"all tabs loaded : restore {f.RestoreMs:0} ms, UI-thread jobs {f.UiJobsMs:0.0} ms, {f.Loaded} loaded, allocated {f.AllocatedKB / 1024.0:0.0} MB, kept {f.RetainedKB / 1024.0:0.0} MB");
        output.WriteLine($"front tab only  : restore {l.RestoreMs:0} ms, UI-thread jobs {l.UiJobsMs:0.0} ms, {l.Loaded} loaded, allocated {l.AllocatedKB / 1024.0:0.0} MB, kept {l.RetainedKB / 1024.0:0.0} MB");

        Assert.Equal(30, f.Loaded);
        Assert.Equal(1, l.Loaded);
        Assert.True(l.RestoreMs < 5000, $"restoring 30 tabs took {l.RestoreMs:0} ms");
    });

    private sealed class StubResolverForTiming : Therion.Processing.Abstractions.IProjectEntryPointResolver
    {
        public ValueTask<Therion.Processing.Abstractions.EntryPointResolution> ResolveAsync(string pathOrFolder, CancellationToken ct = default)
            => new(new Therion.Processing.Abstractions.EntryPointResolution(
                System.Collections.Immutable.ImmutableArray<string>.Empty, pathOrFolder,
                System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty));
    }
}
