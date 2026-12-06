// Preferences ▸ Git: the git program (the same override as External Tools), the name and email in
// the user's global git configuration, fetch on open, the public-remote check, and the folders where
// git may run, each with Remove (immediate, like the trusted-folder list).

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Build;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class GitPreferencesViewModel : ObservableObject
{
    private readonly IAppSettingsService _settings;
    private readonly IGitPermission? _permission;
    private readonly IExternalToolPathOverrides? _overrides;
    private readonly IGitService? _git;
    private readonly IGitRemoteMemory? _remotes;
    private GitIdentity _loadedIdentity = new(null, null);

    [ObservableProperty] private string _gitPath = "";
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _userEmail = "";
    /// <summary>False until the global identity was read (or git was not found).</summary>
    [ObservableProperty] private bool _identityLoaded;
    [ObservableProperty] private string _identityNote = "";
    [ObservableProperty] private bool _fetchOnOpen;
    [ObservableProperty] private bool _checkPublicRemotes;
    [ObservableProperty] private int _checkedRemoteCount;

    public ObservableCollection<string> AllowedFolders { get; } = new();

    public string CheckedRemotesText => string.Format(Resources.Tr.Get("Pref_Git_CheckedRemotesFmt"), CheckedRemoteCount);
    partial void OnCheckedRemoteCountChanged(int value) => OnPropertyChanged(nameof(CheckedRemotesText));

    public GitPreferencesViewModel(IAppSettingsService settings, IGitPermission? permission = null,
        IExternalToolPathOverrides? overrides = null, IGitService? git = null, IGitRemoteMemory? remotes = null)
    {
        _settings = settings;
        _permission = permission;
        _overrides = overrides;
        _git = git;
        _remotes = remotes;
        var s = settings.Current;
        _fetchOnOpen = s.GitFetchOnOpen;
        _checkPublicRemotes = s.GitCheckPublicRemotes;
        _gitPath = overrides?.Overrides.TryGetValue(ExternalToolLocator.Git, out var p) == true ? p : "";
        if (permission is not null) foreach (var f in permission.GitAllowedFolders) AllowedFolders.Add(f);
        _checkedRemoteCount = remotes?.Checked.Count ?? 0;
        _identityNote = Resources.Tr.Get("Pref_Git_IdentityLoading");
    }

    /// <summary>Reads the global name and email (git must be found; no repository is entered).</summary>
    public async Task LoadIdentityAsync()
    {
        GitRunner? runner = null;
        try { runner = _git is null ? null : await _git.GetRunnerAsync().ConfigureAwait(true); }
        catch { /* treated as not found */ }
        if (runner is null)
        {
            IdentityNote = Resources.Tr.Get("Pref_Git_IdentityNoGit");
            return;
        }
        _loadedIdentity = await GitGlobalConfig.ReadIdentityAsync(runner).ConfigureAwait(true);
        UserName = _loadedIdentity.Name ?? "";
        UserEmail = _loadedIdentity.Email ?? "";
        IdentityLoaded = true;
        IdentityNote = Resources.Tr.Get("Pref_Git_IdentityHelp");
    }

    [RelayCommand]
    private void RemoveFolder(string? folder)
    {
        if (folder is null) return;
        _permission?.DisallowGit(folder);
        AllowedFolders.Remove(folder);
    }

    [RelayCommand]
    private void ForgetRemotes()
    {
        _remotes?.Forget();
        CheckedRemoteCount = 0;
    }

    /// <summary>Writes the settings, the git path override and (when changed) the global identity.</summary>
    public void Apply()
    {
        _settings.Update(st => st with { GitFetchOnOpen = FetchOnOpen, GitCheckPublicRemotes = CheckPublicRemotes });
        if (_overrides is not null)
        {
            var current = _overrides.Overrides.TryGetValue(ExternalToolLocator.Git, out var p) ? p : "";
            if (!string.Equals(current, GitPath.Trim(), StringComparison.Ordinal)) _overrides.Set(ExternalToolLocator.Git, GitPath.Trim());
        }
        var identity = new GitIdentity(UserName.Trim(), UserEmail.Trim());
        if (IdentityLoaded && identity.IsComplete
            && (identity.Name != (_loadedIdentity.Name ?? "") || identity.Email != (_loadedIdentity.Email ?? "")))
            _ = WriteIdentityAsync(identity);
    }

    private async Task WriteIdentityAsync(GitIdentity identity)
    {
        if (_git is null || await _git.GetRunnerAsync().ConfigureAwait(false) is not { } runner) return;
        await GitGlobalConfig.WriteIdentityAsync(runner, identity).ConfigureAwait(false);
    }
}
