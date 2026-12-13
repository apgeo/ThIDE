// A write that another program blocks for a moment (Windows: a reader that doesn't share write access)
// is tried again briefly instead of failing the save; any other failure is not retried.

using Therion.Workspace.Editing;

namespace Therion.Workspace.Tests.Editing;

public class SourceFileIoRetryTests
{
    [Fact]
    public void A_write_blocked_for_a_moment_is_tried_again_until_it_succeeds()
    {
        var calls = 0;
        SourceFileIo.RetryWhileInUse(() => { if (++calls < 3) throw new IOException("in use"); },
            _ => true, attempts: 5, TimeSpan.Zero);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void A_write_still_blocked_after_the_last_attempt_fails_with_the_original_error()
    {
        var calls = 0;
        var ex = Assert.Throws<IOException>(() => SourceFileIo.RetryWhileInUse(
            () => { calls++; throw new IOException("in use"); }, _ => true, attempts: 4, TimeSpan.Zero));
        Assert.Equal("in use", ex.Message);
        Assert.Equal(4, calls);
    }

    [Fact]
    public void Other_failures_are_not_retried()
    {
        var calls = 0;
        Assert.Throws<IOException>(() => SourceFileIo.RetryWhileInUse(
            () => { calls++; throw new IOException("disk full"); }, _ => false, attempts: 5, TimeSpan.Zero));
        Assert.Throws<UnauthorizedAccessException>(() => SourceFileIo.RetryWhileInUse(
            () => { calls++; throw new UnauthorizedAccessException(); }, _ => true, attempts: 5, TimeSpan.Zero));
        Assert.Equal(2, calls);
    }
}
