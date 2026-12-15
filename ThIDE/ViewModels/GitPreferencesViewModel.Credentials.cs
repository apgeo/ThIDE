// Settings ▸ Git ▸ Sign-in and the compare program.
//
// Sign-in: which credential helpers git uses and where each keeps sign-ins ("?" explains it all,
// with how to remove one and where SSH keys are); when none is set, set up the safe one this computer
// has, for every project or this project only (the user's choice, written to git's configuration);
// forget the sign-in for a server (git credential reject). ThIDE itself stores no password or token.
//
// Compare program: a tool found on this computer, git's configured diff tool, or a command line with
// {left} and {right}, for "Open in external compare".

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class GitPreferencesViewModel
{
    private CredentialSetup? _credentials;
    private IExternalCompareService? _compare;

    /// <summary>The helpers git uses, one line each, or that none is set.</summary>
    [ObservableProperty] private string _credentialSummary = "";
    /// <summary>The safe helper to set up ("libsecret: the desktop's Secret Service…"); empty when one is set or none fits.</summary>
    [ObservableProperty] private string _credentialSuggestion = "";
    [ObservableProperty] private bool _canSetUpHelper;
    /// <summary>0: for every project (global configuration); 1: this project only.</summary>
    [ObservableProperty] private int _helperScopeIndex;
    [ObservableProperty] private string _credentialNote = "";
    /// <summary>The server whose remembered sign-in to forget (the open project's remote by default).</summary>
    [ObservableProperty] private string _forgetServer = "";
    [ObservableProperty] private bool _plainTextWarning;

    /// <summary>The "?" text: where sign-ins are kept, how to remove them, SSH keys.</summary>
    public string CredentialHelp => CredentialTexts.Help(_credentials);

    public ObservableCollection<CompareToolOption> CompareTools { get; } = new();
    [ObservableProperty] private int _compareToolIndex;
    [ObservableProperty] private string _compareCommand = "";
    [ObservableProperty] private bool _isCustomCompare;
    [ObservableProperty] private string _compareNote = "";
    private string _loadedCompareTool = "";

    /// <summary>The compare program choices (set before <see cref="LoadCredentialsAsync"/>; null in tests without one).</summary>
    public IExternalCompareService? CompareService
    {
        get => _compare;
        set => _compare = value;
    }

    partial void OnCompareToolIndexChanged(int value)
    {
        IsCustomCompare = value >= 0 && value < CompareTools.Count && CompareTools[value].Id == ExternalCompare.CustomId;
        CompareNote = value >= 0 && value < CompareTools.Count && CompareTools[value].Path is { } p ? p : "";
        CheckCompareCommand();
    }

    partial void OnCompareCommandChanged(string value) => CheckCompareCommand();

    private void CheckCompareCommand()
    {
        if (!IsCustomCompare) return;
        CompareNote = CompareCommand.Trim().Length == 0 || ExternalCompare.CheckCustom(CompareCommand) is null
            ? Tr.Get("Pref_Git_Compare_CustomHelp") : Tr.Get("Git_Compare_CustomInvalid");
    }

    /// <summary>Reads the credential helpers and the compare programs (after the window opened).</summary>
    public async Task LoadCredentialsAsync()
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.Settings);
        var runner = _git is null ? null : await _git.GetRunnerAsync().ConfigureAwait(true);
        var repo = _git?.Current is { State: GitRepoState.Ready, Repository: { } r } ? r : null;
        if (runner is not null)
        {
            try
            {
                _credentials = await GitCredentialHelpers.ReadAsync(runner, repo).ConfigureAwait(true);
                if (repo is not null && ForgetServer.Length == 0)
                {
                    var ops = new GitOperations(runner, repo);
                    var remotes = await ops.RemotesAsync(default).ConfigureAwait(true);
                    var name = remotes.Contains("origin") ? "origin" : remotes.FirstOrDefault();
                    if (name is not null && await ops.RemoteUrlAsync(name, default).ConfigureAwait(true) is { } url
                        && GitUrl.Classify(url) == GitUrlKind.Http)
                        ForgetServer = GitRedaction.Redact(url).Replace(":" + GitRedaction.Mask, "", StringComparison.Ordinal);
                }
            }
            catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException) { _credentials = null; }
        }
        ShowCredentials();
        await LoadCompareToolsAsync().ConfigureAwait(true);
    }

    private void ShowCredentials()
    {
        var helpers = _credentials is null ? [] : GitCredentialHelpers.Effective(_credentials.Configured, null);
        CredentialSummary = _credentials is null ? Tr.Get("Pref_Git_Cred_NoGit") : CredentialTexts.Summary(_credentials.Configured.Where(h => h.Value.Trim().Length > 0).ToList());
        PlainTextWarning = _credentials?.Configured.Any(h => h.Storage == CredentialStorage.PlainTextFile) == true;
        CanSetUpHelper = _credentials is { Suggested: not null } && helpers.Count == 0;
        CredentialSuggestion = CanSetUpHelper
            ? string.Format(Tr.Get("Git_Cred_HelperLineFmt"), GitCredentialHelpers.NameOf(_credentials!.Suggested!), CredentialTexts.Storage(_credentials.Suggested!))
            : "";
        OnPropertyChanged(nameof(CredentialHelp));
    }

    private async Task LoadCompareToolsAsync()
    {
        _loadedCompareTool = _settings.Current.GitCompareTool ?? "";
        CompareCommand = _settings.Current.GitCompareCommand ?? "";
        CompareTools.Clear();
        if (_compare is not null)
            foreach (var o in await _compare.OptionsAsync().ConfigureAwait(true)) CompareTools.Add(o);
        else
            CompareTools.Add(new CompareToolOption("", Tr.Get("Pref_Git_Compare_Auto"), null));
        var index = CompareTools.ToList().FindIndex(o => o.Id == _loadedCompareTool);
        if (index < 0 && _loadedCompareTool.Length > 0)
        {
            // The chosen tool is not found now (uninstalled): keep the choice, and say so.
            CompareTools.Add(new CompareToolOption(_loadedCompareTool, string.Format(Tr.Get("Pref_Git_Compare_MissingFmt"), _loadedCompareTool), null));
            index = CompareTools.Count - 1;
        }
        CompareToolIndex = Math.Max(0, index);
        OnCompareToolIndexChanged(CompareToolIndex);
    }

    /// <summary>The compare settings as they would be saved.</summary>
    internal (string Tool, string Command) CompareChoice() =>
        (CompareToolIndex >= 0 && CompareToolIndex < CompareTools.Count ? CompareTools[CompareToolIndex].Id : _loadedCompareTool, CompareCommand.Trim());

    /// <summary>Sets up the suggested credential helper where the user chose (asked: it changes git's configuration).</summary>
    [RelayCommand]
    private async Task SetUpHelper()
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.Settings);
        if (_credentials?.Suggested is not { } helper || _git is null || await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return;
        var repo = _git.Current is { State: GitRepoState.Ready, Repository: { } r } ? r : null;
        var global = HelperScopeIndex == 0 || repo is null;
        var result = await GitCredentialHelpers.ConfigureAsync(runner, global ? null : repo, new CredentialHelperChoice(helper, global)).ConfigureAwait(true);
        CredentialNote = result.Succeeded
            ? string.Format(Tr.Get(global ? "Pref_Git_Cred_SetGlobalFmt" : "Pref_Git_Cred_SetProjectFmt"), GitCredentialHelpers.NameOf(helper))
            : string.Format(Tr.Get("Git_FailedFmt"), result.Message);
        _credentials = await GitCredentialHelpers.ReadAsync(runner, repo).ConfigureAwait(true);
        ShowCredentials();
    }

    /// <summary>Asks every credential helper to forget the sign-in for <see cref="ForgetServer"/>.</summary>
    [RelayCommand]
    private async Task ForgetSignIn()
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.Settings);
        var url = ForgetServer.Trim();
        if (!url.Contains("://", StringComparison.Ordinal) || _git is null || await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner)
        {
            CredentialNote = Tr.Get("Pref_Git_Cred_ForgetBadUrl");
            return;
        }
        var repo = _git.Current is { State: GitRepoState.Ready, Repository: { } r } ? r : null;
        try
        {
            var result = await GitCredentialHelpers.ForgetAsync(runner, repo, url).ConfigureAwait(true);
            CredentialNote = result.Succeeded
                ? string.Format(Tr.Get("Pref_Git_Cred_ForgottenFmt"), GitRedaction.Redact(url))
                : string.Format(Tr.Get("Git_FailedFmt"), result.Message);
        }
        catch (ArgumentException) { CredentialNote = Tr.Get("Pref_Git_Cred_ForgetBadUrl"); }
    }
}
