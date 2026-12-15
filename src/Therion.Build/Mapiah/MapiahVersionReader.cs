// Reads the version of an installed Mapiah without starting it. Mapiah has no --version flag (an
// unknown flag starts the GUI), but every Flutter build carries data/flutter_assets/version.json:
//   Linux bundle / unpacked AppImage / Windows:  <exe dir>/data/flutter_assets/version.json
//   Flatpak:   <flatpak root>/app/<id>/current/active/files/**/data/flutter_assets/version.json
//   macOS:     <app>/Contents/Frameworks/App.framework/Resources/flutter_assets/version.json,
//              else Contents/Info.plist CFBundleShortVersionString
//   AppImage file: the version in the release asset's name.

using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Therion.Build.Mapiah;

public static class MapiahVersionReader
{
    /// <summary>The version of the Mapiah at <paramref name="exePath"/>, or null when it can't be told.</summary>
    public static Version? Read(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        try
        {
            var p = exePath.Replace('\\', '/');

            if (p.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
                return MapiahVersionText.FromAssetName(Path.GetFileName(exePath));

            int exports = p.IndexOf("/exports/bin/", StringComparison.Ordinal);
            if (exports > 0)
            {
                var root = exePath[..exports];
                var appId = Path.GetFileName(exePath);
                return FromFolderTree(Path.Combine(root, "app", appId, "current", "active", "files"), depth: 4);
            }

            int app = p.IndexOf(".app/Contents/", StringComparison.OrdinalIgnoreCase);
            if (app > 0)
            {
                var contents = exePath[..(app + ".app/Contents".Length)];
                return FromVersionJson(Path.Combine(contents, "Frameworks", "App.framework", "Resources", "flutter_assets", "version.json"))
                    ?? FromInfoPlist(Path.Combine(contents, "Info.plist"));
            }

            var dir = Path.GetDirectoryName(exePath);
            return dir is null ? null : FromVersionJson(Path.Combine(dir, "data", "flutter_assets", "version.json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The <c>version</c> field of a Flutter <c>version.json</c>.</summary>
    public static Version? FromVersionJson(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                ? MapiahVersionText.Parse(v.GetString())
                : null;
        }
        catch (JsonException) { return null; }
    }

    private static Version? FromFolderTree(string dir, int depth)
    {
        if (!Directory.Exists(dir)) return null;
        var direct = FromVersionJson(Path.Combine(dir, "data", "flutter_assets", "version.json"));
        if (direct is not null || depth == 0) return direct;
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var v = FromFolderTree(sub, depth - 1);
            if (v is not null) return v;
        }
        return null;
    }

    private static Version? FromInfoPlist(string path)
    {
        if (!File.Exists(path)) return null;
        var m = Regex.Match(File.ReadAllText(path),
            @"<key>CFBundleShortVersionString</key>\s*<string>([^<]+)</string>");
        return m.Success ? MapiahVersionText.Parse(m.Groups[1].Value) : null;
    }
}

/// <summary>Mapiah's version strings: tags <c>vX.Y.Z</c>, assets <c>Mapiah-[v]X.Y.Z-…</c>.</summary>
public static class MapiahVersionText
{
    private static readonly Regex Stable = new(@"^v?(\d+)\.(\d+)\.(\d+)$", RegexOptions.CultureInvariant);

    /// <summary>A stable <c>X.Y.Z</c> (optionally with a leading <c>v</c>), or null — release candidates
    /// (<c>-rcNN</c>) and anything else are not stable releases.</summary>
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Stable.Match(text.Trim());
        return m.Success
            && int.TryParse(m.Groups[1].Value, out var a)
            && int.TryParse(m.Groups[2].Value, out var b)
            && int.TryParse(m.Groups[3].Value, out var c)
            ? new Version(a, b, c)
            : null;
    }

    /// <summary>The version inside a release asset name such as <c>Mapiah-1.2.0-linux-x86_64.AppImage</c>.</summary>
    public static Version? FromAssetName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var m = Regex.Match(name, @"-v?(\d+\.\d+\.\d+)-", RegexOptions.CultureInvariant);
        return m.Success ? Parse(m.Groups[1].Value) : null;
    }

    public static string Format(Version? v) => v is null ? "?" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
}
