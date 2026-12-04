// One disk preflight for every way of rendering: the needs of a stage are added up volume by
// volume, so frames on one disk and the movie on another are each checked where they land, and
// two needs on one disk are checked together.

using Therion.Blender.Execution;

namespace Therion.Blender.Tests;

public class DiskPreflightNeedsTests
{
    private static string VolumeOfTestPath(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries)[0];

    [Fact]
    public void NeedsOnOneVolume_AreAddedUp()
    {
        // 600 + 600 bytes on one volume with 1500 free: each alone fits (×1.5 = 900), together not.
        var needs = new[] { new DiskNeed("/a/frames", 600), new DiskNeed("/a/out", 600) };
        string? problem = DiskPreflight.Check(needs, _ => 1500, VolumeOfTestPath);
        Assert.NotNull(problem);
        Assert.Contains("needs about", problem);
    }

    [Fact]
    public void NeedsOnTwoVolumes_AreEachCheckedWhereTheyLand()
    {
        var needs = new[] { new DiskNeed("/a/frames", 600), new DiskNeed("/b/out", 600) };
        Assert.Null(DiskPreflight.Check(needs, _ => 1000, VolumeOfTestPath));
        string? problem = DiskPreflight.Check(needs, folder => folder.StartsWith("/b", StringComparison.Ordinal) ? 100 : 1_000_000, VolumeOfTestPath);
        Assert.NotNull(problem);
        Assert.Contains("on b", problem);
    }

    [Fact]
    public void AVolumeWhoseFreeSpaceIsUnknown_Passes_AndNothingNeededPasses()
    {
        Assert.Null(DiskPreflight.Check([new DiskNeed("/a/x", long.MaxValue / 4)], _ => null, VolumeOfTestPath));
        Assert.Null(DiskPreflight.Check([new DiskNeed("/a/x", 0), new DiskNeed("", 5)], _ => 1, VolumeOfTestPath));
    }

    [Fact]
    public void TheVolumeOfAPath_IsTheSameForTwoFoldersBesideEachOther()
    {
        string root = Path.GetTempPath();
        Assert.Equal(DiskPreflight.VolumeOf(Path.Combine(root, "x", "frames")), DiskPreflight.VolumeOf(Path.Combine(root, "x", "out", "movie")));
    }

    [Fact]
    public async Task TheRunner_ChecksTheNeedsOfTheStagesAfterIt_OnTheirOwnVolume()
    {
        // The job itself fits; the movie a later stage writes into another folder does not.
        string dir = Directory.CreateTempSubdirectory("thide-preflight-").FullName;
        try
        {
            bool launched = false;
            var runner = new BlenderRunner(
                new CountingLauncher(() => launched = true),
                _ => 200_000_000L);
            var job = new RenderJob(Path.Combine(dir, "render.py"), dir, 2,
                new OutputSpec { Kind = OutputKind.FrameSequence, Width = 64, Height = 64, BaseName = "frame_", OutputDirectory = dir })
            {
                DiskNeeds = [new DiskNeed(Path.Combine(dir, "movie"), 1_000_000_000L)],
            };
            var result = await runner.RunAsync(new BlenderInstallation("/fake/blender", new BlenderVersion(4, 5, 0)), job);
            Assert.Equal(RenderFailureKind.DiskSpace, result.FailureKind);
            Assert.False(launched);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class CountingLauncher(Action started) : IBlenderProcessLauncher
    {
        public IBlenderProcess Start(string executablePath, IReadOnlyList<string> arguments, string workingDirectory)
        {
            started();
            throw new InvalidOperationException("no Blender in this test");
        }
    }
}
