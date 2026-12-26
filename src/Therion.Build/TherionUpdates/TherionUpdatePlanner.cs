// Decides what to offer for Therion. Pure — no I/O — so every branch is unit-tested.

using System;
using System.Linq;
using System.Text.RegularExpressions;
using Therion.Build.Mapiah;

namespace Therion.Build.TherionUpdates;

public static class TherionUpdatePlanner
{
    public const string LatestReleaseApi = "https://api.github.com/repos/therion/therion/releases/latest";
    /// <summary>A release by version ({0} = X.Y.Z).</summary>
    public const string ReleaseByTagApi = "https://api.github.com/repos/therion/therion/releases/tags/v{0}";
    public const string ReleasesPage = "https://github.com/therion/therion/releases";
    /// <summary>Therion's own download page: the installer, and the packages for each system.</summary>
    public const string DownloadPage = "https://therion.speleo.sk/download.php";
    public const string CompatUrl = "https://raw.githubusercontent.com/apgeo/ThIDE/main/compat/therion-compat.json";

    /// <summary>The Windows installer of <paramref name="release"/> (<c>therion-setup-vX.Y.Z.exe</c>), or null.</summary>
    public static MapiahReleaseAsset? WindowsInstaller(MapiahRelease release) =>
        release.Assets.FirstOrDefault(a =>
        {
            var m = Regex.Match(a.Name, @"^therion-setup-v?(\d+\.\d+\.\d+)\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return m.Success && MapiahVersionText.Parse(m.Groups[1].Value) == release.Version;
        });

    /// <param name="installed">The Therion ThIDE would run now.</param>
    /// <param name="release">The release to judge.</param>
    /// <param name="compat">The compatibility file (<see cref="MapiahCompatManifest.Empty"/> when unreadable).</param>
    /// <param name="testedOnly">Offer only versions the compatibility file marks tested.</param>
    /// <param name="skippedVersion">The version the user chose to skip (automatic checks only; null for "Check now").</param>
    /// <param name="windows">Therion publishes a program for this system (Windows only).</param>
    /// <param name="hasPackageManager">There is a package manager whose command ThIDE knows.</param>
    public static TherionUpdateDecision Decide(TherionInstallation installed, MapiahRelease release,
        MapiahCompatManifest compat, bool testedOnly, Version? skippedVersion, bool windows, bool hasPackageManager)
    {
        var status = compat.Evaluate(release.Version);
        var asset = windows ? WindowsInstaller(release) : null;
        var sha = asset is null ? null : compat.Sha256For(release.Version, asset.Name) ?? asset.Sha256;
        var action = ActionFor(installed.Kind, windows, hasPackageManager);

        TherionUpdateDecision Make(MapiahUpdateVerdict verdict, TherionUpdateAction a) =>
            new(verdict, a, release, asset, status, sha);

        if (installed.Kind != TherionInstallKind.NotFound && installed.Version is { } have && have >= release.Version)
            return Make(MapiahUpdateVerdict.UpToDate, TherionUpdateAction.None);
        if (status == MapiahCompatStatus.Blocked)
            return Make(MapiahUpdateVerdict.Blocked, TherionUpdateAction.None);
        if (testedOnly && status != MapiahCompatStatus.Tested)
            return Make(MapiahUpdateVerdict.HeldBackUntested, TherionUpdateAction.None);
        if (action == TherionUpdateAction.RunWindowsInstaller && asset is null)
            return Make(MapiahUpdateVerdict.NoAssetForPlatform, TherionUpdateAction.OpenReleasePage);
        if (skippedVersion is not null && skippedVersion == release.Version)
            return Make(MapiahUpdateVerdict.Skipped, action);
        return Make(installed.Kind == TherionInstallKind.NotFound
            ? MapiahUpdateVerdict.NotInstalled : MapiahUpdateVerdict.UpdateAvailable, action);
    }

    /// <summary>How each kind of install is brought up to date. A path the user set, or a Therion they built
    /// themselves on Linux or macOS, is theirs to update.</summary>
    public static TherionUpdateAction ActionFor(TherionInstallKind kind, bool windows, bool hasPackageManager) => kind switch
    {
        TherionInstallKind.Override => TherionUpdateAction.OpenReleasePage,
        _ when windows => TherionUpdateAction.RunWindowsInstaller,
        TherionInstallKind.External => TherionUpdateAction.OpenReleasePage,
        _ => hasPackageManager ? TherionUpdateAction.UsePackageManager : TherionUpdateAction.OpenReleasePage,
    };
}
