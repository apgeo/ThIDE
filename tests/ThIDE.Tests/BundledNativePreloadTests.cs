using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ThIDE.Services;
using Xunit;

namespace ThIDE.Tests;

/// <summary>
/// The Linux start-up guard that loads the bundled HarfBuzz and PDFium with immediate binding, so a
/// system HarfBuzz/FreeType loaded later by FreeType cannot take over their internal calls.
/// </summary>
public class BundledNativePreloadTests
{
    [Fact]
    public void CandidatePaths_SearchDirectoriesFirst_ThenAppFolderAndRuntimesFolders()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "thide-app");
        var native = Path.Combine(baseDir, "runtimes", "linux-x64", "native");
        var searchDirs = string.Join(Path.PathSeparator, native + Path.DirectorySeparatorChar, baseDir, "");
        const string lib = BundledNativePreload.HarfBuzz;

        var paths = BundledNativePreload.CandidatePaths(lib, searchDirs, baseDir, "linux-x64").ToList();

        Assert.Equal(
            new[]
            {
                Path.Combine(native, lib),
                Path.Combine(baseDir, lib),
                Path.Combine(baseDir, "runtimes", "linux", "native", lib),
            },
            paths);
    }

    [Fact]
    public void CandidatePaths_WithoutSearchDirectories_FallsBackToAppFolder()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "thide-app");
        const string lib = BundledNativePreload.Pdfium;

        var paths = BundledNativePreload.CandidatePaths(lib, null, baseDir, "linux-arm64").ToList();

        Assert.Equal(Path.Combine(baseDir, lib), paths[0]);
        Assert.Equal(Path.Combine(baseDir, "runtimes", "linux-arm64", "native", lib), paths[1]);
        Assert.Equal(Path.Combine(baseDir, "runtimes", "linux", "native", lib), paths[2]);
    }

    [Fact]
    public void BindBundledLibraries_FindsBothBundledLibrariesOnLinux_AndIsANoOpElsewhere()
    {
        var loaded = BundledNativePreload.BindBundledLibraries();
        if (OperatingSystem.IsLinux())
            Assert.Equal(BundledNativePreload.LibraryFileNames, loaded);
        else
            Assert.Empty(loaded);
    }

    // The guard only works when it runs before anything can load the system libraries: keep it the
    // first statement of Main.
    [Fact]
    public void The_guard_is_the_first_statement_of_Main()
    {
        var program = Path.Combine(RepoRoot(), "ThIDE", "Program.cs");
        var text = File.ReadAllText(program);
        int main = text.IndexOf("static void Main(", StringComparison.Ordinal);
        Assert.True(main >= 0, "Main not found");
        var body = text[(text.IndexOf('{', main) + 1)..];
        var firstStatement = body.Split('\n')
            .Select(l => l.Trim())
            .First(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal));
        Assert.Equal("Services.BundledNativePreload.BindBundledLibraries();", firstStatement);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
