// ThIDE's own per-user Mapiah copies, side by side, one folder per version:
//   Linux:   $XDG_DATA_HOME/ThIDE/tools/mapiah/<X.Y.Z>/AppRun        (the unpacked release AppImage)
//   macOS:   ~/Library/Application Support/ThIDE/tools/mapiah/<X.Y.Z>/mapiah.app
//   Windows: %LOCALAPPDATA%\ThIDE\tools\mapiah\installers\<asset>.exe (kept for rollback; the
//            installer itself installs into Program Files)
// state.json beside them names the current and previous version, the last check and a skipped version.
// Only the current and previous versions are kept.

using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Therion.Build.Mapiah;

public sealed record MapiahStoreState
{
    public string? Current { get; init; }
    public string? Previous { get; init; }
    /// <summary>Windows: the cached installer of each version, by version.</summary>
    public System.Collections.Generic.Dictionary<string, string> Installers { get; init; } = new();
    public DateTimeOffset? LastCheckUtc { get; init; }
    public string? SkippedVersion { get; init; }
    public string? LastSeenLatest { get; init; }
    /// <summary>What the last notification was about, for a tool ThIDE cannot install itself: it is said once.</summary>
    public string? LastNotified { get; init; }
}

public sealed class MapiahManagedStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();

    public MapiahManagedStore() : this(DefaultRoot()) { }

    public MapiahManagedStore(string root) => Root = root;

    /// <summary>The folder that holds the managed copies and <c>state.json</c>.</summary>
    public string Root { get; }

    private string StatePath => Path.Combine(Root, "state.json");

    /// <param name="tool">The tool's folder name ("mapiah", "therion").</param>
    public static string DefaultRoot(string tool = "mapiah")
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Therion.Core.UserFolders.ProfileDirVariable)))
            return Path.Combine(Therion.Core.UserFolders.Local, "ThIDE", "tools", tool);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local.Length > 0 ? local : Path.Combine(home, "AppData", "Local"), "ThIDE", "tools", tool);
        }
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", "ThIDE", "tools", tool);
        string? data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(!string.IsNullOrEmpty(data) && Path.IsPathRooted(data) ? data : Path.Combine(home, ".local", "share"),
            "ThIDE", "tools", tool);
    }

    public MapiahStoreState Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(StatePath))
                    return JsonSerializer.Deserialize<MapiahStoreState>(File.ReadAllText(StatePath)) ?? new();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            return new();
        }
    }

    public void Update(Func<MapiahStoreState, MapiahStoreState> change)
    {
        lock (_gate)
        {
            var next = change(Load());
            Directory.CreateDirectory(Root);
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(next, Json));
            File.Move(tmp, StatePath, overwrite: true);
        }
    }

    /// <summary>The folder of one managed version.</summary>
    public string VersionFolder(Version v) => Path.Combine(Root, MapiahVersionText.Format(v));

    /// <summary>The executable inside a managed version folder (null on Windows, where the installer
    /// installs into Program Files).</summary>
    public static string? ExecutableIn(string versionFolder)
    {
        if (OperatingSystem.IsWindows()) return null;
        if (OperatingSystem.IsMacOS()) return MacExecutable(Path.Combine(versionFolder, "mapiah.app"));
        return Path.Combine(versionFolder, "AppRun");
    }

    /// <summary>The executable inside a macOS app bundle: <c>CFBundleExecutable</c> of its Info.plist
    /// (<c>Mapiah</c> from Mapiah 1.3.0, <c>mapiah</c> before), else whichever of the two exists.</summary>
    public static string MacExecutable(string appBundle)
    {
        var macOs = Path.Combine(appBundle, "Contents", "MacOS");
        try
        {
            var plist = Path.Combine(appBundle, "Contents", "Info.plist");
            if (File.Exists(plist))
            {
                var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(plist),
                    @"<key>CFBundleExecutable</key>\s*<string>([^<$/\\]+)</string>");
                if (m.Success) return Path.Combine(macOs, m.Groups[1].Value.Trim());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var upper = Path.Combine(macOs, "Mapiah");
        return File.Exists(upper) ? upper : Path.Combine(macOs, "mapiah");
    }

    /// <summary>The managed Mapiah ThIDE should launch, or null when there is none (or it was deleted).</summary>
    public string? CurrentExecutable()
    {
        var current = MapiahVersionText.Parse(Load().Current);
        if (current is null) return null;
        var exe = ExecutableIn(VersionFolder(current));
        return exe is not null && File.Exists(exe) ? exe : null;
    }

    /// <summary>Makes <paramref name="v"/> current, the old current previous, and deletes older copies.</summary>
    public void SetCurrent(Version v)
    {
        var text = MapiahVersionText.Format(v);
        Update(s => s.Current == text ? s : s with { Previous = s.Current, Current = text });
        Prune();
    }

    /// <summary>Swaps the current and previous versions; false when there is no previous one to go back to.</summary>
    public bool SwapToPrevious()
    {
        var s = Load();
        if (MapiahVersionText.Parse(s.Previous) is not { } prev) return false;
        if (!OperatingSystem.IsWindows())
        {
            var exe = ExecutableIn(VersionFolder(prev));
            if (exe is null || !File.Exists(exe)) return false;
        }
        Update(x => x with { Current = x.Previous, Previous = x.Current });
        return true;
    }

    private void Prune()
    {
        var s = Load();
        var keep = new[] { s.Current, s.Previous }.Where(x => x is not null).ToHashSet(StringComparer.Ordinal);
        if (!Directory.Exists(Root)) return;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var name = Path.GetFileName(dir);
            if (MapiahVersionText.Parse(name) is null || keep.Contains(name)) continue;
            TryDeleteDirectory(dir);
        }
        var stale = s.Installers.Where(kv => !keep.Contains(kv.Key)).ToList();
        foreach (var (version, file) in stale) TryDeleteFile(file);
        if (stale.Count > 0)
            Update(x => x with { Installers = x.Installers.Where(kv => keep.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value) });
    }

    internal static void TryDeleteDirectory(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static void TryDeleteFile(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
