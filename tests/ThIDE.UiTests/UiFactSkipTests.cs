namespace ThIDE.UiTests;

// When a UI test may start the app. Plain facts: they run in every test pass, UI or not.
public class UiFactSkipTests
{
    [Fact]
    public void Skips_without_the_opt_in() =>
        Assert.NotNull(UiFactAttribute.SkipReason(uiTests: null, display: ":99", isLinux: true));

    [Fact]
    public void Skips_on_linux_without_a_display() =>
        Assert.NotNull(UiFactAttribute.SkipReason(uiTests: "1", display: "", isLinux: true));

    [Theory]
    [InlineData(true)]    // Linux with a display
    [InlineData(false)]   // Windows and macOS: no display needed
    public void Runs_when_opted_in(bool isLinux) =>
        Assert.Null(UiFactAttribute.SkipReason(uiTests: "1", display: ":99", isLinux));

    [Fact]
    public void Runs_on_windows_and_macos_without_a_display() =>
        Assert.Null(UiFactAttribute.SkipReason(uiTests: "1", display: null, isLinux: false));
}
