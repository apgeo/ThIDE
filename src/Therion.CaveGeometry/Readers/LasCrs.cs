// What a LAS file says about its coordinate system: the EPSG code and the length unit, from an OGC
// WKT VLR (WKT 1 or 2) or a GeoTIFF GeoKeyDirectory VLR. Only what the model reader needs: no
// projection maths, no CRS database — a code without a stated unit leaves the unit unknown.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Therion.CaveGeometry;

/// <summary>The coordinate system a LAS file declares.</summary>
internal sealed record LasCrs
{
    public int? Epsg { get; init; }
    public string? Name { get; init; }
    /// <summary>"metre", "foot", "US survey foot", or another unit's name.</summary>
    public string? Unit { get; init; }
    /// <summary>One unit in metres, when the unit is a length.</summary>
    public double? MetresPerUnit { get; init; }
    public string? VerticalUnit { get; init; }
    public double? VerticalMetresPerUnit { get; init; }
    /// <summary>Latitude and longitude rather than a projected grid.</summary>
    public bool Geographic { get; init; }
    public required string Source { get; init; }

    public const double UsSurveyFoot = 1200.0 / 3937.0;
    public const double Foot = 0.3048;

    /// <summary>A unit by its size in metres: metre, foot, US survey foot, or the factor itself.</summary>
    public static string UnitName(double metres) =>
        Math.Abs(metres - 1) < 1e-9 ? "metre"
        : Math.Abs(metres - Foot) < 1e-9 ? "foot"
        : Math.Abs(metres - UsSurveyFoot) < 1e-9 ? "US survey foot"
        : metres.ToString("0.#########", CultureInfo.InvariantCulture) + " m";

    // ------------------------------------------------------------------ GeoTIFF keys

    /// <summary>Reads a GeoKeyDirectoryTag (34735), with the GeoDoubleParamsTag (34736) when given.</summary>
    public static LasCrs? FromGeoKeys(byte[] directory, byte[]? doubles)
    {
        doubles ??= [];
        if (directory.Length < 8) return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(6));
        int? projected = null, geographic = null, vertical = null;
        double? linear = null, verticalUnit = null;
        bool isGeographic = false;
        for (int i = 0; i < count && 8 + 8 * i + 8 <= directory.Length; i++)
        {
            var k = directory.AsSpan(8 + 8 * i);
            int id = BinaryPrimitives.ReadUInt16LittleEndian(k);
            int location = BinaryPrimitives.ReadUInt16LittleEndian(k[2..]);
            int value = BinaryPrimitives.ReadUInt16LittleEndian(k[6..]);
            double? Double() => location == 34736 && doubles.Length >= 8 * (value + 1)
                ? BinaryPrimitives.ReadDoubleLittleEndian(doubles.AsSpan(8 * value)) : null;
            switch (id)
            {
                case 1024: isGeographic = location == 0 && value == 2; break; // GTModelTypeGeoKey
                case 2048: if (location == 0) geographic = value; break;       // GeographicTypeGeoKey
                case 3072: if (location == 0) projected = value; break;        // ProjectedCSTypeGeoKey
                case 3076: if (location == 0) linear ??= EpsgUnit(value); break; // ProjLinearUnitsGeoKey
                case 3077: linear = Double() ?? linear; break;                  // ProjLinearUnitSizeGeoKey
                case 4096: if (location == 0) vertical = value; break;         // VerticalCSTypeGeoKey
                case 4099: if (location == 0) verticalUnit = EpsgUnit(value); break; // VerticalUnitsGeoKey
            }
        }
        int? epsg = projected is > 0 and < 32767 ? projected : isGeographic && geographic is > 0 and < 32767 ? geographic : null;
        if (epsg is null && linear is null && !isGeographic) return null;
        return new LasCrs
        {
            Epsg = epsg,
            Unit = linear is { } u ? UnitName(u) : null,
            MetresPerUnit = linear,
            VerticalUnit = verticalUnit is { } v ? UnitName(v) : null,
            VerticalMetresPerUnit = verticalUnit,
            Geographic = isGeographic,
            Source = "GeoTIFF keys",
        };
    }

    private static double? EpsgUnit(int code) => code switch
    {
        9001 => 1.0,
        9002 => Foot,
        9003 => UsSurveyFoot,
        9036 => 1000.0,
        9035 => 1609.344,
        _ => null,
    };

    // ------------------------------------------------------------------ WKT

    private sealed class Node
    {
        public required string Name;
        public List<string> Values = [];
        public List<Node> Children = [];

        public Node? Child(params string[] names) => Children.FirstOrDefault(c => names.Contains(c.Name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Reads an OGC WKT (1 or 2) coordinate system.</summary>
    public static LasCrs? FromWkt(string wkt)
    {
        Node? root;
        try
        {
            int i = 0;
            root = Parse(wkt, ref i, 0);
        }
        catch (FormatException)
        {
            return null;
        }
        if (root is null) return null;

        Node horizontal = root;
        Node? verticalNode = null;
        if (Is(root, "COMPD_CS", "COMPOUNDCRS"))
        {
            horizontal = root.Children.FirstOrDefault(c => Is(c, "PROJCS", "PROJCRS", "GEOGCS", "GEOGCRS", "GEODCRS", "GEOCCS")) ?? root;
            verticalNode = root.Child("VERT_CS", "VERTCRS");
        }
        bool geographic = Is(horizontal, "GEOGCS", "GEOGCRS", "GEODCRS");
        var (unit, metres) = geographic ? (null, null) : LengthUnit(horizontal);
        var (vUnit, vMetres) = verticalNode is null ? (null, null) : LengthUnit(verticalNode);
        return new LasCrs
        {
            Epsg = Authority(horizontal),
            Name = horizontal.Values.FirstOrDefault(),
            Unit = metres is { } m ? UnitName(m) : unit,
            MetresPerUnit = metres,
            VerticalUnit = vMetres is { } vm ? UnitName(vm) : vUnit,
            VerticalMetresPerUnit = vMetres,
            Geographic = geographic,
            Source = "WKT",
        };
    }

    private static bool Is(Node n, params string[] names) => names.Contains(n.Name, StringComparer.OrdinalIgnoreCase);

    private static int? Authority(Node n)
    {
        var a = n.Child("AUTHORITY", "ID");
        if (a is null || a.Values.Count < 2 || !a.Values[0].Equals("EPSG", StringComparison.OrdinalIgnoreCase)) return null;
        return int.TryParse(a.Values[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int code) ? code : null;
    }

    // The CRS's own length unit: a direct UNIT/LENGTHUNIT, else the one its axes give (WKT 2).
    private static (string? Name, double? Metres) LengthUnit(Node crs)
    {
        var u = crs.Child("UNIT", "LENGTHUNIT");
        if (u is null)
        {
            var cs = crs.Children.Where(c => Is(c, "AXIS", "CS")).SelectMany(c => c.Children.Append(c));
            u = cs.FirstOrDefault(c => Is(c, "LENGTHUNIT", "UNIT"));
            u ??= crs.Children.Where(c => Is(c, "AXIS")).Select(a => a.Child("LENGTHUNIT", "UNIT")).FirstOrDefault(x => x is not null);
        }
        if (u is null || u.Values.Count == 0) return (null, null);
        double? metres = u.Values.Count > 1 && double.TryParse(u.Values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double f) && f > 0 ? f : null;
        return (u.Values[0], metres);
    }

    private static Node? Parse(string s, ref int i, int depth)
    {
        if (depth > 64) throw new FormatException();
        SkipSpace(s, ref i);
        int start = i;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
        if (i == start) return null;
        var node = new Node { Name = s[start..i] };
        SkipSpace(s, ref i);
        if (i >= s.Length || s[i] is not ('[' or '(')) return node;
        char close = s[i] == '[' ? ']' : ')';
        i++;
        while (true)
        {
            SkipSpace(s, ref i);
            if (i >= s.Length) throw new FormatException();
            if (s[i] == close) { i++; return node; }
            if (s[i] == ',') { i++; continue; }
            if (s[i] == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < s.Length)
                {
                    if (s[i] == '"')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                        break;
                    }
                    sb.Append(s[i++]);
                }
                i++;
                node.Values.Add(sb.ToString());
                continue;
            }
            if (char.IsLetter(s[i]))
            {
                int save = i;
                var child = Parse(s, ref i, depth + 1);
                if (child is null) throw new FormatException();
                // A bare word (an enum value such as "east") is a value, a word with brackets a node.
                if (s[save..i].IndexOfAny(['[', '(']) < 0)
                    node.Values.Add(child.Name);
                else
                    node.Children.Add(child);
                continue;
            }
            int v = i;
            while (i < s.Length && s[i] != ',' && s[i] != close && !char.IsWhiteSpace(s[i])) i++;
            if (i == v) throw new FormatException();
            node.Values.Add(s[v..i]);
        }
    }

    private static void SkipSpace(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }
}
