// Checks for, downloads, verifies and installs Mapiah releases, and rolls back. The UI layer
// (ThIDE.Services.MapiahUpdateService) decides when to call it and asks the user first.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Therion.Processing.Abstractions;

namespace Therion.Build.Mapiah;

/// <summary>Runs an external program (flatpak, hdiutil, the AppImage, the Windows installer).</summary>
public interface IMapiahCommandRunner
{
    /// <summary>Runs <paramref name="file"/> and waits. <paramref name="elevate"/> asks Windows for admin
    /// rights (the UAC prompt). Returns the exit code and the combined output; throws
    /// <see cref="OperationCanceledException"/> when the user declines the prompt.</summary>
    Task<(int ExitCode, string Output)> RunAsync(string file, IReadOnlyList<string> args, string? workingDirectory,
        bool elevate, CancellationToken ct);
}

public sealed class ProcessMapiahCommandRunner : IMapiahCommandRunner
{
    public async Task<(int ExitCode, string Output)> RunAsync(string file, IReadOnlyList<string> args,
        string? workingDirectory, bool elevate, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file) { WorkingDirectory = workingDirectory ?? "" };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (elevate && OperatingSystem.IsWindows())
        {
            psi.UseShellExecute = true;   // the "runas" verb needs the shell
            psi.Verb = "runas";
        }
        else
        {
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
        }
        Process p;
        try { p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}."); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            throw new OperationCanceledException("The administrator prompt was declined.", ex);
        }
        using (p)
        {
            Task<string> stdout = psi.RedirectStandardOutput ? p.StandardOutput.ReadToEndAsync(ct) : Task.FromResult("");
            Task<string> stderr = psi.RedirectStandardError ? p.StandardError.ReadToEndAsync(ct) : Task.FromResult("");
            try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
            return (p.ExitCode, ((await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false))).Trim());
        }
    }
}

/// <summary>Where a running install is: downloading (with byte progress), then installing.</summary>
public enum MapiahInstallStage { Downloading = 0, Installing = 1 }

/// <summary>Download progress: bytes so far and the total (0 when unknown).</summary>
public readonly record struct MapiahDownloadProgress(long Received, long Total);

public sealed record MapiahInstallResult(bool Success, string Message, string? ExecutablePath = null,
    bool Cancelled = false);

public sealed class MapiahUpdater
{
    private readonly HttpClient _http;
    private readonly IExternalToolLocator _locator;
    private readonly MapiahManagedStore _store;
    private readonly IMapiahCommandRunner _runner;

    public MapiahUpdater(HttpClient http, IExternalToolLocator locator, MapiahManagedStore store, IMapiahCommandRunner runner)
    {
        _http = http;
        _locator = locator;
        _store = store;
        _runner = runner;
    }

    public string ReleaseApiUrl { get; init; } = MapiahReleaseFeed.LatestReleaseApi;
    /// <summary>A release by version ({0} = X.Y.Z).</summary>
    public string ReleaseByTagUrl { get; init; } = "https://api.github.com/repos/rsevero/mapiah/releases/tags/v{0}";
    public string CompatUrl { get; init; } = MapiahCompatManifest.DefaultUrl;
    /// <summary>GitHub's API refuses requests without a User-Agent.</summary>
    public string UserAgent { get; init; } = "ThIDE";
    /// <summary>The asset kind of this platform (overridable for tests).</summary>
    public MapiahAssetKind? AssetKind { get; init; } = MapiahReleaseFeed.CurrentAssetKind();

    public MapiahManagedStore Store => _store;

    /// <summary>The longest a release download may take.</summary>
    public TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(20);

    // ---- detection ------------------------------------------------------

    public async Task<MapiahInstallation> DetectAsync(CancellationToken ct = default)
    {
        var info = await _locator.FindAsync(ExternalToolLocator.Mapiah, ct).ConfigureAwait(false);
        return Classify(info);
    }

    public static MapiahInstallation Classify(ToolInfo? info)
    {
        if (info is null) return new MapiahInstallation(MapiahInstallKind.NotFound, null, null);
        var version = MapiahVersionReader.Read(info.Path);
        var p = info.Path.Replace('\\', '/');
        if (info.Source == "override") return new(MapiahInstallKind.Override, info.Path, version);
        if (info.Source == ExternalToolLocator.ManagedSource) return new(MapiahInstallKind.Managed, info.Path, version);
        if (p.Contains("/exports/bin/org.mapiah.mapiah", StringComparison.Ordinal))
            return new(MapiahInstallKind.Flatpak, info.Path, version,
                FlatpakUserScope: !p.StartsWith("/var/lib/", StringComparison.Ordinal));
        if (p.Contains("/exports/bin/io.github.rsevero.mapiah", StringComparison.Ordinal))
            return new(MapiahInstallKind.FlathubLegacy, info.Path, version);
        return new(MapiahInstallKind.External, info.Path, version);
    }

    // ---- check -----------------------------------------------------------

    /// <summary>Reads the latest release and the compatibility file and decides what to offer.</summary>
    public async Task<MapiahUpdateCheck> CheckAsync(bool testedOnly, Version? skippedVersion, CancellationToken ct = default)
    {
        var installed = await DetectAsync(ct).ConfigureAwait(false);
        MapiahRelease? latest;
        try
        {
            latest = MapiahReleaseFeed.ParseLatest(await GetStringAsync(ReleaseApiUrl, github: true, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            return new MapiahUpdateCheck(installed, null, NoDecision(), "Could not read Mapiah's releases from GitHub: " + ex.Message);
        }
        if (latest is null)
            return new MapiahUpdateCheck(installed, null, NoDecision(), "GitHub listed no stable Mapiah release.");

        MapiahCompatManifest compat;
        string? compatError = null;
        try { compat = MapiahCompatManifest.Parse(await GetStringAsync(CompatUrl, github: false, ct).ConfigureAwait(false)); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            compat = MapiahCompatManifest.Empty;
            compatError = "Could not read ThIDE's Mapiah compatibility list; the new version counts as untested.";
        }

        var decision = MapiahUpdatePlanner.Decide(installed, latest, compat, testedOnly, skippedVersion, AssetKind);

        // The newest release is not tested yet: offer the newest tested one instead, when it is newer
        // than what is installed (or nothing is). Not for the Flatpak, which only ever updates to the newest.
        if (decision.Verdict == MapiahUpdateVerdict.HeldBackUntested
            && installed.Kind != MapiahInstallKind.Flatpak
            && compat.NewestTested is { } tested && tested < latest.Version
            && (installed.Kind == MapiahInstallKind.NotFound || installed.Version is null || installed.Version < tested))
        {
            try
            {
                var json = await GetStringAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    ReleaseByTagUrl, MapiahVersionText.Format(tested)), github: true, ct).ConfigureAwait(false);
                if (MapiahReleaseFeed.ParseLatest(json) is { } testedRelease && testedRelease.Version == tested)
                    decision = MapiahUpdatePlanner.Decide(installed, testedRelease, compat, testedOnly, skippedVersion, AssetKind);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                if (ct.IsCancellationRequested) throw;
            }
        }
        _store.Update(s => s with { LastCheckUtc = DateTimeOffset.UtcNow, LastSeenLatest = MapiahVersionText.Format(latest.Version) });
        return new MapiahUpdateCheck(installed, latest, decision, compatError,
            UntestedOffer(installed, latest, compat, decision, skippedVersion));
    }

    /// <summary>The newest release as an "install anyway" offer: only when it is untested (not blocked, not
    /// too old), newer than what is installed, installable here, and not what <paramref name="decision"/>
    /// already offers.</summary>
    private MapiahUpdateDecision? UntestedOffer(MapiahInstallation installed, MapiahRelease latest,
        MapiahCompatManifest compat, MapiahUpdateDecision decision, Version? skippedVersion)
    {
        if (compat.Evaluate(latest.Version) != MapiahCompatStatus.Untested) return null;
        if (decision.Offers && decision.Release?.Version == latest.Version) return null;
        var d = MapiahUpdatePlanner.Decide(installed, latest, compat, testedOnly: false, skippedVersion, AssetKind);
        return d.Offers && d.Action != MapiahUpdateAction.OpenReleasePage ? d : null;
    }

    private static MapiahUpdateDecision NoDecision() =>
        new(MapiahUpdateVerdict.UpToDate, MapiahUpdateAction.None, null, null, MapiahCompatStatus.Untested, null);

    private async Task<string> GetStringAsync(string url, bool github, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, null));
        if (github)
        {
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    // ---- install ---------------------------------------------------------

    public async Task<MapiahInstallResult> InstallAsync(MapiahUpdateDecision decision,
        IProgress<MapiahDownloadProgress>? progress = null, CancellationToken ct = default,
        Action<MapiahInstallStage>? stage = null)
    {
        if (decision.Release is not { } release)
            return new(false, "There is no release to install.");
        try
        {
            switch (decision.Action)
            {
                case MapiahUpdateAction.UpdateFlatpak:
                    stage?.Invoke(MapiahInstallStage.Installing);
                    return await UpdateFlatpakAsync(ct).ConfigureAwait(false);
                case MapiahUpdateAction.InstallManaged:
                case MapiahUpdateAction.RunWindowsInstaller:
                    if (decision.Asset is not { } asset) return new(false, "This release has no file for this computer.");
                    if (decision.ExpectedSha256 is not { } sha)
                        return new(false, $"{asset.Name} has no published checksum, so ThIDE will not install it.");
                    stage?.Invoke(MapiahInstallStage.Downloading);
                    var file = await DownloadAsync(asset, sha, progress, ct).ConfigureAwait(false);
                    stage?.Invoke(MapiahInstallStage.Installing);
                    try
                    {
                        return decision.Action == MapiahUpdateAction.RunWindowsInstaller
                            ? await RunWindowsInstallerAsync(file, release.Version, ct).ConfigureAwait(false)
                            : OperatingSystem.IsMacOS()
                                ? await InstallMacAsync(file, release.Version, ct).ConfigureAwait(false)
                                : await InstallLinuxAsync(file, release.Version, ct).ConfigureAwait(false);
                    }
                    finally { MapiahManagedStore.TryDeleteFile(file); }
                default:
                    return new(false, "Nothing to install.");
            }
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

    /// <summary>Downloads <paramref name="asset"/> into the store's download folder and checks its
    /// size and SHA-256. Returns the file; throws <see cref="InvalidDataException"/> on a mismatch.</summary>
    public async Task<string> DownloadAsync(MapiahReleaseAsset asset, string expectedSha256,
        IProgress<MapiahDownloadProgress>? progress, CancellationToken ct)
    {
        var dir = Path.Combine(_store.Root, "downloads");
        Directory.CreateDirectory(dir);
        var name = Path.GetFileName(asset.Name);   // never a path from the feed
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("The release file has no name.");
        var target = Path.Combine(dir, name);
        var partial = target + ".part";
        using var req = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, null));
        // A whole-download limit, so a stalled connection cannot hold the install open for ever.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(DownloadTimeout);
        ct = limit.Token;
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? asset.Size;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long received = 0;
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    sha.AppendData(buffer, 0, n);
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    received += n;
                    progress?.Report(new MapiahDownloadProgress(received, total));
                }
            }
            if (asset.Size > 0 && received != asset.Size)
                throw new InvalidDataException($"{asset.Name}: downloaded {received} bytes, expected {asset.Size}.");
            var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{asset.Name}: the checksum does not match (got {actual[..12]}…, expected {expectedSha256[..12]}…). Nothing was installed.");
            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            MapiahManagedStore.TryDeleteFile(partial);
            throw;
        }
    }

    /// <summary>Unpacks the AppImage (<c>--appimage-extract</c>, which needs no FUSE) into the version
    /// folder and makes it current.</summary>
    internal async Task<MapiahInstallResult> InstallLinuxAsync(string appImage, Version version, CancellationToken ct)
    {
        var staging = Path.Combine(_store.Root, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(appImage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var (code, output) = await _runner.RunAsync(appImage, new[] { "--appimage-extract" }, staging, false, ct).ConfigureAwait(false);
            var unpacked = Path.Combine(staging, "squashfs-root");
            if (code != 0 || !File.Exists(Path.Combine(unpacked, "AppRun")))
                throw new InvalidOperationException($"Unpacking the AppImage failed (exit {code}). {Tail(output)}");
            return Commit(unpacked, version);
        }
        finally { MapiahManagedStore.TryDeleteDirectory(staging); }
    }

    /// <summary>Copies mapiah.app out of the DMG into the version folder, drops the quarantine flag and
    /// makes it current.</summary>
    internal async Task<MapiahInstallResult> InstallMacAsync(string dmg, Version version, CancellationToken ct)
    {
        var staging = Path.Combine(_store.Root, ".staging-" + Guid.NewGuid().ToString("N"));
        var mount = Path.Combine(staging, "mnt");
        var outDir = Path.Combine(staging, "out");
        Directory.CreateDirectory(mount);
        Directory.CreateDirectory(outDir);
        bool attached = false;
        try
        {
            var (code, output) = await _runner.RunAsync("hdiutil",
                new[] { "attach", "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount, dmg }, null, false, ct).ConfigureAwait(false);
            if (code != 0) throw new InvalidOperationException($"Opening the disk image failed (exit {code}). {Tail(output)}");
            attached = true;
            var app = Directory.EnumerateDirectories(mount, "*.app").FirstOrDefault()
                ?? throw new InvalidOperationException("The disk image holds no application.");
            (code, output) = await _runner.RunAsync("ditto", new[] { app, Path.Combine(outDir, "mapiah.app") }, null, false, ct).ConfigureAwait(false);
            if (code != 0) throw new InvalidOperationException($"Copying Mapiah failed (exit {code}). {Tail(output)}");
            await _runner.RunAsync("xattr", new[] { "-dr", "com.apple.quarantine", Path.Combine(outDir, "mapiah.app") }, null, false, ct).ConfigureAwait(false);
            return Commit(outDir, version);
        }
        finally
        {
            if (attached)
                try { await _runner.RunAsync("hdiutil", new[] { "detach", mount, "-force" }, null, false, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            MapiahManagedStore.TryDeleteDirectory(staging);
        }
    }

    private MapiahInstallResult Commit(string unpacked, Version version)
    {
        var exe = MapiahManagedStore.ExecutableIn(unpacked);
        if (exe is null || !File.Exists(exe))
            throw new InvalidOperationException("The unpacked release holds no Mapiah executable.");
        var found = MapiahVersionReader.Read(exe);
        if (found is not null && found != version)
            throw new InvalidDataException($"The release says {MapiahVersionText.Format(version)} but holds Mapiah {MapiahVersionText.Format(found)}.");

        var folder = _store.VersionFolder(version);
        MapiahManagedStore.TryDeleteDirectory(folder);
        Directory.Move(unpacked, folder);
        _store.SetCurrent(version);
        return new(true, $"Mapiah {MapiahVersionText.Format(version)} is installed.", MapiahManagedStore.ExecutableIn(folder));
    }

    /// <summary>Keeps the installer (for rollback) and runs it silently, with the admin prompt.</summary>
    internal async Task<MapiahInstallResult> RunWindowsInstallerAsync(string installer, Version version, CancellationToken ct)
    {
        var keepDir = Path.Combine(_store.Root, "installers");
        Directory.CreateDirectory(keepDir);
        var kept = Path.Combine(keepDir, Path.GetFileName(installer));
        File.Copy(installer, kept, overwrite: true);
        var (code, output) = await _runner.RunAsync(kept, InnoSilentArgs, null, elevate: true, ct).ConfigureAwait(false);
        if (code != 0) return new(false, $"The Mapiah installer stopped with code {code}. {Tail(output)}");
        var text = MapiahVersionText.Format(version);
        _store.Update(s => s with { Installers = new Dictionary<string, string>(s.Installers) { [text] = kept } });
        _store.SetCurrent(version);
        return new(true, $"Mapiah {text} is installed.");
    }

    private static readonly string[] InnoSilentArgs = { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-" };

    private async Task<MapiahInstallResult> UpdateFlatpakAsync(CancellationToken ct)
    {
        var installed = await DetectAsync(ct).ConfigureAwait(false);
        var before = installed.Version;
        var (code, output) = await _runner.RunAsync("flatpak",
            new[] { "update", installed.FlatpakUserScope ? "--user" : "--system", "-y", "--noninteractive", "org.mapiah.mapiah" },
            null, false, ct).ConfigureAwait(false);
        if (code != 0) return new(false, $"flatpak update failed (exit {code}). {Tail(output)}");
        var after = (await DetectAsync(ct).ConfigureAwait(false)).Version;
        return after is not null && (before is null || after > before)
            ? new(true, $"Mapiah {MapiahVersionText.Format(after)} is installed (Flatpak).", installed.ExePath)
            : new(true, "The Flatpak repository has no newer Mapiah yet; it can take a while after a release.", installed.ExePath);
    }

    // ---- rollback --------------------------------------------------------

    /// <summary>The version a rollback would go back to, or null.</summary>
    public Version? RollbackTarget()
    {
        var s = _store.Load();
        var prev = MapiahVersionText.Parse(s.Previous);
        if (prev is null) return null;
        if (OperatingSystem.IsWindows())
            return s.Installers.TryGetValue(MapiahVersionText.Format(prev), out var f) && File.Exists(f) ? prev : null;
        var exe = MapiahManagedStore.ExecutableIn(_store.VersionFolder(prev));
        return exe is not null && File.Exists(exe) ? prev : null;
    }

    public async Task<MapiahInstallResult> RollbackAsync(CancellationToken ct = default)
    {
        if (RollbackTarget() is not { } prev) return new(false, "There is no earlier Mapiah to go back to.");
        var text = MapiahVersionText.Format(prev);
        if (OperatingSystem.IsWindows())
        {
            var installer = _store.Load().Installers[text];
            try
            {
                var (code, output) = await _runner.RunAsync(installer, InnoSilentArgs, null, elevate: true, ct).ConfigureAwait(false);
                if (code != 0) return new(false, $"The Mapiah installer stopped with code {code}. {Tail(output)}");
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { return new(false, ex.Message, Cancelled: true); }
        }
        if (!_store.SwapToPrevious()) return new(false, "There is no earlier Mapiah to go back to.");
        return new(true, $"ThIDE now uses Mapiah {text} again.", _store.CurrentExecutable());
    }

    private static string Tail(string output) =>
        string.IsNullOrWhiteSpace(output) ? "" : output.Length <= 300 ? output : "…" + output[^300..];
}
