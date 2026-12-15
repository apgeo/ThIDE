// Preferences ▸ Git: settings, the git path override and the folders where git may run.

using Therion.Build;
using Therion.Processing.Abstractions;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class GitPreferencesViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-gitprefs-" + Guid.NewGuid().ToString("N"));

    public GitPreferencesViewModelTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Settings(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    private sealed class FakeOverrides : IExternalToolPathOverrides
    {
        public Dictionary<string, string> Map = [];
        public IReadOnlyDictionary<string, string> Overrides => Map;
        public void Set(string toolId, string? path) { if (string.IsNullOrEmpty(path)) Map.Remove(toolId); else Map[toolId] = path; }
#pragma warning disable CS0067
        public event EventHandler? OverridesChanged;
#pragma warning restore CS0067
    }

    [Fact]
    public void Apply_saves_the_settings_and_the_git_path()
    {
        var settings = new Settings(AppSettings.Default);
        var overrides = new FakeOverrides();
        var vm = new GitPreferencesViewModel(settings, overrides: overrides);
        Assert.True(vm.FetchOnOpen);
        Assert.True(vm.CheckPublicRemotes);

        vm.FetchOnOpen = false;
        vm.CheckPublicRemotes = false;
        vm.GitPath = " /opt/git/bin/git ";
        vm.Apply();

        Assert.False(settings.Current.GitFetchOnOpen);
        Assert.False(settings.Current.GitCheckPublicRemotes);
        Assert.Equal("/opt/git/bin/git", overrides.Map[ExternalToolLocator.Git]);
    }

    [Fact]
    public void Removing_a_folder_withdraws_the_git_permission_there()
    {
        var trust = new WorkspaceTrustService(Path.Combine(_dir, "trust.json"));
        var folder = Path.Combine(_dir, "cave");
        trust.AllowGit(folder);
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default), trust);

        Assert.Equal([Path.GetFullPath(folder)], vm.AllowedFolders);
        vm.RemoveFolderCommand.Execute(vm.AllowedFolders[0]);

        Assert.Empty(vm.AllowedFolders);
        Assert.False(trust.IsGitAllowed(folder));
    }

    [Fact]
    public void Forgetting_the_checked_remotes_means_each_is_checked_again()
    {
        var memory = new GitRemoteMemory(Path.Combine(_dir, "remotes.json"));
        memory.RememberChecked("https://example.invalid/a.git");
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default), remotes: memory);
        Assert.Equal(1, vm.CheckedRemoteCount);

        vm.ForgetRemotesCommand.Execute(null);

        Assert.Equal(0, vm.CheckedRemoteCount);
        Assert.False(memory.WasChecked("https://example.invalid/a.git"));
    }

    [Fact]
    public async Task Without_git_the_identity_cannot_be_edited()
    {
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default));
        await vm.LoadIdentityAsync();
        Assert.False(vm.IdentityLoaded);
        Assert.Equal(ThIDE.Resources.Tr.Get("Pref_Git_IdentityNoGit"), vm.IdentityNote);
    }

    [Fact]
    public void Periodic_fetch_and_the_large_file_size_are_saved_within_bounds()
    {
        var settings = new Settings(AppSettings.Default);
        var vm = new GitPreferencesViewModel(settings);
        Assert.False(vm.PeriodicFetch);
        Assert.Equal(10, vm.PeriodicFetchMinutes);
        Assert.Equal(50, vm.LargeFileMb);

        vm.PeriodicFetch = true;
        vm.PeriodicFetchMinutes = 0;
        vm.LargeFileMb = 20;
        vm.Apply();

        Assert.True(settings.Current.GitPeriodicFetch);
        Assert.Equal(1, settings.Current.GitPeriodicFetchMinutes);
        Assert.Equal(20, settings.Current.GitLargeFileMb);
    }

    [Fact]
    public void The_forgejo_key_page_is_built_from_a_server_address()
    {
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default)) { SshForgejoServer = "git.example.org" };
        Assert.Equal("https://git.example.org/user/settings/keys", vm.ForgejoKeyPage());
        vm.SshForgejoServer = "http://127.0.0.1:3300/";
        Assert.Equal("http://127.0.0.1:3300/user/settings/keys", vm.ForgejoKeyPage());
        vm.SshForgejoServer = "not a server";
        Assert.Null(vm.ForgejoKeyPage());
    }

    [Fact]
    public async Task An_ssh_key_without_a_passphrase_is_made_only_when_confirmed_and_never_over_a_file()
    {
        if (Therion.Vcs.SshKeys.FindTool("ssh-keygen") is null) return;   // no OpenSSH here
        var key = Path.Combine(_dir, "ssh", "id_test");
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default)) { SshKeyPath = key };
        var asked = 0;
        vm.ConfirmNoPassphrase = _ => { asked++; return Task.FromResult(asked > 1); };

        await vm.CreateSshKeyCommand.ExecuteAsync(null);   // declined
        Assert.False(File.Exists(key));

        await vm.CreateSshKeyCommand.ExecuteAsync(null);
        Assert.True(File.Exists(key));
        Assert.True(vm.HasSshPublicKey);
        Assert.StartsWith("ssh-ed25519 ", vm.SshPublicKey);
        Assert.Equal(Resources.Tr.Get("Pref_Ssh_Created"), vm.SshKeyNote);

        var before = File.ReadAllText(key);
        await vm.CreateSshKeyCommand.ExecuteAsync(null);
        Assert.Equal(Resources.Tr.Get("Pref_Ssh_Exists"), vm.SshKeyNote);
        Assert.Equal(before, File.ReadAllText(key));
    }

    [Fact]
    public async Task Different_passphrases_make_no_key_and_a_bad_host_is_not_tried()
    {
        var key = Path.Combine(_dir, "ssh", "id_test");
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default))
        {
            SshKeyPath = key, SshPassphrase = "invented-one", SshPassphraseAgain = "invented-two",
            FindTool = (_, _) => throw new InvalidOperationException("not to be looked for"),
        };
        await vm.CreateSshKeyCommand.ExecuteAsync(null);
        Assert.Equal(Resources.Tr.Get("Pref_Ssh_PassphraseMismatch"), vm.SshKeyNote);
        Assert.False(File.Exists(key));

        vm.SshTestHost = "-oProxyCommand=x";
        await vm.TestSshCommand.ExecuteAsync(null);
        Assert.Equal(Resources.Tr.Get("Pref_Ssh_BadHost"), vm.SshTestResult);
    }
}

