using Therion.Workspace.History;
using static Therion.Workspace.Tests.History.HistoryFixtures;

namespace Therion.Workspace.Tests.History;

public sealed class SensitiveDataScanTests
{
    [Fact]
    public void A_fix_in_a_real_cs_and_the_entrance_it_locates_are_listed()
    {
        var scan = SensitiveDataScan.Scan(Read(Project()));

        var fix = Assert.Single(scan.Items, i => i.Kind == SensitiveKind.FixedPoint);
        Assert.Equal(("1@entrance.cave", "UTM34N", "entrance.th"), (fix.Station, fix.Cs, fix.File));
        Assert.Equal(["500000", "5000000", "1200"], fix.Values);
        var entrance = Assert.Single(scan.Items, i => i.Kind == SensitiveKind.Entrance);
        Assert.True(entrance.Georeferenced);
        Assert.True(scan.HasCoordinates);
        Assert.True(scan.HasLocatedEntrances);
    }

    [Theory]
    [InlineData("cs local\n")]
    [InlineData("cs LOCAL\n")]
    [InlineData("")]
    public void A_local_fix_publishes_no_coordinates(string cs)
    {
        var p = Project();
        p["entrance.th"] = Entrance.Replace("cs UTM34N\n", cs);

        var scan = SensitiveDataScan.Scan(Read(p));

        Assert.False(scan.HasCoordinates);
        var entrance = Assert.Single(scan.Items);
        Assert.Equal(SensitiveKind.Entrance, entrance.Kind);
        Assert.False(entrance.Georeferenced);
    }

    [Fact]
    public void A_survey_entrance_option_counts_and_reaches_through_equates()
    {
        var p = Project();
        p["entrance.th"] = Entrance.Replace("    station 1 \"Entrance\" entrance\n", "");
        p["lower.th"] = Lower.Replace("survey lower", "survey lower -entrance 2");

        var item = Assert.Single(SensitiveDataScan.Scan(Read(p)).Items, i => i.Kind == SensitiveKind.Entrance);

        Assert.Equal("2@lower.cave", item.Station);
        Assert.True(item.Georeferenced);   // 0@lower is equated to 3@entrance, which the UTM fix places
    }

    [Fact]
    public void Only_the_files_given_are_scanned()
    {
        var s = Read(Project());

        Assert.True(SensitiveDataScan.Scan(s, ["lower.th"]).IsEmpty);
        Assert.Equal(2, SensitiveDataScan.Scan(s, ["entrance.th"]).Items.Length);
    }

    [Fact]
    public void What_the_remote_already_shows_is_not_new()
    {
        var before = Read(Project());
        var moved = Project();
        moved["entrance.th"] = Entrance.Replace("1200", "1201");
        var after = Read(moved);

        Assert.True(SensitiveDataScan.ScanNew(before, before).IsEmpty);
        var item = Assert.Single(SensitiveDataScan.ScanNew(before, after).Items);
        Assert.Equal(SensitiveKind.FixedPoint, item.Kind);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" local ", false)]
    [InlineData("UTM34N", true)]
    [InlineData("EPSG:31700", true)]
    [InlineData("lat-long", true)]
    public void Real_coordinate_systems(string? cs, bool real) => Assert.Equal(real, SensitiveDataScan.IsRealCoordinateSystem(cs));
}
