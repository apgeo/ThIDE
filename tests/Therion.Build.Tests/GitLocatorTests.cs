// Where the locator looks for git, and the macOS guard: Apple's /usr/bin/git is a stub that opens an
// "install the command-line tools" dialog when run, so it is only a candidate once they are installed.

namespace Therion.Build.Tests;

public class GitLocatorTests
{
    [Fact]
    public void Windows_looks_in_git_for_windows_machine_wide_then_per_user()
    {
        var paths = ExternalToolLocator.WindowsGitCandidatePaths("PF", "LAD").ToList();
        Assert.Equal([Path.Combine("PF", "Git", "cmd", "git.exe"), Path.Combine("LAD", "Programs", "Git", "cmd", "git.exe")], paths);
    }

    [Fact]
    public void Mac_prefers_homebrew_and_skips_the_stub_without_the_command_line_tools()
    {
        var without = ExternalToolLocator.MacGitCandidatePaths(() => false).ToList();
        Assert.Equal(["/opt/homebrew/bin/git", "/usr/local/bin/git"], without);

        var with = ExternalToolLocator.MacGitCandidatePaths(() => true).ToList();
        Assert.Equal("/usr/bin/git", with[^1]);
    }

    [Fact]
    public void The_command_line_tools_are_checked_only_when_the_stub_is_reached()
    {
        bool asked = false;
        var first = ExternalToolLocator.MacGitCandidatePaths(() => { asked = true; return true; }).Take(2).ToList();
        Assert.Equal(2, first.Count);
        Assert.False(asked);
    }
}
