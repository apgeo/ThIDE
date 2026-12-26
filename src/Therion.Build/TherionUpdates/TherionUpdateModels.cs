// Therion updates — shared types.
//
// The same idea as the managed Mapiah updates (Therion.Build.Mapiah): read the latest release from
// GitHub, compare it with a compatibility file kept in the ThIDE repository, ask the user, install. The
// difference is what Therion publishes: an installer for Windows and nothing else. So ThIDE installs
// Therion on Windows only. On Linux and macOS it comes from a package manager, which needs the user's
// password or compiles for minutes; there ThIDE says a new version is out, says whether the package
// sources have it, and gives the command, which it can run in a terminal window (TerminalRunner).
//
// The release, compatibility-list, version-text and download types are the ones of the Mapiah updates.

using System;
using Therion.Build.Mapiah;

namespace Therion.Build.TherionUpdates;

/// <summary>How ThIDE handles new Therion releases (Settings → External Tools → Therion).</summary>
public enum TherionUpdateMode
{
    /// <summary>Never contact GitHub on its own; "Check now" still works.</summary>
    Off = 0,
    /// <summary>Say that a new version exists; installing is left to the user.</summary>
    Notify = 1,
    /// <summary>Offer to install the new version (the default; the same as <see cref="Notify"/> where ThIDE
    /// cannot install Therion).</summary>
    AskToInstall = 2,
}

/// <summary>Where the Therion that ThIDE runs comes from.</summary>
public enum TherionInstallKind
{
    NotFound = 0,
    /// <summary>Therion's Windows installer, for all users (Program Files).</summary>
    WindowsAllUsers = 1,
    /// <summary>Therion's Windows installer, for this user alone.</summary>
    WindowsPerUser = 2,
    /// <summary>A Linux distribution's package.</summary>
    LinuxPackage = 3,
    /// <summary>Homebrew (Therion's own tap, therion/homebrew-therion).</summary>
    Homebrew = 4,
    /// <summary>Built or placed there by the user.</summary>
    External = 5,
    /// <summary>The path the user set in Settings → External Tools.</summary>
    Override = 6,
}

/// <summary>The Therion that ThIDE would run now. <paramref name="Version"/> is null when it did not say.</summary>
public sealed record TherionInstallation(TherionInstallKind Kind, string? ExePath, Version? Version);

/// <summary>What this computer's package manager can do about Therion.</summary>
/// <param name="Command">What to type in a terminal to install or update Therion.</param>
/// <param name="Candidate">The newest version its package sources list, or null when that is not known.</param>
public sealed record TherionPackage(string Command, Version? Candidate);

public enum TherionUpdateAction
{
    None = 0,
    /// <summary>Download, verify and run Therion's Windows installer.</summary>
    RunWindowsInstaller = 1,
    /// <summary>Show the package manager's command.</summary>
    UsePackageManager = 2,
    /// <summary>Only point at the release page.</summary>
    OpenReleasePage = 3,
}

/// <summary>The outcome of comparing what is installed with what is released.</summary>
public sealed record TherionUpdateDecision(
    MapiahUpdateVerdict Verdict,
    TherionUpdateAction Action,
    MapiahRelease? Release,
    MapiahReleaseAsset? Asset,
    MapiahCompatStatus Compat,
    string? ExpectedSha256)
{
    /// <summary>True when there is a version the user can move to.</summary>
    public bool Offers => (Verdict is MapiahUpdateVerdict.UpdateAvailable or MapiahUpdateVerdict.NotInstalled)
        && Action != TherionUpdateAction.None;

    /// <summary>True when ThIDE itself can install it.</summary>
    public bool Installable => Offers && Action == TherionUpdateAction.RunWindowsInstaller;
}

/// <summary>The full result of "Check now" / the daily check.</summary>
/// <param name="Decision">What ThIDE offers under the user's settings (with "only tested versions" on, the
/// newest tested release).</param>
/// <param name="Package">The package manager's side, on Linux and macOS; null when there is none to use.</param>
/// <param name="Untested">The newest release when it is not tested with ThIDE yet and <paramref name="Decision"/>
/// does not already offer it. Null otherwise.</param>
public sealed record TherionUpdateCheck(
    TherionInstallation Installed,
    MapiahRelease? Latest,
    TherionUpdateDecision Decision,
    TherionPackage? Package = null,
    string? Error = null,
    TherionUpdateDecision? Untested = null)
{
    /// <summary>The package sources list something newer than what is installed.</summary>
    public bool PackageHasUpdate => Package?.Candidate is { } c && (Installed.Version is null || c > Installed.Version);
}
