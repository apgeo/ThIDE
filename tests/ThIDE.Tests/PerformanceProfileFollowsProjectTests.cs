// The performance profile follows the open project: from the moment its root is set, through
// Preferences saved while another project came into force, the View menu and the Diagnostics panel,
// the advisor's suggestions (once per project, muted, judged against that project's own figures), and
// settings.json, which holds the user's own values only. Settings live in temp folders; project roots
// are invented paths that are never opened.

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using ThIDE.Services;
using ThIDE.Services.Performance;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class PerformanceProfileFollowsProjectTests
{
    private const string RootA = "/invented/cave-a";
    private const string RootB = "/invented/cave-b";
    private static readonly ProjectSize Small = new(20, 300, 280, 0);
    private static readonly ProjectSize Large = new(1500, 90000, 85000, 10);

    private static void English(Action body) => UiLanguageCollection.In(CultureInfo.InvariantCulture, () => UiThread.Run(body));

    private static AppSettingsService NewService(Func<AppSettings, AppSettings>? user = null)
    {
        var svc = new AppSettingsService(TestProfile.NewPath("settings.json"));
        if (user is not null) svc.Save(user(svc.Current));
        return svc;
    }

    /// <summary>Gives <paramref name="root"/> its own profile, then leaves no project open.</summary>
    private static void ChooseProfile(AppSettingsService svc, string root, string profile)
    {
        svc.SetActiveProject(root, isLarge: false);
        svc.SetProjectProfile(profile);
        svc.SetActiveProject(null, isLarge: false);
    }

    private static readonly string[] LargeKeys =
    {
        nameof(AppSettings.ValidateOnType), nameof(AppSettings.AutoRecalcLeads), nameof(AppSettings.EnableProjectAnalytics),
        nameof(AppSettings.EnableObjectBrowserEntities), nameof(AppSettings.EnableTodoScan), nameof(AppSettings.EnableMediaScan),
        nameof(AppSettings.EnableModel3DAutoPreview),
    };

    private static AppSettings AllOn(AppSettings s) => s with
    {
        ValidateOnType = true, AutoRecalcLeads = true, EnableProjectAnalytics = true, EnableObjectBrowserEntities = true,
        EnableTodoScan = true, EnableMediaScan = true, EnableModel3DAutoPreview = true,
    };

    private static object Get(AppSettings s, string key) => PerformanceProfiles.Knobs.First(k => k.Key == key).Get(s);

    // ---- Preferences saved after the profile in force changed --------------------------------

    [Fact]
    public void Preferences_ok_after_another_project_came_into_force_writes_no_profile_value_into_the_users_settings() => English(() =>
    {
        var svc = NewService(AllOn);
        ChooseProfile(svc, RootA, PerformanceProfile.LargeProject);
        svc.SetActiveProject(RootA, isLarge: false);
        var vm = new PreferencesViewModel(svc);
        Assert.False(vm.EnableTodoScan);                 // the dialog shows A's profile

        svc.SetActiveProject(RootB, isLarge: false);     // B finished loading while the dialog was open
        vm.EditorFontSize = 17;
        vm.Apply();

        foreach (var key in LargeKeys)
        {
            Assert.Equal(true, Get(svc.User, key));
            Assert.Equal(true, Get(svc.Current, key));
        }
        Assert.Equal(17, svc.User.EditorFontSize);
        Assert.Null(ProjectRoots.ChoiceFor(svc.User, RootB));
        Assert.Empty(ProjectRoots.ChoiceFor(svc.User, RootA)!.Overrides);
    });

    [Fact]
    public void Preferences_ok_after_a_profile_came_into_force_turns_no_user_value_into_a_project_change() => English(() =>
    {
        var svc = NewService(s => AllOn(s) with { DefaultPerformanceProfile = PerformanceProfile.Auto });
        svc.SetActiveProject(RootB, isLarge: false);
        var vm = new PreferencesViewModel(svc);
        Assert.True(vm.EnableTodoScan);

        svc.SetActiveProject(RootB, isLarge: true);      // the load ended: B is large, Auto brings Large project
        vm.EditorFontSize = 17;
        vm.Apply();

        Assert.Null(ProjectRoots.ChoiceFor(svc.User, RootB));   // no "own changes" undoing the profile
        Assert.Equal(PerformanceProfile.LargeProject, svc.ActiveProfile);
        Assert.False(svc.Current.EnableTodoScan);
        foreach (var key in LargeKeys) Assert.Equal(true, Get(svc.User, key));
    });

    [Fact]
    public void A_row_edited_in_preferences_is_saved_even_when_the_profile_changed_meanwhile() => English(() =>
    {
        var svc = NewService(AllOn);
        ChooseProfile(svc, RootA, PerformanceProfile.LargeProject);
        svc.SetActiveProject(RootB, isLarge: false);
        var vm = new PreferencesViewModel(svc);
        vm.MaxParseLines = 1234;
        vm.EnableMediaScan = false;

        svc.SetActiveProject(RootA, isLarge: false);
        vm.Apply();

        Assert.Equal(1234, svc.User.MaxParseLines);      // Large project leaves this one to the user
        Assert.Equal(1234, svc.Current.MaxParseLines);
        Assert.False(svc.Current.EnableMediaScan);       // what the row showed is what is in force
        Assert.True(svc.User.EnableTodoScan);
    });

    [Fact]
    public void The_git_page_saves_fetch_on_open_only_when_it_was_edited() => English(() =>
    {
        var svc = NewService();
        ChooseProfile(svc, RootA, PerformanceProfile.LowResources);
        svc.SetActiveProject(RootA, isLarge: false);
        var git = new GitPreferencesViewModel(svc);
        Assert.False(git.FetchOnOpen);

        svc.SetActiveProject(RootB, isLarge: false);
        git.Apply();

        Assert.True(svc.User.GitFetchOnOpen);
        Assert.True(svc.Current.GitFetchOnOpen);
    });

    // ---- View menu and Diagnostics panel follow the value in force ------------------------------

    [Fact]
    public void Minimap_indent_guides_and_whole_project_diagnostics_follow_the_profile() => English(() =>
    {
        var svc = NewService(s => s with { EditorShowMinimap = true, EditorShowIndentGuides = true, DiagnosticsWorkspaceScope = true });
        var vm = MainWindowViewModelHost.Create(new ScriptedDocumentService(), settings: svc);
        Assert.True(vm.ShowMinimap);
        Assert.True(vm.Diagnostics.ShowProjectScope);

        svc.SetActiveProject(RootA, isLarge: false);
        svc.SetProjectProfile(PerformanceProfile.LowResources);

        Assert.False(vm.ShowMinimap);
        Assert.False(vm.ShowIndentGuides);
        Assert.False(vm.Diagnostics.ShowProjectScope);
        Assert.True(svc.User.EditorShowMinimap);         // following the profile writes nothing
        Assert.Empty(ProjectRoots.ChoiceFor(svc.User, RootA)!.Overrides);

        vm.ShowMinimap = true;                           // one click turns it on, for this project
        Assert.True(svc.Current.EditorShowMinimap);
        Assert.Equal("True", ProjectRoots.ChoiceFor(svc.User, RootA)!.Overrides[nameof(AppSettings.EditorShowMinimap)]);

        svc.SetActiveProject(null, isLarge: false);
        Assert.True(vm.ShowIndentGuides);
        Assert.True(vm.Diagnostics.ShowProjectScope);
    });

    // ---- project keys ------------------------------------------------------------------------

    [Fact]
    public void A_project_keeps_its_profile_under_another_spelling_of_its_root()
    {
        var svc = NewService();
        svc.SetActiveProject(RootA + "/", isLarge: false);
        Assert.Equal(RootA, svc.ActiveProjectRoot);
        svc.SetProjectProfile(PerformanceProfile.LargeProject);
        Assert.Equal(new[] { RootA }, svc.User.ProjectPerformance.Keys);

        svc.SetActiveProject(null, isLarge: false);
        svc.SetActiveProject(RootA, isLarge: false);
        Assert.Equal(PerformanceProfile.LargeProject, svc.ActiveProfile);
        if (!OperatingSystem.IsLinux())
        {
            svc.SetActiveProject(null, isLarge: false);
            svc.SetActiveProject(RootA.ToUpperInvariant(), isLarge: false);
            Assert.Equal(PerformanceProfile.LargeProject, svc.ActiveProfile);
        }

        var muted = ProjectRoots.WithMuted(AppSettings.Default, RootA + "/", muted: true);
        Assert.True(ProjectRoots.IsMuted(muted, RootA));
        Assert.Equal(muted, ProjectRoots.WithMuted(muted, RootA, muted: true));
        Assert.False(ProjectRoots.IsMuted(ProjectRoots.WithMuted(muted, RootA, muted: false), RootA + "/"));
    }

    // ---- the advisor -------------------------------------------------------------------------

    private sealed class Notes : INotificationService
    {
        public List<AppNotification> Posts { get; } = new();
        public event EventHandler<AppNotification>? Posted;
        public event EventHandler? UnreadChanged;
        public ObservableCollection<AppNotification> History { get; } = new();
        public int UnreadCount => 0;
        public void Post(AppNotification n) { Posts.Add(n); Posted?.Invoke(this, n); UnreadChanged?.Invoke(this, EventArgs.Empty); }
        public void Info(string title, string message, string? actionLabel = null, Action? action = null) =>
            Post(new AppNotification(title, message, NotificationKind.Info, actionLabel, action));
        public void Success(string title, string message, string? actionLabel = null, Action? action = null) => Info(title, message);
        public void Warning(string title, string message, string? actionLabel = null, Action? action = null) => Info(title, message);
        public void Error(string title, string message, string? actionLabel = null, Action? action = null) => Info(title, message);
        public void MarkAllRead() { }
        public void Clear() { }
    }

    /// <summary>An advisor over an invented project whose root and size the test sets, with fixed figures.</summary>
    private sealed class Rig
    {
        public string? Root;
        public ProjectSize? Size;
        public readonly List<UiStall> Stalls = new();
        public int Keys;
        public double KeysP95;
        public int KeyResets;
        public readonly Notes Notes = new();
        public readonly PerformanceAdvisor Advisor;
        public readonly AppSettingsService Settings;

        public Rig(AppSettingsService settings)
        {
            Settings = settings;
            Advisor = new PerformanceAdvisor(settings, () => Root, () => Size, Notes,
                new PerformanceFigures(_ => Stalls.ToList(), () => Keys, () => KeysP95, () => { KeyResets++; Keys = 0; KeysP95 = 0; }));
        }

        /// <summary>What opening a project does: the root changes, then its graph is published.</summary>
        public void Open(string root, ProjectSize size)
        {
            Root = root;
            Size = null;
            Advisor.OnRootChanged();
            Size = size;
            Advisor.OnProjectChanged();
        }

        public static UiStall Stall(double ms) =>
            new(DateTime.UtcNow, Stopwatch.GetTimestamp(), ms, new[] { new FeatureCost("Analytics", ms - 50, 1, true) });
    }

    [Fact]
    public void The_profile_follows_the_project_as_soon_as_its_root_changes() => English(() =>
    {
        var svc = NewService();
        ChooseProfile(svc, RootB, PerformanceProfile.LowResources);
        var rig = new Rig(svc);
        rig.Open(RootA, Small);
        Assert.Equal(PerformanceProfile.Standard, svc.ActiveProfile);
        Assert.True(svc.Current.GitFetchOnOpen);

        rig.Root = RootB;
        rig.Size = null;
        rig.Advisor.OnRootChanged();                     // B's graph is not built yet

        Assert.Equal(RootB, svc.ActiveProjectRoot);
        Assert.Equal(PerformanceProfile.LowResources, svc.ActiveProfile);
        Assert.False(svc.Current.GitFetchOnOpen);        // what reacts to the root reads B's profile
    });

    [Fact]
    public void Auto_remembers_a_large_project_for_its_next_open_and_refines_the_size_once_the_graph_is_built() => English(() =>
    {
        var svc = NewService(s => s with { DefaultPerformanceProfile = PerformanceProfile.Auto });
        var rig = new Rig(svc);
        rig.Root = RootA;
        rig.Advisor.OnRootChanged();
        Assert.Equal(PerformanceProfile.Standard, svc.ActiveProfile);   // size not known yet
        rig.Size = Large;
        rig.Advisor.OnProjectChanged();
        Assert.Equal(PerformanceProfile.LargeProject, svc.ActiveProfile);

        rig.Open(RootB, Small);
        Assert.Equal(PerformanceProfile.Standard, svc.ActiveProfile);

        rig.Root = RootA;
        rig.Size = null;
        rig.Advisor.OnRootChanged();
        Assert.Equal(PerformanceProfile.LargeProject, svc.ActiveProfile);
    });

    [Fact]
    public void Auto_opens_a_large_project_as_large_from_the_start_in_the_next_session() => English(() =>
    {
        var path = TestProfile.NewPath("settings.json");
        var first = new AppSettingsService(path);
        first.Save(AllOn(first.Current) with { DefaultPerformanceProfile = PerformanceProfile.Auto });
        var rig = new Rig(first);
        rig.Open(RootB, Small);
        rig.Open(RootA, Large);
        Assert.Equal(new[] { RootA }, first.User.LargeProjects);
        Assert.True(first.User.EnableTodoScan);          // remembering it writes no profile value
        Assert.Null(ProjectRoots.ChoiceFor(first.User, RootA));
        var written = 0;
        first.Changed += (_, _) => written++;
        rig.Advisor.OnProjectChanged();                  // each later re-check of the same project
        Assert.Equal(0, written);

        var next = new AppSettingsService(path);         // the next session
        rig = new Rig(next) { Root = RootA + "/" };
        rig.Advisor.OnRootChanged();
        Assert.Equal(PerformanceProfile.LargeProject, next.ActiveProfile);
        Assert.False(next.Current.EnableTodoScan);

        rig.Size = Small;                                // it was split up meanwhile
        rig.Advisor.OnProjectChanged();
        Assert.Equal(PerformanceProfile.Standard, next.ActiveProfile);
        Assert.Empty(new AppSettingsService(path).User.LargeProjects);
    });

    [Fact]
    public void A_suggestion_comes_once_per_project_and_never_after_dont_suggest() => English(() =>
    {
        var svc = NewService();
        var rig = new Rig(svc);
        rig.Open(RootA, Large);
        Assert.Single(rig.Notes.Posts);
        Assert.Equal(PerformanceAdvisor.SuggestionOnScreen, rig.Notes.Posts[0].ToastDuration);
        rig.Advisor.OnProjectChanged();
        rig.Open(RootA, Large);
        Assert.Single(rig.Notes.Posts);                  // once per project per session

        rig.Advisor.Mute(RootA + "/");
        var next = new Rig(svc);                         // the next session
        next.Open(RootA, Large);
        Assert.Empty(next.Notes.Posts);
        next.Open(RootB, Large);
        Assert.Single(next.Notes.Posts);
    });

    [Fact]
    public void Freezes_after_a_stutter_are_still_judged() => English(() =>
    {
        var rig = new Rig(NewService());
        rig.Open(RootA, Small);
        rig.Advisor.OnStall(Rig.Stall(150));             // a stutter: nothing to suggest
        for (int i = 0; i < 3; i++)
        {
            var freeze = Rig.Stall(900);
            rig.Stalls.Add(freeze);
            rig.Advisor.OnStall(freeze);
        }
        var s = Assert.Single(rig.Notes.Posts);
        Assert.Contains("3 times in the last two minutes", s.Message);
    });

    [Fact]
    public void Stalls_and_typing_from_before_the_project_was_open_do_not_count_against_it() => English(() =>
    {
        var rig = new Rig(NewService());
        rig.Open(RootA, Small);
        rig.Keys = 500;
        rig.KeysP95 = 80;                                // slow typing in A
        for (int i = 0; i < 3; i++) rig.Stalls.Add(Rig.Stall(900));   // and freezes while leaving it

        rig.Root = RootB;
        rig.Size = null;
        rig.Advisor.OnRootChanged();
        rig.Advisor.OnStall(Rig.Stall(900));             // while B opens: not judged
        Assert.Equal(2, rig.KeyResets);                  // A's open, then B's
        rig.Size = Small;
        rig.Advisor.OnProjectChanged();
        rig.Advisor.OnStall(Rig.Stall(900));

        Assert.Empty(rig.Notes.Posts);
    });

    [Fact]
    public void Apply_from_the_history_does_nothing_once_the_project_chose_another_profile_or_closed() => English(() =>
    {
        var svc = NewService();
        var rig = new Rig(svc);
        rig.Open(RootA, Large);
        var suggestion = Assert.Single(rig.Notes.Posts);

        svc.SetProjectProfile(PerformanceProfile.LowResources);   // chosen in Help ▸ Performance meanwhile
        suggestion.Action!();
        Assert.Equal(PerformanceProfile.LowResources, svc.ActiveProfile);

        svc.SetProjectProfile(null);
        rig.Open(RootB, Small);
        suggestion.Action!();                            // A is no longer open
        Assert.Null(ProjectRoots.ChoiceFor(svc.User, RootA));
        Assert.Null(ProjectRoots.ChoiceFor(svc.User, RootB));
    });

    [Fact]
    public void Apply_says_so_when_it_replaces_the_projects_own_changes() => English(() =>
    {
        var svc = NewService();
        svc.SetActiveProject(RootA, isLarge: false);
        svc.SetProjectProfile(PerformanceProfile.LargeProject);
        svc.Update(s => s with { EnableTodoScan = true });   // the project's own change
        svc.SetActiveProject(null, isLarge: false);
        var rig = new Rig(svc);
        rig.Open(RootA, Small);
        for (int i = 0; i < 3; i++)
        {
            var freeze = Rig.Stall(900);
            rig.Stalls.Add(freeze);
            rig.Advisor.OnStall(freeze);
        }
        var suggestion = Assert.Single(rig.Notes.Posts);

        suggestion.Action!();

        Assert.Equal(PerformanceProfile.LowResources, svc.ActiveProfile);
        Assert.False(svc.Current.EnableTodoScan);
        Assert.Contains("in place of the project's own changes", rig.Notes.Posts[^1].Message);
    });

    // ---- settings.json and concurrent use ----------------------------------------------------

    private sealed record OlderSettings
    {
        public bool EnableTodoScan { get; init; }
        public bool EditorShowMinimap { get; init; }
        public int MaxParseLines { get; init; }
        public int EditorFontSize { get; init; }
    }

    [Fact]
    public void Settings_json_holds_the_users_values_only_and_reads_without_the_profile_fields()
    {
        var path = TestProfile.NewPath("settings.json");
        var svc = new AppSettingsService(path);
        svc.Save(svc.Current with { EnableTodoScan = true, EditorShowMinimap = true, MaxParseLines = 77777 });
        svc.SetActiveProject(RootA, isLarge: false);
        svc.SetProjectProfile(PerformanceProfile.LowResources);
        svc.Update(s => s with { EditorFontSize = 17, EnableMediaScan = true });
        Assert.False(svc.Current.EnableTodoScan);

        var json = File.ReadAllText(path);
        var older = JsonSerializer.Deserialize<OlderSettings>(json)!;   // what an older ThIDE reads
        Assert.True(older.EnableTodoScan);
        Assert.True(older.EditorShowMinimap);
        Assert.Equal(77777, older.MaxParseLines);
        Assert.Equal(17, older.EditorFontSize);

        // A file an older ThIDE wrote has none of the profile fields, and loads with the defaults for them.
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove(nameof(AppSettings.DefaultPerformanceProfile));
        node.Remove(nameof(AppSettings.ProjectPerformance));
        node.Remove(nameof(AppSettings.PerformanceSuggestionsMuted));
        node.Remove(nameof(AppSettings.LargeProjects));
        File.WriteAllText(path, node.ToJsonString());
        var reread = new AppSettingsService(path);
        Assert.Empty(reread.User.ProjectPerformance);
        Assert.Equal(PerformanceProfile.Standard, reread.User.DefaultPerformanceProfile);
        Assert.Empty(reread.User.PerformanceSuggestionsMuted);
        Assert.Empty(reread.User.LargeProjects);
        Assert.True(reread.Current.EnableTodoScan);
        Assert.Equal(17, reread.Current.EditorFontSize);
        reread.SetActiveProject(RootA, isLarge: false);
        Assert.True(reread.Current.EnableTodoScan);
    }

    [Fact]
    public void Readers_on_other_threads_always_see_one_consistent_set_while_writers_switch_projects()
    {
        var svc = NewService(AllOn);
        ChooseProfile(svc, RootA, PerformanceProfile.LargeProject);
        const int Writes = 200;
        using var stop = new CancellationTokenSource();
        var mixed = 0;
        var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var s = svc.Current;                      // Large project turns both off, Standard neither
                if (s.EnableTodoScan != s.AutoRecalcLeads) Interlocked.Increment(ref mixed);
            }
        })).ToArray();
        var switcher = Task.Run(() =>
        {
            for (int i = 0; i < Writes; i++) svc.SetActiveProject(i % 2 == 0 ? RootA : RootB, isLarge: false);
        });
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < Writes; i++) svc.Update(s => s with { EditorFontSize = s.EditorFontSize + 1 });
        });
        Task.WaitAll(switcher, writer);
        stop.Cancel();
        Task.WaitAll(readers);

        Assert.Equal(0, mixed);
        Assert.Equal(AppSettings.Default.EditorFontSize + Writes, svc.User.EditorFontSize);
        Assert.True(svc.User.EnableTodoScan);
        Assert.True(svc.User.AutoRecalcLeads);
        Assert.Null(ProjectRoots.ChoiceFor(svc.User, RootB));
        Assert.Empty(ProjectRoots.ChoiceFor(svc.User, RootA)!.Overrides);
    }
}
