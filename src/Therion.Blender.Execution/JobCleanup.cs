// One rule for what a render job leaves on disk when it ends, whichever way it came in: the app's
// render queue (QueuedRenderService), the folder worker (RenderWorker) and the render node
// (RenderNodeWorker). A cancel keeps the frames, so that the same job can go on. What a job made
// is deleted only once that way in can no longer go on with it: the job succeeded (its outputs
// were delivered), the user discarded it, a bundle was refused (nothing of it was played), or the
// server cancelled it (its lease is gone, and the server does not hand it back).

namespace Therion.Blender.Execution;

/// <summary>How a render job ended, as far as what it leaves on disk goes.</summary>
public enum JobEnding
{
    /// <summary>It succeeded: its outputs were delivered.</summary>
    Succeeded,

    /// <summary>Blender failed on it (or delivering its outputs did); another try goes on from its frames.</summary>
    Failed,

    /// <summary>Its bundle broke a rule, and nothing of it was played; or, in the app, what it
    /// was asked to render can no longer be read. Another try cannot go on with it.</summary>
    Refused,

    /// <summary>The user cancelled it: in the app, the panel's or an agent's cancel; in the
    /// folder worker, a <c>&lt;job&gt;.cancel</c> file. It goes on when it is taken again.</summary>
    CancelledByUser,

    /// <summary>The server cancelled it (a heartbeat answered <c>cancel</c>): the job is no
    /// longer the node's, and the server does not hand it back.</summary>
    WithdrawnByServer,

    /// <summary>The node lost its lease (the server answered 404, 409 or 410, or no heartbeat got
    /// through): the server may hand the job back to the node, which goes on from its frames.</summary>
    LeaseLost,

    /// <summary>It ran longer than it was allowed; its frames are kept for another try.</summary>
    TimedOut,

    /// <summary>Whatever runs the jobs stopped (the app closed, the worker was stopped): the job
    /// goes on at the next start.</summary>
    WorkerStopped,

    /// <summary>The user discarded it: in the app, <b>Discard</b> on the queue's row (or the
    /// queue forgot it, being past the ended jobs it remembers); in the folder worker, a cancelled
    /// job whose zip was removed from the inbox.</summary>
    Discarded,
}

/// <summary>The way a job came in.</summary>
public enum JobMode
{
    /// <summary>ThIDE's render queue (the panel, MCP).</summary>
    App,

    /// <summary>The folder worker (<c>therion-cli render-worker --inbox</c>).</summary>
    Folder,

    /// <summary>The render node (<c>therion-cli render-worker --server</c>).</summary>
    Node,
}

/// <summary>What a job keeps on disk while it can go on.</summary>
[Flags]
public enum JobParts
{
    None = 0,

    /// <summary>The bundle's zip: in the folder worker the job's zip in the inbox, on a node the
    /// <c>bundle.zip</c> it downloaded (a try that finds it whole does not download it again).</summary>
    Zip = 1,

    /// <summary>The bundle unpacked (<c>bundle/</c>): unpacked again from the zip at each try.</summary>
    Bundle = 2,

    /// <summary>The frames rendered so far (<c>frames/</c>; in the app the queue's folder of the
    /// job): what a job that goes on starts from.</summary>
    Frames = 4,

    /// <summary>The results on their way (a node's <c>out/</c>): composed again from the frames
    /// at each try.</summary>
    Out = 8,

    All = Zip | Bundle | Frames | Out,
}

/// <summary>The one table of what is deleted when a job ends, used by every way in.</summary>
public static class JobCleanup
{
    /// <summary>
    /// What is deleted when a job of <paramref name="mode"/> ends as <paramref name="ending"/>.
    /// <list type="table">
    /// <item>Succeeded, Refused, Discarded, WithdrawnByServer: everything; nothing can go on.</item>
    /// <item>CancelledByUser: the unpacked bundle and the results on their way; the zip and the
    /// frames stay, so that the job goes on when it is taken again.</item>
    /// <item>Failed, TimedOut, LeaseLost: the same; and in the folder worker the zip too, which
    /// takes the job out of the inbox (or the worker would take it again at once): its frames
    /// stay for the same bundle sent again.</item>
    /// <item>WorkerStopped: nothing; the job goes on at the next start.</item>
    /// </list>
    /// The frames a job keeps go after <see cref="RenderWorkerOptions.KeepScratch"/> untouched,
    /// or past <see cref="RenderWorkerOptions.KeepScratchBytes"/>, in the workers; in the app
    /// when the job is discarded, or forgotten past <see cref="RenderQueue.KeptEnded"/> ended jobs.
    /// </summary>
    public static JobParts Deleted(JobEnding ending, JobMode mode) => ending switch
    {
        JobEnding.Succeeded or JobEnding.Refused or JobEnding.Discarded or JobEnding.WithdrawnByServer => JobParts.All,
        JobEnding.WorkerStopped => JobParts.None,
        JobEnding.CancelledByUser => JobParts.Bundle | JobParts.Out,
        JobEnding.Failed or JobEnding.TimedOut or JobEnding.LeaseLost
            => JobParts.Bundle | JobParts.Out | (mode == JobMode.Folder ? JobParts.Zip : JobParts.None),
        _ => throw new ArgumentOutOfRangeException(nameof(ending), ending, "Unknown job ending."),
    };

    /// <summary>Whether a job that ended so keeps its frames, so that it can go on.</summary>
    public static bool KeepsFrames(JobEnding ending, JobMode mode) => (Deleted(ending, mode) & JobParts.Frames) == 0;

    /// <summary>
    /// Deletes what <see cref="Deleted"/> says of a job whose folder is <paramref name="folder"/>
    /// (holding <c>bundle/</c>, <c>frames/</c>, <c>out/</c> and on a node <c>bundle.zip</c>) and
    /// whose zip is <paramref name="zip"/> (null: the folder's <c>bundle.zip</c>). Everything
    /// deleted takes the folder with it. A file that cannot be removed now is left.
    /// </summary>
    public static void Apply(JobEnding ending, JobMode mode, string folder, string? zip = null)
    {
        var parts = Deleted(ending, mode);
        string zipPath = zip ?? Path.Combine(folder, NodeZipName);
        if (parts == JobParts.All)
        {
            if (zip is not null) TryDelete(zip);
            TryDeleteFolder(folder);
            return;
        }
        if (parts.HasFlag(JobParts.Zip))
        {
            TryDelete(zipPath);
            if (zip is null) TryDelete(zipPath + ".part");   // a node's download on its way
        }
        if (parts.HasFlag(JobParts.Bundle)) TryDeleteFolder(Path.Combine(folder, BundleFolderName));
        if (parts.HasFlag(JobParts.Frames)) TryDeleteFolder(Path.Combine(folder, PlanOutputs.FramesFolderName));
        if (parts.HasFlag(JobParts.Out)) TryDeleteFolder(Path.Combine(folder, OutFolderName));
    }

    /// <summary>The bundle unpacked, in a job's folder.</summary>
    public const string BundleFolderName = "bundle";

    /// <summary>A node's results on their way, in a job's folder.</summary>
    public const string OutFolderName = "out";

    /// <summary>The bundle a node downloaded, in a job's folder.</summary>
    public const string NodeZipName = "bundle.zip";

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
