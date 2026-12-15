// Reads Mapiah releases from the GitHub REST API (GET /repos/rsevero/mapiah/releases/latest), and the
// compatibility file kept in the ThIDE repository (compat/mapiah-compat.json).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Therion.Build.Mapiah;

public static class MapiahReleaseFeed
{
    public const string LatestReleaseApi = "https://api.github.com/repos/rsevero/mapiah/releases/latest";
    public const string ReleasesPage = "https://github.com/rsevero/mapiah/releases";

    /// <summary>The release in a <c>releases/latest</c> answer, or null when it is not a stable release.</summary>
    public static MapiahRelease? ParseLatest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseRelease(doc.RootElement);
    }

    internal static MapiahRelease? ParseRelease(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object) return null;
        if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (r.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
        var tag = Str(r, "tag_name");
        var version = MapiahVersionText.Parse(tag);
        if (tag is null || version is null) return null;

        DateTimeOffset? published = DateTimeOffset.TryParse(Str(r, "published_at"), out var p) ? p : null;
        var assets = new List<MapiahReleaseAsset>();
        if (r.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in list.EnumerateArray())
            {
                var name = Str(a, "name");
                var url = Str(a, "browser_download_url");
                if (name is null || url is null) continue;
                long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                assets.Add(new MapiahReleaseAsset(name, url, size, Sha256FromDigest(Str(a, "digest"))));
            }
        }
        return new MapiahRelease(tag, version, published, Str(r, "html_url") ?? ReleasesPage, assets);
    }

    /// <summary>The hex SHA-256 in a GitHub asset <c>digest</c> ("sha256:…"), lower case, or null.</summary>
    public static string? Sha256FromDigest(string? digest)
    {
        if (string.IsNullOrEmpty(digest) || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest[7..].Trim().ToLowerInvariant();
        return Regex.IsMatch(hex, "^[0-9a-f]{64}$") ? hex : null;
    }

    /// <summary>The asset ThIDE installs on this platform: the Linux x86-64 AppImage, the Windows x64
    /// installer or the macOS universal DMG. Null when the release lacks it (macOS builds can arrive later).</summary>
    public static MapiahReleaseAsset? FindAsset(MapiahRelease release, MapiahAssetKind kind)
    {
        var pattern = kind switch
        {
            MapiahAssetKind.LinuxX64AppImage => @"^Mapiah-v?(\d+\.\d+\.\d+)-linux-x86_64\.AppImage$",
            MapiahAssetKind.WindowsX64Installer => @"^Mapiah-v?(\d+\.\d+\.\d+)-windows-x64\.exe$",
            _ => @"^Mapiah-v?(\d+\.\d+\.\d+)-macOS-universal\.dmg$",
        };
        return release.Assets.FirstOrDefault(a =>
        {
            var m = Regex.Match(a.Name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return m.Success && MapiahVersionText.Parse(m.Groups[1].Value) == release.Version;
        });
    }

    /// <summary>The asset kind for the running OS, or null where Mapiah publishes none (e.g. Linux on ARM).</summary>
    public static MapiahAssetKind? CurrentAssetKind()
    {
        if (OperatingSystem.IsWindows())
            return RuntimeInformation.OSArchitecture == Architecture.X64 ? MapiahAssetKind.WindowsX64Installer : null;
        if (OperatingSystem.IsMacOS()) return MapiahAssetKind.MacUniversalDmg;
        if (OperatingSystem.IsLinux())
            return RuntimeInformation.OSArchitecture == Architecture.X64 ? MapiahAssetKind.LinuxX64AppImage : null;
        return null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// <c>compat/mapiah-compat.json</c> in the ThIDE repository: which Mapiah versions the owner tested
/// with ThIDE, which are blocked, the oldest one supported, and the SHA-256 of each tested asset.
/// Fetched from GitHub at check time, so approving a new Mapiah needs no ThIDE release.
/// </summary>
public sealed class MapiahCompatManifest
{
    public const string DefaultUrl = "https://raw.githubusercontent.com/apgeo/ThIDE/main/compat/mapiah-compat.json";

    private readonly Dictionary<Version, Entry> _entries;

    private MapiahCompatManifest(Version? minimum, Dictionary<Version, Entry> entries)
    {
        MinimumVersion = minimum;
        _entries = entries;
    }

    private sealed record Entry(string Status, string? Notes, Dictionary<string, string> Sha256);

    /// <summary>A manifest with nothing in it: every version is untested.</summary>
    public static MapiahCompatManifest Empty { get; } = new(null, new());

    public Version? MinimumVersion { get; }

    /// <summary>The newest version marked tested, or null.</summary>
    public Version? NewestTested =>
        _entries.Where(e => e.Value.Status == "tested").Select(e => e.Key).DefaultIfEmpty().Max();

    public static MapiahCompatManifest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var entries = new Dictionary<Version, Entry>();
        if (root.TryGetProperty("versions", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in list.EnumerateArray())
            {
                var version = v.TryGetProperty("version", out var t) ? MapiahVersionText.Parse(t.GetString()) : null;
                if (version is null) continue;
                var status = v.TryGetProperty("status", out var s) ? (s.GetString() ?? "").Trim().ToLowerInvariant() : "";
                var notes = v.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (v.TryGetProperty("sha256", out var h) && h.ValueKind == JsonValueKind.Object)
                    foreach (var p in h.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String && Regex.IsMatch(p.Value.GetString()!, "^[0-9a-fA-F]{64}$"))
                            hashes[p.Name] = p.Value.GetString()!.ToLowerInvariant();
                entries[version] = new Entry(status, notes, hashes);
            }
        }
        var min = root.TryGetProperty("minimumVersion", out var m) && m.ValueKind == JsonValueKind.String
            ? MapiahVersionText.Parse(m.GetString()) : null;
        return new MapiahCompatManifest(min, entries);
    }

    public MapiahCompatStatus Evaluate(Version version)
    {
        if (_entries.TryGetValue(version, out var e))
        {
            if (e.Status == "blocked") return MapiahCompatStatus.Blocked;
            if (e.Status == "tested") return MapiahCompatStatus.Tested;
        }
        if (MinimumVersion is not null && version < MinimumVersion) return MapiahCompatStatus.TooOld;
        return MapiahCompatStatus.Untested;
    }

    /// <summary>The note the owner wrote for this version (why it is blocked, what was tested), or null.</summary>
    public string? NotesFor(Version version) => _entries.TryGetValue(version, out var e) ? e.Notes : null;

    /// <summary>The SHA-256 the owner recorded for <paramref name="assetName"/> of <paramref name="version"/>, or null.</summary>
    public string? Sha256For(Version version, string assetName) =>
        _entries.TryGetValue(version, out var e) && e.Sha256.TryGetValue(assetName, out var h) ? h : null;
}
