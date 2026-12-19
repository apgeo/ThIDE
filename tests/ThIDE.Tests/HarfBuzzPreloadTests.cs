using System;
using System.IO;
using System.Linq;
using ThIDE.Services;
using Xunit;

namespace ThIDE.Tests;

/// <summary>
/// The Linux start-up guard that loads the bundled HarfBuzz with immediate binding, so a system
/// HarfBuzz loaded later by FreeType cannot take over its internal calls.
/// </summary>
public class HarfBuzzPreloadTests
{
    [Fact]
    public void CandidatePaths_SearchDirectoriesFirst_ThenAppFolderAndRuntimesFolder()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "thide-app");
        var native = Path.Combine(baseDir, "runtimes", "linux-x64", "native");
        var searchDirs = string.Join(Path.PathSeparator, native + Path.DirectorySeparatorChar, baseDir, "");

        var paths = HarfBuzzPreload.CandidatePaths(searchDirs, baseDir, "linux-x64").ToList();

        Assert.Equal(
            new[]
            {
                Path.Combine(native, HarfBuzzPreload.LibraryFileName),
                Path.Combine(baseDir, HarfBuzzPreload.LibraryFileName),
            },
            paths);
    }

    [Fact]
    public void CandidatePaths_WithoutSearchDirectories_FallsBackToAppFolder()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "thide-app");

        var paths = HarfBuzzPreload.CandidatePaths(null, baseDir, "linux-arm64").ToList();

        Assert.Equal(Path.Combine(baseDir, HarfBuzzPreload.LibraryFileName), paths[0]);
        Assert.Equal(Path.Combine(baseDir, "runtimes", "linux-arm64", "native", HarfBuzzPreload.LibraryFileName), paths[1]);
    }

    [Fact]
    public void BindBundledHarfBuzz_FindsTheBundledLibraryOnLinux_AndIsANoOpElsewhere()
    {
        Assert.Equal(OperatingSystem.IsLinux(), HarfBuzzPreload.BindBundledHarfBuzz());
    }
}
