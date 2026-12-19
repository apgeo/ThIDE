// Preferences marks the rows a performance profile or the project's own change controls, and what a
// marked row shows stays what is in force: editing it changes the project's value, "Use my setting"
// puts the user's own back, and the marks follow the UI language. Settings live in a temp folder;
// the project roots are invented paths that are never opened.

using System.Globalization;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.Services.Performance;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class PreferencesSourceBadgeTests
{
    private const string Root = "/invented/cave-project";
    private static readonly CultureInfo Ro = new("ro-RO");

    private static void English(Action body) => UiLanguageCollection.In(CultureInfo.InvariantCulture, () => UiThread.Run(body));

    /// <summary>A service with the user's own settings, then the invented project open.</summary>
    private static AppSettingsService Service(Func<AppSettings, AppSettings> user, string? projectProfile = null, bool large = false)
    {
        var svc = new AppSettingsService(TestProfile.NewPath("settings.json"));
        svc.Save(user(svc.Current));
        svc.SetActiveProject(Root, large);
        if (projectProfile is not null) svc.SetProjectProfile(projectProfile);
        return svc;
    }

    private sealed class FakeLanguage : ILanguageService
    {
        public CultureInfo CurrentCulture => Tr.Culture;
        public event EventHandler? LanguageChanged;
        public void SetLanguage(string cultureName) { }

        public void SwitchTo(CultureInfo culture)
        {
            Tr.Culture = culture;
            LocProxy.Instance.Invalidate();
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }

        public int Listeners => LanguageChanged?.GetInvocationList().Length ?? 0;
    }

    [Fact]
    public void Rows_on_the_users_own_settings_carry_no_mark() => English(() =>
    {
        var vm = new PreferencesViewModel(Service(s => s));
        Assert.All(vm.Sources.Values, b => Assert.False(b.IsVisible));
        Assert.Equal(SettingSource.User, vm.Sources[nameof(AppSettings.EnableTodoScan)].Source);
        Assert.False(vm.ShowSourceNoteVisualization);
        Assert.False(vm.ShowSourceNotePerformance);
    });

    [Fact]
    public void With_no_project_open_the_default_profile_is_not_in_force() => English(() =>
    {
        var svc = new AppSettingsService(TestProfile.NewPath("settings.json"));
        svc.Save(svc.Current with { DefaultPerformanceProfile = PerformanceProfile.LargeProject });
        Assert.True(svc.Current.EnableTodoScan);
        var vm = new PreferencesViewModel(svc);
        Assert.All(vm.Sources.Values, b => Assert.False(b.IsVisible));
    });

    [Fact]
    public void A_row_the_default_profile_sets_is_marked_with_it_and_the_users_own_value() => English(() =>
    {
        var vm = new PreferencesViewModel(Service(s => s with { DefaultPerformanceProfile = PerformanceProfile.LargeProject }));
        var todo = vm.Sources[nameof(AppSettings.EnableTodoScan)];

        Assert.False(vm.EnableTodoScan);                    // what is in force
        Assert.Equal(SettingSource.DefaultProfile, todo.Source);
        Assert.True(todo.IsVisible);
        Assert.Equal("Large project profile", todo.Text);
        Assert.Contains("the default for projects without a profile of their own", todo.ToolTip);
        Assert.Contains("Your setting: on.", todo.ToolTip);
        Assert.True(todo.CanUseMine);
        // Large project leaves the size limits alone.
        Assert.False(vm.Sources[nameof(AppSettings.MaxParseLines)].IsVisible);
        Assert.True(vm.ShowSourceNoteVisualization);
        Assert.True(vm.ShowSourceNoteEditor);
        Assert.False(vm.ShowSourceNotePerformance);
        Assert.StartsWith("The Large project profile is on for this project", vm.SourceNote);
    });

    [Fact]
    public void A_row_the_projects_own_profile_sets_is_marked_with_it() => English(() =>
    {
        var vm = new PreferencesViewModel(Service(s => s, PerformanceProfile.LowResources));
        var lines = vm.Sources[nameof(AppSettings.MaxParseLines)];

        Assert.Equal(10000, vm.MaxParseLines);
        Assert.Equal(SettingSource.ProjectProfile, lines.Source);
        Assert.Equal("Low resources profile", lines.Text);
        Assert.Contains("chosen for this project", lines.ToolTip);
        Assert.Contains("Your setting: 20000.", lines.ToolTip);
        Assert.True(vm.ShowSourceNotePerformance);
    });

    [Fact]
    public void A_row_the_project_changed_is_marked_as_a_project_setting() => English(() =>
    {
        var svc = Service(s => s with { EnableTodoScan = false }, PerformanceProfile.LargeProject);
        svc.Update(s => s with { EnableTodoScan = true });
        var vm = new PreferencesViewModel(svc);
        var todo = vm.Sources[nameof(AppSettings.EnableTodoScan)];

        Assert.True(vm.EnableTodoScan);
        Assert.Equal(SettingSource.Project, todo.Source);
        Assert.Equal("Project setting", todo.Text);
        Assert.Contains("Changed for this project only.", todo.ToolTip);
        Assert.Contains("The Large project profile's value: off.", todo.ToolTip);
        Assert.Contains("Your setting: off.", todo.ToolTip);
    });

    [Fact]
    public void The_git_fetch_row_is_marked_once_the_git_page_is_attached() => English(() =>
    {
        var svc = Service(s => s, PerformanceProfile.LowResources);
        var vm = new PreferencesViewModel(svc);
        vm.AttachGit(new GitPreferencesViewModel(svc));
        Assert.Equal(SettingSource.ProjectProfile, vm.Sources[nameof(AppSettings.GitFetchOnOpen)].Source);
        Assert.True(vm.ShowSourceNoteGit);
    });

    [Fact]
    public void Editing_a_marked_row_keeps_what_it_shows_in_force_and_the_users_own_setting() => English(() =>
    {
        var svc = Service(s => s with { EnableTodoScan = false }, PerformanceProfile.LowResources);
        var vm = new PreferencesViewModel(svc);

        vm.EnableTodoScan = true;
        vm.MaxParseLines = 15000;
        Assert.Equal(SettingSource.Project, vm.Sources[nameof(AppSettings.EnableTodoScan)].Source);   // shown before OK
        Assert.Equal(SettingSource.Project, vm.Sources[nameof(AppSettings.MaxParseLines)].Source);
        vm.Apply();

        Assert.True(svc.Current.EnableTodoScan);
        Assert.Equal(15000, svc.Current.MaxParseLines);
        Assert.False(svc.User.EnableTodoScan);
        Assert.Equal(AppSettings.Default.MaxParseLines, svc.User.MaxParseLines);
        Assert.False(svc.Current.AutoRecalcLeads);           // the rest of the profile still applies

        var again = new PreferencesViewModel(svc);
        Assert.True(again.EnableTodoScan);
        Assert.Equal(15000, again.MaxParseLines);
        Assert.Equal(SettingSource.Project, again.Sources[nameof(AppSettings.MaxParseLines)].Source);
    });

    [Fact]
    public void Editing_an_unmarked_row_changes_the_users_own_setting() => English(() =>
    {
        var svc = Service(s => s, PerformanceProfile.LargeProject);
        var vm = new PreferencesViewModel(svc);
        vm.MaxParseLines = 30000;
        Assert.False(vm.Sources[nameof(AppSettings.MaxParseLines)].IsVisible);
        vm.Apply();
        Assert.Equal(30000, svc.User.MaxParseLines);
        Assert.Equal(30000, svc.Current.MaxParseLines);
    });

    [Fact]
    public void Use_my_setting_puts_the_users_own_value_in_force_for_the_project() => English(() =>
    {
        var svc = Service(s => s with { EnableTodoScan = true }, PerformanceProfile.LargeProject);
        var vm = new PreferencesViewModel(svc);
        var todo = vm.Sources[nameof(AppSettings.EnableTodoScan)];
        Assert.True(todo.CanUseMine);

        todo.UseMineCommand.Execute(null);

        Assert.True(vm.EnableTodoScan);
        Assert.False(todo.CanUseMine);
        Assert.Equal(SettingSource.Project, todo.Source);    // the profile would still turn it off
        vm.Apply();
        Assert.True(svc.Current.EnableTodoScan);
        Assert.Equal("True", svc.User.ProjectPerformance[Root].Overrides[nameof(AppSettings.EnableTodoScan)]);
    });

    [Fact]
    public void Setting_a_row_back_to_what_the_profile_gives_drops_the_projects_own_change() => English(() =>
    {
        var svc = Service(s => s with { EnableTodoScan = false }, PerformanceProfile.LargeProject);
        svc.Update(s => s with { EnableTodoScan = true });
        var vm = new PreferencesViewModel(svc);
        var todo = vm.Sources[nameof(AppSettings.EnableTodoScan)];

        todo.UseMineCommand.Execute(null);                   // the user's own value is the profile's: off

        Assert.False(vm.EnableTodoScan);
        Assert.Equal(SettingSource.ProjectProfile, todo.Source);
        vm.Apply();
        var own = svc.User.ProjectPerformance[Root];
        Assert.Equal(PerformanceProfile.LargeProject, own.Profile);
        Assert.Empty(own.Overrides);
        Assert.False(svc.Current.EnableTodoScan);
    });

    [Fact]
    public void Undoing_the_last_change_of_a_project_on_the_default_profile_leaves_it_on_the_default() => English(() =>
    {
        var svc = Service(s => s with { DefaultPerformanceProfile = PerformanceProfile.LargeProject });
        var vm = new PreferencesViewModel(svc);
        vm.EnableTodoScan = true;
        vm.Apply();
        Assert.True(svc.Current.EnableTodoScan);
        Assert.True(svc.User.ProjectPerformance.ContainsKey(Root));

        var again = new PreferencesViewModel(svc);
        Assert.Equal(SettingSource.Project, again.Sources[nameof(AppSettings.EnableTodoScan)].Source);
        again.EnableTodoScan = false;
        Assert.Equal(SettingSource.DefaultProfile, again.Sources[nameof(AppSettings.EnableTodoScan)].Source);
        again.Apply();
        Assert.False(svc.User.ProjectPerformance.ContainsKey(Root));
        Assert.False(svc.Current.EnableTodoScan);
    });

    [Fact]
    public void The_marks_and_the_page_note_follow_a_language_switch() => English(() =>
    {
        var language = new FakeLanguage();
        var vm = new PreferencesViewModel(Service(s => s, PerformanceProfile.LargeProject), language: language);
        var todo = vm.Sources[nameof(AppSettings.EnableTodoScan)];
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.Equal("Large project profile", todo.Text);

        language.SwitchTo(Ro);

        Assert.Equal("Profilul Proiect mare", todo.Text);
        Assert.Contains("Setarea dvs.: pornit.", todo.ToolTip);
        Assert.StartsWith("Profilul Proiect mare este activ pentru acest proiect", vm.SourceNote);
        Assert.Contains(nameof(PreferencesViewModel.SourceNote), raised);

        vm.Detach();
        Assert.Equal(0, language.Listeners);
    });
}
