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
}
