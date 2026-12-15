// The one-time hint in the built-in compare window, and Preferences opening at the compare program.

using Therion.Vcs;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class CompareProgramHintTests
{
    private sealed class Settings(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    private sealed class Compare(params CompareToolOption[] options) : IExternalCompareService
    {
        public int Asked;
        public Task<IReadOnlyList<CompareToolOption>> OptionsAsync(CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult<IReadOnlyList<CompareToolOption>>(options);
        }
        public Task<string?> OpenAsync(string title, string leftTitle, string leftText, string rightTitle, string rightText,
            ExternalCompareSource? source, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }

    private static readonly CompareToolOption Custom = new(ExternalCompare.CustomId, "Custom command", null);

    [Fact]
    public async Task The_first_comparison_names_the_installed_programs_once()
    {
        var settings = new Settings(AppSettings.Default);
        var compare = new Compare(new CompareToolOption("meld", "Meld", "/usr/bin/meld"), new("kdiff3", "KDiff3", "/usr/bin/kdiff3"),
            new(ExternalCompare.GitDifftoolId, "git difftool (vimdiff)", null), Custom);

        var first = await CompareProgramHint.TakeAsync(settings, compare);
        var second = await CompareProgramHint.TakeAsync(settings, compare);

        Assert.NotNull(first);
        Assert.Contains("Meld, KDiff3, git difftool (vimdiff)", first);
        Assert.DoesNotContain("Custom command", first);
        Assert.Null(second);
        Assert.True(settings.Current.GitCompareHintShown);
    }

    [Fact]
    public async Task With_no_other_program_nothing_is_shown_and_the_hint_waits()
    {
        var settings = new Settings(AppSettings.Default);

        Assert.Null(await CompareProgramHint.TakeAsync(settings, new Compare(Custom)));
        Assert.False(settings.Current.GitCompareHintShown);
        Assert.NotNull(await CompareProgramHint.TakeAsync(settings, new Compare(new CompareToolOption("meld", "Meld", "/usr/bin/meld"), Custom)));
    }

    [Fact]
    public async Task Someone_who_already_chose_a_program_is_not_told()
    {
        var settings = new Settings(AppSettings.Default with { GitCompareTool = "meld" });
        var compare = new Compare(new CompareToolOption("meld", "Meld", "/usr/bin/meld"));

        Assert.Null(await CompareProgramHint.TakeAsync(settings, compare));
        Assert.True(settings.Current.GitCompareHintShown);
        Assert.Equal(0, compare.Asked);
    }

    [Fact]
    public void Preferences_open_at_the_compare_program()
    {
        var vm = new PreferencesViewModel(new Settings(AppSettings.Default));

        vm.SelectSectionById(CompareProgramHint.PreferencesTarget);

        Assert.True(vm.IsGit);
        Assert.Equal("Preferences.Git.CompareTool", vm.FocusTarget);

        vm.SelectSectionById("keyboard");
        Assert.Null(vm.FocusTarget);
    }
}
