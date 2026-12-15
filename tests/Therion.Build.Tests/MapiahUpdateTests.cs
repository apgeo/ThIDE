// Managed Mapiah updates: version reading, the GitHub release feed, the compatibility list, the
// decision, the per-user store, and a whole check → download → verify → install → roll back run
// against a fake GitHub and a fake AppImage. No network, no real Mapiah.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build;
using Therion.Build.Mapiah;
using Therion.Processing.Abstractions;

namespace Therion.Build.Tests;

public class MapiahVersionTests
{
    [Theory]
    [InlineData("v1.2.0", 1, 2, 0)]
    [InlineData("1.10.3", 1, 10, 3)]
    public void Stable_versions_parse(string text, int a, int b, int c) =>
        Assert.Equal(new Version(a, b, c), MapiahVersionText.Parse(text));

    [Theory]
    [InlineData("v1.2.0-rc01")]
    [InlineData("1.2")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_is_not_a_stable_release(string? text) => Assert.Null(MapiahVersionText.Parse(text));

    [Theory]
    [InlineData("Mapiah-1.2.0-linux-x86_64.AppImage")]
    [InlineData("Mapiah-v1.2.0-windows-x64.exe")]
    public void The_version_is_read_from_an_asset_name(string name) =>
        Assert.Equal(new Version(1, 2, 0), MapiahVersionText.FromAssetName(name));
}

public class MapiahVersionReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-mvr-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static void VersionJson(string flutterAssetsParent, string version)
    {
        var d = Path.Combine(flutterAssetsParent, "data", "flutter_assets");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "version.json"), $"{{\"app_name\":\"mapiah\",\"version\":\"{version}\",\"package_name\":\"mapiah\"}}");
    }

    [Fact]
    public void A_bundle_or_unpacked_appimage_reads_data_flutter_assets()
    {
        VersionJson(_dir, "1.2.0");
        Assert.Equal(new Version(1, 2, 0), MapiahVersionReader.Read(Path.Combine(_dir, "AppRun")));
    }

    [Fact]
    public void A_flatpak_wrapper_reads_the_installed_app_tree()
    {
        var root = Path.Combine(_dir, "flatpak");
        VersionJson(Path.Combine(root, "app", "org.mapiah.mapiah", "current", "active", "files", "bin"), "1.1.0");
        var wrapper = Path.Combine(root, "exports", "bin", "org.mapiah.mapiah");
        Assert.Equal(new Version(1, 1, 0), MapiahVersionReader.Read(wrapper));
    }

    [Fact]
    public void A_mac_app_falls_back_to_info_plist()
    {
        var contents = Path.Combine(_dir, "mapiah.app", "Contents");
        Directory.CreateDirectory(contents);
        File.WriteAllText(Path.Combine(contents, "Info.plist"),
            "<plist><dict><key>CFBundleShortVersionString</key>\n  <string>1.0.5</string></dict></plist>");
        Assert.Equal(new Version(1, 0, 5), MapiahVersionReader.Read(Path.Combine(contents, "MacOS", "mapiah")));
    }

    [Fact]
    public void A_mac_bundle_names_its_executable_in_info_plist()
    {
        var app = Path.Combine(_dir, "mapiah.app");
        Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
        File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"),
            "<plist><dict><key>CFBundleExecutable</key>\n\t<string>Mapiah</string></dict></plist>");
        Assert.Equal(Path.Combine(app, "Contents", "MacOS", "Mapiah"), MapiahManagedStore.MacExecutable(app));

        File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"), "<plist><dict></dict></plist>");
        Assert.Equal(Path.Combine(app, "Contents", "MacOS", "mapiah"), MapiahManagedStore.MacExecutable(app));   // before 1.3.0
    }

    [Fact]
    public void An_appimage_file_is_read_by_its_name() =>
        Assert.Equal(new Version(1, 0, 2), MapiahVersionReader.Read("/home/u/Applications/Mapiah-1.0.2-linux-x86_64.AppImage"));

    [Fact]
    public void Nothing_to_read_gives_null() => Assert.Null(MapiahVersionReader.Read(Path.Combine(_dir, "nope", "mapiah")));
}

internal static class MapiahFixtures
{
    public const string AppImageSha = "c568b4649f6349fb7f7281ed17fed1b60894ed02119ff80f8ac0368b34d30f88";

    public static string ReleaseJson(string version, bool prerelease = false, string? appImageSha = AppImageSha, long size = 52192448) => $$"""
        {
          "tag_name": "v{{version}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/rsevero/mapiah/releases/tag/v{{version}}",
          "published_at": "2026-12-07T13:00:00Z",
          "assets": [
            { "name": "Mapiah-{{version}}-linux-x86_64.AppImage", "size": {{size}},
              "browser_download_url": "https://example.invalid/Mapiah-{{version}}-linux-x86_64.AppImage",
              "digest": {{(appImageSha is null ? "null" : $"\"sha256:{appImageSha}\"")}} },
            { "name": "Mapiah-v{{version}}-windows-x64.exe", "size": 10,
              "browser_download_url": "https://example.invalid/Mapiah-v{{version}}-windows-x64.exe", "digest": null },
            { "name": "Mapiah-User-Guide-en.pdf", "size": 10, "browser_download_url": "https://example.invalid/guide.pdf" }
          ]
        }
        """;

    public static string Compat(params (string Version, string Status, string? AppImageSha)[] entries) =>
        "{ \"schema\": 1, \"minimumVersion\": \"1.0.2\", \"versions\": [" +
        string.Join(",", entries.Select(e =>
            $"{{\"version\":\"{e.Version}\",\"status\":\"{e.Status}\",\"sha256\":{{" +
            (e.AppImageSha is null ? "" : $"\"Mapiah-{e.Version}-linux-x86_64.AppImage\":\"{e.AppImageSha}\"") + "}}")) +
        "] }";

    public static MapiahRelease Release(string version) => MapiahReleaseFeed.ParseLatest(ReleaseJson(version))!;
}

public class MapiahReleaseFeedTests
{
    [Fact]
    public void The_latest_release_is_read_with_its_assets_and_digests()
    {
        var r = MapiahReleaseFeed.ParseLatest(MapiahFixtures.ReleaseJson("1.2.0"))!;

        Assert.Equal(new Version(1, 2, 0), r.Version);
        var appImage = MapiahReleaseFeed.FindAsset(r, MapiahAssetKind.LinuxX64AppImage)!;
        Assert.Equal("Mapiah-1.2.0-linux-x86_64.AppImage", appImage.Name);
        Assert.Equal(MapiahFixtures.AppImageSha, appImage.Sha256);
        Assert.Equal("Mapiah-v1.2.0-windows-x64.exe", MapiahReleaseFeed.FindAsset(r, MapiahAssetKind.WindowsX64Installer)!.Name);
        Assert.Null(MapiahReleaseFeed.FindAsset(r, MapiahAssetKind.MacUniversalDmg));   // the DMG often arrives later
    }

    [Fact]
    public void A_prerelease_is_not_offered() =>
        Assert.Null(MapiahReleaseFeed.ParseLatest(MapiahFixtures.ReleaseJson("1.3.0", prerelease: true)));

    [Theory]
    [InlineData("sha256:ABCDEF", null)]
    [InlineData("md5:00", null)]
    [InlineData(null, null)]
    public void Only_a_full_sha256_digest_counts(string? digest, string? expected) =>
        Assert.Equal(expected, MapiahReleaseFeed.Sha256FromDigest(digest));
}

public class MapiahCompatManifestTests
{
    private static readonly MapiahCompatManifest M = MapiahCompatManifest.Parse(
        MapiahFixtures.Compat(("1.2.0", "tested", MapiahFixtures.AppImageSha), ("1.1.0", "blocked", null), ("1.0.2", "tested", null)));

    [Fact]
    public void Versions_are_tested_blocked_untested_or_too_old()
    {
        Assert.Equal(MapiahCompatStatus.Tested, M.Evaluate(new Version(1, 2, 0)));
        Assert.Equal(MapiahCompatStatus.Blocked, M.Evaluate(new Version(1, 1, 0)));
        Assert.Equal(MapiahCompatStatus.Untested, M.Evaluate(new Version(1, 3, 0)));
        Assert.Equal(MapiahCompatStatus.TooOld, M.Evaluate(new Version(0, 4, 4)));
        Assert.Equal(new Version(1, 2, 0), M.NewestTested);
    }

    [Fact]
    public void Hashes_are_looked_up_by_exact_asset_name() =>
        Assert.Equal(MapiahFixtures.AppImageSha, M.Sha256For(new Version(1, 2, 0), "Mapiah-1.2.0-linux-x86_64.AppImage"));

    [Fact]
    public void The_file_in_the_repository_parses_and_lists_a_tested_version()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "compat", "mapiah-compat.json"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var m = MapiahCompatManifest.Parse(File.ReadAllText(Path.Combine(dir!, "compat", "mapiah-compat.json")));
        Assert.NotNull(m.NewestTested);
        Assert.NotNull(m.MinimumVersion);
    }
}

public class MapiahUpdatePlannerTests
{
    private static readonly MapiahCompatManifest Compat = MapiahCompatManifest.Parse(
        MapiahFixtures.Compat(("1.2.0", "tested", null), ("1.1.0", "blocked", null)));

    private static MapiahUpdateDecision Decide(MapiahInstallKind kind, string? have, string latest,
        bool testedOnly = true, string? skipped = null, MapiahAssetKind? asset = MapiahAssetKind.LinuxX64AppImage) =>
        MapiahUpdatePlanner.Decide(
            new MapiahInstallation(kind, kind == MapiahInstallKind.NotFound ? null : "/x/mapiah", MapiahVersionText.Parse(have)),
            MapiahFixtures.Release(latest), Compat, testedOnly, MapiahVersionText.Parse(skipped), asset);

    [Fact]
    public void Same_or_newer_is_up_to_date() =>
        Assert.Equal(MapiahUpdateVerdict.UpToDate, Decide(MapiahInstallKind.Managed, "1.2.0", "1.2.0").Verdict);

    [Fact]
    public void A_tested_newer_release_is_offered_with_its_digest()
    {
        var d = Decide(MapiahInstallKind.Managed, "1.0.2", "1.2.0");
        Assert.Equal(MapiahUpdateVerdict.UpdateAvailable, d.Verdict);
        Assert.Equal(MapiahUpdateAction.InstallManaged, d.Action);
        Assert.Equal(MapiahFixtures.AppImageSha, d.ExpectedSha256);
        Assert.True(d.Offers);
    }

    [Fact]
    public void An_untested_release_is_held_back_unless_the_user_allows_it()
    {
        Assert.Equal(MapiahUpdateVerdict.HeldBackUntested, Decide(MapiahInstallKind.Managed, "1.2.0", "1.3.0").Verdict);
        Assert.Equal(MapiahUpdateVerdict.UpdateAvailable, Decide(MapiahInstallKind.Managed, "1.2.0", "1.3.0", testedOnly: false).Verdict);
    }

    [Fact]
    public void A_blocked_release_is_never_offered() =>
        Assert.Equal(MapiahUpdateVerdict.Blocked, Decide(MapiahInstallKind.Managed, "1.0.2", "1.1.0", testedOnly: false).Verdict);

    [Fact]
    public void A_skipped_release_is_not_offered_again()
    {
        var d = Decide(MapiahInstallKind.Managed, "1.0.2", "1.2.0", skipped: "1.2.0");
        Assert.Equal(MapiahUpdateVerdict.Skipped, d.Verdict);
        Assert.False(d.Offers);
    }

    [Fact]
    public void Each_kind_of_install_gets_its_own_action()
    {
        Assert.Equal(MapiahUpdateAction.UpdateFlatpak, Decide(MapiahInstallKind.Flatpak, "1.0.2", "1.2.0").Action);
        Assert.Equal(MapiahUpdateAction.OpenReleasePage, Decide(MapiahInstallKind.Override, "1.0.2", "1.2.0").Action);
        Assert.Equal(MapiahUpdateAction.InstallManaged, Decide(MapiahInstallKind.External, "1.0.2", "1.2.0").Action);
        Assert.Equal(MapiahUpdateAction.InstallManaged, Decide(MapiahInstallKind.FlathubLegacy, "0.3.0", "1.2.0").Action);
        Assert.Equal(MapiahUpdateAction.RunWindowsInstaller,
            Decide(MapiahInstallKind.External, "1.0.2", "1.2.0", asset: MapiahAssetKind.WindowsX64Installer).Action);
    }

    [Fact]
    public void Nothing_installed_offers_an_install() =>
        Assert.Equal(MapiahUpdateVerdict.NotInstalled, Decide(MapiahInstallKind.NotFound, null, "1.2.0").Verdict);

    [Fact]
    public void A_release_without_this_platforms_file_points_at_the_release_page()
    {
        var d = Decide(MapiahInstallKind.Managed, "1.0.2", "1.2.0", asset: MapiahAssetKind.MacUniversalDmg);
        Assert.Equal(MapiahUpdateVerdict.NoAssetForPlatform, d.Verdict);
        Assert.Equal(MapiahUpdateAction.OpenReleasePage, d.Action);
    }
}

public class MapiahManagedStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-mstore-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Install(MapiahManagedStore store, string v)
    {
        var folder = store.VersionFolder(MapiahVersionText.Parse(v)!);
        var exe = MapiahManagedStore.ExecutableIn(folder);
        if (exe is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllText(exe, "");
        }
        else Directory.CreateDirectory(folder);
        store.SetCurrent(MapiahVersionText.Parse(v)!);
    }

    [Fact]
    public void Only_the_current_and_previous_versions_are_kept_and_rollback_swaps_them()
    {
        var store = new MapiahManagedStore(_root);
        Install(store, "1.0.2");
        Install(store, "1.1.0");
        Install(store, "1.2.0");

        var s = store.Load();
        Assert.Equal("1.2.0", s.Current);
        Assert.Equal("1.1.0", s.Previous);
        Assert.False(Directory.Exists(Path.Combine(_root, "1.0.2")));
        if (!OperatingSystem.IsWindows())
            // macOS file systems are usually case-insensitive, so the probe for "Mapiah" (1.3.0 and later)
            // already matches the "mapiah" this test writes.
            Assert.EndsWith(Path.Combine("1.2.0", OperatingSystem.IsMacOS() ? "mapiah.app/Contents/MacOS/mapiah" : "AppRun"), store.CurrentExecutable(),
                OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        Assert.True(store.SwapToPrevious());
        Assert.Equal("1.1.0", store.Load().Current);
        Assert.Equal("1.2.0", store.Load().Previous);
    }

    [Fact]
    public void A_deleted_managed_copy_is_not_reported()
    {
        var store = new MapiahManagedStore(_root);
        Install(store, "1.2.0");
        Directory.Delete(Path.Combine(_root, "1.2.0"), true);
        Assert.Null(store.CurrentExecutable());
    }
}

/// <summary>The whole flow on Linux: the fake runner plays the AppImage's --appimage-extract.</summary>
public class MapiahUpdaterLinuxFlowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-mupd-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static readonly byte[] Payload1 = Encoding.UTF8.GetBytes("fake AppImage 1.2.0");
    private static readonly byte[] Payload2 = Encoding.UTF8.GetBytes("fake AppImage 1.3.0 (a little longer)");
    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    private sealed class FakeHttp : HttpMessageHandler
    {
        public readonly Dictionary<string, Func<HttpResponseMessage>> Routes = new();
        public readonly List<string> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.ToString());
            Assert.NotEmpty(request.Headers.UserAgent);
            return Task.FromResult(Routes.TryGetValue(request.RequestUri!.ToString(), out var f) ? f() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static HttpResponseMessage Ok(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s) };
    private static HttpResponseMessage Ok(byte[] b) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(b) };

    /// <summary>Unpacks a "release": writes squashfs-root/AppRun and its version.json for the version
    /// named in the AppImage's file name.</summary>
    private sealed class FakeAppImageRunner : IMapiahCommandRunner
    {
        public int Calls;
        public Task<(int, string)> RunAsync(string file, IReadOnlyList<string> args, string? cwd, bool elevate, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(new[] { "--appimage-extract" }, args);
            var v = MapiahVersionText.Format(MapiahVersionText.FromAssetName(Path.GetFileName(file)));
            var root = Path.Combine(cwd!, "squashfs-root");
            Directory.CreateDirectory(Path.Combine(root, "data", "flutter_assets"));
            File.WriteAllText(Path.Combine(root, "AppRun"), "#!/bin/sh\n");
            File.WriteAllText(Path.Combine(root, "data", "flutter_assets", "version.json"), $"{{\"version\":\"{v}\"}}");
            return Task.FromResult((0, "squashfs-root/AppRun"));
        }
    }

    /// <summary>Stands in for the locator: the managed copy when there is one, else "not found".</summary>
    private sealed class ManagedOnlyLocator(MapiahManagedStore store) : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken ct = default) =>
            ValueTask.FromResult(store.CurrentExecutable() is { } p
                ? new ToolInfo(toolId, p, null, ExternalToolLocator.ManagedSource) : null);
    }

    private (MapiahUpdater Updater, FakeHttp Http, FakeAppImageRunner Runner) Make(string latest, string compat)
    {
        var http = new FakeHttp();
        http.Routes["https://api.test/latest"] = () => Ok(latest);
        http.Routes["https://compat.test/mapiah-compat.json"] = () => Ok(compat);
        http.Routes["https://api.test/tags/1.2.0"] = () => Ok(MapiahFixtures.ReleaseJson("1.2.0", appImageSha: Sha(Payload1), size: Payload1.Length));
        http.Routes["https://example.invalid/Mapiah-1.2.0-linux-x86_64.AppImage"] = () => Ok(Payload1);
        http.Routes["https://example.invalid/Mapiah-1.3.0-linux-x86_64.AppImage"] = () => Ok(Payload2);
        var store = new MapiahManagedStore(_root);
        var runner = new FakeAppImageRunner();
        var updater = new MapiahUpdater(new HttpClient(http), new ManagedOnlyLocator(store), store, runner)
        {
            ReleaseApiUrl = "https://api.test/latest",
            ReleaseByTagUrl = "https://api.test/tags/{0}",
            CompatUrl = "https://compat.test/mapiah-compat.json",
            AssetKind = MapiahAssetKind.LinuxX64AppImage,
        };
        return (updater, http, runner);
    }

    [Fact]
    public async Task Check_install_update_and_roll_back()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;   // the managed layout is the Linux one
        var compat = MapiahFixtures.Compat(("1.2.0", "tested", Sha(Payload1)), ("1.3.0", "tested", Sha(Payload2)));
        var (updater, _, runner) = Make(MapiahFixtures.ReleaseJson("1.2.0", appImageSha: null, size: Payload1.Length), compat);

        var first = await updater.CheckAsync(testedOnly: true, skippedVersion: null);
        Assert.Equal(MapiahUpdateVerdict.NotInstalled, first.Decision.Verdict);
        Assert.Equal(Sha(Payload1), first.Decision.ExpectedSha256);   // from the compatibility list
        var installed = await updater.InstallAsync(first.Decision);
        Assert.True(installed.Success, installed.Message);
        Assert.Equal(new Version(1, 2, 0), (await updater.DetectAsync()).Version);
        Assert.Equal(MapiahInstallKind.Managed, (await updater.DetectAsync()).Kind);

        var (updater2, _, _) = Make(MapiahFixtures.ReleaseJson("1.3.0", appImageSha: null, size: Payload2.Length), compat);
        var second = await updater2.CheckAsync(true, null);
        Assert.Equal(MapiahUpdateVerdict.UpdateAvailable, second.Decision.Verdict);
        Assert.True((await updater2.InstallAsync(second.Decision)).Success);
        Assert.Equal(new Version(1, 3, 0), (await updater2.DetectAsync()).Version);
        Assert.Equal(new Version(1, 2, 0), updater2.RollbackTarget());

        var back = await updater2.RollbackAsync();
        Assert.True(back.Success, back.Message);
        Assert.Equal(new Version(1, 2, 0), (await updater2.DetectAsync()).Version);
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public async Task A_checksum_mismatch_installs_nothing()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
        var wrong = new string('0', 64);
        var (updater, _, runner) = Make(MapiahFixtures.ReleaseJson("1.2.0", appImageSha: null, size: Payload1.Length),
            MapiahFixtures.Compat(("1.2.0", "tested", wrong)));

        var check = await updater.CheckAsync(true, null);
        var result = await updater.InstallAsync(check.Decision);

        Assert.False(result.Success);
        Assert.Contains("checksum", result.Message);
        Assert.Equal(0, runner.Calls);
        Assert.Null(updater.Store.CurrentExecutable());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root, "downloads")));
    }

    [Fact]
    public async Task Without_any_checksum_nothing_is_installed()
    {
        var (updater, _, runner) = Make(MapiahFixtures.ReleaseJson("1.2.0", appImageSha: null, size: Payload1.Length),
            MapiahFixtures.Compat(("1.2.0", "tested", null)));

        var check = await updater.CheckAsync(true, null);
        var result = await updater.InstallAsync(check.Decision);

        Assert.False(result.Success);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task An_untested_latest_release_falls_back_to_the_newest_tested_one()
    {
        var (updater, http, _) = Make(MapiahFixtures.ReleaseJson("1.3.0"), MapiahFixtures.Compat(("1.2.0", "tested", null)));

        var check = await updater.CheckAsync(testedOnly: true, skippedVersion: null);

        Assert.Equal(new Version(1, 3, 0), check.Latest!.Version);
        Assert.Equal(MapiahUpdateVerdict.NotInstalled, check.Decision.Verdict);
        Assert.Equal(new Version(1, 2, 0), check.Decision.Release!.Version);
        Assert.Contains("https://api.test/tags/1.2.0", http.Requests);
    }

    [Fact]
    public async Task An_unreachable_compatibility_list_makes_every_version_untested()
    {
        var (updater, http, _) = Make(MapiahFixtures.ReleaseJson("1.2.0"), "{}");
        http.Routes.Remove("https://compat.test/mapiah-compat.json");

        var check = await updater.CheckAsync(true, null);

        Assert.Equal(MapiahUpdateVerdict.HeldBackUntested, check.Decision.Verdict);
        Assert.NotNull(check.Error);
    }

    [Fact]
    public async Task GitHub_unreachable_is_reported_not_thrown()
    {
        var (updater, http, _) = Make("{}", "{}");
        http.Routes.Remove("https://api.test/latest");

        var check = await updater.CheckAsync(true, null);

        Assert.Null(check.Latest);
        Assert.False(check.Decision.Offers);
        Assert.NotNull(check.Error);
    }
}

public class ManagedLocatorOrderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-mloc-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class FakeOverrides(Dictionary<string, string> map) : IExternalToolPathOverrides
    {
        public IReadOnlyDictionary<string, string> Overrides => map;
        public void Set(string toolId, string? path) { }
        public event EventHandler? OverridesChanged { add { } remove { } }
    }

    [Fact]
    public async Task The_managed_copy_wins_over_well_known_installs_but_not_over_the_users_override()
    {
        Directory.CreateDirectory(_dir);
        var managed = Path.Combine(_dir, "AppRun");
        var mine = Path.Combine(_dir, "my-mapiah");
        File.WriteAllText(managed, "");
        File.WriteAllText(mine, "");

        var noOverride = new ExternalToolLocator(new FakeOverrides(new()), id => id == ExternalToolLocator.Mapiah ? managed : null);
        var found = await noOverride.FindAsync(ExternalToolLocator.Mapiah);
        Assert.Equal(managed, found!.Path);
        Assert.Equal(ExternalToolLocator.ManagedSource, found.Source);

        var withOverride = new ExternalToolLocator(new FakeOverrides(new() { [ExternalToolLocator.Mapiah] = mine }), _ => managed);
        Assert.Equal(mine, (await withOverride.FindAsync(ExternalToolLocator.Mapiah))!.Path);
    }
}
