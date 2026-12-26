// Implementation Plan �9bis.1 / �9bis.5. Locator: user overrides first,
// then well-known install locations per OS, then PATH. Version sniffing
// spawns `<exe> --version` with a short timeout.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Therion.Processing.Abstractions;

namespace Therion.Build;

public sealed class ExternalToolLocator : IExternalToolLocator
{
    public const string Therion = "therion";
    public const string Loch = "loch";
    public const string Aven = "aven";
    /// <summary>The Mapiah .th2 sketch editor (a Flutter desktop app the user installs separately).</summary>
    public const string Mapiah = "mapiah";
    /// <summary>Survex <c>dump3d</c> — dumps a .3d model to text.</summary>
    public const string Dump3d = "dump3d";
    /// <summary>Survex <c>extend</c> — makes an extended elevation from a .3d.</summary>
    public const string Extend = "extend";
    /// <summary>Blender (≥ 4.2), used headless by the Blender Animation module to render.</summary>
    public const string Blender = "blender";
    /// <summary>The git command-line tool, for the projects kept in a git repository.</summary>
    public const string Git = "git";

    // GUI viewers/editors: invoking `<exe> --version` actually pops their window open, so
    // we detect them by path only and never spawn them for version sniffing.
    private static readonly HashSet<string> GuiTools =
        new(StringComparer.OrdinalIgnoreCase) { Loch, Aven, Mapiah };

    /// <summary>The <see cref="ToolInfo.Source"/> of a copy ThIDE installed itself (managed Mapiah updates).</summary>
    public const string ManagedSource = "managed";

    private readonly IExternalToolPathOverrides? _overrides;
    private readonly Func<string, string?>? _managedPath;

    public ExternalToolLocator() { }

    public ExternalToolLocator(IExternalToolPathOverrides overrides)
    {
        _overrides = overrides;
    }

    /// <param name="managedPath">The executable of a tool ThIDE installed itself (tool id → path or null).
    /// It is tried after the user's override and before the well-known locations.</param>
    public ExternalToolLocator(IExternalToolPathOverrides? overrides, Func<string, string?>? managedPath)
    {
        _overrides = overrides;
        _managedPath = managedPath;
    }

    public async ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken cancellationToken = default)
    {
        // 1) User override.
        if (_overrides is not null
            && _overrides.Overrides.TryGetValue(toolId, out var overridePath)
            && !string.IsNullOrWhiteSpace(overridePath)
            && File.Exists(overridePath))
        {
            var v = await ResolveVersionAsync(toolId, overridePath, cancellationToken).ConfigureAwait(false);
            return new ToolInfo(toolId, overridePath, v, Source: "override");
        }

        // 1b) A copy ThIDE installed and keeps up to date itself.
        if (_managedPath?.Invoke(toolId) is { Length: > 0 } managed && File.Exists(managed))
        {
            var v = await ResolveVersionAsync(toolId, managed, cancellationToken).ConfigureAwait(false);
            return new ToolInfo(toolId, managed, v, Source: ManagedSource);
        }

        // 2) Well-known.
        foreach (var path in GetCandidatePaths(toolId))
        {
            if (File.Exists(path))
            {
                var v = await ResolveVersionAsync(toolId, path, cancellationToken).ConfigureAwait(false);
                return new ToolInfo(toolId, path, v, Source: "well-known");
            }
        }

        // 3) PATH fallback.
        var envPath = Environment.GetEnvironmentVariable("PATH");
        if (envPath is not null)
        {
            var exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? toolId + ".exe" : toolId;
            foreach (var dir in envPath.Split(Path.PathSeparator))
            {
                // A relative entry (".") is the current directory, which may be a project folder.
                if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathFullyQualified(dir)) continue;
                try
                {
                    var full = Path.Combine(dir, exeName);
                    if (File.Exists(full) && !IsMacGitStub(toolId, full))
                    {
                        var v = await ResolveVersionAsync(toolId, full, cancellationToken).ConfigureAwait(false);
                        return new ToolInfo(toolId, full, v, Source: "PATH");
                    }
                }
                catch { /* skip invalid PATH entries */ }
            }
        }

        return null;
    }

    // Sniff the version unless the tool is a GUI viewer (which we must not spawn).
    // Mapiah's version is read from the version file in its bundle instead (it has no --version).
    private static async Task<string?> ResolveVersionAsync(string toolId, string exe, CancellationToken ct)
    {
        if (string.Equals(toolId, Mapiah, StringComparison.OrdinalIgnoreCase))
            return global::Therion.Build.Mapiah.MapiahVersionReader.Read(exe) is { } mv ? global::Therion.Build.Mapiah.MapiahVersionText.Format(mv) : null;
        return GuiTools.Contains(toolId) ? null : await SniffVersionAsync(exe, ct).ConfigureAwait(false);
    }

    private static async Task<string?> SniffVersionAsync(string exe, CancellationToken ct)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    // therion writes therion.log into its working directory even for --version, so
                    // run it in a folder of our own and never touch the project's log.
                    WorkingDirectory = ProbeDirectory(),
                },
            };
            if (!p.Start()) return null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return null; }
            var stdout = await p.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            var stderr = await p.StandardError.ReadToEndAsync().ConfigureAwait(false);
            var text = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            if (string.IsNullOrWhiteSpace(text)) return null;
            // First non-empty line, trimmed; pull a version-like token if present.
            var firstLine = text.Split('\n', 2)[0].Trim();
            var m = Regex.Match(firstLine, @"\d+(\.\d+){1,3}");
            return m.Success ? m.Value : firstLine;
        }
        catch { return null; }
    }

    /// <summary>
    /// The folder a tool's <c>--version</c> runs in: a folder of the user's own cache
    /// ($XDG_CACHE_HOME/ThIDE or ~/.cache/ThIDE on Linux, ~/Library/Caches/ThIDE on macOS,
    /// %LOCALAPPDATA%\ThIDE on Windows; the same root as the render folders), made for the user
    /// alone. Never a fixed name in the temp folder every user shares: another user could make it
    /// first, and the tool would write its log where they can read or swap it.
    /// </summary>
    internal static string ProbeDirectory()
    {
        var dir = Path.Combine(UserCacheRoot(), "tool-probe");
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(dir);
            return dir;
        }
        // Each folder that is not there yet is made readable by the user only.
        var missing = new Stack<string>();
        for (string? at = dir; at is not null && !Directory.Exists(at); at = Path.GetDirectoryName(at)) missing.Push(at);
        while (missing.Count > 0)
            Directory.CreateDirectory(missing.Pop(), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return dir;
    }

    /// <summary>ThIDE's folder in the user's cache folder (Therion.Blender.Execution's
    /// PrivateFolders.Root, which this assembly does not reference).</summary>
    internal static string UserCacheRoot()
    {
        if (global::Therion.Core.UserFolders.CacheOverride is { } profileCache) return Path.Combine(profileCache, "ThIDE");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local.Length > 0 ? local : Path.Combine(home, "AppData", "Local"), "ThIDE");
        }
        if (OperatingSystem.IsMacOS()) return Path.Combine(home, "Library", "Caches", "ThIDE");
        string? cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        return Path.Combine(!string.IsNullOrEmpty(cache) && Path.IsPathRooted(cache) ? cache : Path.Combine(home, ".cache"), "ThIDE");
    }

    private static IEnumerable<string> GetCandidatePaths(string toolId)
    {
        // Mapiah ships as a stand-alone Flutter app, not part of the Therion bundle,
        // so its install locations differ from therion/loch/aven.
        if (string.Equals(toolId, Mapiah, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var p in MapiahCandidatePaths()) yield return p;
            yield break;
        }

        if (string.Equals(toolId, Git, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var p in GitCandidatePaths()) yield return p;
            yield break;
        }

        // Blender installs under "Blender Foundation\Blender <X.Y>" (installer/Steam) or as a
        // Microsoft Store package under WindowsApps — not the "Therion/Survex/<tool>" pattern below.
        if (string.Equals(toolId, Blender, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var p in BlenderCandidatePaths()) yield return p;
            yield break;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // Look under both Program Files roots (a 64-bit host, or a 32-bit installer like
            // Survex, may land the exe in either), across the vendor sub-folders that bundle these
            // tools: "Therion" (therion/loch), "Survex" (aven/dump3d/extend — installs to
            // "Program Files (x86)\Survex"), and a folder named after the tool itself. Only paths
            // that actually exist are used by the caller, so listing all combinations is cheap.
            foreach (var root in ProgramFilesRoots())
                foreach (var vendor in new[] { "Therion", "Survex", toolId })
                    yield return Path.Combine(root, vendor, toolId + ".exe");
            // Therion's installer can also install for the current user alone.
            if (WindowsPerUserTherion() is { } perUser) yield return Path.Combine(perUser, toolId + ".exe");
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            yield return "/Applications/Therion.app/Contents/MacOS/" + toolId;
            yield return "/Applications/Survex.app/Contents/MacOS/" + toolId;
            yield return "/usr/local/bin/" + toolId;
            yield return "/opt/homebrew/bin/" + toolId;
        }
        else
        {
            yield return "/usr/bin/" + toolId;
            yield return "/usr/local/bin/" + toolId;
        }
    }

    /// <summary>The folder of a Therion installed for the current user alone (Inno Setup's <c>{autopf}</c>
    /// without administrator rights), or null when Windows names no such folder.</summary>
    internal static string? WindowsPerUserTherion()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local) ? null : Path.Combine(local, "Programs", "Therion");
    }

    /// <summary>
    /// Where git is installed: Git for Windows (machine-wide, then per user); Homebrew on macOS, then
    /// Apple's /usr/bin/git only when the command-line developer tools are installed; the system
    /// folders elsewhere.
    /// </summary>
    private static IEnumerable<string> GitCandidatePaths()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return WindowsGitCandidatePaths(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return MacGitCandidatePaths(MacCommandLineToolsInstalled);
        return ["/usr/bin/git", "/usr/local/bin/git"];
    }

    internal static IEnumerable<string> WindowsGitCandidatePaths(string? programFiles, string? localAppData)
    {
        if (!string.IsNullOrEmpty(programFiles)) yield return Path.Combine(programFiles, "Git", "cmd", "git.exe");
        if (!string.IsNullOrEmpty(localAppData)) yield return Path.Combine(localAppData, "Programs", "Git", "cmd", "git.exe");
    }

    /// <summary>
    /// macOS git locations, most preferred first. /usr/bin/git is a stub until the command-line tools
    /// are installed, and running it (even for --version) pops up Apple's install dialog, so it is
    /// listed only when <paramref name="commandLineToolsInstalled"/> says they are there.
    /// </summary>
    internal static IEnumerable<string> MacGitCandidatePaths(Func<bool> commandLineToolsInstalled)
    {
        yield return "/opt/homebrew/bin/git";
        yield return "/usr/local/bin/git";
        if (commandLineToolsInstalled()) yield return "/usr/bin/git";
    }

    /// <summary>On macOS, /usr/bin/git without the command-line tools behind it: never to be run.</summary>
    private static bool IsMacGitStub(string toolId, string path) =>
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
        && string.Equals(toolId, Git, StringComparison.OrdinalIgnoreCase)
        && string.Equals(path, "/usr/bin/git", StringComparison.Ordinal)
        && !MacCommandLineToolsInstalled();

    private static bool? _macCommandLineTools;

    /// <summary><c>xcode-select -p</c> succeeds: a developer folder is chosen, so /usr/bin/git is real.
    /// (xcode-select itself never shows the install dialog.)</summary>
    private static bool MacCommandLineToolsInstalled()
    {
        if (_macCommandLineTools is { } known) return known;
        bool installed = false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/usr/bin/xcode-select", "-p")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p is not null)
            {
                _ = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                installed = p.WaitForExit(5000) && p.ExitCode == 0;
                if (!p.HasExited) try { p.Kill(); } catch { }
            }
        }
        catch { installed = false; }
        return (_macCommandLineTools = installed).Value;
    }

    /// <summary>Distinct Program Files roots on Windows (64-bit + the x86 root), most-specific first.</summary>
    private static IEnumerable<string> ProgramFilesRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var root = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(root) && seen.Add(root)) yield return root;
        }
    }

    /// <summary>Blender install locations: the "Blender Foundation" installer/Steam folders and,
    /// on Windows, the Microsoft Store package under WindowsApps (best-effort — that directory is
    /// ACL-locked, so enumeration may fail; the exact path via a user override always works).</summary>
    private static IEnumerable<string> BlenderCandidatePaths()
    {
        var found = new List<string>();
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            foreach (var root in ProgramFilesRoots())
            {
                // %ProgramFiles%\Blender Foundation\Blender <X.Y>\blender.exe (newest picked by the caller).
                var foundation = Path.Combine(root, "Blender Foundation");
                TryAddDirs(found, foundation, "Blender*", "blender.exe");
                // Microsoft Store: %ProgramFiles%\WindowsApps\BlenderFoundation.Blender_*\Blender\blender.exe
                TryAddDirs(found, Path.Combine(root, "WindowsApps"), "BlenderFoundation.Blender_*", Path.Combine("Blender", "blender.exe"));
            }
            // Store execution alias (on PATH-adjacent), if the package registered one.
            var localApps = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localApps))
                found.Add(Path.Combine(localApps, "Microsoft", "WindowsApps", "blender.exe"));
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            found.Add("/Applications/Blender.app/Contents/MacOS/Blender");
        }
        else
        {
            found.Add("/usr/bin/blender");
            found.Add("/usr/local/bin/blender");
            found.Add("/snap/bin/blender");
            found.Add("/var/lib/flatpak/exports/bin/org.blender.Blender");
        }
        return found;
    }

    /// <summary>Adds <c>&lt;dir&gt;/&lt;version-dir&gt;/&lt;leaf&gt;</c> for each subdirectory of
    /// <paramref name="parent"/> matching <paramref name="pattern"/>. Silent on ACL/IO errors.</summary>
    private static void TryAddDirs(List<string> into, string parent, string pattern, string leaf)
    {
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(parent, pattern))
                into.Add(Path.Combine(dir, leaf));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* WindowsApps is ACL-locked */ }
    }

    private static IEnumerable<string> MapiahCandidatePaths()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // Default Mapiah installer location on this dev machine is Program Files (x86).
            var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(pfx86)) yield return Path.Combine(pfx86, "Mapiah", "mapiah.exe");
            if (!string.IsNullOrEmpty(pf))    yield return Path.Combine(pf, "Mapiah", "mapiah.exe");
            if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "Mapiah", "mapiah.exe");
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            foreach (var p in MacMapiahCandidatePaths(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
                yield return p;
        }
        else
        {
            foreach (var p in LinuxMapiahCandidatePaths(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
                yield return p;
        }
    }

    /// <summary>
    /// Linux Mapiah locations, most preferred first. Flatpak installs a launcher wrapper that
    /// forwards arguments into the sandboxed app. "org.mapiah.mapiah" is the flatpak the Mapiah
    /// project publishes; "io.github.rsevero.mapiah" is the Flathub build, frozen at 0.3.0, which
    /// has no filesystem permission and so cannot open the file it is given. It stays in the list
    /// for users who have nothing else, but comes last, after any native install.
    /// </summary>
    internal static IEnumerable<string> LinuxMapiahCandidatePaths(string? home)
    {
        foreach (var p in Flatpak("org.mapiah.mapiah")) yield return p;
        yield return "/usr/bin/mapiah";
        yield return "/usr/local/bin/mapiah";
        if (!string.IsNullOrEmpty(home))
        {
            // Mapiah's Linux release asset is an AppImage (Mapiah-X.Y.Z-linux-x86_64.AppImage),
            // which users keep in ~/Applications or ~/.local/bin, often next to older ones.
            yield return Path.Combine(home, ".local/bin/mapiah");
            foreach (var p in AppImagesNewestFirst(Path.Combine(home, "Applications"))) yield return p;
            foreach (var p in AppImagesNewestFirst(Path.Combine(home, ".local/bin"))) yield return p;
        }
        foreach (var p in Flatpak("io.github.rsevero.mapiah")) yield return p;

        IEnumerable<string> Flatpak(string id)
        {
            yield return "/var/lib/flatpak/exports/bin/" + id;
            if (!string.IsNullOrEmpty(home))
                yield return Path.Combine(home, ".local/share/flatpak/exports/bin/" + id);
        }
    }

    /// <summary>
    /// The <c>Mapiah*.AppImage</c> files in <paramref name="dir"/>, highest version first (the
    /// version is read from the release asset's name; names without one sort last).
    /// </summary>
    internal static IEnumerable<string> AppImagesNewestFirst(string dir)
    {
        string[] files;
        try
        {
            if (!Directory.Exists(dir)) return [];
            files = Directory.GetFiles(dir, "*.AppImage")
                .Where(f => Path.GetFileName(f).StartsWith("mapiah", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }

        return files
            .OrderByDescending(f => AppImageVersion(Path.GetFileName(f)))
            .ThenByDescending(f => f, StringComparer.Ordinal);
    }

    private static Version AppImageVersion(string fileName)
    {
        var m = Regex.Match(fileName, @"(\d+)\.(\d+)\.(\d+)");
        return m.Success
            && int.TryParse(m.Groups[1].Value, out var a)
            && int.TryParse(m.Groups[2].Value, out var b)
            && int.TryParse(m.Groups[3].Value, out var c)
            ? new Version(a, b, c)
            : new Version(0, 0, 0);
    }

    /// <summary>
    /// macOS Mapiah locations. Up to 1.2.0 the DMG held <c>mapiah.app</c> with the executable
    /// <c>mapiah</c>; from 1.3.0 it is <c>Mapiah.app</c> with <c>Mapiah</c>. Every spelling is listed
    /// for case-sensitive volumes, the system folder before the per-user <c>~/Applications</c>.
    /// </summary>
    internal static IEnumerable<string> MacMapiahCandidatePaths(string? home)
    {
        var roots = new List<string> { "/Applications" };
        if (!string.IsNullOrEmpty(home)) roots.Add(Path.Combine(home, "Applications"));
        foreach (var root in roots)
            foreach (var app in new[] { "Mapiah.app", "mapiah.app" })
                foreach (var exe in new[] { "Mapiah", "mapiah" })
                    yield return Path.Combine(root, app, "Contents", "MacOS", exe);
    }
}
