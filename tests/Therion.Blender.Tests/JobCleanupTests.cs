// One rule for what a render job leaves on disk, in the three ways a job comes in: the app's
// render queue, the folder worker and the render node (the node's own endings are in
// RenderNodeTests). A cancel keeps the frames, so that the same job can go on; what a job made is
// deleted only once that way in can no longer go on with it. Invented caves, a fake Blender.

using System.Text.Json.Nodes;
using Therion.Blender.Execution;
using Therion.Blender.Plan;
using Therion.Blender.Player;
using Therion.Blender.Sources;
using Therion.Blender.Tests.Player;
using Therion.Blender.Tests.SceneProbe;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace Therion.Blender.Tests;

public sealed class JobCleanupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"thide-cleanup-{Guid.NewGuid():N}");

    public JobCleanupTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    // ---- the table ----

    [Fact]
    public void TheTable_SaysWhatEachEndingDeletes_InEachWayIn()
    {
        const JobParts all = JobParts.All, kept = JobParts.Bundle | JobParts.Out;
        var expected = new Dictionary<JobEnding, (JobParts App, JobParts Folder, JobParts Node)>
        {
            [JobEnding.Succeeded] = (all, all, all),
            [JobEnding.Refused] = (all, all, all),
            [JobEnding.Discarded] = (all, all, all),
            [JobEnding.WithdrawnByServer] = (all, all, all),
            [JobEnding.CancelledByUser] = (kept, kept, kept),
            [JobEnding.Failed] = (kept, kept | JobParts.Zip, kept),
            [JobEnding.TimedOut] = (kept, kept | JobParts.Zip, kept),
            [JobEnding.LeaseLost] = (kept, kept | JobParts.Zip, kept),
            [JobEnding.WorkerStopped] = (JobParts.None, JobParts.None, JobParts.None),
        };
        Assert.Equal(Enum.GetValues<JobEnding>().Order(), expected.Keys.Order());
        foreach (var (ending, (app, folder, node)) in expected)
        {
            Assert.Equal(app, JobCleanup.Deleted(ending, JobMode.App));
            Assert.Equal(folder, JobCleanup.Deleted(ending, JobMode.Folder));
            Assert.Equal(node, JobCleanup.Deleted(ending, JobMode.Node));
        }
        // Whatever can still go on keeps its frames.
        Assert.All(new[] { JobEnding.CancelledByUser, JobEnding.Failed, JobEnding.TimedOut, JobEnding.LeaseLost, JobEnding.WorkerStopped },
            e => Assert.True(JobCleanup.KeepsFrames(e, JobMode.App) && JobCleanup.KeepsFrames(e, JobMode.Folder) && JobCleanup.KeepsFrames(e, JobMode.Node)));
    }

    [Theory]
    [InlineData(JobEnding.Succeeded, false, false, false, false)]
    [InlineData(JobEnding.WithdrawnByServer, false, false, false, false)]
    [InlineData(JobEnding.LeaseLost, true, false, true, false)]
    [InlineData(JobEnding.CancelledByUser, true, false, true, false)]
    [InlineData(JobEnding.WorkerStopped, true, true, true, true)]
    public void Apply_DeletesWhatTheTableSays_OfANodesJobFolder(JobEnding ending, bool zip, bool bundle, bool frames, bool outbox)
    {
        string folder = JobFolder("job");
        JobCleanup.Apply(ending, JobMode.Node, folder);
        Assert.Equal((zip, bundle, frames, outbox), (
            File.Exists(Path.Combine(folder, JobCleanup.NodeZipName)),
            Directory.Exists(Path.Combine(folder, JobCleanup.BundleFolderName)),
            Directory.Exists(Path.Combine(folder, PlanOutputs.FramesFolderName)),
            Directory.Exists(Path.Combine(folder, JobCleanup.OutFolderName))));
        if (!zip && !frames) Assert.False(Directory.Exists(folder));
    }

    private string JobFolder(string name)
    {
        string folder = Path.Combine(_dir, name);
        foreach (string part in new[] { JobCleanup.BundleFolderName, PlanOutputs.FramesFolderName, JobCleanup.OutFolderName })
        {
            Directory.CreateDirectory(Path.Combine(folder, part));
            File.WriteAllBytes(Path.Combine(folder, part, "a"), [1]);
        }
        File.WriteAllBytes(Path.Combine(folder, JobCleanup.NodeZipName), [1]);
        return folder;
    }

    // ---- the app's queue ----

    private readonly SceneSpec _spec = SceneSpecTests.ValidSpec();

    private RenderSource Source()
    {
        string model = Path.Combine(_dir, "a.lox");
        if (!File.Exists(model)) File.WriteAllText(model, "invented");
        return new RenderSource(new ResolvedModelSource { Path = model, Format = CaveSourceFormat.Lox, Kind = ModelSourceKind.ExternalFile });
    }

    private string Root => Path.Combine(_dir, "queue");

    /// <summary>A render service that writes a frame into the frames folder it is given, then
    /// does what <see cref="Work"/> says.</summary>
    private sealed class Service : IBlenderRenderService
    {
        public readonly List<RenderOptions> Options = [];
        public Func<CancellationToken, Task<RenderResult>> Work = _ => Task.FromResult(new RenderResult { Succeeded = true });

        public static Task<RenderResult> Forever(CancellationToken ct)
            => Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => new RenderResult { FailureKind = RenderFailureKind.Cancelled }, TaskScheduler.Default);

        public Task<RenderResult> RenderAsync(SceneSpec spec, RenderSource source, RenderOptions options,
            IProgress<RenderProgress>? progress = null, CancellationToken ct = default)
        {
            lock (Options) Options.Add(options);
            if (options.FramesDirectory is { } frames)
            {
                Directory.CreateDirectory(frames);
                File.WriteAllBytes(Path.Combine(frames, $"frame_{Options.Count:0000}.png"), [1]);
            }
            return Work(ct);
        }

        public Task<string> ExportScriptAsync(SceneSpec spec, RenderSource source, string outputDir,
            IProgress<RenderProgress>? progress = null, CancellationToken ct = default, bool interactive = false)
            => throw new NotSupportedException();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    private async Task<(string Id, string Folder)> CancelledRender(QueuedRenderService service, Service inner)
    {
        inner.Work = Service.Forever;
        int before = inner.Options.Count;
        var render = service.RenderAsync(_spec, Source(), new RenderOptions { Owner = "panel" });
        await WaitFor(() => inner.Options.Count == before + 1);
        string id = service.Queue.Running!.Id;
        Assert.True(service.Queue.Cancel(id));
        try { await render; } catch (OperationCanceledException) { }
        return (id, Path.GetDirectoryName(inner.Options[^1].FramesDirectory)!);
    }

    [Fact]
    public async Task App_ARenderThatSucceeds_TakesItsFramesFolderWithIt()
    {
        var inner = new Service();
        using var queue = new RenderQueue();
        var service = new QueuedRenderService(inner, queue, Root);
        await service.RenderAsync(_spec, Source(), new RenderOptions());
        Assert.False(Directory.Exists(Path.GetDirectoryName(inner.Options.Single().FramesDirectory)));
    }

    [Fact]
    public async Task App_ACancelledRender_KeepsItsFrames_AndGoesOnFromThemWhenAsked()
    {
        var inner = new Service();
        using var queue = new RenderQueue();
        var service = new QueuedRenderService(inner, queue, Root);
        var (id, folder) = await CancelledRender(service, inner);
        Assert.True(Directory.EnumerateFiles(folder, "*.png", SearchOption.AllDirectories).Any(), "a cancel deleted the frames");
        Assert.Equal(RenderJobState.Cancelled, queue.Jobs.Single().State);
        Assert.True(queue.CanGoOn(id));

        inner.Work = _ => Task.FromResult(new RenderResult { Succeeded = true });
        await queue.GoOn(id)!;
        // The same job, with the same frames folder, now as one that went on.
        Assert.Equal(inner.Options[0].FramesDirectory, inner.Options[1].FramesDirectory);
        var job = Assert.Single(queue.Jobs);
        Assert.Equal((id, RenderJobState.Succeeded, RenderQueue.RestartOwner), (job.Id, job.State, job.Request.Owner));
        Assert.False(Directory.Exists(folder), "the job went on and succeeded, and left its frames behind");
        Assert.False(queue.CanGoOn(id));
    }

    [Fact]
    public async Task App_ARenderThatFailsInBlender_KeepsItsFrames_UntilItIsDiscarded()
    {
        var inner = new Service { Work = _ => Task.FromResult(new RenderResult { FailureKind = RenderFailureKind.Crashed, ErrorMessage = "an invented crash" }) };
        using var queue = new RenderQueue();
        var service = new QueuedRenderService(inner, queue, Root);
        await service.RenderAsync(_spec, Source(), new RenderOptions());
        string folder = Path.GetDirectoryName(inner.Options.Single().FramesDirectory)!;
        var job = Assert.Single(queue.Jobs);
        Assert.Equal(RenderJobState.Failed, job.State);
        Assert.True(Directory.Exists(folder), "a failure deleted the frames another try goes on from");
        Assert.True(queue.CanGoOn(job.Id));

        Assert.True(queue.Discard(job.Id));
        Assert.False(Directory.Exists(folder));
        Assert.Empty(queue.Jobs);
        Assert.False(queue.Discard(job.Id));
    }

    [Fact]
    public async Task App_ARenderThatCannotGoOn_IsRefused_AndItsFramesGo()
    {
        var inner = new Service();
        using var queue = new RenderQueue();
        var service = new QueuedRenderService(inner, queue, Root);
        var (id, folder) = await CancelledRender(service, inner);
        File.Delete(Path.Combine(_dir, "a.lox"));   // the model is gone: nothing can render it again

        Assert.Null(queue.GoOn(id));
        var job = Assert.Single(queue.Jobs);
        Assert.Equal((RenderJobState.Failed, RenderNodeFailure.Refused), (job.State, job.Result!.FailureKind));
        Assert.Contains("cannot go on", job.Result.Error);
        Assert.False(Directory.Exists(folder));
        Assert.False(queue.CanGoOn(id));
    }

    [Fact]
    public async Task App_AKeptRender_GoesOnAfterARestart_AndFoldersOfNoJobGo()
    {
        string file = Path.Combine(_dir, "render-queue.json");
        var inner = new Service();
        string id, folder;
        using (var before = new RenderQueue(file))
            (id, folder) = await CancelledRender(new QueuedRenderService(inner, before, Root), inner);
        // A folder of no job: a crash left it, or a ThIDE from before jobs kept their frames. One
        // written to lately may be a second ThIDE's, rendering: it stays.
        string stray = Path.Combine(Root, "stray", PlanOutputs.FramesFolderName);
        string busy = Path.Combine(Root, "busy", PlanOutputs.FramesFolderName);
        Directory.CreateDirectory(stray);
        Directory.CreateDirectory(busy);
        var old = DateTime.UtcNow - QueuedRenderService.StrayAfter - TimeSpan.FromHours(1);
        Directory.SetLastWriteTimeUtc(stray, old);
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(stray)!, old);

        using var after = new RenderQueue(file);
        var again = new Service();
        _ = new QueuedRenderService(again, after, Root);
        Assert.False(Directory.Exists(Path.GetDirectoryName(stray)));
        Assert.True(Directory.Exists(busy));
        Assert.True(Directory.Exists(folder), "a restart deleted the frames of a cancelled render");
        Assert.True(after.CanGoOn(id));
        await after.GoOn(id)!;
        Assert.Equal(Path.Combine(folder, PlanOutputs.FramesFolderName), again.Options.Single().FramesDirectory);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task App_AQueueInMemoryOnly_TakesTheFramesItKeptWithItWhenItShutsDown()
    {
        var inner = new Service();
        var queue = new RenderQueue();
        var service = new QueuedRenderService(inner, queue, Root);
        var (_, folder) = await CancelledRender(service, inner);
        Assert.True(Directory.Exists(folder));
        queue.Dispose();
        Assert.False(Directory.Exists(folder), "nothing can go on with them after it");
    }

    [Fact]
    public async Task App_AnEndedJobTheQueueForgets_TakesItsFramesWithIt()
    {
        var inner = new Service { Work = _ => Task.FromResult(new RenderResult { FailureKind = RenderFailureKind.Cancelled }) };
        using var queue = new RenderQueue();
        var service = new QueuedRenderService(inner, queue, Root);
        for (int i = 0; i <= RenderQueue.KeptEnded; i++) await service.RenderAsync(_spec, Source(), new RenderOptions());
        Assert.Equal(RenderQueue.KeptEnded, queue.Jobs.Count);
        Assert.False(Directory.Exists(Path.GetDirectoryName(inner.Options[0].FramesDirectory)), "the forgotten job's frames are left behind");
        Assert.True(Directory.Exists(Path.GetDirectoryName(inner.Options[^1].FramesDirectory)));
    }

    // ---- the folder worker ----

    private string Inbox => Path.Combine(_dir, "inbox");
    private string Outbox => Path.Combine(_dir, "outbox");
    private string Scratch => Path.Combine(_dir, "scratch");

    private string BundleInInbox(string name, Action<JsonObject>? editPlan = null)
    {
        string lox = Path.Combine(_dir, "small.lox");
        if (!File.Exists(lox)) LoxWriter.WriteFile(InventedCave.Build(InventedCaveSize.Small), lox);
        var source = new ResolvedModelSource { Path = lox, Format = CaveSourceFormat.Lox, Kind = ModelSourceKind.ExternalFile };
        var content = RenderBundleWriter.FromModel(source, PlanFixtures.Preset("Orbit showcase") with
        {
            Output = new OutputSpec { Kind = OutputKind.Video, Width = 96, Height = 64, BaseName = "clip" },
            Animation = new AnimationSpec { Fps = 8, DurationSeconds = 1 },
        }, Path.Combine(_dir, "work-" + name));
        Directory.CreateDirectory(Inbox);
        string zip = Path.Combine(Inbox, name + ".zip");
        RenderBundleWriter.WriteZip(content, zip);
        if (editPlan is not null)
        {
            using var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Update);
            var entry = archive.GetEntry(name + "/" + ScenePlanSerializer.FileName)!;
            JsonObject plan;
            using (var reader = new StreamReader(entry.Open())) plan = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
            entry.Delete();
            editPlan(plan);
            using var writer = new StreamWriter(archive.CreateEntry(name + "/" + ScenePlanSerializer.FileName).Open());
            writer.Write(plan.ToJsonString());
        }
        return zip;
    }

    private RenderWorker Worker(RenderNodeTests.FakeBlender blender, TimeSpan? maxTime = null) => new(
        new BlenderLocator(new RenderNodeTests.FakeProbe()), new BlenderRunner(blender),
        new RenderWorkerOptions { Inbox = Inbox, Outbox = Outbox, Scratch = Scratch, MaxTime = maxTime ?? TimeSpan.FromHours(1), Poll = TimeSpan.FromMilliseconds(100) },
        () => typeof(JobCleanupTests).Assembly.Location);

    private string Part(string job, string part) => Path.Combine(Scratch, job, part);

    private async Task WhenFramesAre(string job, int count)
    {
        string frames = Part(job, PlanOutputs.FramesFolderName);
        await WaitFor(() => Directory.Exists(frames) && Directory.GetFiles(frames).Length >= count);
    }

    [Fact]
    public async Task Folder_AJobThatSucceeds_TakesItsZipAndScratchWithIt()
    {
        string zip = BundleInInbox("ok");
        var record = await Worker(new RenderNodeTests.FakeBlender(frames: 2)).ProcessAsync(zip, CancellationToken.None);
        Assert.Equal(RenderJobState.Succeeded, record.State);
        Assert.False(File.Exists(zip));
        Assert.False(Directory.Exists(Path.Combine(Scratch, "ok")));
    }

    [Fact]
    public async Task Folder_ARefusedBundle_LeavesNothing()
    {
        string zip = BundleInInbox("bad", plan => plan["moduleFolders"] = new JsonArray("modules"));
        var record = await Worker(new RenderNodeTests.FakeBlender(frames: 2)).ProcessAsync(zip, CancellationToken.None);
        Assert.Equal(RenderNodeFailure.Refused, record.Result!.FailureKind);
        Assert.False(File.Exists(zip));
        Assert.False(Directory.Exists(Path.Combine(Scratch, "bad")));
    }

    [Fact]
    public async Task Folder_AJobThatFailsInBlender_LeavesTheInbox_AndKeepsItsFrames()
    {
        string zip = BundleInInbox("crash");
        var record = await Worker(new RenderNodeTests.FakeBlender(frames: 3, exitCode: 1)).ProcessAsync(zip, CancellationToken.None);
        Assert.Equal(RenderJobState.Failed, record.State);
        Assert.False(File.Exists(zip), "a failed job's zip stays in the inbox, to be taken again at once");
        Assert.NotEmpty(Directory.GetFiles(Part("crash", PlanOutputs.FramesFolderName)));
        Assert.False(Directory.Exists(Part("crash", JobCleanup.BundleFolderName)));
    }

    [Fact]
    public async Task Folder_AJobThatRunsOutOfTime_LeavesTheInbox_AndKeepsItsFrames()
    {
        string zip = BundleInInbox("slow");
        var record = await Worker(new RenderNodeTests.FakeBlender(frames: 600, delayMs: 20), maxTime: TimeSpan.FromSeconds(1))
            .ProcessAsync(zip, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(RenderNodeFailure.TimedOut, record.Result!.FailureKind);
        Assert.False(File.Exists(zip));
        Assert.NotEmpty(Directory.GetFiles(Part("slow", PlanOutputs.FramesFolderName)));
        Assert.False(Directory.Exists(Part("slow", JobCleanup.BundleFolderName)));
    }

    [Fact]
    public async Task Folder_ACancelledJob_KeepsItsZipAndFrames_AndIsDiscardedWhenItsZipIsRemoved()
    {
        string zip = BundleInInbox("stop");
        var worker = Worker(new RenderNodeTests.FakeBlender(frames: 600, delayMs: 20));
        var job = worker.ProcessAsync(zip, CancellationToken.None);
        await WhenFramesAre("stop", 2);
        File.WriteAllText(Path.Combine(Inbox, "stop" + RenderWorker.CancelSuffix), "");
        var record = await job.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(RenderJobState.Cancelled, record.State);
        Assert.True(File.Exists(zip), "a cancel took the job's zip out of the inbox");
        Assert.NotEmpty(Directory.GetFiles(Part("stop", PlanOutputs.FramesFolderName)));
        Assert.False(Directory.Exists(Part("stop", JobCleanup.BundleFolderName)));
        Assert.Empty(worker.DiscardRemoved());

        // The user takes the zip away, its cancel file left: the job will not go on.
        File.Delete(zip);
        Assert.Equal(["stop"], worker.DiscardRemoved());
        Assert.False(Directory.Exists(Path.Combine(Scratch, "stop")));
    }

    [Fact]
    public async Task Folder_AWorkerStoppedInTheMiddleOfAJob_KeepsAllOfIt()
    {
        string zip = BundleInInbox("halt");
        using var stop = new CancellationTokenSource();
        var job = Worker(new RenderNodeTests.FakeBlender(frames: 600, delayMs: 20)).ProcessAsync(zip, stop.Token);
        await WhenFramesAre("halt", 2);
        stop.Cancel();
        var record = await job.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(RenderJobState.Cancelled, record.State);
        Assert.True(File.Exists(zip));
        Assert.True(Directory.Exists(Part("halt", JobCleanup.BundleFolderName)));
        Assert.NotEmpty(Directory.GetFiles(Part("halt", PlanOutputs.FramesFolderName)));
    }
}
