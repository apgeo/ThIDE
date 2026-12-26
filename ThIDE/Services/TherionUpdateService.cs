// Therion updates — when ThIDE checks, and how it asks.
//
// The same rules as for Mapiah (MapiahUpdateService): no request leaves the computer until the user has
// said yes once, then at most one check a day, and a toast that offers what the settings allow. On Windows
// "Update" runs Therion's installer. On Linux and macOS ThIDE cannot install Therion, so the toast gives
// the package manager's command, and says each version only once: there may be nothing to do about it.

using System;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build;
using Therion.Build.Mapiah;
using Therion.Build.TherionUpdates;
using ThIDE.Resources;

namespace ThIDE.Services;

public interface ITherionUpdateService
{
    /// <summary>Raised when a check, install or rollback starts, moves on or finishes.</summary>
    event EventHandler? StateChanged;

    /// <summary>The result of the last check in this session, or null.</summary>
    TherionUpdateCheck? LastCheck { get; }
    bool IsBusy { get; }
    /// <summary>Download progress of the running install (0–1), or null (unknown, or not downloading).</summary>
    double? Progress { get; }
    /// <summary>The version being installed right now, or null when no install is running.</summary>
    Version? InstallingVersion { get; }
    /// <summary>One line for the status bar and Settings while an install runs.</summary>
    string? ActivityText { get; }
    /// <summary>The version "Roll back" would return to, or null.</summary>
    Version? RollbackTarget { get; }
    /// <summary>Asks before an untested version is installed (title, message, confirm button → yes).
    /// Set by the main window; without it an untested version is never installed.</summary>
    Func<string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Called once the main window is up: asks for consent, or runs the daily check.</summary>
    void Start();
    /// <summary>"Check now": checks regardless of the schedule and of a skipped version.</summary>
    Task<TherionUpdateCheck?> CheckNowAsync(CancellationToken ct = default);
    Task<MapiahInstallResult> InstallOfferedAsync(CancellationToken ct = default);
    /// <summary>Installs the newest release although it is not tested with ThIDE yet, after the warning
    /// (<paramref name="confirm"/>, or <see cref="Confirm"/>).</summary>
    Task<MapiahInstallResult> InstallUntestedAsync(Func<string, string, string, Task<bool>>? confirm = null, CancellationToken ct = default);
    Task<MapiahInstallResult> RollbackAsync(CancellationToken ct = default);
    /// <summary>A build found no Therion: says how to get it (on Windows, ThIDE installs it on request).</summary>
    Task OfferMissingAsync();
    /// <summary>Copies the package manager's command to the clipboard.</summary>
    void CopyCommand();
    /// <summary>ThIDE can open a terminal here to run the package manager's command.</summary>
    bool CanRunCommand { get; }
    /// <summary>The command runs in a terminal window now.</summary>
    bool IsCommandRunning { get; }
    /// <summary>Runs the package manager's command in a terminal window, then says which Therion is there.</summary>
    Task RunCommandAsync(CancellationToken ct = default);
    void OpenReleasePage();
}

public sealed class TherionUpdateService : ITherionUpdateService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly TherionUpdater _updater;
    private readonly IAppSettingsService _settings;
    private readonly INotificationService? _notifications;
    private readonly IShellOpener? _shell;
    private readonly Action<string> _copy;
    private readonly ITerminalRunner? _terminal;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MapiahInstallStage _stage;
    private int _started;
    private int _missingSaid;

    public TherionUpdateService(TherionUpdater updater, IAppSettingsService settings,
        INotificationService? notifications = null, IShellOpener? shell = null, Action<string>? copy = null,
        ITerminalRunner? terminal = null)
    {
        _updater = updater;
        _settings = settings;
        _notifications = notifications;
        _shell = shell;
        _terminal = terminal;
        _copy = copy ?? (text => ClipboardHelper.SetText(text));
    }

    public event EventHandler? StateChanged;
    public TherionUpdateCheck? LastCheck { get; private set; }
    public bool IsBusy { get; private set; }
    public double? Progress { get; private set; }
    public Version? InstallingVersion { get; private set; }
    public Version? RollbackTarget => _updater.RollbackTarget();
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    public string? ActivityText => InstallingVersion is not { } v ? null
        : _stage == MapiahInstallStage.Installing ? Text("StageInstalling", v)
        : Progress is { } p ? string.Format(Tr.Get("TherionUpd_StageDownloadingPct"), MapiahVersionText.Format(v), (int)Math.Round(p * 100))
        : Text("StageDownloading", v);

    /// <summary>Overridable for tests: the delay before the startup check.</summary>
    internal TimeSpan Delay { get; init; } = TimeSpan.FromSeconds(20);

    private static string Text(string key, Version? v) => string.Format(Tr.Get("TherionUpd_" + key), MapiahVersionText.Format(v));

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
        if (s.TherionUpdateMode == TherionUpdateMode.Off) return;
        if (s.TherionUpdateCheckAllowed is null) { AskConsent(); return; }
        if (s.TherionUpdateCheckAllowed != true) return;
        if (_updater.Store.Load().LastCheckUtc is { } t && DateTimeOffset.UtcNow - t < CheckInterval) return;
        await CheckAsync(automatic: true, CancellationToken.None).ConfigureAwait(false);
    }

    private void AskConsent() => _notifications?.Post(new AppNotification(
        Tr.Get("TherionUpd_ConsentTitle"), Tr.Get("TherionUpd_ConsentMessage"), NotificationKind.Info,
        Tr.Get("MapiahUpd_ConsentYes"), () =>
        {
            _settings.Update(st => st with { TherionUpdateCheckAllowed = true });
            _ = Task.Run(() => CheckAsync(automatic: true, CancellationToken.None));
        },
        Tr.Get("MapiahUpd_ConsentNo"), () =>
            _settings.Update(st => st with { TherionUpdateCheckAllowed = false, TherionUpdateMode = TherionUpdateMode.Off })));

    public Task<TherionUpdateCheck?> CheckNowAsync(CancellationToken ct = default) => CheckAsync(automatic: false, ct);

    private async Task<TherionUpdateCheck?> CheckAsync(bool automatic, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false)) return LastCheck;
        TherionUpdateCheck check;
        try
        {
            SetBusy(true);
            var skipped = automatic ? MapiahVersionText.Parse(_updater.Store.Load().SkippedVersion) : null;
            check = await _updater.CheckAsync(_settings.Current.TherionUpdatesTestedOnly, skipped, ct).ConfigureAwait(false);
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

    /// <summary>The toast after an automatic check. Nothing is shown when Therion is not installed (a build
    /// says so, see <see cref="OfferMissingAsync"/>) or did not tell its version.</summary>
    private void OfferIfNeeded(TherionUpdateCheck check)
    {
        if (_notifications is null || check.Latest is null || check.Installed is { Version: null }) return;
        var d = check.Decision;
        var untested = check.Untested?.Release;
        var release = d.Verdict == MapiahUpdateVerdict.UpdateAvailable ? d.Release : untested;
        if (release is null) return;

        bool tested = d.Verdict == MapiahUpdateVerdict.UpdateAvailable && d.Compat == MapiahCompatStatus.Tested;
        var title = Text("AvailableTitle", release.Version);
        var message = string.Format(Tr.Get("TherionUpd_AvailableMessage"), MapiahVersionText.Format(check.Installed.Version),
            Tr.Get(tested ? "MapiahUpd_Tested" : "MapiahUpd_Untested"));
        if (untested is not null && untested.Version != release.Version) message += " " + Text("NewerUntested", untested.Version);
        var skip = (Label: Tr.Get("MapiahUpd_Skip"), Act: (Action)(() => Skip(release.Version)));

        bool install = _settings.Current.TherionUpdateMode == TherionUpdateMode.AskToInstall
            && (d.Installable || check.Untested is { Installable: true });
        if (install && d.Installable)
        {
            // With a newer untested version out, the second button installs that one (after the warning).
            var second = check.Untested is { Installable: true } && untested is not null
                ? (Label: string.Format(Tr.Get("MapiahUpd_InstallUntestedVersion"), MapiahVersionText.Format(untested.Version)),
                   Act: (Action)(() => _ = Task.Run(() => InstallUntestedAsync())))
                : skip;
            Post(Tr.Get("MapiahUpd_Update"), () => _ = Task.Run(() => InstallOfferedAsync()), second);
            return;
        }
        if (install)
        {
            Post(Tr.Get("MapiahUpd_InstallAnyway"), () => _ = Task.Run(() => InstallUntestedAsync()), skip);
            return;
        }

        if (check.Package is { } package && check.Installed.Kind is not (TherionInstallKind.External or TherionInstallKind.Override))
        {
            // Said once per version, and once more when the package sources get something newer.
            var about = MapiahVersionText.Format(release.Version) + (check.PackageHasUpdate ? "/" + MapiahVersionText.Format(package.Candidate) : "");
            if (_updater.Store.Load().LastNotified == about) return;
            _updater.Store.Update(s => s with { LastNotified = about });
            message += " " + DescribePackage(check);
            if (package.Candidate is null || check.PackageHasUpdate)
            {
                var (label, act) = CommandAction(package.Command);
                Post(label, act, skip);
                return;
            }
        }
        Post(Tr.Get("MapiahUpd_ReleaseNotes"), () => _shell?.Open(release.HtmlUrl), skip);

        void Post(string label, Action act, (string Label, Action Act) second) => _notifications.Post(
            new AppNotification(title, message, NotificationKind.Info, label, act, second.Label, second.Act) { SecondaryOnToast = true });
    }

    /// <summary>What the package manager has: nothing newer, a version to install, or (unknown) the command to try.</summary>
    internal static string DescribePackage(TherionUpdateCheck check) => check.Package switch
    {
        null => string.Empty,
        { Candidate: null } p => string.Format(Tr.Get("TherionUpd_PackageTry"), p.Command),
        { Candidate: { } c } p when check.PackageHasUpdate => string.Format(Tr.Get("TherionUpd_PackageHas"), MapiahVersionText.Format(c), p.Command),
        { Candidate: { } c } => Text("PackageBehind", c),
    };

    private void Skip(Version v) => _updater.Store.Update(s => s with { SkippedVersion = MapiahVersionText.Format(v) });

    public async Task<MapiahInstallResult> InstallOfferedAsync(CancellationToken ct = default)
    {
        var check = LastCheck ?? await CheckNowAsync(ct).ConfigureAwait(false);
        return check?.Decision is { Installable: true } decision
            ? await InstallAsync(decision, null, ct).ConfigureAwait(false)
            : new MapiahInstallResult(false, Tr.Get("TherionUpd_NothingToInstall"));
    }

    public async Task<MapiahInstallResult> InstallUntestedAsync(Func<string, string, string, Task<bool>>? confirm = null, CancellationToken ct = default)
    {
        var check = LastCheck ?? await CheckNowAsync(ct).ConfigureAwait(false);
        return check?.Untested is { Installable: true } decision
            ? await InstallAsync(decision, confirm, ct).ConfigureAwait(false)
            : new MapiahInstallResult(false, Tr.Get("TherionUpd_NothingToInstall"));
    }

    private async Task<MapiahInstallResult> InstallAsync(TherionUpdateDecision decision,
        Func<string, string, string, Task<bool>>? confirm, CancellationToken ct)
    {
        if (InstallingVersion is null && decision.Compat != MapiahCompatStatus.Tested
            && !await ConfirmUntestedAsync(decision.Release!.Version, confirm ?? Confirm).ConfigureAwait(false))
            return new MapiahInstallResult(false, Tr.Get("MapiahUpd_Cancelled"), Cancelled: true);
        return await RunAsync(decision.Release!.Version,
            (progress, stage) => _updater.InstallAsync(decision, progress, ct, stage)).ConfigureAwait(false);
    }

    /// <summary>The warning before an untested version is installed. No way to ask → no install.</summary>
    private static async Task<bool> ConfirmUntestedAsync(Version version, Func<string, string, string, Task<bool>>? confirm)
    {
        if (confirm is null) return false;
        try
        {
            return await confirm(Tr.Get("TherionUpd_WarnTitle"), Text("WarnMessage", version), Tr.Get("MapiahUpd_WarnOk")).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public async Task<MapiahInstallResult> RollbackAsync(CancellationToken ct = default) =>
        RollbackTarget is { } target
            ? await RunAsync(target, (progress, stage) => _updater.RollbackAsync(progress, ct, stage)).ConfigureAwait(false)
            : new MapiahInstallResult(false, Tr.Get("TherionUpd_NothingToInstall"));

    /// <summary>Runs one install at a time, with its progress, and reports how it ended.</summary>
    private async Task<MapiahInstallResult> RunAsync(Version version,
        Func<IProgress<MapiahDownloadProgress>, Action<MapiahInstallStage>, Task<MapiahInstallResult>> install)
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            // A second click while one runs: say so (with how far it got) instead of doing nothing.
            var busy = new MapiahInstallResult(false, ActivityText ?? Tr.Get("TherionUpd_Busy"));
            _notifications?.Info(Tr.Get("TherionUpd_AlreadyRunningTitle"), busy.Message);
            return busy;
        }
        MapiahInstallResult result;
        try
        {
            InstallingVersion = version;
            _stage = MapiahInstallStage.Downloading;
            Progress = null;
            SetBusy(true);
            _notifications?.Info(Text("StartedTitle", version), Tr.Get("MapiahUpd_StartedMessage"));
            // Report at most once per whole percent, so the UI thread is not flooded.
            int lastPct = -1;
            var progress = new Progress<MapiahDownloadProgress>(p =>
            {
                if (p.Total <= 0 || _stage != MapiahInstallStage.Downloading) return;
                int pct = (int)(100L * p.Received / p.Total);
                if (pct == lastPct) return;
                lastPct = pct;
                Progress = (double)p.Received / p.Total;
                StateChanged?.Invoke(this, EventArgs.Empty);
            });
            result = await install(progress, s =>
            {
                _stage = s;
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
        if (_notifications is not null && !result.Cancelled)
        {
            if (result.Success) _notifications.Success(Tr.Get("TherionUpd_DoneTitle"), result.Message);
            else _notifications.Warning(Tr.Get("TherionUpd_FailedTitle"), result.Message);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public async Task OfferMissingAsync()
    {
        if (_notifications is null || Interlocked.Exchange(ref _missingSaid, 1) == 1) return;   // once per session
        var title = Tr.Get("TherionUpd_MissingTitle");
        if (_updater.CanInstall)
        {
            _notifications.Post(new AppNotification(title, Tr.Get("TherionUpd_MissingWindows"), NotificationKind.Warning,
                Tr.Get("TherionUpd_InstallForMe"), () => _ = Task.Run(() => InstallMissingAsync()),
                Tr.Get("TherionUpd_DownloadPage"), OpenDownloadPage) { SecondaryOnToast = true });
            return;
        }
        var package = await _updater.PackageForInstallAsync().ConfigureAwait(false);
        var (label, act) = CommandAction(package?.Command ?? "");
        _notifications.Post(package is null
            ? new AppNotification(title, Tr.Get("TherionUpd_MissingOther"), NotificationKind.Warning,
                Tr.Get("TherionUpd_DownloadPage"), OpenDownloadPage)
            : new AppNotification(title, string.Format(Tr.Get("TherionUpd_MissingPackage"), package.Command), NotificationKind.Warning,
                label, act,
                Tr.Get("TherionUpd_DownloadPage"), OpenDownloadPage) { SecondaryOnToast = true });
    }

    private async Task InstallMissingAsync()
    {
        var check = await CheckNowAsync().ConfigureAwait(false);
        if (check?.Decision is { Installable: true } d) await InstallAsync(d, null, CancellationToken.None).ConfigureAwait(false);
        else if (check?.Untested is { Installable: true } u) await InstallAsync(u, null, CancellationToken.None).ConfigureAwait(false);
        else
        {
            _notifications?.Warning(Tr.Get("TherionUpd_FailedTitle"), check?.Error ?? Tr.Get("TherionUpd_CheckFailed"));
            OpenDownloadPage();
        }
    }

    private void OpenDownloadPage() => _shell?.Open(TherionUpdatePlanner.DownloadPage);

    public bool CanRunCommand => _terminal?.Available == true;
    public bool IsCommandRunning => Volatile.Read(ref _commandRunning) != 0;
    private int _commandRunning;

    /// <summary>The button for a package manager's command: run it where a terminal can be opened, else copy it.</summary>
    private (string Label, Action Act) CommandAction(string command) => CanRunCommand
        ? (Tr.Get("TherionUpd_RunCommand"), () => _ = Task.Run(() => RunAsync(command, CancellationToken.None)))
        : (Tr.Get("TherionUpd_CopyCommand"), () => _copy(command));

    public Task RunCommandAsync(CancellationToken ct = default) =>
        LastCheck?.Package is { } p ? RunAsync(p.Command, ct) : Task.CompletedTask;

    private async Task RunAsync(string command, CancellationToken ct)
    {
        if (_terminal is null || Interlocked.Exchange(ref _commandRunning, 1) == 1) return;   // one window at a time
        try
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            var before = (await _updater.DetectAsync(ct).ConfigureAwait(false)).Version;
            var code = await _terminal.RunAsync(command, ct).ConfigureAwait(false);
            if (code is null)
            {
                _copy(command);
                _notifications?.Warning(Tr.Get("TherionUpd_FailedTitle"), Tr.Get("TherionUpd_TerminalFailed"));
                return;
            }
            // What counts is the Therion that is there now, not the exit code.
            var now = (await _updater.DetectAsync(ct).ConfigureAwait(false)).Version;
            if (now is not null && now != before) _notifications?.Success(Tr.Get("TherionUpd_DoneTitle"), Text("NowInstalled", now));
            else _notifications?.Warning(Tr.Get("TherionUpd_FailedTitle"),
                now is null ? Tr.Get("TherionUpd_KindNotFound") : Text("StillInstalled", now));
            await CheckNowAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _commandRunning, 0);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void CopyCommand()
    {
        if (LastCheck?.Package is { } p) _copy(p.Command);
    }

    public void OpenReleasePage() =>
        _shell?.Open(LastCheck?.Decision.Release?.HtmlUrl ?? LastCheck?.Latest?.HtmlUrl ?? TherionUpdatePlanner.ReleasesPage);

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
