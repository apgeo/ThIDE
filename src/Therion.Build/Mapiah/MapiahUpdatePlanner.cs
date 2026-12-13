// Decides what to offer: compares the Mapiah ThIDE would launch with the latest release, applies the
// compatibility file and the user's choices. Pure — no I/O — so every branch is unit-tested.

using System;

namespace Therion.Build.Mapiah;

public static class MapiahUpdatePlanner
{
    /// <param name="installed">The Mapiah ThIDE would launch now.</param>
    /// <param name="latest">The latest stable release.</param>
    /// <param name="compat">The compatibility file (<see cref="MapiahCompatManifest.Empty"/> when unreadable).</param>
    /// <param name="testedOnly">Offer only versions the compatibility file marks tested.</param>
    /// <param name="skippedVersion">The version the user chose to skip (automatic checks only; pass null for "Check now").</param>
    /// <param name="assetKind">This platform's asset, or null where Mapiah publishes none.</param>
    public static MapiahUpdateDecision Decide(
        MapiahInstallation installed,
        MapiahRelease latest,
        MapiahCompatManifest compat,
        bool testedOnly,
        Version? skippedVersion,
        MapiahAssetKind? assetKind)
    {
        var status = compat.Evaluate(latest.Version);
        var asset = assetKind is { } k ? MapiahReleaseFeed.FindAsset(latest, k) : null;
        var action = ActionFor(installed.Kind, assetKind);
        var sha = asset is null ? null : compat.Sha256For(latest.Version, asset.Name) ?? asset.Sha256;

        MapiahUpdateDecision Make(MapiahUpdateVerdict verdict, MapiahUpdateAction a) =>
            new(verdict, a, latest, asset, status, sha);

        if (installed.Kind != MapiahInstallKind.NotFound
            && installed.Version is { } have && have >= latest.Version)
            return Make(MapiahUpdateVerdict.UpToDate, MapiahUpdateAction.None);

        if (status == MapiahCompatStatus.Blocked)
            return Make(MapiahUpdateVerdict.Blocked, MapiahUpdateAction.None);
        if (testedOnly && status != MapiahCompatStatus.Tested)
            return Make(MapiahUpdateVerdict.HeldBackUntested, MapiahUpdateAction.None);

        if ((action is MapiahUpdateAction.InstallManaged or MapiahUpdateAction.RunWindowsInstaller) && asset is null)
            return Make(MapiahUpdateVerdict.NoAssetForPlatform, MapiahUpdateAction.OpenReleasePage);

        if (skippedVersion is not null && skippedVersion == latest.Version)
            return Make(MapiahUpdateVerdict.Skipped, action);

        return Make(installed.Kind == MapiahInstallKind.NotFound
            ? MapiahUpdateVerdict.NotInstalled
            : MapiahUpdateVerdict.UpdateAvailable, action);
    }

    /// <summary>How each kind of install is brought up to date. ThIDE never overwrites a copy the user
    /// installed on Linux or macOS: it installs its own beside it and launches that one instead.</summary>
    public static MapiahUpdateAction ActionFor(MapiahInstallKind kind, MapiahAssetKind? assetKind) => kind switch
    {
        MapiahInstallKind.Override => MapiahUpdateAction.OpenReleasePage,
        MapiahInstallKind.Flatpak => MapiahUpdateAction.UpdateFlatpak,
        _ when assetKind is null => MapiahUpdateAction.OpenReleasePage,
        _ when assetKind == MapiahAssetKind.WindowsX64Installer => MapiahUpdateAction.RunWindowsInstaller,
        _ => MapiahUpdateAction.InstallManaged,
    };
}
