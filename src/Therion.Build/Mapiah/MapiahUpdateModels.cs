// Managed Mapiah updates — shared types.
//
// ThIDE keeps the user's Mapiah current without a ThIDE release: it reads the latest release from
// GitHub, checks it against a compatibility file kept in the ThIDE repository (so the owner can
// approve a Mapiah version without shipping ThIDE), asks the user, then installs per user and
// side by side (Linux, macOS), runs the official installer (Windows) or updates the Flatpak.
// Design: the Mapiah × ThIDE analysis doc, section "Keeping Mapiah current without a ThIDE release".

using System;
using System.Collections.Generic;

namespace Therion.Build.Mapiah;

/// <summary>How ThIDE handles new Mapiah releases (Settings → External Tools → Mapiah).</summary>
public enum MapiahUpdateMode
{
    /// <summary>Never contact GitHub on its own; "Check now" still works.</summary>
    Off = 0,
    /// <summary>Say that a new version exists; installing is left to the user.</summary>
    Notify = 1,
    /// <summary>Offer to install the new version (the default).</summary>
    AskToInstall = 2,
}

/// <summary>Where the Mapiah that ThIDE launches comes from.</summary>
public enum MapiahInstallKind
{
    NotFound = 0,
    /// <summary>A copy ThIDE installed in its own tools folder.</summary>
    Managed = 1,
    /// <summary>The official Flatpak (org.mapiah.mapiah), user or system wide.</summary>
    Flatpak = 2,
    /// <summary>The old Flathub build (io.github.rsevero.mapiah, frozen at 0.3.0).</summary>
    FlathubLegacy = 3,
    /// <summary>A copy the user installed (Program Files, /Applications, an AppImage, a source build…).</summary>
    External = 4,
    /// <summary>The path the user set in Settings → External Tools.</summary>
    Override = 5,
}

/// <summary>The release asset ThIDE installs on each platform.</summary>
public enum MapiahAssetKind
{
    LinuxX64AppImage = 0,
    WindowsX64Installer = 1,
    MacUniversalDmg = 2,
}

/// <summary>The Mapiah that ThIDE would launch now.</summary>
public sealed record MapiahInstallation(
    MapiahInstallKind Kind,
    string? ExePath,
    Version? Version,
    bool FlatpakUserScope = false);

/// <summary>One downloadable file of a GitHub release.</summary>
public sealed record MapiahReleaseAsset(string Name, string Url, long Size, string? Sha256);

/// <summary>A stable Mapiah release as GitHub lists it.</summary>
public sealed record MapiahRelease(
    string Tag,
    Version Version,
    DateTimeOffset? PublishedAt,
    string HtmlUrl,
    IReadOnlyList<MapiahReleaseAsset> Assets);

/// <summary>What the compatibility file says about one Mapiah version.</summary>
public enum MapiahCompatStatus
{
    /// <summary>The owner tested this version with ThIDE.</summary>
    Tested = 0,
    /// <summary>Not listed: newer than anything tested, or the file could not be read.</summary>
    Untested = 1,
    /// <summary>Known not to work with ThIDE.</summary>
    Blocked = 2,
    /// <summary>Older than the oldest version ThIDE supports.</summary>
    TooOld = 3,
}

/// <summary>What ThIDE does to bring Mapiah up to date.</summary>
public enum MapiahUpdateAction
{
    None = 0,
    /// <summary>Download, verify and install a ThIDE-managed copy (Linux AppImage, macOS DMG).</summary>
    InstallManaged = 1,
    /// <summary>Run the official Windows installer (needs the admin prompt).</summary>
    RunWindowsInstaller = 2,
    /// <summary><c>flatpak update org.mapiah.mapiah</c>.</summary>
    UpdateFlatpak = 3,
    /// <summary>Only point at the release page (the user set the path themselves).</summary>
    OpenReleasePage = 4,
}

/// <summary>Why a check ended the way it did.</summary>
public enum MapiahUpdateVerdict
{
    /// <summary>The newest release is installed (or newer).</summary>
    UpToDate = 0,
    /// <summary>A newer release can be installed.</summary>
    UpdateAvailable = 1,
    /// <summary>A newer release exists but is not yet tested with ThIDE, and only tested versions are offered.</summary>
    HeldBackUntested = 2,
    /// <summary>The newer release is blocked by the compatibility file.</summary>
    Blocked = 3,
    /// <summary>The user chose "Skip this version" for it.</summary>
    Skipped = 4,
    /// <summary>No Mapiah found; it can be installed.</summary>
    NotInstalled = 5,
    /// <summary>The release has no file for this platform.</summary>
    NoAssetForPlatform = 6,
}

/// <summary>The outcome of comparing what is installed with what is released.</summary>
public sealed record MapiahUpdateDecision(
    MapiahUpdateVerdict Verdict,
    MapiahUpdateAction Action,
    MapiahRelease? Release,
    MapiahReleaseAsset? Asset,
    MapiahCompatStatus Compat,
    string? ExpectedSha256)
{
    /// <summary>True when the user should be offered something to click.</summary>
    public bool Offers => (Verdict is MapiahUpdateVerdict.UpdateAvailable or MapiahUpdateVerdict.NotInstalled)
        && Action != MapiahUpdateAction.None;
}

/// <summary>The full result of "Check now" / the daily check.</summary>
/// <param name="Decision">What ThIDE offers under the user's settings (with "only tested versions" on, the
/// newest tested release).</param>
/// <param name="Untested">The newest release when it is not tested with ThIDE yet and <paramref name="Decision"/>
/// does not already offer it: the user may install it anyway, after a warning. Null otherwise.</param>
public sealed record MapiahUpdateCheck(
    MapiahInstallation Installed,
    MapiahRelease? Latest,
    MapiahUpdateDecision Decision,
    string? Error = null,
    MapiahUpdateDecision? Untested = null);
