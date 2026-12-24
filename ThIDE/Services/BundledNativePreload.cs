// Linux start-up guard for native libraries bundled with the app that carry their own copy of a
// library the system also has: libHarfBuzzSharp.so (HarfBuzz, used by Avalonia for text shaping)
// and pdfium.so (which contains its own FreeType).
//
// Both call their own exported functions through the PLT, and with the default lazy binding each
// call is resolved on first use, through the process-wide symbol lookup. FreeType 2.14 and later
// loads the system libharfbuzz.so.0 on demand with RTLD_GLOBAL (its auto-hinter needs it) — for
// example while fontconfig scans the fonts because its cache is missing (first start of a new
// account, a container, a cleared ~/.cache) — and with it puts the system HarfBuzz and FreeType in
// the global scope. From then on the still-unresolved calls of a bundled library bind to the system
// copy instead of to itself, objects of two versions get mixed, and the process aborts (for
// HarfBuzz: "free(): invalid pointer" inside hb_font_create).
//
// Loading the bundled libraries ourselves with RTLD_NOW, first thing in Main, before anything can
// load the system ones, resolves all of their calls at once, to themselves. The runtime's own later
// load of the same file gets this already-loaded copy, so the binding holds for the life of the
// process. HarfBuzzSharp 14 and later links with -Bsymbolic-functions and no longer needs this; the
// guard is then harmless.
//
// Windows (per-module import tables) and macOS (two-level namespace) cannot mix libraries this way,
// so the guard only runs on Linux. It is best-effort and never throws; a library it cannot load is
// reported on standard error, and the runtime then loads it itself, as before.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace ThIDE.Services;

internal static class BundledNativePreload
{
    internal const string HarfBuzz = "libHarfBuzzSharp.so";
    internal const string Pdfium = "pdfium.so";
    internal static readonly IReadOnlyList<string> LibraryFileNames = new[] { HarfBuzz, Pdfium };

    private const int RTLD_NOW = 0x0002;

    // Kept so the libraries are never unloaded; the runtime loads the same files later.
    private static readonly Dictionary<string, IntPtr> s_handles = new(StringComparer.Ordinal);

    [DllImport("libc.so.6", EntryPoint = "dlopen")]
    private static extern IntPtr DlOpenLibc([MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int flags);

    // glibc before 2.34 has dlopen in libdl.
    [DllImport("libdl.so.2", EntryPoint = "dlopen")]
    private static extern IntPtr DlOpenLibdl([MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int flags);

    /// <summary>
    /// Loads the bundled libraries with immediate binding. Call first thing in Main, before Avalonia
    /// initialises. Returns the file names that were found and loaded (none off Linux).
    /// </summary>
    public static IReadOnlyList<string> BindBundledLibraries()
    {
        var loaded = new List<string>();
        if (!OperatingSystem.IsLinux()) return loaded;
        foreach (var name in LibraryFileNames)
        {
            if (s_handles.ContainsKey(name) || TryLoad(name)) loaded.Add(name);
            else Console.Error.WriteLine($"ThIDE: could not preload the bundled {name}; text or PDF rendering may fail if the system copy gets loaded first.");
        }
        return loaded;
    }

    private static bool TryLoad(string name)
    {
        try
        {
            foreach (var path in CandidatePaths(name,
                         AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string,
                         AppContext.BaseDirectory,
                         RuntimeInformation.RuntimeIdentifier))
            {
                if (!File.Exists(path)) continue;
                var handle = DlOpen(path);
                if (handle == IntPtr.Zero) continue;
                s_handles[name] = handle;
                return true;
            }
        }
        catch (Exception)
        {
            // No glibc (musl: neither library has dlopen under these names) or anything else
            // unexpected: the runtime then loads the library itself, as before.
        }
        return false;
    }

    private static IntPtr DlOpen(string path)
    {
        try { return DlOpenLibc(path, RTLD_NOW); }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return DlOpenLibdl(path, RTLD_NOW);
        }
    }

    /// <summary>
    /// Where the runtime looks for a native library: its native search directories (the app folder,
    /// or runtimes/&lt;rid&gt;/native in a build that is not published for one runtime), then the app
    /// folder and its runtimes folders (the exact runtime, then plain "linux") as a fallback.
    /// </summary>
    internal static IEnumerable<string> CandidatePaths(string fileName, string? nativeSearchDirectories, string baseDirectory, string runtimeIdentifier)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var dirs = new List<string>();
        if (!string.IsNullOrEmpty(nativeSearchDirectories))
            dirs.AddRange(nativeSearchDirectories.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        dirs.Add(baseDirectory);
        dirs.Add(Path.Combine(baseDirectory, "runtimes", runtimeIdentifier, "native"));
        dirs.Add(Path.Combine(baseDirectory, "runtimes", "linux", "native"));
        foreach (var dir in dirs)
        {
            var path = Path.GetFullPath(Path.Combine(dir, fileName));
            if (seen.Add(path)) yield return path;
        }
    }
}
