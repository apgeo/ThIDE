// Writes small uncompressed LAS files for the reader, CLI and MCP tests: any version 1.0-1.4, any point format,
// VLRs and EVLRs, the legacy or the 64-bit point count. Only the fields the reader looks at are
// filled (position, classification, withheld, colour); the rest of each record is zero.

using System.Buffers.Binary;
using System.Text;

namespace Therion.MeshSurvey.Tests.Synthetic;

internal sealed class LasBuilder
{
    public record struct Pt(int X, int Y, int Z, byte Class = 1, bool Withheld = false, ushort R = 0, ushort G = 0, ushort B = 0);

    public int Minor { get; init; } = 2;
    public int Format { get; init; }
    public double[] Scale { get; init; } = [0.01, 0.01, 0.01];
    public double[] Offset { get; init; } = [0, 0, 0];
    public List<Pt> Points { get; } = [];
    public List<(string User, ushort Id, byte[] Data)> Vlrs { get; } = [];
    public List<(string User, ushort Id, byte[] Data)> Evlrs { get; } = [];
    public bool WktFlag { get; init; }
    /// <summary>1.4: leave the legacy 32-bit count at zero (as for more than 4 billion points).</summary>
    public bool LegacyCountZero { get; init; }
    public int ExtraBytes { get; init; }

    private static readonly int[] BaseLength = [20, 28, 26, 34, 57, 63, 30, 36, 38, 59, 67];

    public int RecordLength => BaseLength[Format] + ExtraBytes;

    public byte[] Build()
    {
        int headerSize = Minor switch { <= 2 => 227, 3 => 235, _ => 375 };
        var vlrBytes = new MemoryStream();
        foreach (var (user, id, data) in Vlrs)
        {
            var h = new byte[54];
            Encoding.ASCII.GetBytes(user).CopyTo(h, 2);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(18), id);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(20), (ushort)data.Length);
            vlrBytes.Write(h);
            vlrBytes.Write(data);
        }
        int offset = headerSize + (int)vlrBytes.Length;
        int rec = RecordLength;
        var head = new byte[headerSize];
        "LASF"u8.CopyTo(head);
        if (WktFlag) BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(6), 16);
        head[24] = 1;
        head[25] = (byte)Minor;
        Encoding.ASCII.GetBytes("ThIDE tests").CopyTo(head, 58);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(94), (ushort)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(96), (uint)offset);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(100), (uint)Vlrs.Count);
        head[104] = (byte)Format;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(105), (ushort)rec);
        if (!LegacyCountZero) BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(107), (uint)Points.Count);
        for (int i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(131 + 8 * i), Scale[i]);
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(155 + 8 * i), Offset[i]);
        }
        if (Points.Count > 0)
        {
            double Coord(int axis, Func<Pt, int> f, bool max) =>
                (max ? Points.Max(f) : Points.Min(f)) * Scale[axis] + Offset[axis];
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(179), Coord(0, p => p.X, true));
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(187), Coord(0, p => p.X, false));
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(195), Coord(1, p => p.Y, true));
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(203), Coord(1, p => p.Y, false));
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(211), Coord(2, p => p.Z, true));
            BinaryPrimitives.WriteDoubleLittleEndian(head.AsSpan(219), Coord(2, p => p.Z, false));
        }
        long evlrStart = offset + (long)rec * Points.Count;
        if (Minor >= 4)
        {
            if (Evlrs.Count > 0)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(235), (ulong)evlrStart);
                BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(243), (uint)Evlrs.Count);
            }
            BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(247), (ulong)Points.Count);
        }

        var output = new MemoryStream();
        output.Write(head);
        vlrBytes.WriteTo(output);
        var r = new byte[rec];
        bool legacy = Format < 6;
        foreach (var p in Points)
        {
            Array.Clear(r);
            BinaryPrimitives.WriteInt32LittleEndian(r, p.X);
            BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(4), p.Y);
            BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(8), p.Z);
            if (legacy)
            {
                r[14] = 1 | 1 << 3;
                r[15] = (byte)(p.Class & 0x1F | (p.Withheld ? 0x80 : 0));
            }
            else
            {
                r[14] = 1 | 1 << 4;
                r[15] = (byte)(p.Withheld ? 0x04 : 0);
                r[16] = p.Class;
            }
            int rgb = Format switch { 2 => 20, 3 or 5 => 28, 7 or 8 or 10 => 30, _ => -1 };
            if (rgb >= 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(rgb), p.R);
                BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(rgb + 2), p.G);
                BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(rgb + 4), p.B);
            }
            output.Write(r);
        }
        foreach (var (user, id, data) in Evlrs)
        {
            var h = new byte[60];
            Encoding.ASCII.GetBytes(user).CopyTo(h, 2);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(18), id);
            BinaryPrimitives.WriteUInt64LittleEndian(h.AsSpan(20), (ulong)data.Length);
            output.Write(h);
            output.Write(data);
        }
        return output.ToArray();
    }

    /// <summary>A LAS 1.2 (format 0) of the vertices of a cave's surface mesh, in millimetre steps.</summary>
    public static byte[] FromCave(SyntheticCave cave, double spacing = 0.15)
    {
        var b = new LasBuilder { Format = 0, Scale = [0.001, 0.001, 0.001], Offset = [1000, 2000, 300] };
        foreach (var v in cave.Mesh(spacing).Vertices)
            b.Points.Add(new((int)Math.Round(v.X * 1000), (int)Math.Round(v.Y * 1000), (int)Math.Round(v.Z * 1000)));
        return b.Build();
    }

    /// <summary>A GeoKeyDirectory VLR body: projected CS <paramref name="epsg"/>, linear unit
    /// <paramref name="unitCode"/> (9001 metre, 9002 foot, 9003 US survey foot).</summary>
    public static byte[] GeoKeys(int epsg, int unitCode)
    {
        ushort[] keys = [1, 1, 0, 3, 1024, 0, 1, 1, 3072, 0, 1, (ushort)epsg, 3076, 0, 1, (ushort)unitCode];
        var b = new byte[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2 * i), keys[i]);
        return b;
    }
}
