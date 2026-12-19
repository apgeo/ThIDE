using Therion.Core;

namespace Therion.Semantics.Tests;

// The helper takes the variable's value through internal overloads, so no test sets the real
// environment variable (which every test in the process would see).
public class UserFoldersTests
{
    [Fact]
    public void With_a_profile_dir_all_folders_are_under_it()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-profile-test"));
        Assert.Equal(Path.Combine(dir, "config"), UserFolders.RoamingFor(dir));
        Assert.Equal(Path.Combine(dir, "local"), UserFolders.LocalFor(dir));
        Assert.Equal(Path.Combine(dir, "cache"), UserFolders.CacheOverrideFor(dir));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Without_a_profile_dir_the_operating_system_folders_are_used(string? value)
    {
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), UserFolders.RoamingFor(value));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), UserFolders.LocalFor(value));
        Assert.Null(UserFolders.CacheOverrideFor(value));
    }

    [Fact]
    public void A_relative_profile_dir_is_made_absolute() =>
        Assert.True(Path.IsPathRooted(UserFolders.RoamingFor("some-profile")));
}
