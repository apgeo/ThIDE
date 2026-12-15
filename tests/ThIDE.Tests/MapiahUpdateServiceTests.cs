// When ThIDE checks for Mapiah updates: never before the user agreed, never when turned off, at most
// once a day. GitHub is faked (the handler records every request), so "no request" is checked directly.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build;
using Therion.Build.Mapiah;
using Therion.Processing.Abstractions;
using ThIDE.Services;

namespace ThIDE.Tests;

public class MapiahUpdateServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-mus-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class CountingHttp : HttpMessageHandler
    {
        public readonly List<string> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>Keeps what is posted, on the calling thread (the real hub posts through the UI dispatcher).</summary>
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

    private sealed class NoMapiah : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken ct = default) => ValueTask.FromResult<ToolInfo?>(null);
    }

    private sealed class NoRunner : IMapiahCommandRunner
    {
        public Task<(int ExitCode, string Output)> RunAsync(string f, IReadOnlyList<string> a, string? w, bool e, CancellationToken ct) =>
            throw new InvalidOperationException("nothing should run");
    }

    private (MapiahUpdateService Service, CountingHttp Http, AppSettingsService Settings, RecordingNotifications Notes, MapiahManagedStore Store) Make()
    {
        var http = new CountingHttp();
        var store = new MapiahManagedStore(Path.Combine(_dir, "tools"));
        var updater = new MapiahUpdater(new HttpClient(http), new NoMapiah(), store, new NoRunner())
        {
            ReleaseApiUrl = "https://api.test/latest",
            CompatUrl = "https://compat.test/c.json",
        };
        var settings = new AppSettingsService(Path.Combine(_dir, "settings.json"));
        var notes = new RecordingNotifications();
        return (new MapiahUpdateService(updater, settings, notes) { Delay = TimeSpan.Zero }, http, settings, notes, store);
    }

    [Fact]
    public async Task Before_the_user_agrees_nothing_is_sent_and_ThIDE_asks_once()
    {
        var (service, http, settings, notes, _) = Make();
        Assert.Null(settings.Current.MapiahUpdateCheckAllowed);

        await service.RunStartupAsync();

        Assert.Empty(http.Requests);
        var ask = Assert.Single(notes.History);
        Assert.True(ask.HasAction);
        Assert.True(ask.HasSecondaryAction);

        ask.SecondaryAction!();   // "No thanks"
        Assert.False(settings.Current.MapiahUpdateCheckAllowed);
        Assert.Equal(MapiahUpdateMode.Off, settings.Current.MapiahUpdateMode);
    }

    [Fact]
    public async Task Turned_off_means_no_request_and_no_question()
    {
        var (service, http, settings, notes, _) = Make();
        settings.Update(s => s with { MapiahUpdateMode = MapiahUpdateMode.Off, MapiahUpdateCheckAllowed = true });

        await service.RunStartupAsync();

        Assert.Empty(http.Requests);
        Assert.Empty(notes.History);
    }

    [Fact]
    public async Task After_consent_it_checks_at_most_once_a_day()
    {
        var (service, http, settings, _, store) = Make();
        settings.Update(s => s with { MapiahUpdateCheckAllowed = true });

        store.Update(s => s with { LastCheckUtc = DateTimeOffset.UtcNow.AddHours(-2) });
        await service.RunStartupAsync();
        Assert.Empty(http.Requests);

        store.Update(s => s with { LastCheckUtc = DateTimeOffset.UtcNow.AddHours(-25) });
        await service.RunStartupAsync();
        Assert.Contains("https://api.test/latest", http.Requests);
    }

    [Fact]
    public async Task A_failed_check_shows_no_toast_and_offers_nothing()
    {
        var (service, _, settings, notes, _) = Make();
        settings.Update(s => s with { MapiahUpdateCheckAllowed = true });

        var check = await service.CheckNowAsync();

        Assert.NotNull(check);
        Assert.Null(check!.Latest);
        Assert.NotNull(check.Error);
        Assert.Empty(notes.History);
        var install = await service.InstallOfferedAsync();
        Assert.False(install.Success);
    }

    // ---- feedback while an install runs, and why an older version is offered ----

    private sealed class ScriptedHttp : HttpMessageHandler
    {
        public readonly TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Latest = "1.3.0";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            string? body = url switch
            {
                "https://api.test/latest" => ReleaseJson(Latest),
                "https://api.test/tags/1.2.0" => ReleaseJson("1.2.0"),
                "https://compat.test/c.json" =>
                    "{\"minimumVersion\":\"1.0.2\",\"versions\":[{\"version\":\"1.2.0\",\"status\":\"tested\",\"sha256\":{}}]}",
                _ => null,
            };
            if (body is not null) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            await Gate.Task.WaitAsync(ct);   // the download hangs until the test lets it go
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static string ReleaseJson(string v) =>
            "{\"tag_name\":\"v" + v + "\",\"html_url\":\"https://example.invalid/r\",\"assets\":[{\"name\":\"Mapiah-" + v +
            "-linux-x86_64.AppImage\",\"size\":10,\"browser_download_url\":\"https://example.invalid/a\",\"digest\":\"sha256:" +
            new string('a', 64) + "\"}]}";
    }

    private sealed class OldAppImage(string version = "1.0.2") : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken ct = default) =>
            ValueTask.FromResult<ToolInfo?>(new ToolInfo(toolId, "/opt/x/Mapiah-" + version + "-linux-x86_64.AppImage", null, "well-known"));
    }

    private (MapiahUpdateService Service, ScriptedHttp Http, RecordingNotifications Notes) MakeScripted(string installed = "1.0.2")
    {
        var http = new ScriptedHttp();
        var updater = new MapiahUpdater(new HttpClient(http), new OldAppImage(installed), new MapiahManagedStore(Path.Combine(_dir, "tools")), new NoRunner())
        {
            ReleaseApiUrl = "https://api.test/latest",
            ReleaseByTagUrl = "https://api.test/tags/{0}",
            CompatUrl = "https://compat.test/c.json",
            AssetKind = MapiahAssetKind.LinuxX64AppImage,
        };
        var settings = new AppSettingsService(Path.Combine(_dir, "settings.json"));
        settings.Update(s => s with { MapiahUpdateCheckAllowed = true });
        var notes = new RecordingNotifications();
        return (new MapiahUpdateService(updater, settings, notes) { Delay = TimeSpan.Zero }, http, notes);
    }

    [Fact]
    public async Task The_offer_says_when_a_newer_untested_version_exists()
    {
        var (service, _, notes) = MakeScripted();

        await service.RunStartupAsync();

        var offer = Assert.Single(notes.History);
        Assert.Contains("1.2.0", offer.Title);
        Assert.Contains("1.3.0", offer.Message);
    }

    [Fact]
    public async Task An_install_says_it_started_shows_its_progress_and_a_second_click_is_answered()
    {
        var (service, http, notes) = MakeScripted();
        await service.CheckNowAsync();

        var first = service.InstallOfferedAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (service.InstallingVersion is null && DateTime.UtcNow < deadline) await Task.Delay(10);

        Assert.Equal(new Version(1, 2, 0), service.InstallingVersion);
        Assert.Contains("1.2.0", service.ActivityText);
        Assert.Contains(notes.History, n => n.Title.Contains("1.2.0") && n.Kind == NotificationKind.Info);

        var second = await service.InstallOfferedAsync();
        Assert.False(second.Success);
        Assert.Contains(notes.History, n => n.Message == second.Message);

        http.Gate.SetResult();
        var done = await first;
        Assert.False(done.Success);           // the fake download answers 404
        Assert.Null(service.InstallingVersion);
        Assert.Null(service.ActivityText);
    }

    // ---- installing a newer version that is not tested yet, after a warning ----

    [Fact]
    public async Task The_offer_also_lets_the_user_install_the_newer_untested_version()
    {
        var (service, _, notes) = MakeScripted();

        await service.RunStartupAsync();

        var offer = Assert.Single(notes.History);
        Assert.Contains("1.2.0", offer.Title);   // "Update" installs the tested one…
        Assert.Contains("1.3.0", offer.SecondaryActionLabel);   // …the second button the untested one
        Assert.True(offer.SecondaryOnToast);
        Assert.Equal(new Version(1, 3, 0), service.LastCheck?.Untested?.Release?.Version);
    }

    [Fact]
    public async Task With_the_newest_tested_version_installed_an_untested_one_is_still_offered()
    {
        var (service, _, notes) = MakeScripted(installed: "1.2.0");

        await service.RunStartupAsync();

        var offer = Assert.Single(notes.History);
        Assert.Contains("1.3.0", offer.Title);
        Assert.Contains("1.2.0", offer.Message);
        Assert.True(offer.HasAction);
        Assert.Equal(MapiahUpdateVerdict.HeldBackUntested, service.LastCheck?.Decision.Verdict);
    }

    [Fact]
    public async Task An_untested_version_is_installed_only_after_the_warning_is_answered_yes()
    {
        var (service, http, notes) = MakeScripted(installed: "1.2.0");
        await service.CheckNowAsync();

        // No way to warn: nothing is installed.
        var r = await service.InstallUntestedAsync();
        Assert.True(r.Cancelled);

        // Warned, and the user says no.
        string? warning = null;
        r = await service.InstallUntestedAsync((_, message, _) => { warning = message; return Task.FromResult(false); });
        Assert.True(r.Cancelled);
        Assert.Contains("1.3.0", warning);
        Assert.DoesNotContain(notes.History, n => n.Kind == NotificationKind.Info && n.Title.Contains("1.3.0"));

        // The user says yes: the install starts.
        service.Confirm = (_, _, _) => Task.FromResult(true);
        var install = service.InstallUntestedAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (service.InstallingVersion is null && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.Equal(new Version(1, 3, 0), service.InstallingVersion);
        http.Gate.SetResult();
        Assert.False((await install).Success);   // the fake download answers 404
    }

    [Fact]
    public async Task A_tested_offer_installs_without_a_warning()
    {
        var (service, http, _) = MakeScripted();
        await service.CheckNowAsync();
        bool asked = false;
        service.Confirm = (_, _, _) => { asked = true; return Task.FromResult(false); };

        var install = service.InstallOfferedAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (service.InstallingVersion is null && DateTime.UtcNow < deadline) await Task.Delay(10);
        http.Gate.SetResult();
        await install;

        Assert.False(asked);
    }
}
