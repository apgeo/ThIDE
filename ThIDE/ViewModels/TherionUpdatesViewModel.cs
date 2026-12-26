// Settings → External Tools → Therion updates: the update policy (written at once, like the tool path
// overrides on the same page), what is installed, what is available, and the buttons. Where ThIDE cannot
// install Therion (Linux, macOS) the install buttons give way to the package manager's command.

using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Build.Mapiah;
using Therion.Build.TherionUpdates;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class TherionUpdatesViewModel : ObservableObject
{
    private readonly ITherionUpdateService _service;
    private readonly IAppSettingsService _settings;
    private readonly bool _loading;

    [ObservableProperty] private int _modeIndex;
    [ObservableProperty] private bool _testedOnly;
    [ObservableProperty] private string _installedText = string.Empty;
    [ObservableProperty] private string _availableText = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressPercent;
    /// <summary>True while an install runs (drives the status-bar indicator and the progress bar).</summary>
    [ObservableProperty] private bool _isInstalling;
    /// <summary>No byte count to show (installing, or the size is unknown): the bar just moves.</summary>
    [ObservableProperty] private bool _progressIndeterminate;
    [ObservableProperty] private string _activityText = string.Empty;
    [ObservableProperty] private bool _canUpdate;
    [ObservableProperty] private string _updateLabel = Tr.Get("MapiahUpd_Update");
    /// <summary>The newest release is out but untested: "Install X (untested)…" (with a warning).</summary>
    [ObservableProperty] private bool _canInstallUntested;
    [ObservableProperty] private string _installUntestedLabel = string.Empty;
    [ObservableProperty] private bool _canRollBack;
    [ObservableProperty] private string _rollBackLabel = Tr.Get("MapiahUpd_RollBack");
    /// <summary>There is a package manager's command to copy.</summary>
    [ObservableProperty] private bool _canCopyCommand;
    /// <summary>…and a terminal to run it in.</summary>
    [ObservableProperty] private bool _canRunCommand;
    [ObservableProperty] private bool _isCommandRunning;

    /// <summary>Shows the untested-version warning over the Settings window (set by the view).</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Raised after an install or rollback, so the tool grid re-detects the path.</summary>
    public event EventHandler? InstallationChanged;

    /// <param name="canInstall">ThIDE can install Therion here (Windows).</param>
    public TherionUpdatesViewModel(ITherionUpdateService service, IAppSettingsService settings, bool canInstall)
    {
        _service = service;
        _settings = settings;
        CanInstall = canInstall;
        Modes = canInstall
            ? [Tr.Get("MapiahUpd_ModeOff"), Tr.Get("MapiahUpd_ModeNotify"), Tr.Get("MapiahUpd_ModeAsk")]
            : [Tr.Get("MapiahUpd_ModeOff"), Tr.Get("MapiahUpd_ModeNotify")];
        HelpText = Tr.Get(canInstall ? "TherionUpd_HelpWindows" : "TherionUpd_HelpOther");
        _loading = true;
        ModeIndex = Math.Min((int)settings.Current.TherionUpdateMode, Modes.Length - 1);
        TestedOnly = settings.Current.TherionUpdatesTestedOnly;
        _loading = false;
        service.StateChanged += (_, _) => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public bool CanInstall { get; }
    /// <summary>The choices, in <see cref="TherionUpdateMode"/> order.</summary>
    public string[] Modes { get; }
    public string HelpText { get; }

    partial void OnModeIndexChanged(int value)
    {
        if (_loading || value < 0 || value >= Modes.Length) return;
        var mode = (TherionUpdateMode)value;
        // Choosing to be told or asked about updates is the consent to check GitHub once a day.
        _settings.Update(s => s with
        {
            TherionUpdateMode = mode,
            TherionUpdateCheckAllowed = mode == TherionUpdateMode.Off ? s.TherionUpdateCheckAllowed : true,
        });
    }

    partial void OnTestedOnlyChanged(bool value)
    {
        if (!_loading) _settings.Update(s => s with { TherionUpdatesTestedOnly = value });
    }

    public void Refresh()
    {
        IsBusy = _service.IsBusy;
        IsInstalling = _service.InstallingVersion is not null;
        ProgressIndeterminate = IsInstalling && _service.Progress is null;
        ProgressPercent = (_service.Progress ?? 0) * 100;
        ActivityText = _service.ActivityText ?? string.Empty;

        var check = _service.LastCheck;
        InstalledText = check is null ? Tr.Get("MapiahUpd_NotCheckedYet") : DescribeInstalled(check.Installed);
        AvailableText = check is null ? string.Empty : DescribeAvailable(check);
        CanUpdate = !IsBusy && check?.Decision.Installable == true;
        UpdateLabel = CanUpdate && check!.Decision is { Release: { } r } d
            ? string.Format(Tr.Get(d.Verdict == MapiahUpdateVerdict.NotInstalled ? "MapiahUpd_InstallVersion" : "MapiahUpd_UpdateTo"),
                MapiahVersionText.Format(r.Version))
            : Tr.Get("MapiahUpd_Update");
        CanInstallUntested = !IsBusy && check?.Untested?.Installable == true;
        InstallUntestedLabel = check?.Untested?.Release is { } u
            ? string.Format(Tr.Get("MapiahUpd_InstallUntestedVersion"), MapiahVersionText.Format(u.Version))
            : string.Empty;
        CanCopyCommand = check is { Package: not null }
            && (check.Decision.Action == TherionUpdateAction.UsePackageManager || check.Untested?.Action == TherionUpdateAction.UsePackageManager)
            && (check.Package.Candidate is null || check.PackageHasUpdate);
        CanRunCommand = CanCopyCommand && _service.CanRunCommand;
        IsCommandRunning = _service.IsCommandRunning;

        var back = _service.RollbackTarget;
        CanRollBack = !IsBusy && back is not null;
        RollBackLabel = back is null
            ? Tr.Get("MapiahUpd_RollBack")
            : string.Format(Tr.Get("MapiahUpd_RollBackTo"), MapiahVersionText.Format(back));
    }

    private static string DescribeInstalled(TherionInstallation i) => string.Format(
        Tr.Get(i.Kind switch
        {
            TherionInstallKind.NotFound => "TherionUpd_KindNotFound",
            TherionInstallKind.WindowsPerUser => "TherionUpd_KindWindowsPerUser",
            TherionInstallKind.LinuxPackage => "TherionUpd_KindLinuxPackage",
            TherionInstallKind.Homebrew => "TherionUpd_KindHomebrew",
            TherionInstallKind.Override => "TherionUpd_KindOverride",
            TherionInstallKind.External => "TherionUpd_KindExternal",
            _ => "TherionUpd_KindWindowsAllUsers",
        }),
        i.Version is null ? Tr.Get("MapiahUpd_VersionUnknown") : MapiahVersionText.Format(i.Version));

    private static string DescribeAvailable(TherionUpdateCheck check)
    {
        if (check.Latest is null) return check.Error ?? Tr.Get("TherionUpd_CheckFailed");
        var d = check.Decision;
        var latest = MapiahVersionText.Format(check.Latest.Version);
        var offered = d.Release is { } r ? MapiahVersionText.Format(r.Version) : latest;
        var text = d.Verdict switch
        {
            MapiahUpdateVerdict.UpToDate => string.Format(Tr.Get("TherionUpd_UpToDate"), latest),
            MapiahUpdateVerdict.UpdateAvailable or MapiahUpdateVerdict.NotInstalled => offered == latest
                ? string.Format(Tr.Get("TherionUpd_Available"), offered,
                    Tr.Get(d.Compat == MapiahCompatStatus.Tested ? "MapiahUpd_Tested" : "MapiahUpd_Untested"))
                : string.Format(Tr.Get("TherionUpd_AvailableTestedOlder"), offered, latest),
            MapiahUpdateVerdict.HeldBackUntested => string.Format(Tr.Get("TherionUpd_HeldBack"), latest),
            MapiahUpdateVerdict.Blocked => string.Format(Tr.Get("TherionUpd_Blocked"), latest),
            MapiahUpdateVerdict.Skipped => string.Format(Tr.Get("TherionUpd_Skipped"), latest),
            _ => string.Format(Tr.Get("TherionUpd_NoAsset"), latest),
        };
        bool newer = d.Verdict is not (MapiahUpdateVerdict.UpToDate or MapiahUpdateVerdict.Skipped);
        var action = check.Untested?.Action ?? d.Action;
        if (newer && check.Installed.Kind == TherionInstallKind.Override) text += " " + Tr.Get("TherionUpd_OverrideSet");
        else if (newer && action == TherionUpdateAction.UsePackageManager) text += " " + TherionUpdateService.DescribePackage(check);
        // A compatibility-list problem matters only when there is something newer to judge.
        return check.Error is null || !newer ? text : text + "\n" + check.Error;   // its own line: the text may end in a command
    }

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        ResultText = string.Empty;
        if (await _service.CheckNowAsync().ConfigureAwait(true) is null) ResultText = Tr.Get("TherionUpd_CheckFailed");
        Refresh();
    }

    [RelayCommand]
    private Task UpdateNowAsync() => InstallAsync(_service.InstallOfferedAsync());

    [RelayCommand]
    private Task InstallUntestedAsync() => InstallAsync(_service.InstallUntestedAsync(Confirm));

    [RelayCommand]
    private Task RollBackAsync() => InstallAsync(_service.RollbackAsync());

    private async Task InstallAsync(Task<MapiahInstallResult> install)
    {
        ResultText = string.Empty;
        var r = await install.ConfigureAwait(true);
        ResultText = r.Message;
        if (r.Success) await _service.CheckNowAsync().ConfigureAwait(true);
        Refresh();
        if (r.Success) InstallationChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CopyCommand()
    {
        _service.CopyCommand();
        ResultText = Tr.Get("TherionUpd_CommandCopied");
    }

    [RelayCommand]
    private async Task RunCommandAsync()
    {
        ResultText = Tr.Get("TherionUpd_InTerminal");
        await _service.RunCommandAsync().ConfigureAwait(true);
        ResultText = string.Empty;
        Refresh();
        InstallationChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenReleasePage() => _service.OpenReleasePage();
}
