// The survey dates of one model of an invented cave found for the legs of another by where their
// ends are (SurveyLegDates): to the centimetre either way, whatever the direction of a leg, the
// earliest of a leg surveyed twice, splays left out; and the reveal by date reading them the same.

using Therion.Cave3D;
using Therion.CaveGeometry;

namespace Therion.Blender.Tests;

public class SurveyLegDatesTests
{
    private static readonly DateOnly First = new(1987, 7, 12), Second = new(1994, 3, 1), Later = new(2003, 10, 20);

    private static CaveModel Dated() => RevealFixtures.Cave(
        [new(0, 0, 0), new(10, 0, 0), new(20, 0, 0), new(20, 10, 0), new(25, 5, 1)],
        [
            (0, 1, CaveShotFlags.None, First),
            (1, 2, CaveShotFlags.None, Second),
            (2, 1, CaveShotFlags.None, Later),       // the same leg again, later, the other way
            (2, 3, CaveShotFlags.Splay, First),      // a splay: not a leg of the cave
            (3, 4, CaveShotFlags.None, null),        // no date
        ]);

    [Fact]
    public void ALeg_IsFoundByItsEnds_ToTheCentimetre_InEitherDirection()
    {
        var dates = new SurveyLegDates(Dated());
        Assert.Equal(2, dates.Count);
        Assert.Equal(First, dates.DateOf(new(0, 0, 0), new(10, 0, 0)));
        Assert.Equal(First, dates.DateOf(new(10.009, 0, 0), new(0, -0.006, 0.004)));   // within a centimetre, reversed
        Assert.Null(dates.DateOf(new(0, 0, 0), new(10.03, 0, 0)));                     // three centimetres off
        Assert.Equal(Second, dates.DateOf(new(20, 0, 0), new(10, 0, 0)));              // the earliest of two
        Assert.Equal((Second, Second), dates.DatesOf(new(10, 0, 0), new(20, 0, 0)));
        Assert.Null(dates.DateOf(new(20, 0, 0), new(20, 10, 0)));                      // a splay is no leg
        Assert.Null(dates.DateOf(new(20, 10, 0), new(25, 5, 1)));                      // undated
        Assert.Null(dates.DateOf(new(0, 0, 0), new(20, 0, 0)));                        // two legs are not one
    }

    [Fact]
    public void CopyDates_DatesTheLegsThatHaveNone_AndLeavesTheOthersAsTheyWere()
    {
        var bare = RevealFixtures.Straight(3);   // s0 … s3 along X, 10 m apart, no dates
        var own = new DateOnly(2010, 1, 1);
        var shots = bare.Shots.Select((s, i) => i == 2 ? s with { DateFrom = own, DateTo = own } : s).ToList();

        var copied = SurveyLegDates.CopyDates(shots, Dated(), out int matched);

        Assert.Equal(2, matched);
        Assert.Equal([First, Second, own], copied.Select(s => s.DateFrom));
        Assert.Equal([First, Second, own], copied.Select(s => s.DateTo));
        Assert.Equal(shots.Select(s => (s.FromPosition, s.ToPosition)), copied.Select(s => (s.FromPosition, s.ToPosition)));
    }

    [Fact]
    public void TheRevealByDate_ReadsTheSameDates_ForAModelWithoutAny()
    {
        var bare = RevealFixtures.Straight(2);
        var field = RevealField.Build(bare, new RevealOptions { Source = RevealSource.Date, Dates = Dated() });
        Assert.NotNull(field);
        Assert.Equal(
            [RevealField.DecimalYear(First), RevealField.DecimalYear(Second)],
            field!.Legs.Select(l => l.FromValue));
        Assert.Equal(0, field.LegsWithoutDate);
    }
}
