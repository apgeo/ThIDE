// One model, opened once: normalised, with its exact spatial indexes built. Leg checks work as soon
// as it is open; the slow stage (void, skeleton) and the fast stage (stations, legs, splays) build on
// it. Public coordinates are model coordinates (metres, Z up, north applied, not recentred); the
// library works internally in a recentred frame.

using System.Security.Cryptography;
using Therion.Cave3D;
using Therion.MeshSurvey.Plan;
using Therion.MeshSurvey.Volume;
using Therion.CaveGeometry;
using Therion.MeshSurvey.Model;
using Therion.MeshSurvey.Spatial;

namespace Therion.MeshSurvey;

public sealed partial class MeshSurveySession
{
    public NormalizedModel Model { get; }

    /// <summary>Exact triangle queries (null for a point cloud).</summary>
    public TriangleBvh? Bvh { get; }

    /// <summary>Inside/outside of the mesh (null for a point cloud).</summary>
    public FastWindingNumber? Winding { get; }

    /// <summary>Nearest scan point (null for a mesh).</summary>
    internal KdTree? PointTree { get; }

    /// <summary>The file the model came from, when opened from a file.</summary>
    public string? SourcePath { get; init; }

    /// <summary>SHA-256 of that file, lower-case hex.</summary>
    public string? SourceSha256 { get; init; }

    /// <summary>The reader's warnings, when opened from a file.</summary>
    public IReadOnlyList<string> ReadWarnings { get; init; } = [];

    /// <summary>The file's format, when opened from a file.</summary>
    public ModelFileFormat? SourceFormat { get; init; }

    /// <summary>What a LAS/LAZ file's header says and what reading it kept; null for other formats.</summary>
    public LasFileInfo? SourceLas { get; init; }

    /// <summary>The coordinate system the file declares ("EPSG:32634"), if any.</summary>
    public string? SourceCoordinateSystem { get; init; }

    /// <summary>The coordinate system written with the fix: the one given in the options, else the
    /// file's own when the model coordinates are the file's (metres, Z up, not turned).</summary>
    public string? CoordinateSystemFor(InputOptions input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.CoordinateSystem is { } given) return given;
        bool asStored = Model.Scale == 1.0 && !Model.SourceYUp && Model.NorthRotation == 0;
        return asStored ? SourceCoordinateSystem : null;
    }

    private MeshSurveySession(NormalizedModel model)
    {
        Model = model;
        if (model.Mesh is { } mesh)
        {
            Bvh = new TriangleBvh(mesh);
            Winding = new FastWindingNumber(Bvh);
        }
        else
        {
            PointTree = new KdTree(model.Points ?? []);
        }
    }

    /// <summary>Opens a model already in memory.</summary>
    public static MeshSurveySession Open(RawModel raw, InputOptions? input = null)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return new MeshSurveySession(ModelNormalizer.Normalize(raw, input ?? new InputOptions()));
    }

    /// <summary>Reads and opens a model file (STL, PLY, OBJ, glb, XYZ, LAS, LAZ). A point cloud is
    /// thinned to <see cref="InputOptions.PointSpacing"/> as it is read; LAS/LAZ noise and withheld
    /// points are left out unless <see cref="InputOptions.KeepNoise"/> / <see cref="InputOptions.KeepWithheld"/>.</summary>
    public static MeshSurveySession Open(string path, InputOptions? input = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        input ??= new InputOptions();
        if (!(input.PointSpacing >= 0)) throw new ArgumentException("input.pointSpacing must not be negative.", nameof(input));
        var file = ModelReader.Read(path, new ModelReadOptions
        {
            PointSpacing = input.PointSpacing,
            MetresPerUnit = ModelNormalizer.MetresPer(input.Units),
            KeepNoise = input.KeepNoise,
            KeepWithheld = input.KeepWithheld,
        });
        string sha;
        using (var stream = File.OpenRead(path)) sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        var raw = RawModel.From(file, Path.GetFileNameWithoutExtension(path));
        return new MeshSurveySession(ModelNormalizer.Normalize(raw, input))
        {
            SourcePath = path,
            SourceSha256 = sha,
            ReadWarnings = file.Warnings,
            SourceFormat = file.Format,
            SourceLas = file.Las,
            SourceCoordinateSystem = file.CoordinateSystem,
        };
    }

    /// <summary>Checks a straight leg between two points given in model coordinates.</summary>
    public LegCheck CheckLeg(CaveVector3 from, CaveVector3 to, LegCheckOptions? options = null)
    {
        var check = CheckLegInternal(Model.ToInternal(from), Model.ToInternal(to), options ?? new LegCheckOptions());
        return check.FirstHitPoint is { } p ? check with { FirstHitPoint = Model.ToModel(p) } : check;
    }

    /// <summary>A point picked on the wall (model coordinates), moved just into the void: along the normal
    /// of the nearest wall within 2 m, to whichever side is inside, by <paramref name="offset"/> (at least
    /// 5 cm). A point cloud has no wall of its own: the point goes to the nearest void voxel within 2 m once
    /// the void is built, and stays where it is before that. What <see cref="GuideSnap.Surface"/> does.</summary>
    public CaveVector3 SnapToSurface(CaveVector3 point, double offset = 0.05) =>
        Model.ToModel(SnapToSurfaceInternal(Model.ToInternal(point), offset, PreparedVoid));

    internal CaveVector3 SnapToSurfaceInternal(CaveVector3 p, double offset, VoidGrid? grid)
    {
        if (Bvh is { } bvh && !double.IsInfinity(bvh.Nearest(p, 2.0, out var wall, out int tri)))
        {
            // Into the void along the normal: whichever side of the wall is inside.
            var n = bvh.NormalOf(tri);
            offset = Math.Max(offset, 0.05);
            var a = wall + n * offset;
            var b = wall - n * offset;
            return InVoidInternal(a) ? a : b;
        }
        if (Bvh is null && grid is not null)
        {
            int id = grid.NearestVoid(p, Math.Max(1, (int)Math.Ceiling(2.0 / grid.VoxelSize)));
            if (id >= 0) return grid.Center(id);
        }
        return p;
    }

    /// <summary>Whether a point in model coordinates is in the void.</summary>
    public bool IsInVoid(CaveVector3 point) => InVoidInternal(Model.ToInternal(point));

    internal bool InVoidInternal(CaveVector3 p)
    {
        if (Winding is not null) return Winding.IsInside(p);
        // A point cloud has no inside until its void is built; before that, every point counts.
        return PreparedVoid?.Contains(p) ?? true;
    }

    /// <summary>Whether a mesh wall lies between two points (never for a point cloud: ask its void).</summary>
    internal bool WallBetween(CaveVector3 a, CaveVector3 b) => Bvh?.SegmentHits(a, b) == true;

    private bool OutsideModel(CaveVector3 p)
    {
        var b = Model.Bounds;
        const double margin = 0.5;
        return b.IsEmpty || p.X < b.Min.X - margin || p.Y < b.Min.Y - margin || p.Z < b.Min.Z - margin
            || p.X > b.Max.X + margin || p.Y > b.Max.Y + margin || p.Z > b.Max.Z + margin;
    }

    /// <summary>Distance from <paramref name="p"/> to the nearest wall (mesh) or scan point, up to
    /// <paramref name="max"/> (+∞ beyond).</summary>
    internal double WallDistanceInternal(CaveVector3 p, double max)
    {
        if (Bvh is not null) return Bvh.Nearest(p, max, out _, out _);
        if (PointTree is null || PointTree.Count == 0) return double.PositiveInfinity;
        double d = PointTree.NearestDistance(p);
        return d <= max ? d : double.PositiveInfinity;
    }

    internal LegCheck CheckLegInternal(CaveVector3 a, CaveVector3 b, LegCheckOptions o)
    {
        double length = (b - a).Length;
        bool tooShort = length < o.MinLength, tooLong = length > o.MaxLength;

        bool aOut = OutsideModel(a), bOut = OutsideModel(b);
        if (aOut || bOut)
            return new LegCheck { Status = LegCheckStatus.EndpointOutside, Length = length, FromInVoid = !aOut, ToInVoid = !bOut, TooShort = tooShort, TooLong = tooLong };
        bool aIn = InVoidInternal(a), bIn = InVoidInternal(b);
        if (!aIn || !bIn)
            return new LegCheck { Status = LegCheckStatus.EndpointInRock, Length = length, FromInVoid = aIn, ToInVoid = bIn, TooShort = tooShort, TooLong = tooLong };
        if (length < 1e-9)
            return new LegCheck { Status = LegCheckStatus.OutOfRange, Length = 0, TooShort = true };

        var dir = (b - a) / length;
        int crossings = 0;
        double? firstHit = null;
        double rock = 0;
        if (Bvh is not null)
        {
            var hits = new List<double>();
            Bvh.SegmentCrossings(a, b, hits);
            crossings = hits.Count;
            if (crossings > 0)
            {
                firstHit = hits[0];
                double prev = 0;
                for (int i = 0; i <= hits.Count; i++)
                {
                    double next = i < hits.Count ? hits[i] : length;
                    if (next - prev > 1e-9 && !InVoidInternal(a + dir * (0.5 * (prev + next)))) rock += next - prev;
                    prev = next;
                }
                // Grazing an edge (a crossing in and straight back out with no rock between) is not a block.
                if (rock < 1e-6) { crossings = 0; firstHit = null; }
            }
        }

        double fromAllow = o.FromAllowance ?? o.Clearance, toAllow = o.ToAllowance ?? o.Clearance;
        double step = Math.Clamp(o.Clearance / 2, 0.01, 0.1);
        if (Bvh is null) step = Math.Min(step, Math.Max(0.005, o.PointRadius / 2));
        double search = Math.Max(o.Clearance * 4, 2.0);
        double minClear = double.PositiveInfinity, minAt = 0;
        int samples = Math.Max(2, (int)Math.Ceiling(length / step) + 1);
        bool inShell = false;
        double shellStart = 0;
        for (int i = 0; i < samples; i++)
        {
            double t = length * i / (samples - 1);
            double d = WallDistanceInternal(a + dir * t, search);
            if (Bvh is null)
            {
                // A point cloud blocks where the leg passes through the scan's shell of points.
                bool hit = d < o.PointRadius;
                if (hit && !inShell) { inShell = true; shellStart = t; crossings++; firstHit ??= t; }
                if (!hit && inShell) { inShell = false; rock += t - shellStart; }
            }
            if (t < fromAllow || t > length - toAllow) continue;
            if (d < minClear) { minClear = d; minAt = t; }
        }
        if (inShell) rock += length - shellStart;

        LegCheckStatus status;
        if (crossings > 0) status = LegCheckStatus.Blocked;
        else if (minClear < o.Clearance) status = LegCheckStatus.Tight;
        else if (tooShort || tooLong) status = LegCheckStatus.OutOfRange;
        else status = LegCheckStatus.Clear;
        return new LegCheck
        {
            Status = status,
            Length = length,
            MinClearance = minClear,
            MinClearanceAt = minAt,
            FirstHit = firstHit,
            FirstHitPoint = firstHit is { } f ? a + dir * f : null,
            Crossings = crossings,
            RockThickness = rock,
            TooShort = tooShort,
            TooLong = tooLong,
        };
    }
}
