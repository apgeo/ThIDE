// The Mapiah link as the user sees it: the status-bar text, when it shows, and the menu and Settings
// toggles written straight to the settings (both languages for the status text).

using System.Globalization;
using Therion.Build.Git;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class MapiahLinkViewModelTests
{
    internal sealed class FakeLink : IMapiahLinkService
    {
        public bool IsLinked { get; set; }
        public string? PeerDescription { get; set; }
        public bool HasLaunchedLinked { get; set; }
        public string? UnlinkedMapiahPath { get; set; }
        public event EventHandler? StateChanged;
        public void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
        public int Focused, Disconnected;
        public bool IsOpenInMapiah(string path) => false;
        public bool IsDirtyInMapiah(string path) => false;
        public Task<MapiahEditResult> EditAsync(string th2Path, CancellationToken ct = default) => Task.FromResult(new MapiahEditResult(MapiahEditOutcome.Launched));
        public bool CanShowInMapiah(string filePath) => false;
        public Task<bool> ShowInMapiahAsync(string filePath, int offset, int line) => Task.FromResult(false);
        public Task FocusMapiahAsync() { Focused++; return Task.CompletedTask; }
        public Task DisconnectAsync() { Disconnected++; return Task.CompletedTask; }
        public Func<IReadOnlyList<string>, Task<bool>>? AskOverwrite { get; set; }
        public string? GitNote { get; set; }
        public Task<string?> ResolveGitRefAsync(string? gitRef, string? nearFile = null) => Task.FromResult(gitRef == "gone" ? null : (string?)"abc");
        public List<bool> Steps { get; } = new();
        public Task<string?> GoToGitChangeAsync(bool forward) { Steps.Add(forward); return Task.FromResult<string?>("Git change 1 / 2"); }
        public bool ShowResult { get; set; } = true;
        public List<string> Shown { get; } = new();
        public Task<bool> ShowGitChangesAsync(string th2Path) { Shown.Add(th2Path); return Task.FromResult(ShowResult); }
        public event EventHandler<string>? ChangeNavigated;
        public void Navigated(string message) => ChangeNavigated?.Invoke(this, message);
        public Task<bool> ConfirmWriteAsync(IReadOnlyCollection<string> paths) => Task.FromResult(true);
    }

    [Fact]
    public void Defaults_link_follow_and_all_layers_on_and_station_points_show_their_definition()
    {
        var vm = new MapiahLinkViewModel(new FakeLink(), new FakeSettings());
        Assert.True(vm.LinkEnabled);
        Assert.True(vm.FollowSelection);
        Assert.True(vm.ShowGitChanges && vm.ShowStationChecks && vm.ShowDiagnostics);
        Assert.True(vm.GitBaseHead);
        Assert.False(vm.GitBaseMergeBase);
        Assert.Equal(0, vm.StationClickIndex);
    }

    [Fact]
    public void A_Mapiah_that_did_not_link_is_named_in_the_status_until_one_links()
    {
        UiLanguageCollection.In(new CultureInfo("en"), () =>
        {
            var link = new FakeLink { HasLaunchedLinked = true, UnlinkedMapiahPath = "/opt/old/mapiah" };
            var vm = new MapiahLinkViewModel(link, new FakeSettings());
            Assert.True(vm.IsStatusVisible);
            Assert.Equal("Mapiah: did not link", vm.StatusText);
            Assert.Contains("/opt/old/mapiah", vm.StatusTip);

            link.IsLinked = true;
            link.Raise();
            Assert.Equal("Mapiah: linked", vm.StatusText);
        });
        UiLanguageCollection.In(new CultureInfo("ro"), () =>
        {
            var vm = new MapiahLinkViewModel(new FakeLink { HasLaunchedLinked = true, UnlinkedMapiahPath = "" }, new FakeSettings());
            Assert.Equal("Mapiah: nu s-a legat", vm.StatusText);
        });
    }

    [Fact]
    public void The_status_shows_once_a_linked_Mapiah_was_started_and_follows_the_link()
    {
        UiLanguageCollection.In(new CultureInfo("en"), () =>
        {
            var link = new FakeLink();
            var vm = new MapiahLinkViewModel(link, new FakeSettings());
            Assert.False(vm.IsStatusVisible);

            link.HasLaunchedLinked = true;
            link.Raise();
            Assert.True(vm.IsStatusVisible);
            Assert.Equal("Mapiah: not linked", vm.StatusText);
            Assert.False(vm.FocusMapiahCommand.CanExecute(null));

            link.IsLinked = true;
            link.PeerDescription = "Mapiah 1.5.0";
            link.Raise();
            Assert.Equal("Mapiah: linked", vm.StatusText);
            Assert.Contains("Mapiah 1.5.0", vm.StatusTip);
            Assert.True(vm.DisconnectCommand.CanExecute(null));
            vm.FocusMapiahCommand.Execute(null);
            vm.DisconnectCommand.Execute(null);
            Assert.Equal((1, 1), (link.Focused, link.Disconnected));
        });
        UiLanguageCollection.In(new CultureInfo("ro"), () =>
        {
            var vm = new MapiahLinkViewModel(new FakeLink { IsLinked = true }, new FakeSettings());
            Assert.Equal("Mapiah: legat", vm.StatusText);
        });
    }

    [Fact]
    public void Toggles_are_written_to_the_settings_at_once()
    {
        var settings = new FakeSettings();
        var vm = new MapiahLinkViewModel(new FakeLink(), settings);

        vm.FollowSelection = false;
        vm.ShowGitChanges = false;
        vm.ShowStationChecks = false;
        vm.ShowDiagnostics = false;
        vm.GitBaseMergeBase = true;
        vm.StationClickIndex = 1;
        vm.LinkEnabled = false;

        var s = settings.Current;
        Assert.False(s.MapiahFollowSelection);
        Assert.False(s.MapiahShowGitChanges || s.MapiahShowStationChecks || s.MapiahShowDiagnostics);
        Assert.Equal(GitDiffBase.MergeBase, s.MapiahGitBase);
        Assert.False(s.MapiahStationShowsDefinition);
        Assert.False(s.MapiahLinkEnabled);
        Assert.False(vm.GitBaseHead);   // reloaded from the settings: the radio pair stays consistent
    }

    [Fact]
    public void A_settings_change_made_elsewhere_shows_in_the_menu()
    {
        var settings = new FakeSettings();
        var vm = new MapiahLinkViewModel(new FakeLink(), settings);
        settings.Save(settings.Current with { MapiahShowDiagnostics = false, MapiahGitBase = GitDiffBase.MergeBase });
        Assert.False(vm.ShowDiagnostics);
        Assert.True(vm.GitBaseMergeBase);
        Assert.False(vm.GitBaseHead);
    }

    [Fact]
    public void The_launch_carries_the_bridge_argument_last_and_the_token_only_in_the_environment()
    {
        var psi = MapiahService.WithArgs(new System.Diagnostics.ProcessStartInfo("flatpak"), "/w",
            new MapiahBridgeLaunch(4711, "secret"), "run", "org.mapiah.mapiah", "/w/plan.th2");
        Assert.Equal(["run", "org.mapiah.mapiah", "/w/plan.th2", "--ide_bridge=127.0.0.1:4711"], psi.ArgumentList);
        Assert.Equal("secret", psi.Environment["MAPIAH_IDE_BRIDGE_TOKEN"]);
        Assert.DoesNotContain(psi.ArgumentList, a => a.Contains("secret"));

        var plain = MapiahService.WithArgs(new System.Diagnostics.ProcessStartInfo("mapiah"), "/w", null, "plan.th2");
        Assert.Equal(["plan.th2"], plain.ArgumentList);
        Assert.False(plain.Environment.ContainsKey("MAPIAH_IDE_BRIDGE_TOKEN") && plain.Environment["MAPIAH_IDE_BRIDGE_TOKEN"] == "secret");
    }

    [Fact]
    public async Task Picking_a_ref_saves_it_as_the_git_base_and_a_cancelled_picker_changes_nothing()
    {
        var settings = new FakeSettings();
        var vm = new MapiahLinkViewModel(new FakeLink(), settings);
        var starts = new List<string>();
        string? answer = "release/1.2";
        vm.PickGitRef = start => { starts.Add(start); return Task.FromResult(answer); };

        await vm.PickGitBaseCommand.ExecuteAsync(null);
        Assert.Equal(GitDiffBase.Ref, settings.Current.MapiahGitBase);
        Assert.Equal("release/1.2", settings.Current.MapiahGitBaseRef);
        Assert.True(vm.GitBaseRef);
        Assert.False(vm.GitBaseHead);
        Assert.Contains("release/1.2", vm.GitBaseRefHeader);

        answer = null;
        await vm.PickGitBaseCommand.ExecuteAsync(null);
        Assert.Equal("release/1.2", settings.Current.MapiahGitBaseRef);
        Assert.Equal(["HEAD", "release/1.2"], starts);   // the picker starts from the current ref once the base is a ref
    }

    [Fact]
    public async Task The_picker_starts_from_HEAD_when_the_chosen_ref_no_longer_exists()
    {
        var settings = new FakeSettings();
        settings.Save(settings.Current with { MapiahGitBase = GitDiffBase.Ref, MapiahGitBaseRef = "gone" });
        var vm = new MapiahLinkViewModel(new FakeLink(), settings);
        string? start = null;
        vm.PickGitRef = s => { start = s; return Task.FromResult<string?>(null); };
        await vm.PickGitBaseCommand.ExecuteAsync(null);
        Assert.Equal("HEAD", start);
    }

    [Fact]
    public void A_missing_git_base_is_noted_in_the_status_while_linked()
    {
        UiLanguageCollection.In(new CultureInfo("en"), () =>
        {
            var link = new FakeLink { IsLinked = true, GitNote = "base x is gone" };
            var vm = new MapiahLinkViewModel(link, new FakeSettings());
            Assert.Contains("git base missing", vm.StatusText);
            Assert.Contains("base x is gone", vm.StatusTip);
        });
    }

    [Fact]
    public void The_change_commands_need_a_link_and_ask_it_for_the_next_and_previous_change()
    {
        var link = new FakeLink();
        var vm = new MapiahLinkViewModel(link, new FakeSettings());
        Assert.False(vm.NextChangeCommand.CanExecute(null));
        Assert.False(vm.PreviousChangeCommand.CanExecute(null));

        link.IsLinked = true;
        link.Raise();
        Assert.True(vm.NextChangeCommand.CanExecute(null));
        vm.NextChangeCommand.Execute(null);
        vm.PreviousChangeCommand.Execute(null);
        Assert.Equal([true, false], link.Steps);
    }

    [Fact]
    public void A_change_message_shows_in_the_status_for_a_moment()
    {
        UiLanguageCollection.In(new CultureInfo("en"), () =>
        {
            var link = new FakeLink { IsLinked = true, HasLaunchedLinked = true };
            var vm = new MapiahLinkViewModel(link, new FakeSettings()) { FlashTime = TimeSpan.FromMilliseconds(50) };
            link.Navigated("Git change 3 / 11");
            Assert.Equal("Mapiah: linked · Git change 3 / 11", vm.StatusText);
            SpinWait.SpinUntil(() => vm.StatusText == "Mapiah: linked", TimeSpan.FromSeconds(5));
            Assert.Equal("Mapiah: linked", vm.StatusText);
        });
    }
}
