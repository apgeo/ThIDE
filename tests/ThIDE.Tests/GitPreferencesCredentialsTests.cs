// Settings ▸ Git ▸ Sign-in and the compare program: the helpers git uses are read (none in a fresh
// configuration, so git forgets a sign-in when the command ends), the suggested safe helper is set up
// only when asked and only in git's configuration, a server's sign-in can be forgotten, and the compare
// program choice is saved. Real git with a throw-away global configuration.

using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class GitPreferencesCredentialsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-gitcred-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;

    public GitPreferencesCredentialsTests()
    {
        Directory.CreateDirectory(_dir);
        _globalConfig = Path.Combine(_dir, "gitconfig");
        File.WriteAllText(_globalConfig, "[user]\n\tname = Test Caver\n\temail = caver@example.invalid\n");
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Settings(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    private sealed class Git(GitRunner runner) : IGitService
    {
        public GitSnapshot Current => GitSnapshot.Nothing;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void RequestRefresh(bool refreshIndex = false) { }
        public Task<GitSnapshot> RefreshAsync(bool refreshIndex = false) => Task.FromResult(Current);
        public Task AllowGitHereAsync() => Task.CompletedTask;
        public Task<HeadVersion> ReadHeadVersionAsync(string fullPath, CancellationToken ct = default) => Task.FromResult(new HeadVersion(false, ""));
        public Task<GitRunner?> GetRunnerAsync() => Task.FromResult<GitRunner?>(runner);
    }

    private sealed class Compare : IExternalCompareService
    {
        public Task<IReadOnlyList<CompareToolOption>> OptionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompareToolOption>>(
            [
                new("", "auto", null),
                new("meld", "Meld", "/usr/bin/meld"),
                new(ExternalCompare.CustomId, "custom", null),
            ]);
        public Task<string?> OpenAsync(string title, string leftTitle, string leftText, string rightTitle, string rightText,
            ExternalCompareSource? source, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }

    private GitPreferencesViewModel Vm(Settings settings)
    {
        var runner = new GitRunner(GitBin.Executable!, _ => true)
        {
            ExtraEnvironment = new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = _globalConfig, ["GIT_CONFIG_NOSYSTEM"] = "1" },
        };
        return new GitPreferencesViewModel(settings, git: new Git(runner)) { CompareService = new Compare() };
    }

    [GitFactHere]
    public async Task A_fresh_configuration_has_no_helper_and_one_is_set_up_only_when_asked()
    {
        var vm = Vm(new Settings(AppSettings.Default));
        await vm.LoadCredentialsAsync();

        Assert.Equal(Tr.Get("Git_Cred_None"), vm.CredentialSummary);
        Assert.Contains(Tr.Get("Git_Cred_Help_Intro"), vm.CredentialHelp);
        Assert.Contains(".ssh", vm.CredentialHelp);
        Assert.DoesNotContain("helper", File.ReadAllText(_globalConfig));
        Assert.True(vm.CanSetUpHelper);

        vm.HelperScopeIndex = 0;
        await vm.SetUpHelperCommand.ExecuteAsync(null);

        var config = File.ReadAllText(_globalConfig);
        Assert.Contains("helper", config);
        Assert.DoesNotContain("store", config);   // never the plain-text helper
        Assert.False(vm.CanSetUpHelper);
        Assert.NotEqual(Tr.Get("Git_Cred_None"), vm.CredentialSummary);
    }

    [GitFactHere]
    public async Task A_plain_text_helper_is_warned_about()
    {
        File.AppendAllText(_globalConfig, "[credential]\n\thelper = store\n");
        var vm = Vm(new Settings(AppSettings.Default));
        await vm.LoadCredentialsAsync();
        Assert.True(vm.PlainTextWarning);
        Assert.False(vm.CanSetUpHelper);
    }

    [GitFactHere]
    public async Task Forget_needs_a_server_address()
    {
        var vm = Vm(new Settings(AppSettings.Default));
        await vm.LoadCredentialsAsync();
        vm.ForgetServer = "not an address";
        await vm.ForgetSignInCommand.ExecuteAsync(null);
        Assert.Equal(Tr.Get("Pref_Git_Cred_ForgetBadUrl"), vm.CredentialNote);

        vm.ForgetServer = "https://git.example.invalid/caver/cave.git";
        await vm.ForgetSignInCommand.ExecuteAsync(null);
        Assert.Contains("git.example.invalid", vm.CredentialNote);
    }

    [GitFactHere]
    public async Task The_compare_program_choice_is_saved()
    {
        var settings = new Settings(AppSettings.Default with { GitCompareTool = "meld" });
        var vm = Vm(settings);
        await vm.LoadCredentialsAsync();
        Assert.Equal("meld", vm.CompareTools[vm.CompareToolIndex].Id);
        Assert.Equal("/usr/bin/meld", vm.CompareNote);

        vm.CompareToolIndex = 2;
        Assert.True(vm.IsCustomCompare);
        vm.CompareCommand = "kdiff3 {left}";
        Assert.Equal(Tr.Get("Git_Compare_CustomInvalid"), vm.CompareNote);
        vm.CompareCommand = " kdiff3 {left} {right} ";
        vm.Apply();

        Assert.Equal(ExternalCompare.CustomId, settings.Current.GitCompareTool);
        Assert.Equal("kdiff3 {left} {right}", settings.Current.GitCompareCommand);
    }

    [GitFactHere]
    public async Task A_chosen_program_that_is_gone_stays_chosen_and_says_so()
    {
        var settings = new Settings(AppSettings.Default with { GitCompareTool = "winmerge" });
        var vm = Vm(settings);
        await vm.LoadCredentialsAsync();
        Assert.Equal("winmerge", vm.CompareTools[vm.CompareToolIndex].Id);
        vm.Apply();
        Assert.Equal("winmerge", settings.Current.GitCompareTool);
    }

    [Fact]
    public void The_memory_helper_says_how_long_in_minutes_or_hours()
    {
        Assert.Equal(string.Format(Tr.Get("Git_Cred_Store_CacheFmt"), 15), CredentialTexts.CacheText(TimeSpan.FromMinutes(15)));
        Assert.Equal(string.Format(Tr.Get("Git_Cred_Store_CacheHoursFmt"), 48),
            CredentialTexts.Storage(GitCredentialHelpers.CacheTwoDays));
    }
}
