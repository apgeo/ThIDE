namespace Therion.Core;

/// <summary>
/// The per-user folders ThIDE keeps its own files in (settings, layouts, caches, plugins, ...).
/// Normally these are the operating system's own: <see cref="Environment.SpecialFolder.ApplicationData"/>
/// and <see cref="Environment.SpecialFolder.LocalApplicationData"/>, which .NET reads from
/// XDG_CONFIG_HOME / XDG_DATA_HOME on Linux and macOS and from the known-folder APIs on Windows.
/// Setting the environment variable <c>THIDE_PROFILE_DIR</c> moves all of them under one folder, the
/// same way on every operating system: a throw-away profile for tests and for trying things out.
/// Only ThIDE's own files go through here; software installed on the machine is still looked for
/// in the real folders.
/// </summary>
public static class UserFolders
{
    /// <summary>The environment variable that moves ThIDE's per-user folders under one folder.</summary>
    public const string ProfileDirVariable = "THIDE_PROFILE_DIR";

    /// <summary>Where ThIDE's settings and other roaming files live: the profile folder's
    /// <c>config</c> when <c>THIDE_PROFILE_DIR</c> is set, else the operating system's
    /// ApplicationData folder (which may be empty; callers keep their own fallbacks).</summary>
    public static string Roaming => RoamingFor(Environment.GetEnvironmentVariable(ProfileDirVariable));

    /// <summary>Where ThIDE's local, machine-bound data lives: the profile folder's <c>local</c> when
    /// <c>THIDE_PROFILE_DIR</c> is set, else the operating system's LocalApplicationData folder
    /// (which may be empty).</summary>
    public static string Local => LocalFor(Environment.GetEnvironmentVariable(ProfileDirVariable));

    /// <summary>The folder ThIDE's caches live in when <c>THIDE_PROFILE_DIR</c> is set (its
    /// <c>cache</c>), else null: the caches then keep their per-OS default places.</summary>
    public static string? CacheOverride => CacheOverrideFor(Environment.GetEnvironmentVariable(ProfileDirVariable));

    internal static string RoamingFor(string? profileDir) =>
        Normalize(profileDir) is { } dir
            ? Path.Combine(dir, "config")
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    internal static string LocalFor(string? profileDir) =>
        Normalize(profileDir) is { } dir
            ? Path.Combine(dir, "local")
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    internal static string? CacheOverrideFor(string? profileDir) =>
        Normalize(profileDir) is { } dir ? Path.Combine(dir, "cache") : null;

    private static string? Normalize(string? profileDir) =>
        string.IsNullOrWhiteSpace(profileDir) ? null : Path.GetFullPath(profileDir);
}
