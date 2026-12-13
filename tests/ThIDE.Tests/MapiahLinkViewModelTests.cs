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
    private sealed class FakeLink : IMapiahLinkService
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
        Assert.Equal(["run", "org.mapiah.mapiah", "/w/plan.th2", "--ide-bridge=127.0.0.1:4711"], psi.ArgumentList);
        Assert.Equal("secret", psi.Environment["MAPIAH_IDE_BRIDGE_TOKEN"]);
        Assert.DoesNotContain(psi.ArgumentList, a => a.Contains("secret"));

        var plain = MapiahService.WithArgs(new System.Diagnostics.ProcessStartInfo("mapiah"), "/w", null, "plan.th2");
        Assert.Equal(["plan.th2"], plain.ArgumentList);
        Assert.False(plain.Environment.ContainsKey("MAPIAH_IDE_BRIDGE_TOKEN") && plain.Environment["MAPIAH_IDE_BRIDGE_TOKEN"] == "secret");
    }
}
