// Running a command in a terminal window: which terminal, and what the script reports. No window opens
// here: the script runs in /bin/sh, as the terminal would run it.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Therion.Build.TherionUpdates;

namespace Therion.Build.Tests;

public class TerminalRunnerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide term's " + Guid.NewGuid().ToString("N"));
    public TerminalRunnerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void The_users_own_terminal_comes_first()
    {
        var t = new TerminalRunner(_dir) { Windows = false, Mac = false, FileExists = f => f is "/usr/bin/x-terminal-emulator" or "/usr/bin/konsole" };
        Assert.Equal("/usr/bin/x-terminal-emulator", t.FindTerminal("s")!.Value.File);
        t = new TerminalRunner(_dir) { Windows = false, Mac = false, FileExists = f => f == "/usr/bin/gnome-terminal" };
        Assert.Equal(new[] { "--", "/bin/sh", "s" }, t.FindTerminal("s")!.Value.Args);
    }

    [Fact]
    public async Task Without_a_terminal_nothing_runs()
    {
        var t = new TerminalRunner(_dir) { Windows = false, Mac = false, FileExists = _ => false };
        Assert.False(t.Available);
        Assert.Null(await t.RunAsync("true"));
        Assert.False(new TerminalRunner(_dir) { Windows = true }.Available);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Theory]
    [InlineData("true && true", "0")]
    [InlineData("true && (exit 7)", "7")]
    public async Task The_script_reports_how_the_command_ended(string command, string code)
    {
        if (OperatingSystem.IsWindows()) return;
        var marker = Path.Combine(_dir, "done");
        var script = Path.Combine(_dir, "s.command");
        await File.WriteAllTextAsync(script, TerminalRunner.Script(command, marker));
        using var p = Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { script }, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        p.StandardInput.Close();   // "Enter"
        var shown = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        Assert.Contains("$ " + command, shown);
        Assert.Equal(code, (await File.ReadAllTextAsync(marker)).Trim());
    }

    [Fact]
    public async Task A_closed_window_is_reported_too()
    {
        if (OperatingSystem.IsWindows()) return;
        var marker = Path.Combine(_dir, "done");
        var script = Path.Combine(_dir, "s.command");
        await File.WriteAllTextAsync(script, TerminalRunner.Script("kill -HUP $$; sleep 1", marker));
        using var p = Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { script }, RedirectStandardOutput = true })!;
        await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        Assert.Equal("130", (await File.ReadAllTextAsync(marker)).Trim());
    }
}
