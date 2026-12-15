// Settings → External Tools → Mapiah updates: the update policy (written at once, like the tool
// path overrides on the same page), what is installed, what is available, and Check now / Update now /
// Roll back / Release page.

using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Build.Mapiah;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class MapiahUpdatesViewModel : ObservableObject
{
    private readonly IMapiahUpdateService _service;
    private readonly IAppSettingsService _settings;
    private bool _loading;

    [ObservableProperty] private int _modeIndex;
    [ObservableProperty] private bool _testedOnly;
    [ObservableProperty] private string _installedText = string.Empty;
    [ObservableProperty] private string _availableText = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private bool _showProgress;
    /// <summary>True while an install runs (drives the status-bar indicator and the progress bar).</summary>
    [ObservableProperty] private bool _isInstalling;
    /// <summary>No byte count to show (installing, or the size is unknown): the bar just moves.</summary>
    [ObservableProperty] private bool _progressIndeterminate;
    [ObservableProperty] private string _activityText = string.Empty;
    [ObservableProperty] private bool _canUpdate;
    [ObservableProperty] private string _updateLabel = string.Empty;
    /// <summary>The newest release is out but untested: "Install X (untested)…" (with a warning).</summary>
    [ObservableProperty] private bool _canInstallUntested;
    [ObservableProperty] private string _installUntestedLabel = string.Empty;
    [ObservableProperty] private bool _canRollBack;
    [ObservableProperty] private string _rollBackLabel = string.Empty;

    /// <summary>Shows the untested-version warning over the Settings window (set by the view).</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Raised after an install or rollback, so the tool grid re-detects the path.</summary>
    public event EventHandler? InstallationChanged;

    public MapiahUpdatesViewModel(IMapiahUpdateService service, IAppSettingsService settings)
    {
        _service = service;
        _settings = settings;
        _loading = true;
        var s = settings.Current;
        _modeIndex = (int)s.MapiahUpdateMode;
        _testedOnly = s.MapiahUpdatesTestedOnly;
        _loading = false;
        _updateLabel = Tr.Get("MapiahUpd_Update");
        _rollBackLabel = Tr.Get("MapiahUpd_RollBack");
        service.StateChanged += (_, _) => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    /// <summary>The three modes, in <see cref="MapiahUpdateMode"/> order.</summary>
    public string[] Modes { get; } =
    {
        Tr.Get("MapiahUpd_ModeOff"),
        Tr.Get("MapiahUpd_ModeNotify"),
        Tr.Get("MapiahUpd_ModeAsk"),
    };

    partial void OnModeIndexChanged(int value)
    {
        if (_loading || value < 0 || value > 2) return;
        var mode = (MapiahUpdateMode)value;
        // Choosing to be told or asked about updates is the consent to check GitHub once a day.
        _settings.Update(s => s with
        {
            MapiahUpdateMode = mode,
            MapiahUpdateCheckAllowed = mode == MapiahUpdateMode.Off ? s.MapiahUpdateCheckAllowed : true,
        });
    }

    partial void OnTestedOnlyChanged(bool value)
    {
        if (_loading) return;
        _settings.Update(s => s with { MapiahUpdatesTestedOnly = value });
    }

    public void Refresh()
    {
        IsBusy = _service.IsBusy;
        IsInstalling = _service.InstallingVersion is not null;
        ShowProgress = IsInstalling;
        ProgressIndeterminate = IsInstalling && _service.Progress is null;
        ProgressPercent = (_service.Progress ?? 0) * 100;
        ActivityText = _service.ActivityText ?? string.Empty;

        var check = _service.LastCheck;
        if (check is null)
        {
            InstalledText = Tr.Get("MapiahUpd_NotCheckedYet");
            AvailableText = string.Empty;
            CanUpdate = false;
            CanInstallUntested = false;
        }
        else
        {
            InstalledText = DescribeInstalled(check.Installed);
            AvailableText = DescribeAvailable(check);
            var d = check.Decision;
            CanUpdate = !IsBusy && d.Offers && d.Action != MapiahUpdateAction.OpenReleasePage;
            UpdateLabel = CanUpdate && d.Release is { } r
                ? string.Format(Tr.Get(d.Verdict == MapiahUpdateVerdict.NotInstalled ? "MapiahUpd_InstallVersion" : "MapiahUpd_UpdateTo"),
                    MapiahVersionText.Format(r.Version))
                : Tr.Get("MapiahUpd_Update");
            CanInstallUntested = !IsBusy && check.Untested is { Offers: true, Release: not null };
            InstallUntestedLabel = check.Untested?.Release is { } u
                ? string.Format(Tr.Get("MapiahUpd_InstallUntestedVersion"), MapiahVersionText.Format(u.Version))
                : string.Empty;
        }

        var back = _service.RollbackTarget;
        CanRollBack = !IsBusy && back is not null;
        RollBackLabel = back is null
            ? Tr.Get("MapiahUpd_RollBack")
            : string.Format(Tr.Get("MapiahUpd_RollBackTo"), MapiahVersionText.Format(back));
    }

    private static string DescribeInstalled(MapiahInstallation i)
    {
        var v = i.Version is null ? Tr.Get("MapiahUpd_VersionUnknown") : MapiahVersionText.Format(i.Version);
        return i.Kind switch
        {
            MapiahInstallKind.NotFound => Tr.Get("MapiahUpd_KindNotFound"),
            MapiahInstallKind.Managed => string.Format(Tr.Get("MapiahUpd_KindManaged"), v),
            MapiahInstallKind.Flatpak => string.Format(Tr.Get("MapiahUpd_KindFlatpak"), v),
            MapiahInstallKind.FlathubLegacy => string.Format(Tr.Get("MapiahUpd_KindFlathub"), v),
            MapiahInstallKind.Override => string.Format(Tr.Get("MapiahUpd_KindOverride"), v),
            _ => string.Format(Tr.Get("MapiahUpd_KindExternal"), v),
        };
    }

    private static string DescribeAvailable(MapiahUpdateCheck check)
    {
        if (check.Latest is null) return check.Error ?? Tr.Get("MapiahUpd_CheckFailed");
        var d = check.Decision;
        var latest = MapiahVersionText.Format(check.Latest.Version);
        var offered = d.Release is { } r ? MapiahVersionText.Format(r.Version) : latest;
        var text = d.Verdict switch
        {
            MapiahUpdateVerdict.UpToDate => string.Format(Tr.Get("MapiahUpd_UpToDate"), latest),
            MapiahUpdateVerdict.UpdateAvailable or MapiahUpdateVerdict.NotInstalled =>
                offered == latest
                    ? string.Format(Tr.Get("MapiahUpd_Available"), offered,
                        d.Compat == MapiahCompatStatus.Tested ? Tr.Get("MapiahUpd_Tested") : Tr.Get("MapiahUpd_Untested"))
                    : string.Format(Tr.Get("MapiahUpd_AvailableTestedOlder"), offered, latest),
            MapiahUpdateVerdict.HeldBackUntested => string.Format(Tr.Get("MapiahUpd_HeldBack"), latest),
            MapiahUpdateVerdict.Blocked => string.Format(Tr.Get("MapiahUpd_Blocked"), latest),
            MapiahUpdateVerdict.Skipped => string.Format(Tr.Get("MapiahUpd_Skipped"), latest),
            MapiahUpdateVerdict.NoAssetForPlatform => string.Format(Tr.Get("MapiahUpd_NoAsset"), latest),
            _ => latest,
        };
        if (d.Action == MapiahUpdateAction.OpenReleasePage && d.Verdict == MapiahUpdateVerdict.UpdateAvailable)
            text += " " + Tr.Get("MapiahUpd_OverrideSet");
        // A compatibility-list problem matters only when there is something newer to judge.
        bool relevant = d.Verdict is not (MapiahUpdateVerdict.UpToDate or MapiahUpdateVerdict.Skipped);
        return check.Error is null || !relevant ? text : text + " " + check.Error;
    }

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        ResultText = string.Empty;
        var check = await _service.CheckNowAsync().ConfigureAwait(true);
        if (check is null) ResultText = Tr.Get("MapiahUpd_CheckFailed");
        Refresh();
    }

    [RelayCommand]
    private async Task UpdateNowAsync()
    {
        ResultText = string.Empty;
        var r = await _service.InstallOfferedAsync().ConfigureAwait(true);
        ResultText = r.Message;
        if (r.Success) await _service.CheckNowAsync().ConfigureAwait(true);
        Refresh();
        InstallationChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task InstallUntestedAsync()
    {
        ResultText = string.Empty;
        var r = await _service.InstallUntestedAsync(Confirm).ConfigureAwait(true);
        ResultText = r.Message;
        if (r.Success) await _service.CheckNowAsync().ConfigureAwait(true);
        Refresh();
        if (r.Success) InstallationChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task RollBackAsync()
    {
        ResultText = string.Empty;
        var r = await _service.RollbackAsync().ConfigureAwait(true);
        ResultText = r.Message;
        Refresh();
        InstallationChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenReleasePage() => _service.OpenReleasePage();
}
