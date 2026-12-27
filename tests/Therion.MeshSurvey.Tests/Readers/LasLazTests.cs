// LAS and LAZ: the LASzip decoder against the LAS twins of invented point sets (every point format the
// fixtures have, point-wise and layered, fixed and variable chunks), the header's scale and offset,
// noise and withheld points, colours, CRS and units, thinning, truncation, format detection, and a
// derived survey from a LAZ passage.

using System.Diagnostics;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;
using Therion.CaveGeometry;
using Therion.CaveGeometry.Laz;
using Therion.MeshSurvey.Tests.Synthetic;
using Xunit.Abstractions;

namespace Therion.MeshSurvey.Tests.Readers;

public sealed class LasLazTests(ITestOutputHelper output) : ReaderTestBase
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Readers", "LasFixtures", name);

    public static TheoryData<string> Pairs => new()
    {
        "las12-f0", "las12-f1", "las12-f2", "las13-f3", "las13-f4", "las13-f5", "las14-f6", "las14-f7", "las14-f8",
    };

    private static (List<byte[]> Records, int Format) Records(string path)
    {
        using var s = File.OpenRead(path);
        var records = new List<byte[]>();
        int format = LasReader.ForEachRecord(s, r => records.Add(r.ToArray()));
        return (records, format);
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Laz_decodes_to_exactly_the_LAS_twins_records(string name)
    {
        var (las, format) = Records(Fixture(name + ".las"));
        var (laz, lazFormat) = Records(Fixture(name + ".laz"));
        Assert.Equal(format, lazFormat);
        Assert.Equal(400, las.Count);
        Assert.Equal(las.Count, laz.Count);
        for (int i = 0; i < las.Count; i++)
            Assert.True(las[i].AsSpan().SequenceEqual(laz[i]), $"{name}: record {i} differs");
    }

    [Theory]
    [InlineData("las13-f3-varchunks", "las13-f3")]
    public void Variable_size_chunks_decode_like_fixed_ones(string variable, string twin)
    {
        var (a, _) = Records(Fixture(variable + ".laz"));
        var (b, _) = Records(Fixture(twin + ".las"));
        Assert.Equal(b.Count, a.Count);
        for (int i = 0; i < a.Count; i++) Assert.True(a[i].AsSpan().SequenceEqual(b[i]), $"record {i} differs");
    }

    [Theory]
    [InlineData("las13-f4")]
    [InlineData("las13-f5")]
    public void Waveform_formats_written_by_LASzip_itself_decode_exactly(string name)
    {
        // LASzip labels the wave packet item version 1, laz-rs (the other twin) version 2.
        using (var s = File.OpenRead(Fixture(name + "-laszip.laz")))
            Assert.Equal(1, LazHead(s).Vlr.Items.Single(i => i.Type == LazItem.WavePacket13).Version);
        var (a, _) = Records(Fixture(name + "-laszip.laz"));
        var (b, _) = Records(Fixture(name + ".las"));
        Assert.Equal(b.Count, a.Count);
        for (int i = 0; i < a.Count; i++) Assert.True(a[i].AsSpan().SequenceEqual(b[i]), $"record {i} differs");
        var file = ModelReader.Read(Fixture(name + "-laszip.laz"));
        Assert.Contains("waveform packets are not read", file.Warnings);
        Assert.NotEmpty(file.Points!.Points);
    }

    [Fact]
    public void Layered_variable_size_chunks_decode_with_extra_bytes()
    {
        // The generator made this one from seed 105 like las14-f7, so its points are the same.
        var (a, _) = Records(Fixture("las14-f7-varchunks.laz"));
        var (b, _) = Records(Fixture("las14-f7.las"));
        Assert.Equal(b.Count, a.Count);
        for (int i = 0; i < a.Count; i++) Assert.True(a[i].AsSpan().SequenceEqual(b[i]), $"record {i} differs");
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void The_reader_gives_the_same_points_and_colours_for_LAS_and_LAZ(string name)
    {
        foreach (bool keep in new[] { true, false })
        {
            var o = new ModelReadOptions { KeepNoise = keep, KeepWithheld = keep };
            var las = ModelReader.Read(Fixture(name + ".las"), o);
            var laz = ModelReader.Read(Fixture(name + ".laz"), o);
            Assert.Equal(ModelFileFormat.Las, las.Format);
            Assert.Equal(ModelFileFormat.Laz, laz.Format);
            Assert.Equal(las.Points!.Points, laz.Points!.Points);
            Assert.Equal(las.Points.Colors, laz.Points.Colors);
            Assert.Equal(las.Warnings, laz.Warnings);
            Assert.True(laz.Las!.Compressed);
            Assert.False(las.Las!.Compressed);
        }
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Scale_offset_noise_withheld_and_colours_follow_the_records(string name)
    {
        var (records, format) = Records(Fixture(name + ".las"));
        bool legacy = format < 6;
        var file = ModelReader.Read(Fixture(name + ".laz"));
        var info = file.Las!;
        Assert.Equal(format, info.PointFormat);
        Assert.Equal(400, info.PointCount);
        Assert.Equal(new CaveVector3(0.001, 0.001, 0.001), info.Scale);
        Assert.Equal(new CaveVector3(5000, 7000, 400), info.Offset);
        Assert.Equal(name[3..5] switch { "12" => "1.2", "13" => "1.3", _ => "1.4" }, info.Version);

        var expected = new List<CaveVector3>();
        var expectedColours = new List<CaveColor>();
        int noise = 0, withheld = 0;
        int rgbAt = format switch { 2 => 20, 3 or 5 => 28, 7 or 8 => 30, _ => -1 };
        foreach (var r in records)
        {
            int cls = legacy ? r[15] & 0x1F : r[16];
            bool held = legacy ? (r[15] & 0x80) != 0 : (r[15] & 4) != 0;
            if (cls is 7 or 18) { noise++; continue; }
            if (held) { withheld++; continue; }
            expected.Add(new CaveVector3(
                BitConverter.ToInt32(r, 0) * 0.001 + 5000, BitConverter.ToInt32(r, 4) * 0.001 + 7000, BitConverter.ToInt32(r, 8) * 0.001 + 400));
            if (rgbAt >= 0)
                expectedColours.Add(new CaveColor((byte)(BitConverter.ToUInt16(r, rgbAt) >> 8), (byte)(BitConverter.ToUInt16(r, rgbAt + 2) >> 8), (byte)(BitConverter.ToUInt16(r, rgbAt + 4) >> 8)));
        }
        Assert.True(noise > 10 && withheld > 0, "the fixture should have noise and withheld points");
        Assert.Equal(noise, info.NoiseDropped);
        Assert.Equal(withheld, info.WithheldDropped);
        Assert.Equal(expected.Count, info.PointsKept);
        Assert.Equal(expected, file.Points!.Points);
        if (rgbAt >= 0) Assert.Equal(expectedColours, file.Points.Colors);
        else Assert.Null(file.Points.Colors);
        Assert.Contains(file.Warnings, w => w.StartsWith($"dropped {noise} noise points", StringComparison.Ordinal));
        Assert.Contains(file.Warnings, w => w.StartsWith($"dropped {withheld} withheld points", StringComparison.Ordinal));
        Assert.Equal(ModelUpAxis.Z, file.UpAxisHint);
    }

    [Theory]
    [InlineData("las12-f1.laz", new long[] { 150, 150, 100 })]
    [InlineData("las14-f8.laz", new long[] { 150, 150, 100 })]
    [InlineData("las13-f3-varchunks.laz", new long[] { 50, 170, 1, 179 })]
    [InlineData("las14-f7-varchunks.laz", new long[] { 120, 30, 250 })]
    public void The_chunk_table_lists_the_chunks(string name, long[] expected)
    {
        using var s = File.OpenRead(Fixture(name));
        var (vlr, dataStart) = LazHead(s);
        var chunks = LazDecompressor.ReadChunks(s, vlr, dataStart, 400)!;
        Assert.Equal(expected, chunks.Select(c => c.Points));
        Assert.Equal(dataStart + 8, chunks[0].Offset);
        for (int i = 1; i < chunks.Count; i++) Assert.Equal(chunks[i - 1].Offset + chunks[i - 1].Bytes, chunks[i].Offset);
        // More points than the chunks listed hold: read in order instead.
        Assert.Null(LazDecompressor.ReadChunks(s, vlr, dataStart, 451));
    }

    private static (LazVlr Vlr, long DataStart) LazHead(Stream s)
    {
        var head = new byte[227];
        s.ReadExactly(head);
        long dataStart = BitConverter.ToUInt32(head, 96);
        int vlrs = (int)BitConverter.ToUInt32(head, 100);
        long at = BitConverter.ToUInt16(head, 94);
        for (int i = 0; i < vlrs; i++)
        {
            var vh = new byte[54];
            s.Position = at;
            s.ReadExactly(vh);
            int length = BitConverter.ToUInt16(vh, 20);
            if (System.Text.Encoding.ASCII.GetString(vh, 2, 16).TrimEnd('\0') == LazVlr.UserId)
            {
                var data = new byte[length];
                s.ReadExactly(data);
                return (LazVlr.Parse(data), dataStart);
            }
            at += 54 + length;
        }
        throw new InvalidOperationException("no LASzip VLR");
    }

    public static TheoryData<string> LazFiles => new()
    {
        "las12-f0.laz", "las12-f1.laz", "las12-f2.laz", "las13-f3.laz", "las14-f6.laz", "las14-f7.laz", "las14-f8.laz",
        "las13-f3-varchunks.laz", "las14-f7-varchunks.laz", "passage.laz",
        "las13-f4.laz", "las13-f5.laz", "las13-f4-laszip.laz", "las13-f5-laszip.laz",
    };

    [Theory]
    [MemberData(nameof(LazFiles))]
    public void Chunks_decoded_at_once_give_what_reading_in_order_gives(string name)
    {
        foreach (bool keep in new[] { false, true })
            foreach (double spacing in new[] { 0.0, 0.05 })
            {
                ModelFile Read(int threads) => ModelReader.Read(Fixture(name),
                    new ModelReadOptions { KeepNoise = keep, KeepWithheld = !keep, PointSpacing = spacing, DecodeThreads = threads });
                var inOrder = Read(1);
                foreach (int threads in new[] { 0, 2, 3 })
                {
                    var atOnce = Read(threads);
                    Assert.Equal(inOrder.Points!.Points, atOnce.Points!.Points);
                    Assert.Equal(inOrder.Points.Colors, atOnce.Points.Colors);
                    Assert.Equal(inOrder.Warnings, atOnce.Warnings);
                    Assert.Equal(inOrder.Las, atOnce.Las);
                }
            }
    }

    [Fact]
    public void A_corrupt_chunk_decoded_at_once_is_a_format_error()
    {
        var data = File.ReadAllBytes(Fixture("las14-f8.laz"));
        using (var s = new MemoryStream(data))
        {
            var (vlr, dataStart) = LazHead(s);
            var chunks = LazDecompressor.ReadChunks(s, vlr, dataStart, 400)!;
            // Overwrite the second chunk: its point count and layer sizes now run past its bytes.
            var c = chunks[1];
            for (int i = 0; i < c.Bytes; i++) data[c.Offset + i] = 0xFF;
        }
        var ex = Assert.Throws<CaveFileFormatException>(() => ModelReader.Read(new MemoryStream(data), ModelFileFormat.Laz, new ModelReadOptions { DecodeThreads = 2 }));
        output.WriteLine(ex.Message);
    }

    [Fact]
    public void A_WKT_coordinate_system_gives_the_EPSG_code_and_metres()
    {
        var file = ModelReader.Read(Fixture("las14-f6.laz"));
        Assert.True(file.UnitsKnown);
        Assert.Equal(1.0, file.MetresPerUnit);
        Assert.Equal("EPSG:32634", file.CoordinateSystem);
        Assert.Equal(32634, file.Las!.Epsg);
        Assert.Equal("metre", file.Las.Unit);
        Assert.Equal("WKT", file.Las.CoordinateSystemSource);
        Assert.Equal("Invented grid", file.Las.CoordinateSystemName);

        var plain = ModelReader.Read(Fixture("las12-f0.las"));
        Assert.False(plain.UnitsKnown);
        Assert.Null(plain.CoordinateSystem);
    }

    [Theory]
    [InlineData(9001, 1.0, "metre")]
    [InlineData(9002, 0.3048, "foot")]
    [InlineData(9003, 1200.0 / 3937.0, "US survey foot")]
    public void GeoTIFF_keys_give_the_unit(int code, double metres, string unit)
    {
        var b = new LasBuilder { Format = 1 };
        b.Vlrs.Add(("LASF_Projection", 34735, LasBuilder.GeoKeys(2264, code)));
        for (int i = 0; i < 20; i++) b.Points.Add(new(i * 100, 0, 0));
        var file = ReadBytes(b.Build(), ModelFileFormat.Las);
        Assert.True(file.UnitsKnown);
        Assert.Equal(metres, file.MetresPerUnit!.Value, 12);
        Assert.Equal(unit, file.Las!.Unit);
        Assert.Equal(2264, file.Las.Epsg);
        Assert.Equal("EPSG:2264", file.CoordinateSystem);
    }

    [Fact]
    public void A_stated_foot_scales_the_model_and_drops_the_coordinate_system()
    {
        var b = new LasBuilder { Format = 0, Scale = [0.01, 0.01, 0.01] };
        b.Vlrs.Add(("LASF_Projection", 34735, LasBuilder.GeoKeys(2264, 9003)));
        for (int i = 0; i <= 100; i++) b.Points.Add(new(i * 100, (i % 7) * 100, (i % 5) * 100)); // 0..100 ft
        var path = WriteBytes("feet.las", b.Build());
        var session = MeshSurveySession.Open(path, new InputOptions { PointSpacing = 0 });
        Assert.False(session.Model.Report.UnitsGuessed);
        Assert.Equal(ModelLengthUnit.Feet, session.Model.Report.Units);
        Assert.Equal(1200.0 / 3937.0, session.Model.Scale, 15);
        Assert.Equal(100 * 1200.0 / 3937.0, session.Model.Bounds.Size.X, 9);
        Assert.Equal("EPSG:2264", session.SourceCoordinateSystem);
        Assert.Null(session.CoordinateSystemFor(new InputOptions())); // feet → metres: no longer that grid
        Assert.Equal("UTM34N", session.CoordinateSystemFor(new InputOptions { CoordinateSystem = "UTM34N" }));
    }

    [Fact]
    public void Versions_one_zero_to_one_four_with_EVLRs_and_the_64_bit_count()
    {
        foreach (int minor in new[] { 0, 1, 2, 3, 4 })
        {
            var b = new LasBuilder { Minor = minor, Format = minor == 4 ? 6 : 1, Offset = [100, 200, 300], LegacyCountZero = minor == 4, WktFlag = minor == 4 };
            if (minor == 4) b.Evlrs.Add(("LASF_Projection", 2112, "PROJCS[\"x\",UNIT[\"foot\",0.3048],AUTHORITY[\"EPSG\",\"2264\"]]\0"u8.ToArray()));
            for (int i = 0; i < 50; i++) b.Points.Add(new(i, 2 * i, -i));
            var file = ReadBytes(b.Build(), ModelFileFormat.Las);
            Assert.Equal($"1.{minor}", file.Las!.Version);
            Assert.Equal(50, file.Points!.Points.Count);
            var last = file.Points.Points[49];
            Assert.Equal(100.49, last.X, 9);
            Assert.Equal(200.98, last.Y, 9);
            Assert.Equal(299.51, last.Z, 9);
            if (minor == 4)
            {
                Assert.Equal(0.3048, file.MetresPerUnit);
                Assert.Equal(2264, file.Las.Epsg);
            }
        }
    }

    [Fact]
    public void WKT2_and_compound_systems_give_the_horizontal_code_and_unit()
    {
        const string wkt2 = "PROJCRS[\"Invented / grid\",BASEGEOGCRS[\"WGS 84\",DATUM[\"World Geodetic System 1984\",ELLIPSOID[\"WGS 84\",6378137,298.257223563,LENGTHUNIT[\"metre\",1]]],"
            + "ANGLEUNIT[\"degree\",0.0174532925199433]],CONVERSION[\"t\",METHOD[\"Transverse Mercator\"],PARAMETER[\"False easting\",500000,LENGTHUNIT[\"metre\",1]]],"
            + "CS[Cartesian,2],AXIS[\"easting\",east,ORDER[1],LENGTHUNIT[\"US survey foot\",0.304800609601219]],AXIS[\"northing\",north,ORDER[2],LENGTHUNIT[\"US survey foot\",0.304800609601219]],"
            + "ID[\"EPSG\",6543]]";
        const string compound = "COMPD_CS[\"c\",PROJCS[\"p\",GEOGCS[\"g\",UNIT[\"degree\",0.0174532925199433]],UNIT[\"metre\",1],AUTHORITY[\"EPSG\",\"32635\"]],"
            + "VERT_CS[\"v\",VERT_DATUM[\"d\",2005],UNIT[\"metre\",1]],AUTHORITY[\"EPSG\",\"9999\"]]";
        foreach (var (wkt, epsg, metres) in new[] { (wkt2, 6543, 0.304800609601219), (compound, 32635, 1.0) })
        {
            var b = new LasBuilder { Minor = 4, Format = 6, WktFlag = true };
            b.Vlrs.Add(("LASF_Projection", 2112, System.Text.Encoding.UTF8.GetBytes(wkt + "\0")));
            for (int i = 0; i < 5; i++) b.Points.Add(new(i, i, i));
            var file = ReadBytes(b.Build(), ModelFileFormat.Las);
            Assert.Equal(epsg, file.Las!.Epsg);
            Assert.Equal(metres, file.MetresPerUnit);
        }
    }

    [Fact]
    public void Eight_bit_values_in_the_colour_fields_are_taken_as_they_are()
    {
        var b = new LasBuilder { Format = 2 };
        b.Points.Add(new(0, 0, 0, R: 10, G: 200, B: 255));
        b.Points.Add(new(1, 0, 0, R: 0, G: 1, B: 2));
        var file = ReadBytes(b.Build(), ModelFileFormat.Las);
        Assert.Equal([new CaveColor(10, 200, 255), new CaveColor(0, 1, 2)], file.Points!.Colors!);
    }

    [Fact]
    public void Thinning_keeps_the_first_point_of_each_cell()
    {
        var b = new LasBuilder { Format = 0, Scale = [0.001, 0.001, 0.001] };
        // A 1 m × 1 m grid of points 1 cm apart (10 201 points), then the same grid again.
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i <= 100; i++)
                for (int j = 0; j <= 100; j++)
                    b.Points.Add(new(i * 10 + 1, j * 10 + 1, 0, Class: (byte)(pass == 0 ? 1 : 2)));
        var data = b.Build();
        var all = ReadBytes(data, ModelFileFormat.Las);
        Assert.Equal(2 * 101 * 101, all.Points!.Points.Count);

        var thin = ModelReader.Read(new MemoryStream(data), ModelFileFormat.Las, new ModelReadOptions { PointSpacing = 0.05 });
        Assert.Equal(21 * 21, thin.Points!.Points.Count);          // cells of 5 cm over 1.01 m
        Assert.Equal(2 * 101 * 101 - 21 * 21, thin.Las!.ThinnedOut);
        Assert.Equal(2 * 101 * 101, thin.Las.PointsRead);
        Assert.Contains(thin.Warnings, w => w.StartsWith("kept 441 of 20,402 points", StringComparison.Ordinal));
        // The first pass's points are kept: the same set whichever way it is read.
        var again = ModelReader.Read(new MemoryStream(data), ModelFileFormat.Las, new ModelReadOptions { PointSpacing = 0.05 });
        Assert.Equal(thin.Points.Points, again.Points!.Points);
        Assert.All(thin.Points.Points, p => Assert.True(Math.Round(p.X * 1000) % 50 == 1 && Math.Round(p.Y * 1000) % 50 == 1));

        // In file units: with a stated unit of 1 cm the same 5 cm spacing is 5 file units.
        var cm = ModelReader.Read(new MemoryStream(data), ModelFileFormat.Las, new ModelReadOptions { PointSpacing = 0.05, MetresPerUnit = 0.01 });
        Assert.Single(cm.Points!.Points);

        // Other point clouds are thinned after reading.
        var xyz = ReadText("0 0 0\n0.001 0 0\n0.5 0 0\n", ModelFileFormat.Xyz);
        Assert.Equal(3, xyz.Points!.Points.Count);
        var thinXyz = ModelReader.Read(new MemoryStream("0 0 0\n0.001 0 0\n0.5 0 0\n"u8.ToArray()), ModelFileFormat.Xyz, new ModelReadOptions { PointSpacing = 0.1 });
        Assert.Equal(2, thinXyz.Points!.Points.Count);
    }

    [Theory]
    [InlineData("las12-f2.laz")]
    [InlineData("las13-f3.laz")]
    [InlineData("las14-f7.laz")]
    [InlineData("las14-f8.laz")]
    [InlineData("las13-f3-varchunks.laz")]
    [InlineData("las13-f5.laz")]
    [InlineData("las12-f1.las")]
    public void A_truncated_file_throws(string name)
    {
        var data = File.ReadAllBytes(Fixture(name));
        foreach (double keep in new[] { 0.95, 0.7, 0.4 })
        {
            var cut = data.AsSpan(0, (int)(data.Length * keep)).ToArray();
            var ex = Assert.Throws<CaveFileFormatException>(() => ModelReader.Read(new MemoryStream(cut), ModelFileFormat.Laz));
            output.WriteLine($"{name} at {keep:P0}: {ex.Message}");
        }
        Assert.Throws<CaveFileFormatException>(() => ModelReader.Read(new MemoryStream(data.AsSpan(0, 200).ToArray()), ModelFileFormat.Las));
    }

    [Fact]
    public void Corrupt_bytes_never_escape_as_anything_but_a_format_error()
    {
        var data = File.ReadAllBytes(Fixture("las14-f8.laz"));
        var random = new Random(7);
        int failures = 0;
        for (int trial = 0; trial < 200; trial++)
        {
            var bad = (byte[])data.Clone();
            for (int k = 0; k < 4; k++) bad[random.Next(400, bad.Length)] ^= (byte)random.Next(1, 256);
            try { ModelReader.Read(new MemoryStream(bad), ModelFileFormat.Laz); }
            catch (CaveFileFormatException) { failures++; }
        }
        output.WriteLine($"{failures} of 200 corrupted files were refused; the rest decoded to other points");
    }

    [Fact]
    public void Format_detection_by_signature_and_extension()
    {
        var las = WriteBytes("a.bin", File.ReadAllBytes(Fixture("las12-f0.las")));
        var laz = WriteBytes("b.bin", File.ReadAllBytes(Fixture("las14-f6.laz")));
        var lasNamedLaz = WriteBytes("c.laz", File.ReadAllBytes(Fixture("las12-f0.las")));
        var garbageLas = WriteBytes("d.las", [1, 2, 3, 4, 5]);
        var garbageLaz = WriteBytes("e.LAZ", [9, 9, 9]);
        Assert.True(ModelReader.TryDetectFormat(las, out var f)); Assert.Equal(ModelFileFormat.Las, f);
        Assert.True(ModelReader.TryDetectFormat(laz, out f)); Assert.Equal(ModelFileFormat.Laz, f);
        Assert.True(ModelReader.TryDetectFormat(lasNamedLaz, out f)); Assert.Equal(ModelFileFormat.Las, f);
        Assert.True(ModelReader.TryDetectFormat(garbageLas, out f)); Assert.Equal(ModelFileFormat.Las, f);
        Assert.True(ModelReader.TryDetectFormat(garbageLaz, out f)); Assert.Equal(ModelFileFormat.Laz, f);
        Assert.Throws<CaveFileFormatException>(() => ModelReader.Read(garbageLas));
        Assert.Equal(400, ModelReader.Read(lasNamedLaz, new ModelReadOptions { KeepNoise = true, KeepWithheld = true }).Points!.Points.Count);
    }

    [Fact]
    public void A_LAZ_passage_becomes_a_survey()
    {
        var o = PlanTests.Base with { Input = new InputOptions(), Void = new VoidOptions { VoxelSize = 0.15, HoleClosing = 0.2 } };
        var session = MeshSurveySession.Open(Fixture("passage.laz"), o.Input);
        Assert.Equal(ModelFileFormat.Laz, session.SourceFormat);
        Assert.Equal(ModelLengthUnit.Metres, session.Model.Report.Units);
        var inspect = session.Inspect(o);
        Assert.True(inspect.IsPointCloud);
        Assert.Equal(6, inspect.Las!.PointFormat);
        Assert.InRange(inspect.Size.X, 13.5, 14.0); // 11 m of tube and two 1.4 m caps
        var prepared = session.Prepare(o);
        Assert.Equal(1, prepared.VoidReport.Components);
        var survey = session.Plan(prepared, o);
        Assert.True(survey.Legs.Count >= 2);
        Assert.Equal(0, survey.Report.Plan.BlockedLegs);
        Assert.InRange(survey.Length, 8, 14);
        // The stations stand in the file's own frame: along x from 5000, near y 7000 and z 400.
        Assert.All(survey.Stations, s => Assert.InRange(s.Position.X, 4998.5, 5012.5));
        Assert.All(survey.Stations, s => Assert.InRange(s.Position.Y, 6998.6, 7001.4));
    }

    private static LazVlr Vlr(params (int Type, int Size, int Version)[] items)
    {
        var data = new byte[34 + 6 * items.Length];
        data[0] = 2; // point-wise, chunked
        data[4] = 2; data[5] = 2;
        BitConverter.GetBytes(50_000u).CopyTo(data, 12);
        BitConverter.GetBytes((ushort)items.Length).CopyTo(data, 32);
        for (int i = 0; i < items.Length; i++)
        {
            BitConverter.GetBytes((ushort)items[i].Type).CopyTo(data, 34 + 6 * i);
            BitConverter.GetBytes((ushort)items[i].Size).CopyTo(data, 36 + 6 * i);
            BitConverter.GetBytes((ushort)items[i].Version).CopyTo(data, 38 + 6 * i);
        }
        return LazVlr.Parse(data);
    }

    [Fact]
    public void LASzip_1_files_are_refused_with_what_to_do()
    {
        var stream = new MemoryStream(new byte[64]);
        // LASzip 1 (2011): version 1 of the point-wise items.
        var old = Vlr((LazItem.Point10, 20, 1), (LazItem.GpsTime11, 8, 1));
        var ex = Assert.Throws<CaveFileFormatException>(() => new LazDecompressor(stream, old, decodeAll: false));
        Assert.Contains("POINT10 version 1", ex.Message);
        Assert.Contains("compress it again", ex.Message);
    }

    [Fact]
    public void A_session_keeps_noise_and_withheld_points_when_asked()
    {
        var path = Fixture("las14-f8.laz");
        var dropped = MeshSurveySession.Open(path, new InputOptions { PointSpacing = 0 }).SourceLas!;
        Assert.True(dropped.NoiseDropped > 0 && dropped.WithheldDropped > 0);
        var noise = MeshSurveySession.Open(path, new InputOptions { PointSpacing = 0, KeepNoise = true }).SourceLas!;
        Assert.Equal(0, noise.NoiseDropped);
        Assert.True(noise.PointsKept > dropped.PointsKept);
        Assert.Equal(400, noise.PointsKept + noise.WithheldDropped);
        var all = MeshSurveySession.Open(path, new InputOptions { PointSpacing = 0, KeepNoise = true, KeepWithheld = true }).SourceLas!;
        Assert.Equal(400, all.PointsKept);
    }

    [Fact]
    public void The_file_coordinate_system_is_written_with_the_fix()
    {
        var session = MeshSurveySession.Open(Fixture("las14-f6.laz"));
        Assert.Equal("EPSG:32634", session.CoordinateSystemFor(new InputOptions()));
        var turned = MeshSurveySession.Open(Fixture("las14-f6.laz"), new InputOptions { NorthRotation = 10 });
        Assert.Null(turned.CoordinateSystemFor(new InputOptions { NorthRotation = 10 }));
        Assert.Equal("EPSG:32634", session.Inspect().CoordinateSystem);
    }

    [Fact]
    public void Decoding_is_fast_enough()
    {
        // The passage fixture, decoded repeatedly: a sanity bound, far below the measured rate.
        var path = Fixture("passage.laz");
        ModelReader.Read(path);
        var sw = Stopwatch.StartNew();
        long points = 0;
        while (sw.Elapsed.TotalSeconds < 1) points += ModelReader.Read(path).Las!.PointsRead;
        double rate = points / sw.Elapsed.TotalSeconds;
        output.WriteLine($"{rate:N0} points/s (layered LAZ, small file)");
        Assert.True(rate > 200_000, $"only {rate:N0} points/s");
    }

    /// <summary>Set THIDE_LAS_PERF_FILE to a large LAS/LAZ to measure the decode rate on it, and
    /// THIDE_LAS_PERF_SHA256 to the SHA-256 of its uncompressed point records to check the decoder on
    /// it (the test does nothing otherwise).</summary>
    [Fact]
    public void Large_file_decode_rate_when_asked()
    {
        var path = Environment.GetEnvironmentVariable("THIDE_LAS_PERF_FILE");
        if (string.IsNullOrEmpty(path)) return;
        if (Environment.GetEnvironmentVariable("THIDE_LAS_PERF_SHA256") is { Length: > 0 } expected)
        {
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var sw0 = Stopwatch.StartNew();
            long n = 0;
            using (var s = File.OpenRead(path)) LasReader.ForEachRecord(s, r => { sha.AppendData(r); n++; });
            Assert.Equal(expected, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant());
            output.WriteLine($"{n:N0} records, every field, match the expected digest ({n / sw0.Elapsed.TotalSeconds:N0} records/s)");
        }
        foreach (double spacing in new[] { 0.0, 0.02 })
        foreach (int threads in new[] { 1, 0 })
        {
            var sw = Stopwatch.StartNew();
            var file = ModelReader.Read(path, new ModelReadOptions { PointSpacing = spacing, DecodeThreads = threads });
            sw.Stop();
            var info = file.Las!;
            output.WriteLine($"{Path.GetFileName(path)} spacing {spacing}, {(threads == 1 ? "one thread" : "all processors")}: {info.PointsRead:N0} read, {info.PointsKept:N0} kept in {sw.Elapsed.TotalSeconds:0.00} s "
                + $"= {info.PointsRead / sw.Elapsed.TotalSeconds:N0} points/s; managed heap {GC.GetTotalMemory(false) / 1048576.0:N0} MiB");
        }
    }
}
