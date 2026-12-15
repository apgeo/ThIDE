namespace Therion.Vcs.Tests;

public class GitVersionTests
{
    [Theory]
    [InlineData("git version 2.53.0", 2, 53, 0)]
    [InlineData("2.45.1.windows.1", 2, 45, 1)]
    [InlineData("git version 2.39.5 (Apple Git-154)", 2, 39, 5)]
    [InlineData("2.25", 2, 25, 0)]
    public void Reads_versions(string text, int major, int minor, int build)
    {
        Assert.Equal(new Version(major, minor, build), GitVersion.TryParse(text));
    }

    [Theory]
    [InlineData("2.25.0", true)]
    [InlineData("2.53.0", true)]
    [InlineData("2.24.9", false)]
    [InlineData("1.9.1", false)]
    [InlineData(null, true)]
    [InlineData("unknown", true)]
    public void Older_than_the_minimum_is_not_supported(string? text, bool supported)
    {
        Assert.Equal(supported, GitVersion.IsSupported(text));
    }
}
