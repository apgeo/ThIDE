using System.Diagnostics;
using Therion.Build;
using Therion.Processing.Abstractions;

namespace Therion.Build.Tests;

// Therion 6.4.1: a failed run by an older Therion gets advice to upgrade (TH_BUILD_004), and an
// initialization file that still sets the dropped convert-path / identify-path gets advice to
// delete the line (TH_BUILD_005). A shell stands in for Therion, so none needs to be installed.
public class TherionVersionNoticeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thv_" + Guid.NewGuid().ToString("N"));
    private readonly string _entry;

    public TherionVersionNoticeTests()
    {
        Directory.CreateDirectory(_dir);
        _entry = Path.Combine(_dir, "thconfig");
        File.WriteAllText(_entry, "");
    }

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    private sealed class FixedLocator(string? version) : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<ToolInfo?>(new ToolInfo(toolId, "/opt/fake/therion", version, "test"));
    }

    // Runs a shell that prints `line` on stderr and exits with `exitCode`, in Therion's place.
    private static TherionCompileOptions Shell(string line, int exitCode) => TherionCompileOptions.Default with
    {
        ConfigureProcess = psi =>
        {
            var p = new ProcessStartInfo
            {
                WorkingDirectory = psi.WorkingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (OperatingSystem.IsWindows())
            {
                p.FileName = "cmd.exe";
                p.ArgumentList.Add("/c");
                p.ArgumentList.Add($"echo {line} 1>&2 & exit /b {exitCode}");
            }
            else
            {
                p.FileName = "/bin/sh";
                p.ArgumentList.Add("-c");
                p.ArgumentList.Add($"echo '{line}' >&2; exit {exitCode}");
            }
            return p;
        },
    };

    [Theory]
    [InlineData("6.4.0", "6.4.0")]
    [InlineData("6.3.4", "6.3.4")]
    [InlineData("6.4", "6.4.0")]
    [InlineData("v6.2.1", "6.2.1")]
    [InlineData("6.4.0-12-gabcdef", "6.4.0")]
    [InlineData("6.4.1", "6.4.1")]
    [InlineData("6.4.2", null)]
    [InlineData("7.0.0", null)]
    [InlineData("unknown", null)]
    [InlineData(null, null)]
    public void Older_than_target_reads_the_leading_release(string? installed, string? expected) =>
        Assert.Equal(expected, TherionCompiler.OlderThanTarget(installed)?.ToString());

    [Fact]
    public async Task A_failed_run_by_an_older_Therion_advises_upgrading()
    {
        var result = await new TherionCompiler(new FixedLocator("6.4.0"))
            .CompileAsync(_entry, Shell("therion: error -- unknown leg flag -- artificial", 1));

        var note = Assert.Single(result.Diagnostics, d => d.Code.Value == TherionCompiler.OlderTherionCode);
        Assert.Contains("6.4.0", note.Message);
        Assert.Contains("6.4.2", note.Message);
    }

    [Theory]
    [InlineData("6.4.0", 0)]     // older, but the run succeeded
    [InlineData("6.4.2", 1)]     // failed, but Therion is current
    [InlineData(null, 1)]        // failed, version unknown
    public async Task No_upgrade_advice_otherwise(string? version, int exitCode)
    {
        var result = await new TherionCompiler(new FixedLocator(version))
            .CompileAsync(_entry, Shell("done", exitCode));

        Assert.DoesNotContain(result.Diagnostics, d => d.Code.Value == TherionCompiler.OlderTherionCode);
    }

    [Theory]
    [InlineData("convert-path")]
    [InlineData("identify-path")]
    public async Task A_dropped_initialization_command_is_explained(string command)
    {
        var result = await new TherionCompiler(new FixedLocator("6.4.2")).CompileAsync(_entry,
            Shell($"therion: error -- therion.ini [3] -- invalid initialization command -- {command}", 1));

        var note = Assert.Single(result.Diagnostics, d => d.Code.Value == TherionCompiler.RemovedInitCommandCode);
        Assert.Contains(command, note.Message);
        Assert.Contains("therion.ini", note.Message);
    }
}
