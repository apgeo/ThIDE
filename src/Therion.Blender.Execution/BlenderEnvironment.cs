// The environment Blender is started with: the variables it and its graphics drivers need, and
// nothing else. A render worker plays plans from elsewhere in that Blender, and a fault in one of
// Blender's readers is the risk that remains; what such a fault could read of the environment (a
// node token, a cloud key, a proxy password the operator's shell holds) is then not there to read.
// Variables that would change what Python or Blender load (PYTHONPATH, PYTHONHOME, BLENDER_USER_*,
// BLENDER_SYSTEM_*) are not passed either. An operator who needs one more names it in
// THIDE_BLENDER_PASS_ENV (names separated by commas).

namespace Therion.Blender.Execution;

/// <summary>The allow-list of the environment Blender gets.</summary>
public static class BlenderEnvironment
{
    /// <summary>The variable that names more variables to pass to Blender, separated by commas.</summary>
    public const string PassVariable = "THIDE_BLENDER_PASS_ENV";

    /// <summary>Variables passed as they are, on every system.</summary>
    private static readonly string[] Names =
    [
        // Where things are, who is rendering, the language and the time.
        "PATH", "HOME", "USER", "LOGNAME", "LANG", "LANGUAGE", "TZ", "TMPDIR", "TEMP", "TMP", "SHELL",
        // A display, for a draft (the solid view) and EEVEE, which need OpenGL.
        "DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY", "XDG_RUNTIME_DIR", "XDG_SESSION_TYPE",
        "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_DATA_DIRS",
        // Libraries a GPU driver or a portable Blender may need found.
        "LD_LIBRARY_PATH", "DYLD_LIBRARY_PATH", "DYLD_FALLBACK_LIBRARY_PATH",
        "OCIO", "OMP_NUM_THREADS",
        // Windows: what its own libraries and drivers look for.
        "SystemRoot", "SystemDrive", "windir", "ComSpec", "PATHEXT", "USERPROFILE", "USERNAME", "USERDOMAIN",
        "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "ALLUSERSPROFILE", "PUBLIC", "HOMEDRIVE", "HOMEPATH",
        "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432",
        "COMPUTERNAME", "NUMBER_OF_PROCESSORS", "OS", "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER",
        "PROCESSOR_LEVEL", "PROCESSOR_REVISION", "DriverData",
        // macOS.
        "__CF_USER_TEXT_ENCODING",
    ];

    /// <summary>Prefixes of variables that choose or tune a GPU, its driver or the locale:
    /// <c>CUDA_VISIBLE_DEVICES</c>, which picks the card a render uses, among them.</summary>
    private static readonly string[] Prefixes =
    [
        "LC_", "CUDA_", "OPTIX_", "NVIDIA_", "__GL_", "__NV_", "HIP_", "ROCR_", "HSA_", "GPU_", "AMD_",
        "MESA_", "LIBGL_", "GALLIUM_", "VK_", "DRI_", "ONEAPI_", "SYCL_", "ZE_", "CYCLES_",
    ];

    /// <summary>Whether the variable <paramref name="name"/> is passed to Blender, on its own
    /// merits or because <paramref name="extra"/> names it.</summary>
    public static bool IsPassed(string name, IReadOnlyCollection<string>? extra = null)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Names.Any(n => string.Equals(n, name, comparison))) return true;
        if (Prefixes.Any(p => name.StartsWith(p, comparison))) return true;
        return extra is not null && extra.Any(n => string.Equals(n, name, comparison));
    }

    /// <summary>The names <see cref="PassVariable"/> lists in <paramref name="environment"/>.</summary>
    public static IReadOnlyCollection<string> Extra(IDictionary<string, string?> environment)
    {
        string? list = environment.FirstOrDefault(e => string.Equals(e.Key, PassVariable,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).Value;
        return (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>Removes from <paramref name="environment"/> (a <see cref="System.Diagnostics.ProcessStartInfo.Environment"/>,
    /// which starts as this process's) every variable Blender is not given.</summary>
    public static void Restrict(IDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var extra = Extra(environment);
        foreach (string name in environment.Keys.ToList())
            if (!IsPassed(name, extra)) environment.Remove(name);
    }
}
