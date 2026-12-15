// Preferences ▸ Git ▸ Compile maps on the server (off unless the user turns it on): a CI workflow for
// the project's git hosting (Forgejo, Gitea, GitHub or GitLab) that installs Therion, compiles each
// thconfig on every push and keeps the exports. "Preview and write…" shows the file before it is
// written; the written file is an ordinary change the user commits. Turning it off offers to remove
// ThIDE's file. The state is the repository itself: the compile is on while ThIDE's workflow file is
// there. Like the SSH helper, these act at once (not on OK). The files are Therion.Workspace's
// ServerMapWorkflow and ServerMapFiles.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Workspace.ServerMaps;
using ThIDE.Resources;

namespace ThIDE.ViewModels;

public sealed partial class GitPreferencesViewModel
{
    private string? _repositoryTop;
    private IReadOnlyList<string> _thconfigs = [];
    private bool _loadingServerMaps;

    /// <summary>The map compile on the server is on (ThIDE's workflow file is in the repository, or the user just turned it on).</summary>
    [ObservableProperty] private bool _serverMaps;
    /// <summary>The host, in <see cref="ServerMapWorkflow.Hosts"/> order: Forgejo, Gitea, GitHub, GitLab.</summary>
    [ObservableProperty] private int _serverMapsHostIndex;
    /// <summary>0: the Debian/Ubuntu package; 1: a container image that has Therion.</summary>
    [ObservableProperty] private int _serverMapsInstallIndex;
    [ObservableProperty] private string _serverMapsImage = "";
    [ObservableProperty] private string _serverMapsNote = "";

    /// <summary>The open project is in a git repository (the workflow goes at its top).</summary>
    public bool HasRepository => _repositoryTop is not null;
    public bool ServerMapsUsesImage => ServerMapsInstallIndex == 1;
    partial void OnServerMapsInstallIndexChanged(int value) => OnPropertyChanged(nameof(ServerMapsUsesImage));

    /// <summary>Shows what writing would do and the file; true to write (set by the window; without it nothing is written).</summary>
    public Func<ServerMapPlan, Task<bool>>? PreviewServerMaps { get; set; }
    /// <summary>Asks before ThIDE's workflow files are removed (set by the window; without it they stay).</summary>
    public Func<string, Task<bool>>? ConfirmRemoveServerMaps { get; set; }

    /// <summary>The repository the open project is in, and its thconfigs (full paths).</summary>
    public void AttachRepository(string? topLevel, IReadOnlyList<string> thconfigs)
    {
        _repositoryTop = string.IsNullOrEmpty(topLevel) ? null : topLevel;
        _thconfigs = thconfigs;
        OnPropertyChanged(nameof(HasRepository));
        _loadingServerMaps = true;
        try
        {
            var current = _repositoryTop is null ? null : ServerMapFiles.Current(_repositoryTop);
            ServerMaps = current is not null;
            if (current is not null)
            {
                ServerMapsHostIndex = Math.Max(0, ServerMapWorkflow.Hosts.ToList().IndexOf(current.Host));
                ServerMapsInstallIndex = current.Install == TherionInstall.Container ? 1 : 0;
                ServerMapsImage = current.Image ?? "";
            }
            ServerMapsNote = current is null ? "" : string.Format(Tr.Get("Pref_Git_ServerMaps_OnFmt"), ServerMapWorkflow.PathFor(current.Host));
        }
        finally { _loadingServerMaps = false; }
    }

    partial void OnServerMapsChanged(bool value)
    {
        if (_loadingServerMaps) return;
        if (value) ServerMapsNote = Tr.Get("Pref_Git_ServerMaps_TurnedOn");
        else _ = TurnServerMapsOffAsync();
    }

    private ServerMapOptions Options() => new(
        ServerMapWorkflow.Hosts[Math.Clamp(ServerMapsHostIndex, 0, ServerMapWorkflow.Hosts.Count - 1)],
        ServerMapsInstallIndex == 1 ? TherionInstall.Container : TherionInstall.Package,
        ServerMapsInstallIndex == 1 ? ServerMapsImage.Trim() : null);

    /// <summary>Builds the workflow file, shows it, and writes it when the user says so.</summary>
    [RelayCommand]
    internal async Task WriteServerMapsAsync()
    {
        if (_repositoryTop is not { } top) return;
        var options = Options();
        if (options.Install == TherionInstall.Container && ServerMapWorkflow.ImageProblem(options.Image) is not null)
        {
            ServerMapsNote = Tr.Get("Pref_Git_ServerMaps_BadImage");
            return;
        }
        var texts = new List<(string, string)>();
        foreach (var path in _thconfigs)
        {
            try { texts.Add((path, File.ReadAllText(path))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left out */ }
        }
        var targets = ServerMapWorkflow.Targets(top, texts);
        if (targets.Count == 0)
        {
            ServerMapsNote = Tr.Get("Pref_Git_ServerMaps_NoThconfig");
            return;
        }
        var plan = ServerMapFiles.Plan(top, ServerMapWorkflow.Generate(options, targets));
        if (PreviewServerMaps is null || !await PreviewServerMaps(plan).ConfigureAwait(true) || !plan.CanWrite) return;
        try
        {
            ServerMapFiles.Apply(top, plan);
            ServerMapsNote = string.Format(Tr.Get("Pref_Git_ServerMaps_WrittenFmt"), plan.Write.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ServerMapsNote = ex.Message;
        }
    }

    /// <summary>Turned off: offers to remove ThIDE's workflow files (only those).</summary>
    internal async Task TurnServerMapsOffAsync()
    {
        if (_repositoryTop is not { } top) return;
        var ours = ServerMapFiles.Find(top).Where(f => f.IsOurs).Select(f => f.Path).ToList();
        if (ours.Count == 0)
        {
            ServerMapsNote = "";
            return;
        }
        if (ConfirmRemoveServerMaps is null
            || !await ConfirmRemoveServerMaps(string.Format(Tr.Get("Pref_Git_ServerMaps_RemoveFmt"), string.Join("\n", ours))).ConfigureAwait(true))
        {
            ServerMapsNote = Tr.Get("Pref_Git_ServerMaps_Kept");
            return;
        }
        try
        {
            var removed = ServerMapFiles.Remove(top);
            ServerMapsNote = string.Format(Tr.Get("Pref_Git_ServerMaps_RemovedFmt"), string.Join(", ", removed));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ServerMapsNote = ex.Message; }
    }
}
