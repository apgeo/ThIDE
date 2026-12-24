// .3d parser tests on a whole Therion export. The corpus test reads whatever real
// export is wired into tests/Corpus/sample_projects (local-only, absent on CI), so it
// asserts only what holds for any export: the header against an independent read of
// the file's own header lines, the content against the .lox written by the same
// Therion run. Exact values are pinned on an invented export that runs everywhere.

using System.Text;
using System.Text.RegularExpressions;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace Therion.Blender.Tests;

public class Survex3dRealFileTests
{
    [CorpusFact]
    public void AvBravo_ParsesHeaderAndContent()
    {
        var path = TestCorpus.AvBravo3d();
        var model = Survex3dReader.ReadFile(path);
        var lox = LoxReader.ReadFile(TestCorpus.AvBravoLox());

        AssertHeaderMatchesFile(File.ReadAllBytes(path), model);
        AssertContentIsConsistent(model);

        // The .lox is a second writer's record of the same cave, read by a second parser.
        Assert.Equal(lox.Shots.Count, model.Shots.Count);
        Assert.Equal(lox.Shots.Count(IsSplay), model.Shots.Count(IsSplay));
        Assert.Equal(lox.Stations.Count(s => s.IsEntrance), model.Stations.Count(s => s.IsEntrance));

        // Positions rather than counts: the two formats need not list the same number
        // of stations for one point.
        AssertEveryPositionIsNear(model.Stations, lox.Stations, "lox");
        AssertEveryPositionIsNear(lox.Stations, model.Stations, "3d");
    }

    [Theory]
    [InlineData("epsg:3857")]
    [InlineData("+proj=utm +zone=12 +datum=WGS84")]
    [InlineData(null)]
    public void InventedExport_ParsesToExactHeaderAndCounts(string? coordinateSystem)
    {
        var bytes = InventedExport(coordinateSystem);

        var model = Survex3dReader.Read(bytes);

        Assert.Equal(CaveSourceFormat.Survex3d, model.SourceFormat);
        Assert.Equal(8, model.FormatVersion);
        Assert.Equal("Invented Cave", model.Title);
        Assert.Equal(coordinateSystem, model.CoordinateSystem);
        Assert.Equal('.', model.SeparatorChar);
        Assert.Equal("@1500000000", model.Datestamp);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_500_000_000), model.Timestamp);

        Assert.Equal(5, model.Stations.Count);
        Assert.Equal(3, model.Stations.Count(s => (s.Flags & CaveStationFlags.Anonymous) == 0));
        Assert.Single(model.Stations, s => s.IsEntrance);
        Assert.Equal(4, model.Shots.Count);
        Assert.Equal(2, model.Shots.Count(IsSplay));

        AssertHeaderMatchesFile(bytes, model);
        AssertContentIsConsistent(model);
    }

    /// <summary>Three named stations, two centerline legs, and two splays ending at
    /// anonymous stations.</summary>
    private static byte[] InventedExport(string? coordinateSystem) => Survex3dFixtureBuilder
        .V8("Invented Cave", coordinateSystem, separator: '.', datestamp: "@1500000000")
        .V8Label(0x02 | 0x04, 0, "demo.1", 10, 20, 30)
        .V8Label(0x02, 1, "2", 14, 23, 29)
        .V8Label(0x02, 1, "3", 19, 23, 27)
        .V8Label(0x20, 6, "", 14, 25, 29)
        .V8Label(0x20, 0, "", 19, 21, 27)
        .V8Style(0x00)
        .V8Move(10, 20, 30)
        .V8Line(0, (0, "demo"), 14, 23, 29)
        .V8Line(0, null, 19, 23, 27)
        .V8Move(14, 23, 29)
        .V8Line(0x04, null, 14, 25, 29)
        .V8Move(19, 23, 27)
        .V8Line(0x04, null, 19, 21, 27)
        .V8Stop()
        .Build();

    /// <summary>Compares the parsed header with a plain split of the v8 header lines:
    /// file id, version, title[\0cs[\0separator]], datestamp.</summary>
    private static void AssertHeaderMatchesFile(byte[] bytes, CaveModel model)
    {
        var lines = Encoding.UTF8.GetString(bytes).Split('\n', 5);
        var fields = lines[2].Split('\0');

        Assert.Equal(CaveSourceFormat.Survex3d, model.SourceFormat);
        Assert.Equal("v8", lines[1]);
        Assert.Equal(8, model.FormatVersion);
        Assert.False(string.IsNullOrEmpty(model.Title));
        Assert.Equal(fields[0], model.Title);
        Assert.Equal(fields.Length > 1 && fields[1].Length > 0 ? fields[1] : null, model.CoordinateSystem);
        Assert.Equal(fields.Length > 2 && fields[2].Length > 0 ? fields[2][0] : '.', model.SeparatorChar);
        Assert.Equal(lines[3], model.Datestamp);
        Assert.NotNull(model.Timestamp);
        Assert.Equal($"@{model.Timestamp.Value.ToUnixTimeSeconds()}", model.Datestamp);

        // Therion writes an authority code or a PROJ string, or nothing for local data.
        if (model.CoordinateSystem is { } cs)
            Assert.Matches(new Regex(@"^((epsg|esri):\d+$|\+proj=)", RegexOptions.IgnoreCase), cs);
    }

    private static void AssertContentIsConsistent(CaveModel model)
    {
        Assert.NotEmpty(model.Stations);
        Assert.Contains(model.Shots, s => !IsSplay(s));

        // Station ids are the sequential file order the parser assigns.
        Assert.Equal(Enumerable.Range(0, model.Stations.Count).Select(i => (uint)i), model.Stations.Select(s => s.Id));

        // Every centerline leg anchors at stations on both ends, with exact double
        // equality since both come through the same cm to m conversion.
        var positions = model.Stations.Select(s => s.Position).ToHashSet();
        Assert.All(model.Shots.Where(s => !IsSplay(s)), leg =>
        {
            Assert.Contains(leg.FromPosition, positions);
            Assert.Contains(leg.ToPosition, positions);
        });

        // Named stations have labels; anonymous splay endpoints may have none.
        var named = model.Stations.Where(s => (s.Flags & CaveStationFlags.Anonymous) == 0).ToList();
        Assert.NotEmpty(named);
        Assert.All(named, s => Assert.False(string.IsNullOrEmpty(s.Name)));

        double Span(Func<CaveVector3, double> axis)
            => model.Stations.Max(s => axis(s.Position)) - model.Stations.Min(s => axis(s.Position));
        Assert.InRange(Math.Max(Span(p => p.X), Math.Max(Span(p => p.Y), Span(p => p.Z))), 1.0, 100_000.0);
    }

    private static bool IsSplay(CaveShot shot) => (shot.Flags & CaveShotFlags.Splay) != 0;

    /// <summary>Each station of <paramref name="from"/> has one of <paramref name="among"/>
    /// within a centimetre on every axis (.3d rounds to whole centimetres).</summary>
    private static void AssertEveryPositionIsNear(
        IReadOnlyList<CaveStation> from, IReadOnlyList<CaveStation> among, string amongName)
    {
        static (long X, long Y, long Z) Cell(CaveVector3 p)
            => ((long)Math.Round(p.X * 100), (long)Math.Round(p.Y * 100), (long)Math.Round(p.Z * 100));

        var cells = among.Select(s => Cell(s.Position)).ToHashSet();
        int unmatched = from.Count(station =>
        {
            var (x, y, z) = Cell(station.Position);
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    for (long dz = -1; dz <= 1; dz++)
                        if (cells.Contains((x + dx, y + dy, z + dz))) return false;
            return true;
        });
        Assert.True(unmatched == 0, $"{unmatched}/{from.Count} stations have none in the {amongName} within 1 cm");
    }
}
