// LAS (1.0-1.4, point formats 0-10) and LAZ point-cloud reader. Streams the points (the file is never
// held whole in memory), applies the header's scale and offset, drops noise (classes 7 and 18) and
// withheld points unless asked to keep them, and can keep only one point per cell of a given size
// as it reads, so a scan of hundreds of millions of points fits. Colours become 8-bit. The CRS
// (an OGC WKT or GeoTIFF-keys VLR or EVLR) gives the EPSG code and the length unit when it states
// them. Up is +Z. LAZ is decompressed by the LASzip port in Laz/ (Apache-2.0).

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;
using Therion.CaveGeometry.Laz;

namespace Therion.CaveGeometry;

/// <summary>What a LAS or LAZ file's header and VLRs say, and what reading it kept.</summary>
public sealed record LasFileInfo
{
    /// <summary>"1.2", "1.4" …</summary>
    public required string Version { get; init; }
    public required int PointFormat { get; init; }
    public required int RecordLength { get; init; }
    /// <summary>LAZ: the points are LASzip-compressed.</summary>
    public bool Compressed { get; init; }
    /// <summary>For LAZ: the compressor, its version and the chunking ("layered, LASzip 2.2r0, chunks of 50000").</summary>
    public string? Compression { get; init; }
    /// <summary>The point count the header gives.</summary>
    public required long PointCount { get; init; }
    public required CaveVector3 Scale { get; init; }
    public required CaveVector3 Offset { get; init; }
    /// <summary>The bounds the header gives (file units).</summary>
    public required BoundingBox HeaderBounds { get; init; }
    public bool HasColors { get; init; }
    public string? GeneratingSoftware { get; init; }

    /// <summary>The EPSG code of the (horizontal) coordinate system, when the file gives one.</summary>
    public int? Epsg { get; init; }
    public string? CoordinateSystemName { get; init; }
    /// <summary>Where the CRS came from: "WKT" or "GeoTIFF keys"; null when the file has none.</summary>
    public string? CoordinateSystemSource { get; init; }
    /// <summary>"metre", "foot", "US survey foot" … when the CRS states it.</summary>
    public string? Unit { get; init; }
    public string? VerticalUnit { get; init; }

    /// <summary>Points read from the file.</summary>
    public long PointsRead { get; init; }
    public long NoiseDropped { get; init; }
    public long WithheldDropped { get; init; }
    /// <summary>Points left out by the thinning (<see cref="ModelReadOptions.PointSpacing"/>).</summary>
    public long ThinnedOut { get; init; }
    public long PointsKept { get; init; }
    /// <summary>The thinning cell in file units (0 = none).</summary>
    public double ThinningCell { get; init; }
}

/// <summary>Reads LAS and LAZ files into a <see cref="CavePointCloud"/>.</summary>
public static class LasReader
{
    private const int MinHeaderSize = 227;
    private static readonly int[] BaseRecordLength = [20, 28, 26, 34, 57, 63, 30, 36, 38, 59, 67];

    /// <summary>True when the bytes start with the "LASF" signature.</summary>
    public static bool IsLas(ReadOnlySpan<byte> head) => head.Length >= 4 && head[0] == 'L' && head[1] == 'A' && head[2] == 'S' && head[3] == 'F';

    /// <summary>True when a LAS header's point format byte marks LASzip compression (bit 7 or 6).</summary>
    public static bool IsCompressed(ReadOnlySpan<byte> head) => head.Length > 104 && (head[104] & 0xC0) != 0;

    /// <summary>Reads a LAS or LAZ from the stream's current position (where "LASF" starts). The stream
    /// must be seekable.</summary>
    /// <exception cref="CaveFileFormatException">The file is malformed, truncated or uses something
    /// not supported (LAZ with waveform packets in point formats 4 and 5).</exception>
    public static ModelFile Read(Stream stream, ModelReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new ModelReadOptions();
        long start = stream.Position;
        var h = ReadHeader(stream, start);
        var warnings = new List<string>();

        // VLRs (and the EVLRs of 1.4): the CRS and the LASzip description.
        byte[]? wkt = null, geoKeys = null, geoDoubles = null, laszip = null;
        void Take(string user, int id, byte[] data)
        {
            if (user == "LASF_Projection")
            {
                if (id == 2112) wkt ??= data;
                else if (id == 34735) geoKeys ??= data;
                else if (id == 34736) geoDoubles ??= data;
            }
            else if (user == LazVlr.UserId && id == LazVlr.RecordId)
            {
                laszip ??= data;
            }
        }
        ReadVlrs(stream, start, h, Take);
        if (h.EvlrStart > 0 && h.EvlrCount > 0) ReadEvlrs(stream, start, h, Take);

        LasCrs? crs = null;
        if (wkt is not null && (h.WktFlag || geoKeys is null))
            crs = LasCrs.FromWkt(Encoding.UTF8.GetString(wkt).TrimEnd('\0', ' ', '\n', '\r'));
        if (crs is null && geoKeys is not null)
            crs = LasCrs.FromGeoKeys(geoKeys, geoDoubles);

        LazDecompressor? laz = null;
        string? compression = null;
        stream.Position = start + h.PointDataOffset;
        if (h.Compressed)
        {
            if (laszip is null) throw new CaveFileFormatException("LAZ: the point format is marked compressed but the file has no LASzip VLR.");
            var vlr = LazVlr.Parse(laszip);
            if (vlr.RecordSize != h.RecordLength)
                throw new CaveFileFormatException($"LAZ: the LASzip items make {vlr.RecordSize}-byte records but the header says {h.RecordLength}.");
            if (vlr.Items.Any(i => i.Type == LazItem.WavePacket14))
                warnings.Add("waveform packets are not read");
            laz = new LazDecompressor(stream, vlr, decodeAll: options.DecodeEveryField, wantColour: HasRgb(h.PointFormat));
            compression = (vlr.Compressor == 3 ? "layered" : "point-wise") + ", LASzip " + vlr.Version
                + (vlr.Compressor == 1 ? "" : vlr.VariableChunks ? ", variable-size chunks" : $", chunks of {vlr.ChunkSize}");
        }
        else
        {
            long available = stream.Length - stream.Position;
            if (h.PointCount > available / h.RecordLength)
                throw new CaveFileFormatException($"LAS: the header counts {h.PointCount:N0} points but the file holds only {available / h.RecordLength:N0} (truncated?).");
            if (h.PointFormat is 4 or 5 or 9 or 10) warnings.Add("waveform packets are not read");
        }

        double? metresPerUnit = crs?.MetresPerUnit;
        double cellMetres = options.PointSpacing;
        double cell = cellMetres > 0 ? cellMetres / (options.MetresPerUnit ?? metresPerUnit ?? 1.0) : 0;
        var result = ReadPoints(stream, h, laz, options, cell);

        if (result.Noise > 0) warnings.Add($"dropped {result.Noise:N0} noise points (classes 7 and 18)");
        if (result.Withheld > 0) warnings.Add($"dropped {result.Withheld:N0} withheld points");
        if (result.Thinned > 0)
            warnings.Add($"kept {result.Points.Count:N0} of {result.Read - result.Noise - result.Withheld:N0} points (one per {cellMetres.ToString("0.###", CultureInfo.InvariantCulture)} m cell)");
        if (crs is not null)
        {
            if (crs.Geographic) warnings.Add("the coordinates are latitude and longitude, not a projected grid: give the unit and expect a distorted model");
            if (crs.MetresPerUnit is { } hu && crs.VerticalMetresPerUnit is { } vu && Math.Abs(hu - vu) > 1e-9)
                warnings.Add($"the vertical unit ({crs.VerticalUnit}) differs from the horizontal ({crs.Unit}); the horizontal one is used for all three axes");
        }

        var info = new LasFileInfo
        {
            Version = $"{h.Major}.{h.Minor}",
            PointFormat = h.PointFormat,
            RecordLength = h.RecordLength,
            Compressed = h.Compressed,
            Compression = compression,
            PointCount = h.PointCount,
            Scale = h.Scale,
            Offset = h.Offset,
            HeaderBounds = h.Bounds,
            HasColors = result.Colors is not null,
            GeneratingSoftware = h.Software,
            Epsg = crs?.Epsg,
            CoordinateSystemName = crs?.Name,
            CoordinateSystemSource = crs?.Source,
            Unit = crs?.Unit,
            VerticalUnit = crs?.VerticalUnit,
            PointsRead = result.Read,
            NoiseDropped = result.Noise,
            WithheldDropped = result.Withheld,
            ThinnedOut = result.Thinned,
            PointsKept = result.Points.Count,
            ThinningCell = cell,
        };
        return new ModelFile
        {
            Format = h.Compressed ? ModelFileFormat.Laz : ModelFileFormat.Las,
            Points = new CavePointCloud { Points = result.Points, Colors = result.Colors },
            UpAxisHint = ModelUpAxis.Z,
            UnitsKnown = metresPerUnit is not null,
            MetresPerUnit = metresPerUnit,
            CoordinateSystem = crs?.Epsg is { } code && !crs.Geographic ? "EPSG:" + code.ToString(CultureInfo.InvariantCulture) : null,
            Las = info,
            Warnings = warnings,
        };
    }

    internal delegate void RecordAction(ReadOnlySpan<byte> record);

    /// <summary>Hands every point record over as an uncompressed file stores it (a LAZ decompressed in
    /// full, every field); returns the point format. For checking the decoder.</summary>
    internal static int ForEachRecord(Stream stream, RecordAction action)
    {
        long start = stream.Position;
        var h = ReadHeader(stream, start);
        byte[]? laszip = null;
        ReadVlrs(stream, start, h, (user, id, data) => { if (user == LazVlr.UserId && id == LazVlr.RecordId) laszip ??= data; });
        stream.Position = start + h.PointDataOffset;
        var laz = h.Compressed ? new LazDecompressor(stream, LazVlr.Parse(laszip ?? throw new CaveFileFormatException("no LASzip VLR")), decodeAll: true) : null;
        var r = new byte[h.RecordLength];
        for (long i = 0; i < h.PointCount; i++)
        {
            if (laz is null) stream.ReadExactly(r);
            else laz.Next(r);
            action(r);
        }
        return h.PointFormat;
    }

    private static bool HasRgb(int format) => format is 2 or 3 or 5 or 7 or 8 or 10;

    private static int RgbOffset(int format) => format switch
    {
        2 => 20,
        3 or 5 => 28,
        _ => 30,
    };

    // ------------------------------------------------------------------ header

    private sealed record Header
    {
        public int Major, Minor, HeaderSize, PointFormat, RecordLength;
        public long PointDataOffset, PointCount, EvlrStart;
        public uint VlrCount, EvlrCount;
        public bool Compressed, WktFlag;
        public CaveVector3 Scale, Offset;
        public BoundingBox Bounds;
        public string? Software;
    }

    private static Header ReadHeader(Stream stream, long start)
    {
        var b = new byte[375];
        int got = ReadUpTo(stream, b);
        if (got < 4 || !IsLas(b)) throw new CaveFileFormatException("LAS: the file does not start with \"LASF\".");
        if (got < MinHeaderSize) throw new CaveFileFormatException("LAS: the header is truncated.");
        var s = b.AsSpan();
        var h = new Header
        {
            Major = b[24],
            Minor = b[25],
            HeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(s[94..]),
            PointDataOffset = BinaryPrimitives.ReadUInt32LittleEndian(s[96..]),
            VlrCount = BinaryPrimitives.ReadUInt32LittleEndian(s[100..]),
            PointFormat = b[104] & 0x3F,
            Compressed = (b[104] & 0xC0) != 0,
            RecordLength = BinaryPrimitives.ReadUInt16LittleEndian(s[105..]),
            PointCount = BinaryPrimitives.ReadUInt32LittleEndian(s[107..]),
            WktFlag = (BinaryPrimitives.ReadUInt16LittleEndian(s[6..]) & 16) != 0,
            Software = Text(s.Slice(58, 32)),
        };
        if (h.Major != 1) throw new CaveFileFormatException($"LAS: version {h.Major}.{h.Minor} is not supported (1.0 to 1.4 are).");
        if (h.HeaderSize < MinHeaderSize)
            throw new CaveFileFormatException($"LAS: the header size {h.HeaderSize} is too small.");
        if (h.PointFormat > 10) throw new CaveFileFormatException($"LAS: point format {h.PointFormat} is not supported (0 to 10 are).");
        if (h.RecordLength < BaseRecordLength[h.PointFormat])
            throw new CaveFileFormatException($"LAS: {h.RecordLength}-byte records are too short for point format {h.PointFormat} ({BaseRecordLength[h.PointFormat]} bytes).");
        double D(int at) => BinaryPrimitives.ReadDoubleLittleEndian(b.AsSpan(at));
        h.Scale = new CaveVector3(D(131), D(139), D(147));
        h.Offset = new CaveVector3(D(155), D(163), D(171));
        h.Bounds = new BoundingBox(new CaveVector3(D(187), D(203), D(219)), new CaveVector3(D(179), D(195), D(211)));
        if (!(h.Scale.X != 0 && h.Scale.Y != 0 && h.Scale.Z != 0 && double.IsFinite(h.Scale.X + h.Scale.Y + h.Scale.Z + h.Offset.X + h.Offset.Y + h.Offset.Z)))
            throw new CaveFileFormatException("LAS: the header's scale or offset is not a usable number.");
        if (h.Minor >= 4 && h.HeaderSize >= 375 && got >= 375)
        {
            h.EvlrStart = (long)BinaryPrimitives.ReadUInt64LittleEndian(s[235..]);
            h.EvlrCount = BinaryPrimitives.ReadUInt32LittleEndian(s[243..]);
            long count = (long)BinaryPrimitives.ReadUInt64LittleEndian(s[247..]);
            if (count > 0 || h.PointCount == 0) h.PointCount = count;
        }
        if (h.PointCount < 0) throw new CaveFileFormatException("LAS: the point count is out of range.");
        if (h.PointDataOffset < h.HeaderSize) throw new CaveFileFormatException("LAS: the points start inside the header.");
        if (start + h.PointDataOffset > stream.Length) throw new CaveFileFormatException("LAS: the points start beyond the end of the file (truncated?).");
        return h;
    }

    private static string? Text(ReadOnlySpan<byte> s)
    {
        int n = s.IndexOf((byte)0);
        var t = Encoding.ASCII.GetString(n < 0 ? s : s[..n]).Trim();
        return t.Length == 0 ? null : t;
    }

    private static int ReadUpTo(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static void ReadVlrs(Stream stream, long start, Header h, Action<string, int, byte[]> take)
    {
        long at = start + h.HeaderSize;
        long end = start + h.PointDataOffset;
        var head = new byte[54];
        for (uint i = 0; i < h.VlrCount; i++)
        {
            if (at + 54 > end) throw new CaveFileFormatException($"LAS: VLR {i + 1} of {h.VlrCount} runs into the points.");
            stream.Position = at;
            stream.ReadExactly(head);
            string user = Text(head.AsSpan(2, 16)) ?? "";
            int id = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(18));
            int length = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(20));
            if (at + 54 + length > end) throw new CaveFileFormatException($"LAS: VLR {i + 1} ({user} {id}) runs into the points.");
            if (Wanted(user, id))
            {
                var data = new byte[length];
                stream.ReadExactly(data);
                take(user, id, data);
            }
            at += 54 + length;
        }
    }

    private static void ReadEvlrs(Stream stream, long start, Header h, Action<string, int, byte[]> take)
    {
        long at = start + h.EvlrStart;
        var head = new byte[60];
        for (uint i = 0; i < h.EvlrCount; i++)
        {
            if (at + 60 > stream.Length) return; // a truncated tail costs only the EVLRs
            stream.Position = at;
            stream.ReadExactly(head);
            string user = Text(head.AsSpan(2, 16)) ?? "";
            int id = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(18));
            long length = (long)BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(20));
            if (length < 0 || at + 60 + length > stream.Length) return;
            if (Wanted(user, id) && length < 1 << 24)
            {
                var data = new byte[length];
                stream.ReadExactly(data);
                take(user, id, data);
            }
            at += 60 + length;
        }
    }

    private static bool Wanted(string user, int id) =>
        user == "LASF_Projection" && id is 2112 or 34735 or 34736 || user == LazVlr.UserId && id == LazVlr.RecordId;

    // ------------------------------------------------------------------ points

    private sealed class PointsRead
    {
        public required List<CaveVector3> Points;
        public List<CaveColor>? Colors;
        public long Read, Noise, Withheld, Thinned;
    }

    private static PointsRead ReadPoints(Stream stream, Header h, LazDecompressor? laz, ModelReadOptions options, double cell)
    {
        long count = h.PointCount;
        int rec = h.RecordLength;
        bool legacy = h.PointFormat < 6;
        bool rgb = HasRgb(h.PointFormat) && options.ReadColors;
        int rgbAt = RgbOffset(h.PointFormat);
        var points = new List<CaveVector3>((int)Math.Min(count, cell > 0 ? 1 << 20 : 1 << 24));
        var colors16 = rgb ? new List<(ushort R, ushort G, ushort B)>(points.Capacity) : null;
        int maxChannel = 0;
        var thinner = cell > 0 ? new CellThinner(cell) : null;
        var result = new PointsRead { Points = points };

        const int Batch = 4096;
        var buffer = new byte[rec * Batch];
        var input = laz is null ? new LazInput(stream, 1 << 20) : null;
        long done = 0;
        try
        {
            while (done < count)
            {
                int n = (int)Math.Min(Batch, count - done);
                if (laz is null) input!.ReadExactly(buffer.AsSpan(0, n * rec));
                else for (int i = 0; i < n; i++) laz.Next(buffer.AsSpan(i * rec, rec));
                for (int i = 0; i < n; i++)
                {
                    var r = buffer.AsSpan(i * rec, rec);
                    int cls = legacy ? r[15] & 0x1F : r[16];
                    bool withheld = legacy ? (r[15] & 0x80) != 0 : (r[15] & 0x04) != 0;
                    if (!options.KeepNoise && cls is 7 or 18) { result.Noise++; continue; }
                    if (!options.KeepWithheld && withheld) { result.Withheld++; continue; }
                    var p = new CaveVector3(
                        BinaryPrimitives.ReadInt32LittleEndian(r) * h.Scale.X + h.Offset.X,
                        BinaryPrimitives.ReadInt32LittleEndian(r[4..]) * h.Scale.Y + h.Offset.Y,
                        BinaryPrimitives.ReadInt32LittleEndian(r[8..]) * h.Scale.Z + h.Offset.Z);
                    if (thinner is not null && !thinner.Keep(p)) { result.Thinned++; continue; }
                    if (points.Count >= Array.MaxLength - 1)
                        throw new CaveFileFormatException($"LAS: more than {points.Count:N0} points to keep; read it with a point spacing (thinning).");
                    points.Add(p);
                    if (colors16 is not null)
                    {
                        var c = r[rgbAt..];
                        ushort red = BinaryPrimitives.ReadUInt16LittleEndian(c), green = BinaryPrimitives.ReadUInt16LittleEndian(c[2..]), blue = BinaryPrimitives.ReadUInt16LittleEndian(c[4..]);
                        maxChannel = Math.Max(maxChannel, Math.Max(red, Math.Max(green, blue)));
                        colors16.Add((red, green, blue));
                    }
                }
                done += n;
                result.Read = done;
            }
        }
        catch (EndOfStreamException)
        {
            throw new CaveFileFormatException($"{(laz is null ? "LAS" : "LAZ")}: the file ends after {done:N0} of {count:N0} points (truncated?).");
        }
        catch (Exception e) when (laz is not null && e is IndexOutOfRangeException or ArgumentException or OverflowException or DivideByZeroException)
        {
            throw new CaveFileFormatException($"LAZ: the compressed data is corrupt after {done:N0} of {count:N0} points ({e.Message}).");
        }

        if (colors16 is not null && colors16.Count > 0)
        {
            // 16-bit colours as the spec says; some writers store 8-bit values in them.
            int shift = maxChannel > 255 ? 8 : 0;
            var colors = new List<CaveColor>(colors16.Count);
            foreach (var (r, g, b) in colors16) colors.Add(new CaveColor((byte)(r >> shift), (byte)(g >> shift), (byte)(b >> shift)));
            result.Colors = colors;
        }
        return result;
    }
}

/// <summary>Keeps the first point of every cube of a given size (deterministic: file order decides).</summary>
internal sealed class CellThinner(double cell)
{
    private readonly HashSet<long> _cells = [];
    private readonly HashSet<(long, long, long)> _far = [];
    private bool _haveOrigin;
    private long _oi, _oj, _ok;

    public bool Keep(CaveVector3 p)
    {
        long i = (long)Math.Floor(p.X / cell), j = (long)Math.Floor(p.Y / cell), k = (long)Math.Floor(p.Z / cell);
        if (!_haveOrigin)
        {
            (_oi, _oj, _ok) = (i, j, k);
            _haveOrigin = true;
        }
        long di = i - _oi, dj = j - _oj, dk = k - _ok;
        const long Half = 1 << 20;
        if (di is >= -Half and < Half && dj is >= -Half and < Half && dk is >= -Half and < Half)
            return _cells.Add((di + Half) << 42 | (dj + Half) << 21 | (dk + Half));
        return _far.Add((i, j, k));
    }
}
