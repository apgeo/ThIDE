// Moving between changes: ordering, wrapping, the position after a reveal, and no changes at all.

using Therion.Build.Git;

namespace Therion.Build.Tests;

public sealed class GitChangeNavigatorTests
{
    private static readonly ChangeSpan[] Changes = [new(20, 22), new(4, 4), new(9, 12)];   // unordered on purpose

    [Fact]
    public void Without_a_position_next_is_the_first_change_and_previous_the_last()
    {
        var first = GitChangeNavigator.Step(Changes, null, forward: true)!.Value;
        Assert.Equal(new ChangeStep(0, 3, new ChangeSpan(4, 4)), first);
        Assert.Equal("1 / 3", first.Position);
        var last = GitChangeNavigator.Step(Changes, null, forward: false)!.Value;
        Assert.Equal(new ChangeStep(2, 3, new ChangeSpan(20, 22)), last);
        Assert.Equal("3 / 3", last.Position);
    }

    [Theory]
    [InlineData(1, 0)]    // before everything: the first
    [InlineData(4, 1)]    // on a change: the one after it
    [InlineData(5, 1)]
    [InlineData(10, 2)]   // inside a change: the next one that starts later
    [InlineData(19, 2)]
    public void Next_is_the_first_change_that_starts_after_the_line(int line, int expected) =>
        Assert.Equal(expected, GitChangeNavigator.Step(Changes, line, forward: true)!.Value.Index);

    [Theory]
    [InlineData(25, 2)]   // after everything: the last
    [InlineData(20, 1)]   // on a change: the one before it
    [InlineData(10, 1)]   // inside a change: the one starting before the line
    [InlineData(9, 0)]
    public void Previous_is_the_last_change_that_starts_before_the_line(int line, int expected) =>
        Assert.Equal(expected, GitChangeNavigator.Step(Changes, line, forward: false)!.Value.Index);

    [Fact]
    public void Both_directions_wrap_around()
    {
        Assert.Equal(0, GitChangeNavigator.Step(Changes, 20, forward: true)!.Value.Index);
        Assert.Equal(2, GitChangeNavigator.Step(Changes, 4, forward: false)!.Value.Index);
        Assert.Equal(2, GitChangeNavigator.Step(Changes, 1, forward: false)!.Value.Index);
    }

    [Fact]
    public void Stepping_from_each_reveal_visits_every_change_once_and_comes_back()
    {
        int? at = null;
        var seen = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            var step = GitChangeNavigator.Step(Changes, at, forward: true)!.Value;
            seen.Add(step.Index);
            at = step.Span.First;
        }
        Assert.Equal([0, 1, 2, 0], seen);
    }

    [Fact]
    public void A_single_change_is_its_own_next_and_previous()
    {
        ChangeSpan[] one = [new(7, 8)];
        Assert.Equal(0, GitChangeNavigator.Step(one, 7, forward: true)!.Value.Index);
        Assert.Equal(0, GitChangeNavigator.Step(one, 7, forward: false)!.Value.Index);
    }

    [Fact]
    public void No_changes_gives_nothing() =>
        Assert.Null(GitChangeNavigator.Step([], 3, forward: true));
}
