// When ThIDE checks for Therion updates and what it says: never before the user agreed, never when turned
// off, at most once a day; on Linux the package manager's command, once per version. GitHub is faked.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build.Mapiah;
using Therion.Build.TherionUpdates;
using Therion.Processing.Abstractions;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public class TherionUpdateServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-tus-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class FakeHttp : HttpMessageHandler
    {
        public readonly List<string> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            string? body = url switch
            {
                "https://api.test/latest" => Release("6.4.2"),
                "https://api.test/tags/6.4.1" => Release("6.4.1"),
                "https://compat.test/c.json" => "{\"versions\":[{\"version\":\"6.4.1\",\"status\":\"tested\"}]}",
                _ => null,
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }

        private static string Release(string v) =>
            "{\"tag_name\":\"v" + v + "\",\"html_url\":\"https://example.invalid/r\",\"assets\":[{\"name\":\"therion-setup-v" + v +
            ".exe\",\"size\":10,\"browser_download_url\":\"https://example.invalid/a\",\"digest\":\"sha256:" + new string('a', 64) + "\"}]}";
    }

    private sealed class RecordingNotifications : INotificationService
    {
        public event EventHandler<AppNotification>? Posted;
        public event EventHandler? UnreadChanged;
        public System.Collections.ObjectModel.ObservableCollection<AppNotification> History { get; } = new();
        public int UnreadCount => History.Count;
        public void Post(AppNotification n) { History.Insert(0, n); Posted?.Invoke(this, n); UnreadChanged?.Invoke(this, EventArgs.Empty); }
        public void Info(string t, string m, string? l = null, Action? a = null) => Post(new(t, m, NotificationKind.Info, l, a));
        public void Success(string t, string m, string? l = null, Action? a = null) => Post(new(t, m, NotificationKind.Success, l, a));
        public void Warning(string t, string m, string? l = null, Action? a = null) => Post(new(t, m, NotificationKind.Warning, l, a));
        public void Error(string t, string m, string? l = null, Action? a = null) => Post(new(t, m, NotificationKind.Error, l, a));
        public void MarkAllRead() { }
        public void Clear() => History.Clear();
    }

    private sealed class Computer : IExternalToolLocator, IMapiahCommandRunner
    {
        public string? Path;
        public string? Version;
        public string Candidate = "6.3.4";
        public int Installs;
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken ct = default) =>
            ValueTask.FromResult(Path is null ? null : new ToolInfo(toolId, Path, Version, "well-known"));
        public Task<(int ExitCode, string Output)> RunAsync(string f, IReadOnlyList<string> a, string? w, bool e, CancellationToken ct)
        {
            if (f.EndsWith("apt-cache", StringComparison.Ordinal)) return Task.FromResult((0, $"therion | {Candidate}-1 | http://x Packages"));
            Installs++;
            return Task.FromResult((0, ""));
        }
    }

    private sealed record Fixture(TherionUpdateService Service, Computer Pc, FakeHttp Http, AppSettingsService Settings,
        RecordingNotifications Notes, MapiahManagedStore Store, List<string> Copied)
    {
        /// <summary>As if a day had passed since the last check.</summary>
        public Task NextDayAsync()
        {
            Store.Update(s => s with { LastCheckUtc = DateTimeOffset.UtcNow.AddHours(-25) });
            return Service.RunStartupAsync();
        }
    }

    private sealed class FakeTerminal(Func<string, int?> run) : ITerminalRunner
    {
        public bool Available => true;
        public Task<int?> RunAsync(string command, CancellationToken ct = default) => Task.FromResult(run(command));
    }

    private Fixture Make(bool windows, string? version = "6.3.4", bool allowed = true, Func<Computer, string, int?>? terminal = null)
    {
        var pc = new Computer { Version = version, Path = version is null ? null : windows ? @"C:\Program Files\Therion\therion.exe" : "/usr/bin/therion" };
        var http = new FakeHttp();
        var store = new MapiahManagedStore(Path.Combine(_dir, "tools"));
        var updater = new TherionUpdater(new HttpClient(http), pc, store, pc)
        {
            ReleaseApiUrl = "https://api.test/latest",
            ReleaseByTagUrl = "https://api.test/tags/{0}",
            CompatUrl = "https://compat.test/c.json",
            Windows = windows,
            FileExists = f => f == "/usr/bin/apt-cache",
            ProgramsRunningFrom = _ => [],
        };
        var settings = new AppSettingsService(Path.Combine(_dir, "settings.json"));
        if (allowed) settings.Update(s => s with { TherionUpdateCheckAllowed = true });
        var notes = new RecordingNotifications();
        var copied = new List<string>();
        return new(new TherionUpdateService(updater, settings, notes, copy: copied.Add,
            terminal: terminal is null ? null : new FakeTerminal(c => terminal(pc, c))), pc, http, settings, notes, store, copied);
    }

    [Fact]
    public async Task Before_the_user_agrees_nothing_is_sent_and_ThIDE_asks()
    {
        var f = Make(windows: false, allowed: false);

        await f.Service.RunStartupAsync();

        Assert.Empty(f.Http.Requests);
        var ask = Assert.Single(f.Notes.History);
        ask.SecondaryAction!();   // "No thanks"
        Assert.False(f.Settings.Current.TherionUpdateCheckAllowed);
        await f.Service.RunStartupAsync();
        Assert.Empty(f.Http.Requests);
        Assert.Single(f.Notes.History);
    }

    [Fact]
    public async Task It_checks_at_most_once_a_day()
    {
        var f = Make(windows: false);
        f.Store.Update(s => s with { LastCheckUtc = DateTimeOffset.UtcNow.AddHours(-2) });
        await f.Service.RunStartupAsync();
        Assert.Empty(f.Http.Requests);
        await f.NextDayAsync();
        Assert.Contains("https://api.test/latest", f.Http.Requests);
    }

    [Fact]
    public async Task On_Windows_the_tested_version_is_offered_and_the_untested_one_beside_it()
    {
        var f = Make(windows: true);

        await f.Service.RunStartupAsync();

        var offer = Assert.Single(f.Notes.History);
        Assert.Contains("6.4.1", offer.Title);
        Assert.Contains("6.4.2", offer.SecondaryActionLabel);
        // The untested one is installed only after a yes to the warning.
        Assert.True((await f.Service.InstallUntestedAsync()).Cancelled);
        Assert.True((await f.Service.InstallUntestedAsync((_, _, _) => Task.FromResult(false))).Cancelled);
        Assert.Equal(0, f.Pc.Installs);
    }

    [Fact]
    public async Task On_Linux_a_version_is_announced_once_and_again_when_the_packages_have_it()
    {
        var f = Make(windows: false);

        await f.Service.RunStartupAsync();
        await f.NextDayAsync();

        var first = Assert.Single(f.Notes.History);
        Assert.Contains("6.4.1", first.Title);
        Assert.Contains("6.3.4", first.Message);

        f.Pc.Candidate = "6.4.1";
        await f.NextDayAsync();
        Assert.Equal(2, f.Notes.History.Count);
        f.Notes.History[0].Action!();
        Assert.Contains("apt install therion", Assert.Single(f.Copied));
    }

    [Fact]
    public async Task The_command_runs_in_a_terminal_and_ThIDE_says_what_is_installed_then()
    {
        string? ran = null;
        var f = Make(windows: false, terminal: (pc, command) => { ran = command; pc.Version = "6.4.1"; return 0; });
        f.Pc.Candidate = "6.4.1";
        var vm = new TherionUpdatesViewModel(f.Service, f.Settings, canInstall: false);
        await vm.CheckNowCommand.ExecuteAsync(null);
        Assert.True(vm.CanRunCommand);

        await vm.RunCommandCommand.ExecuteAsync(null);

        Assert.Contains("apt install therion", ran);
        Assert.Contains(f.Notes.History, n => n.Kind == NotificationKind.Success && n.Message.Contains("6.4.1"));
        Assert.False(vm.CanRunCommand);
        Assert.False(vm.IsCommandRunning);
    }

    [Theory]
    [InlineData(1, 0)]       // the command failed or changed nothing
    [InlineData(null, 1)]    // no terminal opened: the command is on the clipboard instead
    public async Task A_command_that_did_not_update_is_not_called_a_success(int? code, int copies)
    {
        var f = Make(windows: false, terminal: (_, _) => code);
        await f.Service.CheckNowAsync();
        await f.Service.RunCommandAsync();
        Assert.DoesNotContain(f.Notes.History, n => n.Kind == NotificationKind.Success);
        Assert.Contains(f.Notes.History, n => n.Kind == NotificationKind.Warning);
        Assert.Equal(copies, f.Copied.Count);
    }

    [Fact]
    public async Task A_skipped_version_is_not_announced_again()
    {
        var f = Make(windows: true, version: "6.4.1");
        await f.Service.RunStartupAsync();
        Assert.Single(f.Notes.History).SecondaryAction!();   // "Skip this version" (6.4.2)
        await f.NextDayAsync();
        Assert.Single(f.Notes.History);
    }

    [Theory]
    [InlineData(null)]     // the check found no Therion
    [InlineData("")]       // …or one that did not say its version
    public async Task No_toast_without_a_known_version(string? version)
    {
        var f = Make(windows: true, version: version);
        await f.Service.RunStartupAsync();
        Assert.Empty(f.Notes.History);
    }

    [Fact]
    public async Task A_build_without_Therion_offers_it_once()
    {
        var f = Make(windows: false, version: null);
        await f.Service.OfferMissingAsync();
        await f.Service.OfferMissingAsync();
        Assert.Contains("apt install therion", Assert.Single(f.Notes.History).Message);
        Assert.Empty(f.Http.Requests);
    }

    [Fact]
    public async Task Settings_show_the_state_and_only_what_can_be_done()
    {
        var f = Make(windows: false);
        var vm = new TherionUpdatesViewModel(f.Service, f.Settings, canInstall: false);
        Assert.Equal(2, vm.Modes.Length);
        Assert.Equal(1, vm.ModeIndex);

        await vm.CheckNowCommand.ExecuteAsync(null);
        Assert.Contains("6.3.4", vm.InstalledText);
        Assert.Contains("6.4.1", vm.AvailableText);
        Assert.False(vm.CanUpdate);
        Assert.False(vm.CanInstallUntested);
        Assert.False(vm.CanCopyCommand);   // the package sources have nothing newer

        f.Pc.Candidate = "6.4.1";
        await vm.CheckNowCommand.ExecuteAsync(null);
        Assert.True(vm.CanCopyCommand);

        vm.ModeIndex = 0;
        Assert.Equal(TherionUpdateMode.Off, f.Settings.Current.TherionUpdateMode);
    }
}
