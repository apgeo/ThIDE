// What a render that did not finish leaves on disk, with a real Blender: a cancelled render and
// one whose Blender died keep their frames and go on from them; discarding one, or finding it can
// no longer be made, takes its folder away. The fake-Blender tests (JobCleanupTests) say what the
// rule is; these say that the files a real Blender had open a moment ago can be kept, used again
// and deleted on this system. Opt-in like the other Blender tests (THIDE_BLENDER_SMOKE=1).

using System.Runtime.CompilerServices;
using Therion.Blender.Execution;
using Therion.Blender.Presets;
using Therion.Blender.Sources;
using Therion.Blender.Tests.SceneProbe;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace Therion.Blender.Tests;

public sealed class KeptFramesBlenderTests : IDisposable
{
    private const int Frames = 48;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-kept-blender-" + Guid.NewGuid().ToString("N"));
    private readonly Recording _blender = new();

    public KeptFramesBlenderTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string Model => Path.Combine(_root, "small.lox");
    private string Queued => Path.Combine(_root, "queue");
    private string OutDir => Path.Combine(_root, "out");

    private QueuedRenderService Service(RenderQueue queue) => new(
        new BlenderRenderService(
            new BlenderLocator(new ProcessBlenderProbe()), new BlenderRunner(_blender), Path.Combine(_root, "jobs"),
            blenderOverride: () => Environment.GetEnvironmentVariable("THIDE_BLENDER_PATH")),
        queue, Queued);

    private SceneSpec Spec() => BuiltInPresets.OrbitShowcase().Spec with
    {
        Engine = new EngineSpec { Kind = RenderEngineKind.Cycles, Samples = 16, Denoise = false, Gpu = GpuMode.CpuOnly },
        Camera = new CameraSpec { Template = CameraTemplate.Orbit, Orbit = new OrbitParams { Revolutions = 0.25 } },
        Animation = new AnimationSpec { Fps = 8, DurationSeconds = Frames / 8.0 },
        Output = new OutputSpec { Kind = OutputKind.Video, Width = 320, Height = 180, BaseName = "clip", OutputDirectory = OutDir },
    };

    /// <summary>Starts a render and waits until a few of its frames are written.</summary>
    private async Task<(Task<RenderResult> Render, string Id, string Folder)> Rendering(QueuedRenderService service)
    {
        LoxWriter.WriteFile(InventedCave.Build(InventedCaveSize.Small), Model);
        var source = new RenderSource(new ResolvedModelSource { Path = Model, Format = CaveSourceFormat.Lox, Kind = ModelSourceKind.ExternalFile });
        var render = service.RenderAsync(Spec(), source, new RenderOptions { Owner = "panel" });
        var limit = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        while (service.Queue.Running is null || WholeFrames(Queued).Count < 3)
        {
            Assert.False(render.IsCompleted, "the render ended before it could be interrupted: "
                + (render.IsCompletedSuccessfully ? render.Result.ErrorMessage : render.Exception?.Message));
            Assert.True(DateTime.UtcNow < limit, "no frames after five minutes");
            await Task.Delay(50);
        }
        string id = service.Queue.Running.Id;
        return (render, id, Path.Combine(Queued, id));
    }

    /// <summary>The finished frames under <paramref name="folder"/>: Blender marks the one it is
    /// at with an empty file.</summary>
    private static List<string> WholeFrames(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.GetFiles(folder, "frame_*.png", SearchOption.AllDirectories)
                .Where(f => new FileInfo(f).Length > 0).ToList();
        }
        catch (IOException) { return []; }
    }

    private static async Task<RenderResult?> Ended(Task<RenderResult> render)
    {
        try { return await render.WaitAsync(TimeSpan.FromMinutes(2)); }
        catch (OperationCanceledException) { return null; }
    }

    private async Task<(string Id, string Folder, int Kept)> CancelledRender(QueuedRenderService service)
    {
        var (render, id, folder) = await Rendering(service);
        Assert.True(service.Queue.Cancel(id));
        await Ended(render);
        var job = Assert.Single(service.Queue.Jobs);
        Assert.Equal(RenderJobState.Cancelled, job.State);
        int kept = WholeFrames(folder).Count;
        Assert.InRange(kept, 2, Frames - 1);
        Assert.True(service.Queue.CanGoOn(id));
        return (id, folder, kept);
    }

    private async Task GoesOnToTheEnd(QueuedRenderService service, string id, string folder)
    {
        _blender.Lines.Clear();
        await service.Queue.GoOn(id)!;
        var job = Assert.Single(service.Queue.Jobs);
        Assert.True(job.State == RenderJobState.Succeeded, $"{job.State}: {job.Result?.Error}");
        // The frames that were there were not rendered again (the last may have been cut short).
        string resumed = Assert.Single(_blender.Lines, l => l.StartsWith("THIDE:resumed=", StringComparison.Ordinal));
        Assert.InRange(int.Parse(resumed.Split('=', '/')[1]), 2, Frames - 1);
        var movie = await SceneProbeRunner.ReadMovieAsync(Path.Combine(OutDir, "clip.mp4"));
        Assert.Equal(Frames, movie.Frames);
        Assert.False(Directory.Exists(folder), "the job succeeded and left its frames behind");
    }

    [BlenderFact]
    public async Task ACancelledRender_KeepsItsFrames_AndGoesOnFromThem()
    {
        using var queue = new RenderQueue();
        var service = Service(queue);
        var (id, folder, _) = await CancelledRender(service);
        await GoesOnToTheEnd(service, id, folder);
    }

    [BlenderFact]
    public async Task ARenderWhoseBlenderDies_KeepsItsFrames_AndGoesOnFromThem()
    {
        using var queue = new RenderQueue();
        var service = Service(queue);
        var (render, id, folder) = await Rendering(service);
        _blender.KillAll();
        await Ended(render);
        Assert.Equal(RenderJobState.Failed, Assert.Single(queue.Jobs).State);
        Assert.True(WholeFrames(folder).Count >= 2, "a failure deleted the frames");
        Assert.True(queue.CanGoOn(id));
        await GoesOnToTheEnd(service, id, folder);
    }

    [BlenderFact]
    public async Task ACancelledRender_DiscardedAtOnce_LeavesNoFolder()
    {
        using var queue = new RenderQueue();
        var service = Service(queue);
        var (id, folder, _) = await CancelledRender(service);

        Assert.True(queue.Discard(id));

        Assert.False(Directory.Exists(folder), "files left: " + (Directory.Exists(folder)
            ? string.Join(", ", Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            : ""));
        Assert.Empty(queue.Jobs);
    }

    [BlenderFact]
    public async Task ACancelledRender_WhoseModelIsGone_IsRefused_AndLeavesNoFolder()
    {
        using var queue = new RenderQueue();
        var service = Service(queue);
        var (id, folder, _) = await CancelledRender(service);
        File.Delete(Model);

        Assert.Null(queue.GoOn(id));

        var job = Assert.Single(queue.Jobs);
        Assert.Equal((RenderJobState.Failed, RenderNodeFailure.Refused), (job.State, job.Result!.FailureKind));
        Assert.False(Directory.Exists(folder));
        Assert.False(queue.CanGoOn(id));
    }

    /// <summary>The real launcher, keeping what each Blender says and a way to end it as a crash
    /// would, without the render service knowing.</summary>
    private sealed class Recording : IBlenderProcessLauncher
    {
        private readonly RealBlenderProcessLauncher _real = new();
        private readonly List<IBlenderProcess> _started = [];
        public List<string> Lines { get; } = [];

        public IBlenderProcess Start(string executablePath, IReadOnlyList<string> arguments, string workingDirectory)
        {
            var process = _real.Start(executablePath, arguments, workingDirectory);
            lock (_started) _started.Add(process);
            return new Heard(process, Lines);
        }

        public void KillAll()
        {
            lock (_started)
                foreach (var process in _started)
                {
                    try { process.KillTree(); }
                    catch (ObjectDisposedException) { }
                }
        }

        private sealed class Heard(IBlenderProcess inner, List<string> lines) : IBlenderProcess
        {
            public async IAsyncEnumerable<string> ReadLinesAsync([EnumeratorCancellation] CancellationToken ct)
            {
                await foreach (var line in inner.ReadLinesAsync(ct).ConfigureAwait(false))
                {
                    lock (lines) lines.Add(line);
                    yield return line;
                }
            }

            public int ExitCode => inner.ExitCode;
            public void KillTree() => inner.KillTree();
            public Task WaitForExitAsync(TimeSpan timeout) => inner.WaitForExitAsync(timeout);
            public void Dispose() => inner.Dispose();
        }
    }
}
