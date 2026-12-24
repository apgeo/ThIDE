// The live link with Mapiah as the user sees it: the status-bar item ("Mapiah: linked"), the
// Tools ▸ Mapiah submenu (follow selection, the three highlight layers, what git compares with) and
// the two choices in Settings → External Tools → Mapiah. Every toggle is written to the settings at
// once; the link service reacts to the settings change.

using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Build.Git;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class MapiahLinkViewModel : ObservableObject
{
    private readonly IMapiahLinkService _link;
    private readonly IAppSettingsService _settings;
    private bool _loading;

    [ObservableProperty] private bool _isLinked;
    [ObservableProperty] private bool _isStatusVisible;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _statusTip = string.Empty;

    [ObservableProperty] private bool _linkEnabled;
    [ObservableProperty] private bool _followSelection;
    [ObservableProperty] private bool _showGitChanges;
    [ObservableProperty] private bool _showStationChecks;
    [ObservableProperty] private bool _showDiagnostics;
    [ObservableProperty] private bool _gitBaseHead;
    [ObservableProperty] private bool _gitBaseMergeBase;
    [ObservableProperty] private bool _gitBaseRef;
    /// <summary>The menu entry for a named base: "Branch or Commit…", with the ref once one is chosen.</summary>
    [ObservableProperty] private string _gitBaseRefHeader = Tr.Get("MapiahLink_GitBaseRef");

    /// <summary>Opens the picker (set by the main window): gets the ref to start from, returns the chosen ref or null.</summary>
    public Func<string, Task<string?>>? PickGitRef { get; set; }
    /// <summary>0: a station point picked in Mapiah shows the station's definition; 1: its .th2 line.</summary>
    [ObservableProperty] private int _stationClickIndex;

    public MapiahLinkViewModel(IMapiahLinkService link, IAppSettingsService settings)
    {
        _link = link;
        _settings = settings;
        Load();
        link.StateChanged += (_, _) => RefreshState();
        link.ChangeNavigated += (_, message) => OnUi(() => Flash(message));
        settings.Changed += (_, _) => OnUi(Load);
        RefreshState();
    }

    /// <summary>The two Settings choices for a station point picked in Mapiah.</summary>
    public string[] StationClickChoices { get; } =
    {
        Tr.Get("MapiahLink_StationShowsDefinition"),
        Tr.Get("MapiahLink_StationShowsLine"),
    };

    private void Load()
    {
        _loading = true;
        try
        {
            var s = _settings.Current;
            LinkEnabled = s.MapiahLinkEnabled;
            FollowSelection = s.MapiahFollowSelection;
            ShowGitChanges = s.MapiahShowGitChanges;
            ShowStationChecks = s.MapiahShowStationChecks;
            ShowDiagnostics = s.MapiahShowDiagnostics;
            GitBaseHead = s.MapiahGitBase == GitDiffBase.Head;
            GitBaseMergeBase = s.MapiahGitBase == GitDiffBase.MergeBase;
            GitBaseRef = s.MapiahGitBase == GitDiffBase.Ref;
            GitBaseRefHeader = GitBaseRef && s.MapiahGitBaseRef.Length > 0
                ? string.Format(Tr.Get("MapiahLink_GitBaseRefChosen"), s.MapiahGitBaseRef) : Tr.Get("MapiahLink_GitBaseRef");
            StationClickIndex = s.MapiahStationShowsDefinition ? 0 : 1;
        }
        finally { _loading = false; }
        RefreshState();
    }

    public void RefreshState()
    {
        IsLinked = _link.IsLinked;
        IsStatusVisible = IsLinked || (LinkEnabled && _link.HasLaunchedLinked);
        var unlinked = IsLinked ? null : _link.UnlinkedMapiahPath;
        StatusText = Tr.Get(IsLinked ? "MapiahLink_StatusLinked"
            : unlinked is not null ? "MapiahLink_StatusDidNotLink" : "MapiahLink_StatusNotLinked");
        StatusTip = IsLinked && _link.PeerDescription is { } peer
            ? string.Format(Tr.Get("MapiahLink_StatusLinkedTip"), peer)
            : unlinked is not null
                ? string.Format(Tr.Get("MapiahLink_StatusDidNotLinkTip"), unlinked.Length > 0 ? unlinked : "Mapiah")
                : Tr.Get("MapiahLink_StatusNotLinkedTip");
        if (IsLinked && _flash is not null) StatusText += " · " + _flash;
        if (IsLinked && _link.GitNote is { } note)
        {
            StatusText += " · " + Tr.Get("MapiahLink_GitRefGoneShort");
            StatusTip += "\n" + note;
        }
        FocusMapiahCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        NextChangeCommand.NotifyCanExecuteChanged();
        PreviousChangeCommand.NotifyCanExecuteChanged();
    }

    // A short message in the status-bar item ("Mapiah: linked · Git change 3 / 11") that goes away by itself.
    private string? _flash;
    private int _flashes;

    /// <summary>How long a message from moving between changes stays in the status bar.</summary>
    public TimeSpan FlashTime { get; set; } = TimeSpan.FromSeconds(5);

    private void Flash(string message)
    {
        _flash = message;
        RefreshState();
        int mine = ++_flashes;
        _ = Task.Delay(FlashTime).ContinueWith(_ => OnUi(() =>
        {
            if (mine != _flashes) return;
            _flash = null;
            RefreshState();
        }), TaskScheduler.Default);
    }

    [RelayCommand(CanExecute = nameof(IsLinked))]
    private Task NextChangeAsync() => _link.GoToGitChangeAsync(forward: true);

    [RelayCommand(CanExecute = nameof(IsLinked))]
    private Task PreviousChangeAsync() => _link.GoToGitChangeAsync(forward: false);

    partial void OnLinkEnabledChanged(bool value) => Save(s => s with { MapiahLinkEnabled = value });
    partial void OnFollowSelectionChanged(bool value) => Save(s => s with { MapiahFollowSelection = value });
    partial void OnShowGitChangesChanged(bool value) => Save(s => s with { MapiahShowGitChanges = value });
    partial void OnShowStationChecksChanged(bool value) => Save(s => s with { MapiahShowStationChecks = value });
    partial void OnShowDiagnosticsChanged(bool value) => Save(s => s with { MapiahShowDiagnostics = value });

    // The two git bases are radio items: only the one being checked is saved; the settings change then
    // reloads both.
    partial void OnGitBaseHeadChanged(bool value)
    {
        if (value) Save(s => s with { MapiahGitBase = GitDiffBase.Head });
    }

    partial void OnGitBaseMergeBaseChanged(bool value)
    {
        if (value) Save(s => s with { MapiahGitBase = GitDiffBase.MergeBase });
    }

    /// <summary>"Branch or Commit…": the picker starts from the current ref while it still exists, else from HEAD.</summary>
    [RelayCommand]
    private async Task PickGitBaseAsync()
    {
        if (PickGitRef is null) { Load(); return; }
        var current = _settings.Current;
        var start = current.MapiahGitBase == GitDiffBase.Ref && current.MapiahGitBaseRef.Length > 0
            && await _link.ResolveGitRefAsync(current.MapiahGitBaseRef).ConfigureAwait(true) is not null
            ? current.MapiahGitBaseRef : "HEAD";
        var chosen = await PickGitRef(start).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(chosen)) Save(s => s with { MapiahGitBase = GitDiffBase.Ref, MapiahGitBaseRef = chosen.Trim() });
        else Load();   // cancelled: the radio items show the base that still applies
    }

    partial void OnStationClickIndexChanged(int value)
    {
        if (value is 0 or 1) Save(s => s with { MapiahStationShowsDefinition = value == 0 });
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (_loading) return;
        _settings.Update(change);
    }

    [RelayCommand(CanExecute = nameof(IsLinked))]
    private Task FocusMapiahAsync() => _link.FocusMapiahAsync();

    [RelayCommand(CanExecute = nameof(IsLinked))]
    private Task DisconnectAsync() => _link.DisconnectAsync();

    private static void OnUi(Action action)
    {
        if (Avalonia.Application.Current is null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }
}
