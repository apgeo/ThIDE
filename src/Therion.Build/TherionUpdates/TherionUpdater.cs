// Checks for Therion releases on GitHub, installs them on Windows with Therion's own installer, and goes
// back to the version before. The UI layer (ThIDE.Services.TherionUpdateService) decides when to call it
// and asks the user first.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build.Mapiah;
using Therion.Processing.Abstractions;

namespace Therion.Build.TherionUpdates;

public sealed class TherionUpdater
{
    private readonly HttpClient _http;
    private readonly IExternalToolLocator _locator;
    private readonly MapiahManagedStore _store;
    private readonly IMapiahCommandRunner _runner;
    private readonly ICompileGate? _compiles;

    /// <param name="store">Holds the download and the check's state (its own folder, not Mapiah's).</param>
    /// <param name="compiles">Held while the installer runs, so that no compile starts on a half-replaced Therion.</param>
    public TherionUpdater(HttpClient http, IExternalToolLocator locator, MapiahManagedStore store,
        IMapiahCommandRunner runner, ICompileGate? compiles = null)
    {
        _http = http;
        _locator = locator;
        _store = store;
        _runner = runner;
        _compiles = compiles;
    }

    public string ReleaseApiUrl { get; init; } = TherionUpdatePlanner.LatestReleaseApi;
    public string ReleaseByTagUrl { get; init; } = TherionUpdatePlanner.ReleaseByTagApi;
    public string CompatUrl { get; init; } = TherionUpdatePlanner.CompatUrl;
    public string UserAgent { get; init; } = "ThIDE";
    public TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(20);

    // Overridable for tests.
    internal bool Windows { get; init; } = OperatingSystem.IsWindows();
    internal Func<string, bool> FileExists { get; init; } = File.Exists;
    /// <summary>The names of the programs running from a folder (Therion, Loch, XTherion's wish).</summary>
    internal Func<string, IReadOnlyList<string>> ProgramsRunningFrom { get; init; } = RunningFrom;

    public MapiahManagedStore Store => _store;

    /// <summary>ThIDE can install Therion on this computer (Windows).</summary>
    public bool CanInstall => Windows;

    /// <summary>How to install Therion where it is missing, or null when ThIDE knows no package manager here.</summary>
    public Task<TherionPackage?> PackageForInstallAsync(CancellationToken ct = default) =>
        FindPackageAsync(TherionInstallKind.NotFound, ct);

    // ---- detection ------------------------------------------------------

    public async Task<TherionInstallation> DetectAsync(CancellationToken ct = default) =>
        Classify(await _locator.FindAsync(ExternalToolLocator.Therion, ct).ConfigureAwait(false), Windows,
            ExternalToolLocator.WindowsPerUserTherion());

    internal static TherionInstallation Classify(ToolInfo? info, bool windows, string? perUserFolder)
    {
        if (info is null) return new(TherionInstallKind.NotFound, null, null);
        var kind = info.Source == "override" ? TherionInstallKind.Override
            : windows ? IsUnder(info.Path, perUserFolder) ? TherionInstallKind.WindowsPerUser : TherionInstallKind.WindowsAllUsers
            : IsHomebrew(info.Path) ? TherionInstallKind.Homebrew
            : info.Path.StartsWith("/usr/bin/", StringComparison.Ordinal) ? TherionInstallKind.LinuxPackage
            : TherionInstallKind.External;
        return new(kind, info.Path, TherionCompiler.ParseVersion(info.Version));
    }

    private static bool IsUnder(string path, string? folder) =>
        !string.IsNullOrEmpty(folder)
        && path.Replace('\\', '/').StartsWith(folder.Replace('\\', '/').TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

    // Homebrew links its programs into /opt/homebrew/bin (Apple silicon) or /usr/local/bin (Intel); the
    // latter also holds what users build themselves, so the link's target decides.
    private static bool IsHomebrew(string path)
    {
        if (path.StartsWith("/opt/homebrew/", StringComparison.Ordinal)) return true;
        try { return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName.Contains("/Cellar/", StringComparison.Ordinal) == true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The package manager's command for Therion, and what its sources list. Null on Windows and
    /// where ThIDE knows no package manager that has Therion.</summary>
    internal async Task<TherionPackage?> FindPackageAsync(TherionInstallKind installed, CancellationToken ct)
    {
        if (Windows) return null;
        bool update = installed != TherionInstallKind.NotFound;
        if (installed == TherionInstallKind.Homebrew || FileExists("/opt/homebrew/bin/brew") || FileExists("/usr/local/bin/brew"))
            return new(update ? "brew update && brew upgrade therion"
                              : "brew tap therion/homebrew-therion && brew install therion", null);
        if (FileExists("/usr/bin/apt-cache"))
            return new("sudo apt update && sudo apt install therion", await AptCandidateAsync(ct).ConfigureAwait(false));
        if (FileExists("/usr/bin/dnf"))
            return new(update ? "sudo dnf upgrade therion" : "sudo dnf install therion", null);
        return null;
    }

    private async Task<Version?> AptCandidateAsync(CancellationToken ct)
    {
        try
        {
            // madison, not policy: its output is the same in every language.
            var (code, output) = await _runner.RunAsync("/usr/bin/apt-cache", new[] { "madison", "therion" }, null, false, ct).ConfigureAwait(false);
            return code == 0 ? NewestInMadison(output) : null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { return null; }
    }

    /// <summary>The newest version in <c>apt-cache madison</c> output ("therion | 6.3.4-2build1 | http://…").</summary>
    internal static Version? NewestInMadison(string output) =>
        output.Split('\n')
            .Select(l => l.Split('|'))
            .Where(f => f.Length >= 2 && f[0].Trim() == "therion")
            // An epoch ("1:6.3.4") is the package's, not Therion's.
            .Select(f => TherionCompiler.ParseVersion(Regex.Replace(f[1].Trim(), @"^\d+:", "")))
            .Max();

    // ---- check -----------------------------------------------------------

    /// <summary>Reads the latest release and the compatibility file and decides what to offer.</summary>
    public async Task<TherionUpdateCheck> CheckAsync(bool testedOnly, Version? skippedVersion, CancellationToken ct = default)
    {
        var installed = await DetectAsync(ct).ConfigureAwait(false);
        var package = await FindPackageAsync(installed.Kind, ct).ConfigureAwait(false);
        TherionUpdateCheck Failed(string error) => new(installed, null,
            new(MapiahUpdateVerdict.UpToDate, TherionUpdateAction.None, null, null, MapiahCompatStatus.Untested, null), package, error);

        MapiahRelease? latest;
        try { latest = MapiahReleaseFeed.ParseLatest(await GetAsync(ReleaseApiUrl, github: true, ct).ConfigureAwait(false)); }
        catch (Exception ex) when (IsNetworkOrFormat(ex))
        {
            if (ct.IsCancellationRequested) throw;
            return Failed("Could not read Therion's releases from GitHub: " + ex.Message);
        }
        if (latest is null) return Failed("GitHub listed no stable Therion release.");

        MapiahCompatManifest compat;
        string? compatError = null;
        try { compat = MapiahCompatManifest.Parse(await GetAsync(CompatUrl, github: false, ct).ConfigureAwait(false)); }
        catch (Exception ex) when (IsNetworkOrFormat(ex))
        {
            if (ct.IsCancellationRequested) throw;
            compat = MapiahCompatManifest.Empty;
            compatError = "Could not read ThIDE's Therion compatibility list; the new version counts as untested.";
        }

        TherionUpdateDecision Decide(MapiahRelease release, bool tested) => TherionUpdatePlanner.Decide(
            installed, release, compat, tested, skippedVersion, Windows, package is not null);

        var decision = Decide(latest, testedOnly);
        // The newest release is not tested yet: offer the newest tested one instead, when it is newer than
        // what is installed (or nothing is).
        if (decision.Verdict == MapiahUpdateVerdict.HeldBackUntested
            && compat.NewestTested is { } newestTested && newestTested < latest.Version
            && (installed.Version is null || installed.Version < newestTested))
        {
            try
            {
                if (await ReleaseAsync(newestTested, ct).ConfigureAwait(false) is { } testedRelease)
                    decision = Decide(testedRelease, testedOnly);
            }
            catch (Exception ex) when (IsNetworkOrFormat(ex)) { if (ct.IsCancellationRequested) throw; }
        }

        TherionUpdateDecision? untested = null;
        if (compat.Evaluate(latest.Version) == MapiahCompatStatus.Untested
            && !(decision.Offers && decision.Release?.Version == latest.Version)
            && Decide(latest, tested: false) is { Offers: true } u)
            untested = u;

        _store.Update(s => s with { LastCheckUtc = DateTimeOffset.UtcNow, LastSeenLatest = MapiahVersionText.Format(latest.Version) });
        return new(installed, latest, decision, package, compatError, untested);
    }

    private static bool IsNetworkOrFormat(Exception ex) => ex is HttpRequestException or TaskCanceledException or JsonException;

    private Task<string> GetAsync(string url, bool github, CancellationToken ct) =>
        ReleaseDownload.GetStringAsync(_http, url, github, UserAgent, ct);

    private async Task<MapiahRelease?> ReleaseAsync(Version version, CancellationToken ct)
    {
        var url = string.Format(CultureInfo.InvariantCulture, ReleaseByTagUrl, MapiahVersionText.Format(version));
        var release = MapiahReleaseFeed.ParseLatest(await GetAsync(url, github: true, ct).ConfigureAwait(false));
        return release?.Version == version ? release : null;
    }

    // ---- install (Windows) -------------------------------------------------

    public async Task<MapiahInstallResult> InstallAsync(TherionUpdateDecision decision,
        IProgress<MapiahDownloadProgress>? progress = null, CancellationToken ct = default,
        Action<MapiahInstallStage>? stage = null)
    {
        if (decision is not { Action: TherionUpdateAction.RunWindowsInstaller, Release: { } release })
            return new(false, "ThIDE cannot install Therion on this computer.");
        if (decision.Asset is not { } asset) return new(false, "This release has no Windows installer.");
        if (decision.ExpectedSha256 is not { } sha)
            return new(false, $"{asset.Name} has no published checksum, so ThIDE will not install it.");
        try
        {
            var before = await DetectAsync(ct).ConfigureAwait(false);
            if (StillRunning(before) is { } early) return early;   // before a 65 MB download

            stage?.Invoke(MapiahInstallStage.Downloading);
            var file = await ReleaseDownload.FetchAsync(_http, asset, sha, Path.Combine(_store.Root, "downloads"),
                UserAgent, DownloadTimeout, progress, ct).ConfigureAwait(false);
            try
            {
                // The way back is noted only when that version can be fetched and checked again.
                var previous = await CanFetchAsync(before.Version, ct).ConfigureAwait(false) ? before.Version : null;

                using var lease = _compiles?.TryAcquire();
                if (_compiles is not null && lease is null)
                    return new(false, "A compile is running. Wait until it ends, then update Therion.");
                if (StillRunning(before) is { } late) return late;

                stage?.Invoke(MapiahInstallStage.Installing);
                bool perUser = before.Kind is TherionInstallKind.WindowsPerUser or TherionInstallKind.NotFound;
                var (code, output) = await RunInstallerAsync(file, sha, perUser, ct).ConfigureAwait(false);
                if (code != 0) return new(false, $"The Therion installer stopped with code {code}. {output}".TrimEnd());

                var after = await DetectAsync(ct).ConfigureAwait(false);
                var wanted = MapiahVersionText.Format(release.Version);
                if (after.Version is { } now && now != release.Version)
                    return new(false, $"The installer finished, but ThIDE still finds Therion {MapiahVersionText.Format(now)} at {after.ExePath}.");
                if (after.Kind == TherionInstallKind.NotFound)
                    return new(false, "The installer finished, but ThIDE does not find Therion.");
                _store.Update(s => s with
                {
                    Current = wanted,
                    Previous = previous is not null && previous != release.Version ? MapiahVersionText.Format(previous) : null,
                });
                return new(true, $"Therion {wanted} is installed.", after.ExePath);
            }
            finally { MapiahManagedStore.TryDeleteFile(file); }
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, "The download timed out. Nothing was installed.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new(false, ex.Message, Cancelled: true);   // the administrator prompt was declined
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or InvalidDataException or Win32Exception)
        {
            return new(false, ex.Message);
        }
    }

    /// <summary>Runs the installer silently, the way Therion was installed before: for all users (with the
    /// administrator prompt) or for this user alone. A first install is for this user alone.</summary>
    private async Task<(int Code, string Output)> RunInstallerAsync(string file, string sha, bool perUser, CancellationToken ct)
    {
        // The file is checked once more and kept open, so nothing can replace it between the check and the
        // start of a program that may run with administrator rights.
        await using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(hold, ct).ConfigureAwait(false));
        if (!string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded installer changed on disk. Nothing was installed.");
        // Not cancelled once it runs: the installer deletes the old files first.
        return await _runner.RunAsync(file, InstallerArgs(perUser), null, elevate: !perUser, CancellationToken.None).ConfigureAwait(false);
    }

    // /NOCLOSEAPPLICATIONS: by default a silent install closes the programs that use its files, and an open
    // XTherion may hold unsaved work.
    internal static string[] InstallerArgs(bool perUser) =>
        ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/NOCLOSEAPPLICATIONS", perUser ? "/CURRENTUSER" : "/ALLUSERS"];

    private MapiahInstallResult? StillRunning(TherionInstallation installed)
    {
        if (installed.ExePath is null || Path.GetDirectoryName(installed.ExePath) is not { Length: > 0 } dir) return null;
        var names = ProgramsRunningFrom(dir);
        return names.Count == 0 ? null
            : new(false, $"Therion's programs are in use ({string.Join(", ", names)}). Close Loch, XTherion and any running compile, then try again.");
    }

    private static IReadOnlyList<string> RunningFrom(string folder)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try { if (p.MainModule?.FileName is { } f && IsUnder(f, folder)) found.Add(Path.GetFileName(f)); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { /* not ours to see */ }
            }
        }
        return found.ToList();
    }

    // ---- rollback --------------------------------------------------------

    /// <summary>The version a rollback would go back to, or null.</summary>
    public Version? RollbackTarget() => Windows ? MapiahVersionText.Parse(_store.Load().Previous) : null;

    private async Task<bool> CanFetchAsync(Version? version, CancellationToken ct)
    {
        if (version is null) return false;
        try { return await FetchableAsync(version, ct).ConfigureAwait(false) is not null; }
        catch (Exception ex) when (IsNetworkOrFormat(ex)) { if (ct.IsCancellationRequested) throw; return false; }
    }

    // GitHub publishes checksums for files added since mid-2025, that is for Therion 6.4.0 and later.
    private async Task<TherionUpdateDecision?> FetchableAsync(Version version, CancellationToken ct) =>
        await ReleaseAsync(version, ct).ConfigureAwait(false) is { } release
        && TherionUpdatePlanner.WindowsInstaller(release) is { Sha256: { } sha } asset
            ? new(MapiahUpdateVerdict.UpdateAvailable, TherionUpdateAction.RunWindowsInstaller, release, asset, MapiahCompatStatus.Untested, sha)
            : null;

    /// <summary>Installs the version that was there before the last update: its installer is downloaded and
    /// checked again, and replaces the current one.</summary>
    public async Task<MapiahInstallResult> RollbackAsync(IProgress<MapiahDownloadProgress>? progress = null,
        CancellationToken ct = default, Action<MapiahInstallStage>? stage = null)
    {
        if (RollbackTarget() is not { } previous) return new(false, "There is no earlier Therion to go back to.");
        TherionUpdateDecision? decision;
        try { decision = await FetchableAsync(previous, ct).ConfigureAwait(false); }
        catch (Exception ex) when (IsNetworkOrFormat(ex))
        {
            if (ct.IsCancellationRequested) throw;
            return new(false, $"Could not read Therion {MapiahVersionText.Format(previous)} from GitHub: {ex.Message}");
        }
        return decision is null
            ? new(false, $"Therion {MapiahVersionText.Format(previous)} is no longer on GitHub.")
            : await InstallAsync(decision, progress, ct, stage).ConfigureAwait(false);
    }
}
