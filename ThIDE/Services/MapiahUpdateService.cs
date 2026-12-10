// Managed Mapiah updates — when ThIDE checks, and how it asks.
//
// No request leaves the computer until the user has said yes once (a notification at startup asks;
// "Check now" in Settings counts as a yes for that one check). After that ThIDE checks at most once a
// day, a little after startup, and — depending on Settings → External Tools → Mapiah — says a new
// version exists or offers to install it ("Update" / "Skip this version"; closing the toast is "Later",
// and the offer stays in the bell's history). Installing and rolling back live in MapiahUpdater.

using System;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build;
using Therion.Build.Mapiah;
using ThIDE.Resources;

namespace ThIDE.Services;

public interface IMapiahUpdateService
{
    /// <summary>Raised when a check, install or rollback finishes (Settings refreshes its status).</summary>
    event EventHandler? StateChanged;

    /// <summary>The result of the last check in this session, or null.</summary>
    MapiahUpdateCheck? LastCheck { get; }
    bool IsBusy { get; }
    /// <summary>Download progress of the running install (0–1), or null (unknown, or not downloading).</summary>
    double? Progress { get; }
    /// <summary>The version being installed right now, or null when no install is running.</summary>
    Version? InstallingVersion { get; }
    /// <summary>Where the running install is (meaningful while <see cref="InstallingVersion"/> is set).</summary>
    MapiahInstallStage Stage { get; }
    /// <summary>One line for the status bar and Settings while an install runs ("Downloading Mapiah 1.4.0… 45 %").</summary>
    string? ActivityText { get; }
    /// <summary>The version "Roll back" would return to, or null.</summary>
    Version? RollbackTarget { get; }

    /// <summary>Called once the main window is up: asks for consent, or runs the daily check.</summary>
    void Start();
    /// <summary>"Check now": checks regardless of the schedule and of a skipped version.</summary>
    Task<MapiahUpdateCheck?> CheckNowAsync(CancellationToken ct = default);
    /// <summary>Installs what the last check offered (checks first when there is none).</summary>
    Task<MapiahInstallResult> InstallOfferedAsync(CancellationToken ct = default);
    /// <summary>Installs the newest release although it is not tested with ThIDE yet
    /// (<see cref="MapiahUpdateCheck.Untested"/>), after the warning.</summary>
    /// <param name="confirm">Shows the warning (title, message, confirm button) over the calling window;
    /// null uses <see cref="Confirm"/>.</param>
    Task<MapiahInstallResult> InstallUntestedAsync(Func<string, string, string, Task<bool>>? confirm = null,
        CancellationToken ct = default);
    /// <summary>Asks before an untested version is installed (title, message, confirm button → yes).
    /// Set by the main window; without it an untested version is never installed.</summary>
    Func<string, string, string, Task<bool>>? Confirm { get; set; }
    /// <summary>"Install Mapiah for me" from the Mapiah-not-found dialog.</summary>
    Task<MapiahInstallResult> InstallIfMissingAsync(CancellationToken ct = default);
    Task<MapiahInstallResult> RollbackAsync(CancellationToken ct = default);
    void OpenReleasePage();
}

public sealed class MapiahUpdateService : IMapiahUpdateService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    private readonly MapiahUpdater _updater;
    private readonly IAppSettingsService _settings;
    private readonly INotificationService? _notifications;
    private readonly IShellOpener? _shell;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _started;

    public MapiahUpdateService(MapiahUpdater updater, IAppSettingsService settings,
        INotificationService? notifications = null, IShellOpener? shell = null)
    {
        _updater = updater;
        _settings = settings;
        _notifications = notifications;
        _shell = shell;
    }

    public event EventHandler? StateChanged;
    public MapiahUpdateCheck? LastCheck { get; private set; }
    public bool IsBusy { get; private set; }
    public double? Progress { get; private set; }
    public Version? InstallingVersion { get; private set; }
    public MapiahInstallStage Stage { get; private set; }
    public Version? RollbackTarget => _updater.RollbackTarget();
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    public string? ActivityText => InstallingVersion is not { } v ? null
        : Stage == MapiahInstallStage.Installing
            ? string.Format(Tr.Get("MapiahUpd_StageInstalling"), MapiahVersionText.Format(v))
            : Progress is { } p
                ? string.Format(Tr.Get("MapiahUpd_StageDownloadingPct"), MapiahVersionText.Format(v), (int)Math.Round(p * 100))
                : string.Format(Tr.Get("MapiahUpd_StageDownloading"), MapiahVersionText.Format(v));

    /// <summary>Overridable for tests: the delay before the startup check.</summary>
    internal TimeSpan Delay { get; init; } = StartupDelay;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Delay).ConfigureAwait(false);
                await RunStartupAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* a background check never breaks the app */ }
        });
    }

    internal async Task RunStartupAsync()
    {
        var s = _settings.Current;
        if (s.MapiahUpdateMode == MapiahUpdateMode.Off) return;
        if (s.MapiahUpdateCheckAllowed is null) { AskConsent(); return; }
        if (s.MapiahUpdateCheckAllowed != true) return;

        var last = _updater.Store.Load().LastCheckUtc;
        if (last is { } t && DateTimeOffset.UtcNow - t < CheckInterval) return;
        await CheckAndOfferAsync(automatic: true, CancellationToken.None).ConfigureAwait(false);
    }

    private void AskConsent() => _notifications?.Post(new AppNotification(
        Tr.Get("MapiahUpd_ConsentTitle"), Tr.Get("MapiahUpd_ConsentMessage"), NotificationKind.Info,
        Tr.Get("MapiahUpd_ConsentYes"), () =>
        {
            _settings.Update(st => st with { MapiahUpdateCheckAllowed = true });
            _ = Task.Run(() => CheckAndOfferAsync(automatic: true, CancellationToken.None));
        },
        Tr.Get("MapiahUpd_ConsentNo"), () =>
            _settings.Update(st => st with { MapiahUpdateCheckAllowed = false, MapiahUpdateMode = MapiahUpdateMode.Off })));

    public async Task<MapiahUpdateCheck?> CheckNowAsync(CancellationToken ct = default) =>
        await CheckAndOfferAsync(automatic: false, ct).ConfigureAwait(false);

    private async Task<MapiahUpdateCheck?> CheckAndOfferAsync(bool automatic, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false)) return LastCheck;
        MapiahUpdateCheck check;
        try
        {
            SetBusy(true);
            var s = _settings.Current;
            var skipped = automatic ? MapiahVersionText.Parse(_updater.Store.Load().SkippedVersion) : null;
            check = await _updater.CheckAsync(s.MapiahUpdatesTestedOnly, skipped, ct).ConfigureAwait(false);
            LastCheck = check;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            LastCheck = null;
            return null;
        }
        finally
        {
            SetBusy(false);
            _gate.Release();
        }

        if (automatic) OfferIfNeeded(check);
        return check;
    }

    /// <summary>The toast after an automatic check. Nothing is shown when Mapiah isn't installed — the
    /// user may not use it — or when there is nothing to offer. A newer version that is not tested yet is
    /// offered as "install anyway", with a warning before anything is installed.</summary>
    private void OfferIfNeeded(MapiahUpdateCheck check)
    {
        if (_notifications is null || check.Error is not null && check.Latest is null) return;
        if (check.Installed.Kind == MapiahInstallKind.NotFound) return;
        var d = check.Decision;
        var untested = check.Untested is { Verdict: MapiahUpdateVerdict.UpdateAvailable, Release: { } } u ? u : null;
        var ask = _settings.Current.MapiahUpdateMode == MapiahUpdateMode.AskToInstall;
        var have = MapiahVersionText.Format(check.Installed.Version);

        if (d.Verdict == MapiahUpdateVerdict.UpdateAvailable && d.Release is { } release)
        {
            var title = string.Format(Tr.Get("MapiahUpd_AvailableTitle"), MapiahVersionText.Format(release.Version));
            var message = string.Format(Tr.Get("MapiahUpd_AvailableMessage"), have,
                d.Compat == MapiahCompatStatus.Tested ? Tr.Get("MapiahUpd_Tested") : Tr.Get("MapiahUpd_Untested"));
            if (check.Latest is { } newest && newest.Version > release.Version)
                message += " " + string.Format(Tr.Get("MapiahUpd_NewerUntested"), MapiahVersionText.Format(newest.Version));

            if (ask && d.Action != MapiahUpdateAction.OpenReleasePage)
            {
                // With a newer untested version out, the second button installs that one (after the warning).
                _notifications.Post(untested is not null
                    ? new AppNotification(title, message, NotificationKind.Info,
                        Tr.Get("MapiahUpd_Update"), () => _ = Task.Run(() => InstallOfferedAsync()),
                        string.Format(Tr.Get("MapiahUpd_InstallUntestedVersion"), MapiahVersionText.Format(untested.Release!.Version)),
                        () => _ = Task.Run(() => InstallUntestedAsync())) { SecondaryOnToast = true }
                    : new AppNotification(title, message, NotificationKind.Info,
                        Tr.Get("MapiahUpd_Update"), () => _ = Task.Run(() => InstallOfferedAsync()),
                        Tr.Get("MapiahUpd_Skip"), () => Skip(release.Version)) { SecondaryOnToast = true });
            }
            else
            {
                _notifications.Post(new AppNotification(title, message, NotificationKind.Info,
                    Tr.Get("MapiahUpd_ReleaseNotes"), () => _shell?.Open(release.HtmlUrl),
                    Tr.Get("MapiahUpd_Skip"), () => Skip(release.Version)) { SecondaryOnToast = true });
            }
            return;
        }

        // Nothing tested to offer, but a newer untested version is out.
        if (untested?.Release is { } ur)
        {
            var title = string.Format(Tr.Get("MapiahUpd_UntestedTitle"), MapiahVersionText.Format(ur.Version));
            var message = string.Format(Tr.Get("MapiahUpd_UntestedMessage"), have, MapiahVersionText.Format(ur.Version));
            _notifications.Post(ask
                ? new AppNotification(title, message, NotificationKind.Info,
                    Tr.Get("MapiahUpd_InstallAnyway"), () => _ = Task.Run(() => InstallUntestedAsync()),
                    Tr.Get("MapiahUpd_Skip"), () => Skip(ur.Version)) { SecondaryOnToast = true }
                : new AppNotification(title, message, NotificationKind.Info,
                    Tr.Get("MapiahUpd_ReleaseNotes"), () => _shell?.Open(ur.HtmlUrl),
                    Tr.Get("MapiahUpd_Skip"), () => Skip(ur.Version)) { SecondaryOnToast = true });
        }
    }

    private void Skip(Version v) => _updater.Store.Update(s => s with { SkippedVersion = MapiahVersionText.Format(v) });

    public async Task<MapiahInstallResult> InstallOfferedAsync(CancellationToken ct = default)
    {
        var check = LastCheck ?? await CheckNowAsync(ct).ConfigureAwait(false);
        if (check?.Decision is not { Offers: true } decision)
            return new MapiahInstallResult(false, Tr.Get("MapiahUpd_NothingToInstall"));
        if (decision.Action == MapiahUpdateAction.OpenReleasePage)
        {
            OpenReleasePage();
            return new MapiahInstallResult(false, Tr.Get("MapiahUpd_OverrideSet"));
        }
        return await InstallAsync(decision, ct).ConfigureAwait(false);
    }

    public async Task<MapiahInstallResult> InstallUntestedAsync(Func<string, string, string, Task<bool>>? confirm = null,
        CancellationToken ct = default)
    {
        var check = LastCheck ?? await CheckNowAsync(ct).ConfigureAwait(false);
        if (check?.Untested is not { Offers: true } decision)
            return new MapiahInstallResult(false, Tr.Get("MapiahUpd_NothingToInstall"));
        return await InstallAsync(decision, ct, confirm).ConfigureAwait(false);
    }

    public async Task<MapiahInstallResult> InstallIfMissingAsync(CancellationToken ct = default)
    {
        var check = await CheckNowAsync(ct).ConfigureAwait(false);
        if (check is null || check.Latest is null)
            return Report(new MapiahInstallResult(false, check?.Error ?? Tr.Get("MapiahUpd_CheckFailed")));
        if (check.Decision is not { Offers: true } d || d.Action == MapiahUpdateAction.OpenReleasePage)
        {
            OpenReleasePage();
            return Report(new MapiahInstallResult(false, Tr.Get("MapiahUpd_NoAutomaticInstall")));
        }
        return await InstallAsync(d, ct).ConfigureAwait(false);
    }

    private async Task<MapiahInstallResult> InstallAsync(MapiahUpdateDecision decision, CancellationToken ct,
        Func<string, string, string, Task<bool>>? confirm = null)
    {
        if (InstallingVersion is null && decision.Compat != MapiahCompatStatus.Tested
            && !await ConfirmUntestedAsync(decision, confirm ?? Confirm).ConfigureAwait(false))
            return new MapiahInstallResult(false, Tr.Get("MapiahUpd_Cancelled"), Cancelled: true);
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            // A second click while one runs: say so (with how far it got) instead of doing nothing.
            var busy = new MapiahInstallResult(false, ActivityText ?? Tr.Get("MapiahUpd_Busy"));
            _notifications?.Info(Tr.Get("MapiahUpd_AlreadyRunningTitle"), busy.Message);
            return busy;
        }
        MapiahInstallResult result;
        try
        {
            InstallingVersion = decision.Release?.Version;
            Stage = MapiahInstallStage.Downloading;
            Progress = null;
            SetBusy(true);
            if (InstallingVersion is { } v)
                _notifications?.Info(string.Format(Tr.Get("MapiahUpd_StartedTitle"), MapiahVersionText.Format(v)),
                    Tr.Get("MapiahUpd_StartedMessage"));
            // Report at most once per whole percent, so the UI thread is not flooded.
            int lastPct = -1;
            var progress = new Progress<MapiahDownloadProgress>(p =>
            {
                if (p.Total <= 0) return;
                int pct = (int)(100L * p.Received / p.Total);
                if (pct == lastPct) return;
                lastPct = pct;
                Progress = (double)p.Received / p.Total;
                StateChanged?.Invoke(this, EventArgs.Empty);
            });
            result = await _updater.InstallAsync(decision, progress, ct, s =>
            {
                Stage = s;
                if (s == MapiahInstallStage.Installing) Progress = null;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }).ConfigureAwait(false);
            if (result.Success)
            {
                _updater.Store.Update(s => s with { SkippedVersion = null });
                LastCheck = null;
            }
        }
        finally
        {
            Progress = null;
            InstallingVersion = null;
            SetBusy(false);
            _gate.Release();
        }
        return Report(result);
    }

    /// <summary>The warning before an untested version is installed. No way to ask → no install.</summary>
    private async Task<bool> ConfirmUntestedAsync(MapiahUpdateDecision decision, Func<string, string, string, Task<bool>>? confirm)
    {
        if (confirm is null || decision.Release is not { } release) return false;
        var message = string.Format(Tr.Get("MapiahUpd_WarnMessage"), MapiahVersionText.Format(release.Version));
        // Roll back can only return to a copy ThIDE installed itself.
        if (LastCheck?.Installed is { Kind: MapiahInstallKind.Managed, Version: { } have })
            message += " " + string.Format(Tr.Get("MapiahUpd_WarnRollback"), MapiahVersionText.Format(have));
        try { return await confirm(Tr.Get("MapiahUpd_WarnTitle"), message, Tr.Get("MapiahUpd_WarnOk")).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public async Task<MapiahInstallResult> RollbackAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
            return new MapiahInstallResult(false, Tr.Get("MapiahUpd_Busy"));
        try
        {
            SetBusy(true);
            var result = await _updater.RollbackAsync(ct).ConfigureAwait(false);
            LastCheck = null;
            return Report(result);
        }
        finally
        {
            SetBusy(false);
            _gate.Release();
        }
    }

    public void OpenReleasePage() =>
        _shell?.Open(LastCheck?.Decision.Release?.HtmlUrl ?? MapiahReleaseFeed.ReleasesPage);

    private MapiahInstallResult Report(MapiahInstallResult r)
    {
        if (_notifications is not null && !r.Cancelled)
        {
            if (r.Success) _notifications.Success(Tr.Get("MapiahUpd_DoneTitle"), r.Message);
            else _notifications.Warning(Tr.Get("MapiahUpd_FailedTitle"), r.Message);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
        return r;
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
