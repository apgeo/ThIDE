using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ThIDE.Services;
using ThIDE.Services.Performance;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class PerformanceProfileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("thide-perf-profile-").FullName;
    private string SettingsPath => Path.Combine(_dir, "settings.json");
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

    [Fact]
    public void Standard_changes_nothing_and_large_project_turns_off_the_heavy_features()
    {
        var user = AppSettings.Default with { EditorShowMinimap = true };
        Assert.Equal(user, PerformanceProfiles.Apply(user, PerformanceProfile.Standard, null));
        var large = PerformanceProfiles.Apply(user, PerformanceProfile.LargeProject, null);
        Assert.False(large.AutoRecalcLeads);
        Assert.False(large.EnableTodoScan);
        Assert.False(large.EditorShowMinimap);
        Assert.Equal(user.MaxParseLines, large.MaxParseLines);
        var low = PerformanceProfiles.Apply(user, PerformanceProfile.LowResources, null);
        Assert.Equal(10000, low.MaxParseLines);
        Assert.False(low.EnableLivePreview);
    }

    [Fact]
    public void The_projects_own_changes_win_over_its_profile()
    {
        var s = PerformanceProfiles.Apply(AppSettings.Default, PerformanceProfile.LargeProject,
            new Dictionary<string, string> { ["EnableTodoScan"] = "True", ["MaxParseLines"] = "5000" });
        Assert.True(s.EnableTodoScan);
        Assert.Equal(5000, s.MaxParseLines);
    }

    [Theory]
    [InlineData(null, false, "Standard", "Standard")]
    [InlineData(null, true, "Auto", "LargeProject")]
    [InlineData(null, false, "Auto", "Standard")]
    [InlineData("LowResources", false, "Standard", "LowResources")]
    [InlineData(null, false, "LargeProject", "LargeProject")]
    public void The_profile_in_force_is_the_projects_own_else_the_default(string? own, bool large, string def, string expected)
    {
        var user = AppSettings.Default with { DefaultPerformanceProfile = def };
        var choice = own is null ? null : new ProjectPerformanceChoice { Profile = own };
        Assert.Equal(expected, PerformanceProfiles.ActiveProfile(user, choice, large));
    }

    [Fact]
    public void A_project_profile_never_writes_its_values_into_the_users_settings()
    {
        var svc = new AppSettingsService(SettingsPath);
        svc.Save(svc.Current with { EnableTodoScan = true, AutoRecalcLeads = true });
        svc.SetActiveProject("/p/big", isLarge: false);
        svc.SetProjectProfile(PerformanceProfile.LargeProject);
        Assert.False(svc.Current.EnableTodoScan);

        // An unrelated save of what was read keeps the user's own values underneath.
        svc.Save(svc.Current with { EditorWordWrap = true });
        Assert.True(svc.User.EnableTodoScan);
        Assert.True(svc.User.EditorWordWrap);

        // Another project, or none, sees the user's settings again.
        svc.SetActiveProject("/p/small", isLarge: false);
        Assert.True(svc.Current.EnableTodoScan);
        var reread = new AppSettingsService(SettingsPath);
        Assert.True(reread.Current.EnableTodoScan);
        Assert.Equal(PerformanceProfile.LargeProject, reread.Current.ProjectPerformance["/p/big"].Profile);
    }

    [Fact]
    public void Changing_a_profile_setting_becomes_the_projects_own_change()
    {
        var svc = new AppSettingsService(SettingsPath);
        svc.SetActiveProject("/p/big", isLarge: false);
        svc.SetProjectProfile(PerformanceProfile.LargeProject);
        svc.Update(s => s with { EnableTodoScan = true });

        Assert.True(svc.Current.EnableTodoScan);
        Assert.True(svc.User.EnableTodoScan == AppSettings.Default.EnableTodoScan);
        var own = svc.User.ProjectPerformance["/p/big"];
        Assert.Equal(PerformanceProfile.LargeProject, own.Profile);
        Assert.Equal("True", own.Overrides["EnableTodoScan"]);
        Assert.False(svc.Current.AutoRecalcLeads);   // the rest of the profile still applies

        svc.SetProjectProfile(null);                 // back to the default drops the project's changes
        Assert.False(svc.User.ProjectPerformance.ContainsKey("/p/big"));
    }

    [Fact]
    public void A_large_project_on_standard_is_offered_the_large_project_profile() =>
        UiLanguageCollection.In(CultureInfo.InvariantCulture, () =>
        {
            var size = new ProjectSize(1500, 90000, 85000, 10);
            Assert.True(PerformanceProfiles.IsLarge(size));
            Assert.False(PerformanceProfiles.IsLarge(new ProjectSize(20, 300, 280, 0)));
            Assert.True(PerformanceProfiles.IsLarge(new ProjectSize(20, 300, 280, 0), TimeSpan.FromSeconds(4)));
            var s = PerformanceAdvice.AtOpen(PerformanceProfile.Standard, true, size);
            Assert.Equal(PerformanceProfile.LargeProject, s?.Profile);
            Assert.Contains("1500 files and 90000 stations", s!.Message);
            Assert.Null(PerformanceAdvice.AtOpen(PerformanceProfile.LargeProject, true, size));
            Assert.Null(PerformanceAdvice.AtOpen(PerformanceProfile.Standard, false, size));
        });

    [Fact]
    public void Repeated_freezes_or_slow_typing_offer_the_next_lighter_profile() =>
        UiLanguageCollection.In(CultureInfo.InvariantCulture, () =>
        {
            UiStall Freeze(string feature) => new(DateTime.UtcNow, 0, 900, new[] { new FeatureCost(feature, 800, 1, true) });
            var three = new[] { Freeze("Analytics"), Freeze("Analytics"), Freeze("Outline") };
            var s = PerformanceAdvice.WhileWorking(PerformanceProfile.Standard, three, 0, 0);
            Assert.Equal(PerformanceProfile.LargeProject, s?.Profile);
            Assert.Contains("3 times in the last two minutes, mostly in Analytics", s!.Message);

            Assert.Null(PerformanceAdvice.WhileWorking(PerformanceProfile.Standard, three[..2], 0, 0));
            Assert.Equal(PerformanceProfile.LowResources,
                PerformanceAdvice.WhileWorking(PerformanceProfile.LargeProject, Array.Empty<UiStall>(), 150, 80)?.Profile);
            Assert.Null(PerformanceAdvice.WhileWorking(PerformanceProfile.Standard, Array.Empty<UiStall>(), 50, 80));
            Assert.Null(PerformanceAdvice.WhileWorking(PerformanceProfile.LowResources, three, 0, 0));
        });
}
