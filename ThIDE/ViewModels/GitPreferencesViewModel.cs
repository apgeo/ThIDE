// Preferences ▸ Git: the git program (the same override as External Tools), the name and email in
// the user's global git configuration, fetch on open, periodic fetch, the large-file warning, the
// public-remote check, the survey features (the language of suggested commit messages, the check
// before a commit and its optional Therion compile, the moved-station tolerance of the "what changed"
// report), the open project's rules "never push coordinates publicly", "commit received files as
// they arrived" and "copy a file imported from outside the project first" (in its project.json), and the folders where git may run, each with Remove (immediate,
// like the trusted-folder list). The SSH key helper is in GitPreferencesViewModel.Ssh.cs, the map
// compile on the server in GitPreferencesViewModel.ServerMaps.cs, sign-in and the compare program in
// GitPreferencesViewModel.Credentials.cs.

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
    /// <summary>Fetch in the background every <see cref="PeriodicFetchMinutes"/> minutes (off by default).</summary>
    [ObservableProperty] private bool _periodicFetch;
    [ObservableProperty] private int _periodicFetchMinutes;
    /// <summary>The commit sheet warns about files over this many megabytes.</summary>
    [ObservableProperty] private int _largeFileMb;
    /// <summary>Suggested commit messages: 0 the same language as the interface (default), 1 English, 2 Romanian.</summary>
    [ObservableProperty] private int _commitMessageLanguageIndex;
    [ObservableProperty] private bool _compileBeforeCommit;
    /// <summary>After a merge stops on conflicts, combine survey files where both sides only added lines.</summary>
    [ObservableProperty] private bool _combineAdditions;
    [ObservableProperty] private bool _highlightRemovedLegs;
    /// <summary>Metres: the report shows a station as moved beyond this.</summary>
    [ObservableProperty] private decimal _movedStationTolerance;
    /// <summary>A project is open: its rule can be set.</summary>
    public bool HasProject => _projectRoot is not null;
    /// <summary>The open project never pushes coordinates to a public remote (its project.json).</summary>
    [ObservableProperty] private bool _neverPushCoordinates;
    private readonly string? _projectRoot;
    private readonly bool _loadedNeverPush;
    /// <summary>The open project commits a received survey file as it arrived before importing it (its project.json; on by default).</summary>
    [ObservableProperty] private bool _commitRawImports;
    private readonly bool _loadedCommitRawImports;
    /// <summary>The open project copies a file imported from outside it into its incoming folder first, so it can be committed (off by default).</summary>
    [ObservableProperty] private bool _copyOutsideImports;
    private readonly bool _loadedCopyOutsideImports;
    /// <summary>The copy matters only while raw imports are committed.</summary>
    public bool CanCopyOutsideImports => HasProject && CommitRawImports;
    partial void OnCommitRawImportsChanged(bool value) => OnPropertyChanged(nameof(CanCopyOutsideImports));

    /// <summary>Append every git command to <see cref="LogFilePath"/> (off by default).</summary>
    [ObservableProperty] private bool _logFileEnabled;
    /// <summary>The Git log file; empty for <see cref="LogFileDefault"/>.</summary>
    [ObservableProperty] private string _logFilePath = "";
    public string LogFileDefault => GitLogFileWriter.DefaultPath;
    /// <summary>Asks for a file to log to (set by the window; null in tests): the chosen path, or null.</summary>
    public Func<string, Task<string?>>? PickLogFile { get; set; }

    [RelayCommand]
    private async Task BrowseLogFile()
    {
        if (PickLogFile is null) return;
        var current = string.IsNullOrWhiteSpace(LogFilePath) ? LogFileDefault : LogFilePath.Trim();
        if (await PickLogFile(current).ConfigureAwait(true) is { Length: > 0 } chosen) LogFilePath = chosen;
    }

    /// <summary>The setting values of <see cref="CommitMessageLanguageIndex"/>.</summary>
    internal static readonly string[] MessageLanguages = ["ui", "en", "ro"];

    public ObservableCollection<string> AllowedFolders { get; } = new();

    public string CheckedRemotesText => string.Format(Resources.Tr.Get("Pref_Git_CheckedRemotesFmt"), CheckedRemoteCount);
    partial void OnCheckedRemoteCountChanged(int value) => OnPropertyChanged(nameof(CheckedRemotesText));

    public GitPreferencesViewModel(IAppSettingsService settings, IGitPermission? permission = null,
        IExternalToolPathOverrides? overrides = null, IGitService? git = null, IGitRemoteMemory? remotes = null,
        IAskpassBridge? askpass = null, string? projectRoot = null)
    {
        _settings = settings;
        _askpass = askpass;
        _permission = permission;
        _overrides = overrides;
        _git = git;
        _remotes = remotes;
        var s = settings.Current;
        _fetchOnOpen = _fetchOnOpenAtOpen = s.GitFetchOnOpen;
        _checkPublicRemotes = s.GitCheckPublicRemotes;
        _periodicFetch = s.GitPeriodicFetch;
        _periodicFetchMinutes = Math.Clamp(s.GitPeriodicFetchMinutes, 1, 24 * 60);
        _largeFileMb = Math.Max(1, s.GitLargeFileMb);
        _commitMessageLanguageIndex = Math.Max(0, Array.IndexOf(MessageLanguages, s.GitMessageLanguage));
        _compileBeforeCommit = s.GitCompileBeforeCommit;
        _logFileEnabled = s.GitLogFileEnabled;
        _logFilePath = s.GitLogFilePath;
        _combineAdditions = s.GitCombineAdditions;
        _highlightRemovedLegs = s.HighlightRemovedLegs;
        _movedStationTolerance = (decimal)Math.Clamp(s.GitMovedStationTolerance, 0, 100);
        _projectRoot = string.IsNullOrEmpty(projectRoot) ? null : projectRoot;
        _loadedNeverPush = _neverPushCoordinates = ProjectGitRules.NeverPushCoordinatesPublicly(_projectRoot, s.ProjectConfigLocation);
        _loadedCommitRawImports = _commitRawImports = ProjectGitRules.CommitRawImports(_projectRoot, s.ProjectConfigLocation);
        _loadedCopyOutsideImports = _copyOutsideImports = ProjectGitRules.CopyOutsideImports(_projectRoot, s.ProjectConfigLocation);
        _sshKeyPath = SshKeys.DefaultKeyPath;
        _gitPath = overrides?.Overrides.TryGetValue(ExternalToolLocator.Git, out var p) == true ? p : "";
        if (permission is not null) foreach (var f in permission.GitAllowedFolders) AllowedFolders.Add(f);
        _checkedRemoteCount = remotes?.Checked.Count ?? 0;
        _identityNote = Resources.Tr.Get("Pref_Git_IdentityLoading");
    }

    /// <summary>Reads the global name and email (git must be found; no repository is entered).</summary>
    public async Task LoadIdentityAsync()
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.Settings);
        ReadSshKey();
        GitRunner? runner = null;
        try { runner = _git is null ? null : await _git.GetRunnerAsync().ConfigureAwait(true); }
        catch { /* treated as not found */ }
        if (runner is null)
        {
            IdentityNote = Resources.Tr.Get("Pref_Git_IdentityNoGit");
            await LoadCredentialsAsync().ConfigureAwait(true);
            return;
        }
        _loadedIdentity = await GitGlobalConfig.ReadIdentityAsync(runner).ConfigureAwait(true);
        UserName = _loadedIdentity.Name ?? "";
        UserEmail = _loadedIdentity.Email ?? "";
        IdentityLoaded = true;
        IdentityNote = Resources.Tr.Get("Pref_Git_IdentityHelp");
        await LoadCredentialsAsync().ConfigureAwait(true);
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

    private readonly bool _fetchOnOpenAtOpen;

    /// <summary>Writes the settings, the git path override and (when changed) the global identity.</summary>
    public void Apply()
    {
        _settings.Update(st => st with
        {
            // A performance profile can set this one: saved only when edited here, so a profile that
            // came into force while the window was open is neither undone nor written as the user's.
            GitFetchOnOpen = FetchOnOpen == _fetchOnOpenAtOpen ? st.GitFetchOnOpen : FetchOnOpen,
            GitCheckPublicRemotes = CheckPublicRemotes,
            GitPeriodicFetch = PeriodicFetch,
            GitPeriodicFetchMinutes = Math.Clamp(PeriodicFetchMinutes, 1, 24 * 60),
            GitLargeFileMb = Math.Max(1, LargeFileMb),
            GitMessageLanguage = MessageLanguages[Math.Clamp(CommitMessageLanguageIndex, 0, MessageLanguages.Length - 1)],
            GitCompileBeforeCommit = CompileBeforeCommit,
            GitLogFileEnabled = LogFileEnabled,
            GitLogFilePath = (LogFilePath ?? "").Trim(),
            GitCombineAdditions = CombineAdditions,
            HighlightRemovedLegs = HighlightRemovedLegs,
            GitMovedStationTolerance = (double)Math.Clamp(MovedStationTolerance, 0m, 100m),
        });
        if (CompareTools.Count > 0)
        {
            var (tool, command) = CompareChoice();
            _settings.Update(st => st with { GitCompareTool = tool, GitCompareCommand = command });
        }
        if (_projectRoot is not null && NeverPushCoordinates != _loadedNeverPush)
            ProjectGitRules.SetNeverPushCoordinatesPublicly(_projectRoot, _settings.Current.ProjectConfigLocation, NeverPushCoordinates);
        if (_projectRoot is not null && CommitRawImports != _loadedCommitRawImports)
            ProjectGitRules.SetCommitRawImports(_projectRoot, _settings.Current.ProjectConfigLocation, CommitRawImports);
        if (_projectRoot is not null && CopyOutsideImports != _loadedCopyOutsideImports)
            ProjectGitRules.SetCopyOutsideImports(_projectRoot, _settings.Current.ProjectConfigLocation, CopyOutsideImports);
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
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.Settings);
        if (_git is null || await _git.GetRunnerAsync().ConfigureAwait(false) is not { } runner) return;
        await GitGlobalConfig.WriteIdentityAsync(runner, identity).ConfigureAwait(false);
    }
}
