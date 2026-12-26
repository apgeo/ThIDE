// Therion updates: where a Therion comes from, what is offered for it, and a whole check → download →
// verify → install → roll back run against a fake GitHub and a fake installer. No network, no real Therion.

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
using Therion.Build.TherionUpdates;
using Therion.Processing.Abstractions;

namespace Therion.Build.Tests;

public class TherionUpdateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-thupd-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static string Sha(string payload) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    private static string Payload(string version) => "installer of " + version;

    private static string ReleaseJson(string v, bool digest = true) => $$"""
        { "tag_name": "v{{v}}", "draft": false, "prerelease": false, "html_url": "https://example.invalid/{{v}}",
          "assets": [
            { "name": "sha256-v{{v}}.txt", "size": 1, "browser_download_url": "https://example.invalid/sums" },
            { "name": "therion-setup-v{{v}}.exe", "size": {{Payload(v).Length}},
              "browser_download_url": "https://example.invalid/setup-{{v}}",
              "digest": {{(digest ? $"\"sha256:{Sha(Payload(v))}\"" : "null")}} } ] }
        """;

    private static string Compat(params (string Version, string Status)[] entries) => "{ \"versions\": [" + string.Join(",",
        entries.Select(e => $"{{\"version\":\"{e.Version}\",\"status\":\"{e.Status}\",\"sha256\":{{}}}}")) + "] }";

    private sealed class FakeHttp : HttpMessageHandler
    {
        public readonly Dictionary<string, string> Routes = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(
            Routes.TryGetValue(r.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    /// <summary>A computer with one Therion on it, which running an installer replaces.</summary>
    private sealed class Computer : IExternalToolLocator, IMapiahCommandRunner
    {
        public string? Path = @"C:\Program Files\Therion\therion.exe";
        public string? Version = "6.4.0";
        public string Source = "well-known";
        public string Madison = "";
        public int ExitCode;
        public bool InstallerWorks = true;
        public Action? WhileInstalling;
        public readonly List<(string[] Args, bool Elevated)> Installs = new();

        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken ct = default) =>
            ValueTask.FromResult(Path is null ? null : new ToolInfo(toolId, Path, Version, Source));

        public Task<(int, string)> RunAsync(string file, IReadOnlyList<string> args, string? cwd, bool elevate, CancellationToken ct)
        {
            if (file.EndsWith("apt-cache", StringComparison.Ordinal)) return Task.FromResult((0, Madison));
            Installs.Add((args.ToArray(), elevate));
            WhileInstalling?.Invoke();
            if (ExitCode == 0 && InstallerWorks)
            {
                Version = File.ReadAllText(file)["installer of ".Length..];
                Path ??= @"C:\Users\x\AppData\Local\Programs\Therion\therion.exe";
            }
            return Task.FromResult((ExitCode, ""));
        }
    }

    private (TherionUpdater Updater, FakeHttp Http) Make(Computer pc, string latest, string compat, bool windows = true,
        ICompileGate? gate = null, IReadOnlyList<string>? running = null, params string[] files)
    {
        var http = new FakeHttp { Routes = { ["https://api.test/latest"] = ReleaseJson(latest), ["https://compat.test/c.json"] = compat } };
        foreach (var v in new[] { "6.4.0", "6.4.1", "6.4.2" })
        {
            http.Routes["https://api.test/tags/" + v] = ReleaseJson(v);
            http.Routes["https://example.invalid/setup-" + v] = Payload(v);
        }
        http.Routes["https://api.test/tags/6.3.4"] = ReleaseJson("6.3.4", digest: false);
        return (new TherionUpdater(new HttpClient(http), pc, new MapiahManagedStore(_root), pc, gate)
        {
            ReleaseApiUrl = "https://api.test/latest",
            ReleaseByTagUrl = "https://api.test/tags/{0}",
            CompatUrl = "https://compat.test/c.json",
            Windows = windows,
            FileExists = files.Contains,
            ProgramsRunningFrom = _ => running ?? [],
        }, http);
    }

    // ---- where Therion comes from ----

    [Theory]
    [InlineData(@"C:\Program Files\Therion\therion.exe", true, "well-known", TherionInstallKind.WindowsAllUsers)]
    [InlineData(@"C:\Users\x\AppData\Local\Programs\Therion\therion.exe", true, "well-known", TherionInstallKind.WindowsPerUser)]
    [InlineData(@"C:\Program Files\Therion\therion.exe", true, "override", TherionInstallKind.Override)]
    [InlineData("/usr/bin/therion", false, "well-known", TherionInstallKind.LinuxPackage)]
    [InlineData("/usr/local/bin/therion", false, "well-known", TherionInstallKind.External)]
    [InlineData("/opt/homebrew/bin/therion", false, "well-known", TherionInstallKind.Homebrew)]
    public void The_path_says_how_Therion_was_installed(string path, bool windows, string source, TherionInstallKind kind)
    {
        var i = TherionUpdater.Classify(new ToolInfo("therion", path, "6.4.1", source), windows, @"C:\Users\x\AppData\Local\Programs\Therion");
        Assert.Equal(kind, i.Kind);
        Assert.Equal(new Version(6, 4, 1), i.Version);
    }

    [Fact]
    public void The_newest_packaged_version_is_read_from_madison() => Assert.Equal(new Version(6, 4, 1), TherionUpdater.NewestInMadison("""
           therion | 6.3.4-2build1 | http://archive.ubuntu.com/ubuntu resolute/universe amd64 Packages
           therion | 1:6.4.1ds1-1 | http://deb.example resolute/main amd64 Packages
        therion-doc | 9.9.9-1 | http://deb.example resolute/main amd64 Packages
        """));

    // ---- what is offered ----

    [Theory]
    [InlineData(TherionInstallKind.WindowsAllUsers, true, false, TherionUpdateAction.RunWindowsInstaller)]
    [InlineData(TherionInstallKind.NotFound, true, false, TherionUpdateAction.RunWindowsInstaller)]
    [InlineData(TherionInstallKind.Override, true, false, TherionUpdateAction.OpenReleasePage)]
    [InlineData(TherionInstallKind.LinuxPackage, false, true, TherionUpdateAction.UsePackageManager)]
    [InlineData(TherionInstallKind.LinuxPackage, false, false, TherionUpdateAction.OpenReleasePage)]
    [InlineData(TherionInstallKind.External, false, true, TherionUpdateAction.OpenReleasePage)]
    public void Each_kind_of_install_gets_its_own_action(TherionInstallKind kind, bool windows, bool packages, TherionUpdateAction action) =>
        Assert.Equal(action, TherionUpdatePlanner.ActionFor(kind, windows, packages));

    [Fact]
    public async Task An_untested_release_falls_back_to_the_newest_tested_one_and_is_offered_apart()
    {
        var (updater, _) = Make(new Computer(), "6.4.2", Compat(("6.4.1", "tested")));

        var check = await updater.CheckAsync(testedOnly: true, skippedVersion: null);

        Assert.True(check.Decision.Installable);
        Assert.Equal(new Version(6, 4, 1), check.Decision.Release!.Version);
        Assert.Equal(new Version(6, 4, 2), check.Untested?.Release?.Version);
    }

    [Fact]
    public async Task A_blocked_release_is_never_offered()
    {
        var (updater, _) = Make(new Computer(), "6.4.1", Compat(("6.4.1", "blocked")));
        var check = await updater.CheckAsync(testedOnly: false, skippedVersion: null);
        Assert.Equal(MapiahUpdateVerdict.Blocked, check.Decision.Verdict);
        Assert.Null(check.Untested);
    }

    [Fact]
    public async Task On_Linux_the_package_sources_are_asked_and_nothing_is_installed()
    {
        var pc = new Computer { Path = "/usr/bin/therion", Version = "6.3.4", Madison = "therion | 6.3.4-2build1 | http://x Packages" };
        var (updater, _) = Make(pc, "6.4.1", Compat(("6.4.1", "tested")), windows: false, files: "/usr/bin/apt-cache");

        var check = await updater.CheckAsync(true, null);

        Assert.Equal(TherionUpdateAction.UsePackageManager, check.Decision.Action);
        Assert.False(check.Decision.Installable);
        Assert.Equal(new Version(6, 3, 4), check.Package!.Candidate);
        Assert.False(check.PackageHasUpdate);
        Assert.Contains("apt install therion", check.Package.Command);
        Assert.False((await updater.InstallAsync(check.Decision)).Success);
        Assert.Empty(pc.Installs);
    }

    [Fact]
    public async Task GitHub_unreachable_is_reported_not_thrown()
    {
        var (updater, http) = Make(new Computer(), "6.4.1", "{}");
        http.Routes.Remove("https://api.test/latest");
        var check = await updater.CheckAsync(true, null);
        Assert.Null(check.Latest);
        Assert.False(check.Decision.Offers);
        Assert.NotNull(check.Error);
    }

    // ---- install and roll back ----

    [Fact]
    public async Task Update_and_roll_back_on_Windows()
    {
        var pc = new Computer();
        var gate = new CompileGate();
        bool held = false;
        pc.WhileInstalling = () => held = gate.IsBusy;
        var (updater, _) = Make(pc, "6.4.1", Compat(("6.4.1", "tested")), gate: gate);

        var result = await updater.InstallAsync((await updater.CheckAsync(true, null)).Decision);

        Assert.True(result.Success, result.Message);
        Assert.Equal("6.4.1", pc.Version);
        var run = Assert.Single(pc.Installs);
        Assert.True(run.Elevated);
        Assert.Contains("/ALLUSERS", run.Args);
        Assert.Contains("/NOCLOSEAPPLICATIONS", run.Args);
        Assert.True(held);              // no compile could start meanwhile
        Assert.False(gate.IsBusy);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root, "downloads")));
        Assert.Equal(new Version(6, 4, 0), updater.RollbackTarget());

        var back = await updater.RollbackAsync();
        Assert.True(back.Success, back.Message);
        Assert.Equal("6.4.0", pc.Version);
        Assert.Equal(new Version(6, 4, 1), updater.RollbackTarget());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("per-user")]
    public async Task A_first_install_and_a_per_user_one_need_no_administrator(string? existing)
    {
        var perUser = ExternalToolLocator.WindowsPerUserTherion();
        if (perUser is null) return;
        var pc = new Computer { Path = existing is null ? null : Path.Combine(perUser, "therion.exe") };
        var (updater, _) = Make(pc, "6.4.1", Compat(("6.4.1", "tested")));

        var result = await updater.InstallAsync((await updater.CheckAsync(true, null)).Decision);

        Assert.True(result.Success, result.Message);
        var run = Assert.Single(pc.Installs);
        Assert.False(run.Elevated);
        Assert.Contains("/CURRENTUSER", run.Args);
    }

    [Fact]
    public async Task There_is_no_way_back_to_a_version_that_cannot_be_checked()
    {
        var (updater, _) = Make(new Computer { Version = "6.3.4" }, "6.4.1", Compat(("6.4.1", "tested")));
        Assert.True((await updater.InstallAsync((await updater.CheckAsync(true, null)).Decision)).Success);
        Assert.Null(updater.RollbackTarget());
    }

    [Fact]
    public async Task Nothing_is_installed_while_Therions_programs_run_or_a_compile_does()
    {
        var pc = new Computer { Path = Path.Combine(_root, "therion.exe") };   // a path this system can take apart
        var (updater, _) = Make(pc, "6.4.1", Compat(("6.4.1", "tested")), running: ["loch.exe"]);
        var r = await updater.InstallAsync((await updater.CheckAsync(true, null)).Decision);
        Assert.False(r.Success);
        Assert.Contains("loch.exe", r.Message);

        var gate = new CompileGate();
        using var compile = gate.TryAcquire();
        (updater, _) = Make(pc, "6.4.1", Compat(("6.4.1", "tested")), gate: gate);
        Assert.False((await updater.InstallAsync((await updater.CheckAsync(true, null)).Decision)).Success);
        Assert.Empty(pc.Installs);
    }

    [Fact]
    public async Task A_wrong_checksum_installs_nothing()
    {
        var pc = new Computer();
        var (updater, http) = Make(pc, "6.4.1", Compat(("6.4.1", "tested")));
        var decision = (await updater.CheckAsync(true, null)).Decision;
        http.Routes["https://example.invalid/setup-6.4.1"] = "Installer of 6.4.1";
        var r = await updater.InstallAsync(decision);
        Assert.False(r.Success);
        Assert.Contains("checksum", r.Message);
        Assert.Empty(pc.Installs);
    }

    [Fact]
    public async Task An_installer_that_changed_nothing_is_not_called_a_success()
    {
        var (updater, _) = Make(new Computer { InstallerWorks = false }, "6.4.1", Compat(("6.4.1", "tested")));
        var r = await updater.InstallAsync((await updater.CheckAsync(true, null)).Decision);
        Assert.False(r.Success);
        Assert.Contains("6.4.0", r.Message);
        Assert.Null(updater.RollbackTarget());
    }

    // ---- the list in the repository ----

    [Fact]
    public void The_list_in_the_repository_has_the_release_ThIDE_follows_as_tested()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "compat", "therion-compat.json"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var m = MapiahCompatManifest.Parse(File.ReadAllText(Path.Combine(dir!, "compat", "therion-compat.json")));
        var t = Therion.Core.TherionSyntaxVersion.Default;
        var version = new Version(t.Major, t.Minor, t.Patch);
        Assert.Equal(MapiahCompatStatus.Tested, m.Evaluate(version));
        Assert.NotNull(m.Sha256For(version, $"therion-setup-v{version}.exe"));
    }
}
