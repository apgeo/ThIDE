// The vendored LochViewer library (dankez-caveview), read from this assembly's embedded resources.
//
// The release folder is kept byte-exact (Vendor/lochviewer/README.md): the asset host serves these
// files unchanged under /lochviewer/lib/, and a test checks them against the release's checksums.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ThIDE.Services;

/// <summary>
/// The files of the vendored LochViewer library folder (<c>lochviewer.js</c>, its chunks, workers,
/// fonts, texture and licence notices), by forward-slashed path relative to the folder, e.g.
/// <c>assets/parser.worker-Et-IncjT.js</c>.
/// </summary>
public static class LochViewerLibrary
{
    /// <summary>The release vendored (the component desk's name for it).</summary>
    public const string Version = "v2.5.28-slx.13";

    /// <summary>The fork commit the release was built from; the viewer reports <c>2.5.28+&lt;commit&gt;</c>.</summary>
    public const string Commit = "d4fa6e04";

    private const string LibPrefix = "LochViewer/lib/";
    private const string SumsName = "LochViewer/lib.SHA256SUMS";

    private static readonly Assembly Self = typeof(LochViewerLibrary).Assembly;

    // Keyed by the normalised name: MSBuild writes %(RecursiveDir) with the build host's separator.
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Resources = new(() =>
        Self.GetManifestResourceNames().ToDictionary(n => n.Replace('\\', '/'), n => n, StringComparer.Ordinal));

    /// <summary>True when the library's entry module is present.</summary>
    public static bool IsAvailable => Resources.Value.ContainsKey(LibPrefix + "lochviewer.js");

    /// <summary>Every file of the library folder, as a path relative to it.</summary>
    public static IReadOnlyList<string> Files =>
        Resources.Value.Keys.Where(k => k.StartsWith(LibPrefix, StringComparison.Ordinal))
            .Select(k => k[LibPrefix.Length..])
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

    /// <summary>Opens a file of the library folder by its relative path, or returns null for one it does not have.</summary>
    public static Stream? Open(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return null;
        var key = LibPrefix + relativePath.Replace('\\', '/').TrimStart('/');
        return Resources.Value.TryGetValue(key, out var name) ? Self.GetManifestResourceStream(name) : null;
    }

    /// <summary>The release's <c>lib.SHA256SUMS</c> text (lines <c>&lt;hex&gt;  ./&lt;path&gt;</c>), or null.</summary>
    public static string? ReadChecksums()
    {
        if (!Resources.Value.TryGetValue(SumsName, out var name)) return null;
        using var s = Self.GetManifestResourceStream(name);
        if (s is null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}
