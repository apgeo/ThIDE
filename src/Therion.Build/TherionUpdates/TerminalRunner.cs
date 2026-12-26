// Runs one shell command in a terminal window that the user sees: a package manager asks there for the
// password and for a yes, and shows what it does. ThIDE neither sees nor passes on the password.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Therion.Build.TherionUpdates;

public interface ITerminalRunner
{
    /// <summary>There is a terminal ThIDE can open here.</summary>
    bool Available { get; }

    /// <summary>Opens a terminal, runs <paramref name="command"/> in it and waits until it ends. Returns its
    /// exit code, or null when no terminal opened or the wait timed out. Closing the window ends the command.</summary>
    Task<int?> RunAsync(string command, CancellationToken ct = default);
}

public sealed class TerminalRunner : ITerminalRunner
{
    // Debian's x-terminal-emulator is the terminal the user chose; the others are what each desktop installs.
    private static readonly (string Path, string RunOption)[] LinuxTerminals =
    [
        ("/usr/bin/x-terminal-emulator", "-e"),
        ("/usr/bin/ptyxis", "--"),
        ("/usr/bin/gnome-terminal", "--"),
        ("/usr/bin/kgx", "--"),
        ("/usr/bin/konsole", "-e"),
        ("/usr/bin/xfce4-terminal", "-x"),
        ("/usr/bin/xterm", "-e"),
    ];

    private readonly string _folder;

    /// <param name="folder">A folder of the user's own, for the script the terminal runs.</param>
    public TerminalRunner(string folder) => _folder = folder;

    /// <summary>How long a command may take (Homebrew compiles Therion).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromHours(2);

    internal Func<string, bool> FileExists { get; init; } = File.Exists;
    internal bool Mac { get; init; } = OperatingSystem.IsMacOS();
    internal bool Windows { get; init; } = OperatingSystem.IsWindows();

    public bool Available => FindTerminal("") is not null;

    /// <summary>The program and arguments that run <paramref name="script"/> in a new terminal window, or null.</summary>
    internal (string File, string[] Args)? FindTerminal(string script)
    {
        if (Windows) return null;
        if (Mac) return ("/usr/bin/open", ["-a", "Terminal", script]);
        foreach (var (path, option) in LinuxTerminals)
            if (FileExists(path)) return (path, [option, "/bin/sh", script]);
        return null;
    }

    /// <summary>The script: shows the command, runs it, writes its exit code to <paramref name="marker"/>
    /// (also when the window is closed) and keeps the window open until Enter is pressed.</summary>
    internal static string Script(string command, string marker) => string.Join('\n',
        "#!/bin/sh",
        // Homebrew's folders are not in every shell's PATH.
        "PATH=\"$PATH:/opt/homebrew/bin:/usr/local/bin\"; export PATH",
        "code=130",
        $"finish() {{ echo \"$code\" > {Quote(marker + ".part")} && mv {Quote(marker + ".part")} {Quote(marker)}; }}",
        "trap finish EXIT",
        "trap 'exit 130' HUP INT TERM",
        $"printf '%s\\n\\n' {Quote("$ " + command)}",
        command,
        "code=$?",
        "finish",
        "trap - EXIT HUP INT TERM",
        "printf '\\n[%s] Press Enter to close this window. ' \"$code\"",
        "read -r _",
        "");

    private static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    public async Task<int?> RunAsync(string command, CancellationToken ct = default)
    {
        // A new name each time, so a window left open from before cannot report for this one.
        var run = Path.Combine(_folder, "terminal-" + Guid.NewGuid().ToString("N"));
        var script = run + ".command";   // the ending macOS opens in Terminal
        var marker = run + ".done";
        if (FindTerminal(script) is not { } terminal) return null;
        try
        {
            Directory.CreateDirectory(_folder);
            await File.WriteAllTextAsync(script, Script(command, marker), ct).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var psi = new ProcessStartInfo(terminal.File) { UseShellExecute = false, WorkingDirectory = _folder };
            foreach (var a in terminal.Args) psi.ArgumentList.Add(a);
            // Not waited for: many terminals hand the window to a process that already runs, and return at once.
            using var started = Process.Start(psi);
            if (started is null) return null;

            var clock = Stopwatch.StartNew();
            while (!File.Exists(marker))
            {
                if (clock.Elapsed > Timeout) return null;
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            return int.TryParse(await File.ReadAllTextAsync(marker, ct).ConfigureAwait(false), out var code) ? code : null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException) { return null; }
        finally
        {
            // The shell has read past the command by now; it keeps its open file until the window closes.
            foreach (var f in new[] { script, marker, marker + ".part" }) Mapiah.MapiahManagedStore.TryDeleteFile(f);
        }
    }
}
