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
}
