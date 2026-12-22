// A render service whose renders wait their turn in a RenderQueue: whoever asks (a panel, an agent)
// gets the same service, and a second render waits for the first instead of being refused. Exports
// start no Blender and do not wait. Each render keeps its frames in a folder of the queue's, so that
// a render a restart cut short goes on with them when the queue starts it again. The job's record
// keeps the render's options whole, so that it goes on as it was asked for. What the folder keeps
// when the job ends is the one table's (JobCleanup), however the job was started: a job that
// succeeded takes it with it; a cancelled or failed one keeps its frames, to go on with
// (RenderQueue.GoOn) or to be discarded (RenderQueue.Discard), which takes them away.

using Therion.Blender.Sources;
using Therion.Cave3D;

namespace Therion.Blender.Execution;

/// <summary>An <see cref="IBlenderRenderService"/> that renders one job at a time, in turn.</summary>
public sealed class QueuedRenderService : IBlenderRenderService, IRenderEstimator
{
    private readonly IBlenderRenderService _inner;
    private readonly string? _framesRoot;

    /// <param name="inner">The service that renders.</param>
    /// <param name="queue">The queue the renders wait in.</param>
    /// <param name="framesRoot">Where each render keeps its frames (a folder per job) when it
    /// does not name a frames folder itself; null keeps them where the service would.</param>
    public QueuedRenderService(IBlenderRenderService inner, RenderQueue queue, string? framesRoot = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(queue);
        _inner = inner;
        Queue = queue;
        _framesRoot = framesRoot;
        Queue.Replayer = Replay;
        Queue.JobEnded += (_, job) => Clean(job, Ending(job));
        Queue.JobRemoved += (_, job) => Clean(job, JobEnding.Discarded);
        RemoveStrayFolders();
    }

    public RenderQueue Queue { get; }

    public Task<RenderResult> RenderAsync(
        SceneSpec spec, RenderSource source, RenderOptions options, IProgress<RenderProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        string id = NewId();
        var placed = WithFrames(options, id);
        var request = Request(options, spec.Output.BaseName, source, placed) with { Spec = SceneSpecSerializer.Write(spec) };
        return RunAsync(id, request, placed, (p, t) => _inner.RenderAsync(spec, source, placed, p, t), progress, ct);
    }

    public Task<RenderResult> RenderStoryboardAsync(
        Storyboard storyboard, RenderSource source, RenderOptions options, IProgress<RenderProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(storyboard);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        string id = NewId();
        var placed = WithFrames(options, id);
        var request = Request(options, storyboard.Output.BaseName, source, placed) with { Storyboard = StoryboardSerializer.Write(storyboard) };
        return RunAsync(id, request, placed, (p, t) => _inner.RenderStoryboardAsync(storyboard, source, placed, p, t), progress, ct);
    }

    /// <summary>The estimate of the service that renders; it does not wait in the queue.</summary>
    public Task<RenderEstimate> EstimateStoryboardAsync(Storyboard storyboard, RenderSource source, RenderOptions options, CancellationToken ct = default)
        => _inner is IRenderEstimator estimator
            ? estimator.EstimateStoryboardAsync(storyboard, source, options, ct)
            : throw new NotSupportedException("The render service makes no estimates.");

    public Task<string> ExportScriptAsync(
        SceneSpec spec, RenderSource source, string outputDir, IProgress<RenderProgress>? progress = null, CancellationToken ct = default,
        bool interactive = false)
        => _inner.ExportScriptAsync(spec, source, outputDir, progress, ct, interactive);

    public Task<RenderExport> ExportAsync(
        SceneSpec spec, RenderSource source, string outputDir, ExportOptions options, IProgress<RenderProgress>? progress = null,
        CancellationToken ct = default)
        => _inner.ExportAsync(spec, source, outputDir, options, progress, ct);

    /// <summary>
    /// Starts again the renders a restart cut short (<see cref="RenderQueue.Interrupted"/>) whose
    /// model is still there: a scene or a film of an external model file, with its frames. Returns
    /// how many were started; the queue says how each ends.
    /// </summary>
    public int ResumeInterrupted() => Queue.Resume(Replay).Count;

    /// <summary>The render a job's request asks for, again; null when it can no longer be made:
    /// its model is gone, or what it renders can no longer be read.</summary>
    private Func<IProgress<RenderProgress>?, CancellationToken, Task<RenderResult>>? Replay(RenderJobRequest request)
    {
        if (request.Model is not { } model || !File.Exists(model)) return null;
        var format = model.EndsWith(".3d", StringComparison.OrdinalIgnoreCase) ? CaveSourceFormat.Survex3d : CaveSourceFormat.Lox;
        var source = new RenderSource(
            new ResolvedModelSource { Path = model, Format = format, Kind = ModelSourceKind.ExternalFile }, request.Leads);
        // A record from before the options were kept whole has only some of them.
        var options = request.Options is { } kept
            ? kept with { FramesDirectory = request.FramesDirectory }
            : new RenderOptions
            {
                Draft = request.Draft,
                KeepFrames = request.KeepFrames,
                FramesDirectory = request.FramesDirectory,
                JobName = request.Name,
                Owner = request.Owner,
            };
        try
        {
            if (request.Spec is { } spec)
            {
                var scene = SceneSpecSerializer.Read(spec);
                return (p, t) => _inner.RenderAsync(scene, source, options, p, t);
            }
            if (request.Storyboard is { } text)
            {
                var film = StoryboardSerializer.Read(text);
                return (p, t) => _inner.RenderStoryboardAsync(film, source, options, p, t);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or System.Text.Json.JsonException
                                       or StoryboardFormatException) { }
        return null;
    }

    private Task<RenderResult> RunAsync(
        string id, RenderJobRequest request, RenderOptions options,
        Func<IProgress<RenderProgress>?, CancellationToken, Task<RenderResult>> work, IProgress<RenderProgress>? progress, CancellationToken ct)
    {
        return Queue.RunAsync(request, work, progress, ct, id);
    }

    /// <summary>The folder the queue gave a job's frames (<c>&lt;framesRoot&gt;/&lt;id&gt;</c>); null
    /// for frames the caller keeps, or keeps elsewhere, which are not the queue's.</summary>
    private string? FolderOf(RenderJobRecord job)
        => _framesRoot is not null && !job.Request.KeepFrames && job.Request.FramesDirectory is { } frames
           && Path.GetDirectoryName(frames) is { } parent && IsUnder(parent, _framesRoot) ? parent : null;

    /// <summary>How a job of the queue ended: a cancel while the queue shuts down is the app
    /// closing (the job goes on at the next start, when the queue keeps its jobs in a file; in
    /// memory only, nothing can go on with it); a job that cannot be made again was refused.</summary>
    private JobEnding Ending(RenderJobRecord job) => job.State switch
    {
        RenderJobState.Succeeded => JobEnding.Succeeded,
        RenderJobState.Cancelled when Queue.IsShutDown => Queue.KeepsJobs ? JobEnding.WorkerStopped : JobEnding.Discarded,
        RenderJobState.Cancelled => JobEnding.CancelledByUser,
        _ when RenderQueue.CannotGoOn(job.Result) => JobEnding.Refused,
        _ => JobEnding.Failed,
    };

    /// <summary>Applies the cleanup table (<see cref="JobCleanup"/>) to the folder the queue gave
    /// a job's frames.</summary>
    private void Clean(RenderJobRecord job, JobEnding ending)
    {
        if (FolderOf(job) is not { } folder) return;
        if (JobCleanup.KeepsFrames(ending, JobMode.App)) return;
        JobCleanup.Apply(JobEnding.Discarded, JobMode.App, folder);
    }

    /// <summary>
    /// Removes the folders under the queue's frames folder that belong to no job the queue knows
    /// (left by a crash, by a second ThIDE whose queue was in memory only, or by a ThIDE from
    /// before jobs kept their frames) and that nothing has written to for
    /// <see cref="StrayAfter"/>: nothing can go on with them. Only the queue that keeps the state
    /// file does, and a folder written to lately is left: a second ThIDE may be rendering into it.
    /// </summary>
    private void RemoveStrayFolders()
    {
        if (_framesRoot is null || !Queue.KeepsJobs || !Directory.Exists(_framesRoot)) return;
        var known = Queue.Jobs.Concat(Queue.Interrupted).Select(FolderOf).OfType<string>()
            .Select(Path.GetFullPath).ToHashSet(StringComparer.Ordinal);
        var before = DateTime.UtcNow - StrayAfter;
        try
        {
            foreach (var folder in new DirectoryInfo(_framesRoot).EnumerateDirectories())
            {
                if (known.Contains(Path.GetFullPath(folder.FullName))) continue;
                // The folder and its frames folder: a frame written changes the latter.
                var newest = folder.EnumerateDirectories().Select(d => d.LastWriteTimeUtc).Append(folder.LastWriteTimeUtc).Max();
                if (newest < before) JobCleanup.Apply(JobEnding.Discarded, JobMode.App, folder.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>How long a folder of no job is left untouched before the queue removes it.</summary>
    public static readonly TimeSpan StrayAfter = TimeSpan.FromDays(1);

    private RenderOptions WithFrames(RenderOptions options, string id)
        => _framesRoot is null || options.FramesDirectory is not null || options.ComposeOnly || options.KeepFrames
            ? options
            : options with { FramesDirectory = Path.Combine(_framesRoot, id, PlanOutputs.FramesFolderName) };

    private static RenderJobRequest Request(RenderOptions options, string baseName, RenderSource source, RenderOptions placed) => new()
    {
        Name = options.JobName ?? baseName,
        Owner = options.Owner,
        Model = source.Model.Path,
        Leads = source.Leads,
        Draft = options.Draft,
        KeepFrames = options.KeepFrames,
        FramesDirectory = placed.FramesDirectory,
        Options = placed,
    };

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    private static bool IsUnder(string path, string root)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative != "." && !Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal);
    }
}
