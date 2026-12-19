// Linux start-up guard for the bundled HarfBuzz (libHarfBuzzSharp.so, used by Avalonia for text
// shaping).
//
// The bundled library calls its own exported hb_* functions through the PLT, and with the
// default lazy binding each call is resolved on first use, through the process-wide symbol
// lookup. FreeType 2.14 and later loads the system libharfbuzz.so.0 on demand with RTLD_GLOBAL
// (its auto-hinter needs it) — for example while fontconfig scans the fonts because its cache
// is missing (first start of a new account, a container, a cleared ~/.cache). From then on the
// still-unresolved calls of the bundled library bind to the system HarfBuzz instead of to
// itself, objects of two HarfBuzz versions get mixed, and the process aborts with
// "free(): invalid pointer" inside hb_font_create.
//
// Loading the bundled library ourselves with RTLD_NOW, before Avalonia starts and before
// anything can load the system HarfBuzz, resolves all of its calls at once, to itself. The
// runtime's own later load of the same file gets this already-loaded copy, so the binding
// holds for the life of the process. Newer HarfBuzzSharp builds (14.x and later) link with
// -Bsymbolic-functions and no longer need this; the guard is then harmless.
//
// Windows (per-module import tables) and macOS (two-level namespace) cannot mix the two
// libraries this way, so the guard only runs on Linux. It is best-effort and never throws.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace ThIDE.Services;

internal static class HarfBuzzPreload
{
    internal const string LibraryFileName = "libHarfBuzzSharp.so";

    private const int RTLD_NOW = 0x0002;

    // Kept so the library is never unloaded; the runtime loads the same file later.
    private static IntPtr s_handle;

    [DllImport("libc.so.6", EntryPoint = "dlopen")]
    private static extern IntPtr DlOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, int flags);

    /// <summary>
    /// Loads the bundled HarfBuzz with immediate binding. Call first thing in Main, before
    /// Avalonia initialises. Returns true when the library was found and loaded.
    /// </summary>
    public static bool BindBundledHarfBuzz()
    {
        if (!OperatingSystem.IsLinux() || s_handle != IntPtr.Zero) return s_handle != IntPtr.Zero;
        try
        {
            foreach (var path in CandidatePaths(
                         AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string,
                         AppContext.BaseDirectory,
                         RuntimeInformation.RuntimeIdentifier))
            {
                if (!File.Exists(path)) continue;
                s_handle = DlOpen(path, RTLD_NOW);
                if (s_handle != IntPtr.Zero) return true;
            }
        }
        catch (Exception)
        {
            // No glibc (dlopen not found) or anything else unexpected: the runtime then loads the
            // library itself, as before.
        }
        return false;
    }

    /// <summary>
    /// Where the runtime looks for the native library: its native search directories (the app
    /// folder, or runtimes/&lt;rid&gt;/native in a build that is not published for one runtime),
    /// then the app folder and its runtimes folder as a fallback.
    /// </summary>
    internal static IEnumerable<string> CandidatePaths(string? nativeSearchDirectories, string baseDirectory, string runtimeIdentifier)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var dirs = new List<string>();
        if (!string.IsNullOrEmpty(nativeSearchDirectories))
            dirs.AddRange(nativeSearchDirectories.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        dirs.Add(baseDirectory);
        dirs.Add(Path.Combine(baseDirectory, "runtimes", runtimeIdentifier, "native"));
        foreach (var dir in dirs)
        {
            var path = Path.GetFullPath(Path.Combine(dir, LibraryFileName));
            if (seen.Add(path)) yield return path;
        }
    }
}
