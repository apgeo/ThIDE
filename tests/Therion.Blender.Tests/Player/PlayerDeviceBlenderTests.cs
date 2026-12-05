// The Cycles device cascade, in a real Blender, on an invented cave, on a computer without a
// graphics card: the extra module gpu_double stands in for the cards (which backends list one, and
// which then fail as the render starts, as OptiX does when the driver's OptiX library does not
// suit Blender's kernels). Opt-in like the other Blender tests (THIDE_BLENDER_SMOKE=1).

using System.Text.Json;
using Therion.Blender.Execution;
using Therion.Blender.Plan;
using Therion.Blender.Player;
using Therion.Blender.Tests.SceneProbe;

namespace Therion.Blender.Tests.Player;

public class PlayerDeviceBlenderTests
{
    private static readonly Lazy<ProbeAssets> Small = new(() =>
        SceneProbeRunner.Prepare("device-small", InventedCave.Build(InventedCaveSize.Small)));

    private const int Frames = 3;

    /// <summary>A short orbit in Cycles with one sample, and a title: two stages, the first into
    /// numbered frames that a render cut short goes on from.</summary>
    private static SceneSpec Orbit => PlanFixtures.Preset("Orbit showcase") with
    {
        Labels = new LabelsSpec { Overlays = new OverlaySpec { Title = "Invented Cave" } },
        Engine = new EngineSpec { Kind = RenderEngineKind.Cycles, Samples = 1, Denoise = false, Gpu = GpuMode.Auto },
        Camera = new CameraSpec { Template = CameraTemplate.Orbit, Orbit = new OrbitParams { Revolutions = 0.25 } },
        Animation = new AnimationSpec { Fps = 8, DurationSeconds = Frames / 8.0 },
        Output = new OutputSpec { Kind = OutputKind.FrameSequence, Width = 64, Height = 36, BaseName = "clip" },
    };

    private static PlayerJob Job(string name, PlanDevice device, string[] listed, string[] fails)
        => JobAndPlan(name, device, listed, fails).Job;

    private static (ScenePlan Plan, PlayerJob Job) JobAndPlan(string name, PlanDevice device, string[] listed, string[] fails)
        => PlayerRunner.WriteJob("device-" + name, Small.Value, Orbit, plan => plan with
        {
            Features = ["gpu_double", .. plan.Features],
            Sections = new(plan.Sections ?? [])
            {
                ["gpu_double"] = JsonSerializer.SerializeToElement(new { listed, fails }),
            },
            Look = plan.Look with { Device = device },
        });

    private static string StageFrame(PlayerJob job, int number) => Path.Combine(job.Folder, "frames", $"frame_{number:0000}.png");

    private static async Task<string> RunFrames(PlayerJob job, int expectedExit = 0)
    {
        var (exitCode, log) = await PlayerRunner.RunAsync(
            job.ScriptPath, "--stage", "frames", "--modules", PlayerRunner.ExtraModules);
        Assert.True(exitCode == expectedExit,
            $"exit code {exitCode}, expected {expectedExit}: {PlayerRunner.Reported(log, "error").FirstOrDefault()}\n  logs: {job.Folder}");
        return log;
    }

    private static void AssertEveryFrameIsWhole(PlayerJob job)
    {
        for (int frame = 1; frame <= Frames; frame++)
            Assert.True(new FileInfo(StageFrame(job, frame)).Length > 0, $"frame {frame} is empty; logs: {job.Folder}");
    }

    [BlenderFact]
    public async Task ARenderThatOptixFailsAsItStarts_IsRenderedAgainOnCuda_AndTheRunnerCallsItASuccess()
    {
        var (plan, job) = JobAndPlan("optix-fails", PlanDevice.Auto, ["OPTIX", "CUDA"], ["OPTIX"]);

        // As the application runs it: one Blender for both stages, its output read by the runner.
        var result = await new BlenderRunner(new RealBlenderProcessLauncher()).RunAsync(
            SceneProbeRunner.Blender,
            new RenderJob(job.ScriptPath, job.Folder, plan.OutputFrameCount, Orbit.Output with { OutputDirectory = job.Folder })
            {
                ScriptArguments = ["--modules", PlayerRunner.ExtraModules, "--keep-frames"],
            },
            progress: null);

        Assert.True(result.Succeeded, $"{result.FailureKind}: {result.ErrorMessage}\n  logs: {job.Folder}");
        string log = await File.ReadAllTextAsync(result.JobLogPath!);
        Assert.Equal(["OPTIX"], PlayerRunner.Reported(log, "gpu-double-failed"));
        Assert.Equal(["OPTIX", "CUDA"], PlayerRunner.Reported(log, "device"));
        Assert.Empty(PlayerRunner.Reported(log, "render-cancel"));
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("OptiX failed to render (Error: Unable to compile OptiX kernels", warning);
        Assert.EndsWith("rendering on CUDA instead", warning);
        // The frame the failed start left empty was rendered again, with the others.
        AssertEveryFrameIsWhole(job);
        Assert.Equal(Frames, Directory.GetFiles(job.Folder, "clip_*.png").Length);
    }

    [BlenderFact]
    public async Task AnExplicitOptix_ThatFailsAsItStarts_IsRenderedAgainOnCuda_FromAnEmptyFrame()
    {
        var job = Job("optix-named-fails", PlanDevice.Optix, ["OPTIX", "CUDA"], ["OPTIX"]);

        string log = await RunFrames(job);

        Assert.Equal(["OPTIX", "CUDA"], PlayerRunner.Reported(log, "device"));
        Assert.Single(PlayerRunner.Reported(log, "warning"));
        AssertEveryFrameIsWhole(job);
    }

    [BlenderFact]
    public async Task AnOptixFailure_WithoutCuda_FailsAsBefore_AndIsCalledCancelled()
    {
        var job = Job("optix-fails-no-cuda", PlanDevice.Auto, ["OPTIX"], ["OPTIX"]);

        string log = await RunFrames(job, expectedExit: 64);

        Assert.Equal(["OPTIX"], PlayerRunner.Reported(log, "device"));
        Assert.Equal(["1"], PlayerRunner.Reported(log, "render-cancel"));
        Assert.Contains("Unable to compile OptiX kernels", Assert.Single(PlayerRunner.Reported(log, "error")));
        Assert.Empty(PlayerRunner.Reported(log, "warning"));
    }

    [BlenderFact]
    public async Task ACudaThatFails_IsNotRetried()
    {
        // Only OptiX is retried: a failure on CUDA has nowhere better to go.
        var job = Job("cuda-fails", PlanDevice.Cuda, ["CUDA"], ["CUDA"]);

        string log = await RunFrames(job, expectedExit: 64);

        Assert.Equal(["CUDA"], PlayerRunner.Reported(log, "device"));
        Assert.Single(PlayerRunner.Reported(log, "gpu-double-failed"));
    }

    [BlenderFact]
    public async Task AnExplicitOptix_ThatListsNoCard_FallsBackToCuda_NotToTheCpu()
    {
        var job = Job("optix-unlisted", PlanDevice.Optix, ["CUDA"], []);

        string log = await RunFrames(job);

        Assert.Equal(["CUDA"], PlayerRunner.Reported(log, "device"));
        Assert.Equal(["look.device: this computer has no OPTIX device; rendering on CUDA"], PlayerRunner.Reported(log, "warning"));
        AssertEveryFrameIsWhole(job);
    }

    [BlenderFact]
    public async Task ANamedDevice_ThatListsNoCard_FallsBackToTheCpu_WithAWarning_AndAutoWithout()
    {
        var named = Job("cuda-unlisted", PlanDevice.Cuda, [], []);
        string log = await RunFrames(named);
        Assert.Equal(["CPU"], PlayerRunner.Reported(log, "device"));
        Assert.Equal(["look.device: this computer has no CUDA device; rendering on the CPU"], PlayerRunner.Reported(log, "warning"));

        var auto = Job("auto-unlisted", PlanDevice.Auto, [], []);
        log = await RunFrames(auto);
        Assert.Equal(["CPU"], PlayerRunner.Reported(log, "device"));
        Assert.Empty(PlayerRunner.Reported(log, "warning"));
        AssertEveryFrameIsWhole(auto);
    }
}
