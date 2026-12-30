// Builds the void — the air inside the model — as voxels. A mesh is classified by its winding number
// in a flood from just inside every triangle, so holes in a scan do not leak; a point cloud is
// flooded from inside with its points thickened to seal small gaps. Then rock thinner than the
// pillar size is removed (closing), connections narrower than the passage width are cut (opening,
// every cut reported), and parts too small to matter are dropped.

using Therion.Cave3D;
using Therion.CaveGeometry;
using Therion.MeshSurvey.Spatial;

namespace Therion.MeshSurvey.Volume;

/// <summary>Where the void was cut by <see cref="VoidOptions.MinPassageWidth"/>.</summary>
/// <param name="Position">Middle of the narrow connection (internal frame).</param>
/// <param name="Voxels">How many voxels the cut removed.</param>
public readonly record struct VoidCut(CaveVector3 Position, int Voxels);

/// <summary>What the void stage found.</summary>
public sealed record VoidReport
{
    public required double VoxelSize { get; init; }
    public required long EstimatedVoxels { get; init; }
    public required int Voxels { get; init; }
    public required double Volume { get; init; }
    public int WindingEvaluations { get; init; }
    public int ClosingAdded { get; init; }
    public int OpeningRemoved { get; init; }
    public IReadOnlyList<VoidCut> Cuts { get; init; } = [];
    public int Components { get; init; }
    public int ComponentsDropped { get; init; }
    public int Loops { get; init; }
    public int Cavities { get; init; }
    public long EstimatedBytes { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

internal static class VoidBuilder
{
    /// <summary>Bytes a run needs per voxel at its peak, roughly, as measured on a large cave (the voxel sets of
    /// the void stage, then indices, links, distances, labels and thinning state).</summary>
    public const int BytesPerVoxel = 150;

    public static double ChooseVoxelSize(VoidOptions options, double estimatedVolume, out long estimatedVoxels)
    {
        double h = options.VoxelSize > 0 ? options.VoxelSize : Math.Clamp(options.MinPassageWidth / 4, 0.03, 0.5);
        estimatedVoxels = (long)Math.Ceiling(estimatedVolume / (h * h * h));
        while (estimatedVoxels > options.MaxVoxels && options.VoxelSize <= 0)
        {
            h *= Math.Cbrt(2);
            estimatedVoxels = (long)Math.Ceiling(estimatedVolume / (h * h * h));
        }
        return h;
    }

    /// <summary>The volume of the void before it is built. A closed mesh gives it exactly (divergence
    /// theorem); one with holes is counted on a coarse grid; a point cloud is guessed from its box.</summary>
    public static double EstimateVolume(MeshSurveySession session, CancellationToken ct = default)
    {
        var bounds = session.Model.Bounds;
        var s = bounds.Size;
        if (session.Model.Mesh is not { } mesh) return Math.Max(1e-9, s.X * s.Y * s.Z) * 0.05;
        double v = 0, area = 0;
        foreach (var t in mesh.Triangles)
        {
            var a = mesh.Vertices[(int)t.A]; var b = mesh.Vertices[(int)t.B]; var c = mesh.Vertices[(int)t.C];
            v += a.Dot(b.Cross(c));
            area += 0.5 * (b - a).Cross(c - a).Length;
        }
        if (session.Model.Report.BoundaryEdges == 0) return Math.Abs(v) / 6.0;
        double h = Math.Max(0.4, Math.Sqrt(area / 1_000_000));
        return WindingVoid.Build(session, new Frame(GridOrigin(bounds, h), h, bounds), ct, out _).Count * h * h * h;
    }

    private static CaveVector3 GridOrigin(BoundingBox bounds, double h) => new(
        Math.Floor(bounds.Min.X / h) * h - 3 * h,
        Math.Floor(bounds.Min.Y / h) * h - 3 * h,
        Math.Floor(bounds.Min.Z / h) * h - 3 * h);

    public static (VoidGrid Grid, VoidReport Report) Build(
        MeshSurveySession session, MeshSurveyOptions options, IReadOnlyList<CaveVector3> seeds,
        IProgress<MeshSurveyProgress>? progress, CancellationToken ct)
    {
        var model = session.Model;
        var bounds = model.Bounds;
        var vo = options.Void;
        double estimate = EstimateVolume(session, ct);
        double h = ChooseVoxelSize(vo, estimate, out long estimatedVoxels);
        var warnings = new List<string>();
        if (estimatedVoxels > vo.MaxVoxels)
            warnings.Add($"The void needs about {estimatedVoxels:N0} voxels at {h:0.###} m, more than the limit of {vo.MaxVoxels:N0}.");
        var origin = GridOrigin(bounds, h);
        var frame = new Frame(origin, h, bounds);
        if (frame.MaxIndex >= VoxelKey.Limit)
            throw new InvalidOperationException($"The model is too large for {h:0.###} m voxels; set a larger void.voxelSize.");

        progress?.Report(new MeshSurveyProgress("void", 0));
        VoxelSet voidSet;
        int evaluations = 0;
        bool winding = vo.InsideTest == InsideTest.Winding || (vo.InsideTest == InsideTest.Auto && session.Winding is not null);
        if (winding)
        {
            if (session.Winding is null) throw new InvalidOperationException("A point cloud has no winding number; use the flood fill.");
            voidSet = WindingVoid.Build(session, frame, ct, out evaluations);
        }
        else
        {
            voidSet = FloodPoints(session, frame, vo, seeds, ct, warnings);
        }
        progress?.Report(new MeshSurveyProgress("void", 0.5));

        // Closing: rock thinner than the pillar size inside the void becomes void.
        long before = voidSet.Count;
        double closeR = vo.MinPillarSize / (2 * h);
        if (closeR >= 1) { voidSet.Dilate(closeR); voidSet.Erode(closeR); }
        int closingAdded = (int)Math.Max(0, voidSet.Count - before);
        ct.ThrowIfCancellationRequested();

        // Opening: connections narrower than the passage width become rock; report each cut.
        VoxelSet? original = null;
        int openingRemoved = 0;
        double openR = vo.MinPassageWidth / (2 * h);
        if (openR >= 1)
        {
            original = voidSet.Clone();
            voidSet.Erode(openR);
            voidSet.Dilate(openR);
            // Opening is anti-extensive in the continuum; on the grid the ball stamps can add a voxel
            // at a corner, so intersect with the original.
            voidSet.IntersectWith(original);
            openingRemoved = (int)(original.Count - voidSet.Count);
        }
        ct.ThrowIfCancellationRequested();

        // Parts and cuts are counted on index arrays, not on hashed sets.
        var opened = new VoidGrid(origin, h, voidSet.ToArray(), distances: false);
        var label = VoidTopology.Labels26(opened, out int components);
        var cuts = original is not null && openingRemoved > 0 ? FindCuts(original, voidSet, opened, label, frame) : [];
        var size = new long[components];
        foreach (int l in label) size[l]++;
        double voxelVolume = h * h * h;
        long largest = size.Length == 0 ? 0 : size.Max();
        var keep = size.Select(n => n * voxelVolume >= options.Input.MinComponentVolume || n == largest).ToArray();
        int dropped = keep.Count(k => !k);
        progress?.Report(new MeshSurveyProgress("void", 0.8));

        var voxels = new List<(int, int, int)>(opened.Count);
        for (int i = 0; i < opened.Count; i++) if (keep[label[i]]) voxels.Add(opened.Coordinates(i));
        var grid = new VoidGrid(origin, h, voxels.ToArray());
        var (loops, cavities) = VoidTopology.LoopsAndCavities(grid, components - dropped);
        progress?.Report(new MeshSurveyProgress("void", 1));
        return (grid, new VoidReport
        {
            VoxelSize = h,
            EstimatedVoxels = estimatedVoxels,
            Voxels = grid.Count,
            Volume = grid.Volume,
            WindingEvaluations = evaluations,
            ClosingAdded = closingAdded,
            OpeningRemoved = openingRemoved,
            Cuts = cuts,
            Components = components - dropped,
            ComponentsDropped = dropped,
            Loops = loops,
            Cavities = cavities,
            EstimatedBytes = estimatedVoxels * BytesPerVoxel,
            Warnings = warnings,
        });
    }

    internal sealed class Frame(CaveVector3 origin, double h, BoundingBox bounds)
    {
        public CaveVector3 Origin { get; } = origin;
        public double H { get; } = h;
        public int MaxX { get; } = (int)Math.Ceiling((bounds.Max.X - origin.X) / h) + 3;
        public int MaxY { get; } = (int)Math.Ceiling((bounds.Max.Y - origin.Y) / h) + 3;
        public int MaxZ { get; } = (int)Math.Ceiling((bounds.Max.Z - origin.Z) / h) + 3;
        public int MaxIndex => Math.Max(MaxX, Math.Max(MaxY, MaxZ));

        public bool InRange(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x <= MaxX && y <= MaxY && z <= MaxZ;

        public CaveVector3 Center(int x, int y, int z) => new(Origin.X + (x + 0.5) * H, Origin.Y + (y + 0.5) * H, Origin.Z + (z + 0.5) * H);

        public (int, int, int) Voxel(CaveVector3 p) =>
            ((int)Math.Floor((p.X - Origin.X) / H), (int)Math.Floor((p.Y - Origin.Y) / H), (int)Math.Floor((p.Z - Origin.Z) / H));
    }

    internal static readonly (int, int, int)[] Face6 = [(-1, 0, 0), (1, 0, 0), (0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1)];

    private static VoxelSet FloodPoints(MeshSurveySession session, Frame frame, VoidOptions vo, IReadOnlyList<CaveVector3> seeds, CancellationToken ct, List<string> warnings)
    {
        var points = session.Model.Points ?? [];
        var pointVoxels = new VoxelSet();
        foreach (var p in points)
        {
            var (x, y, z) = frame.Voxel(p);
            pointVoxels.Add(x, y, z);
        }
        var shell = pointVoxels.Clone();
        double closeR = vo.HoleClosing / frame.H;
        shell.Dilate(Math.Max(1, closeR));

        // Seeds: given ones, or lattice points enclosed by the shell in all six axis directions. When
        // the given ones find no void (all in the scan's shell, or outside the cave), the lattice is
        // tried after them.
        var starts = new List<(int, int, int)>();
        foreach (var s in seeds) starts.Add(frame.Voxel(s));
        if (starts.Count == 0) starts.AddRange(LatticeSeeds(shell, frame));

        var voidSet = new VoxelSet();
        var rejected = new VoxelSet();
        int leaks = 0;
        Flood(starts);
        if (voidSet.Count == 0 && seeds.Count > 0)
        {
            warnings.Add("No start point given was inside the cave; the void was searched for from points enclosed by the scan instead.");
            Flood(LatticeSeeds(shell, frame));
        }
        if (leaks > 0)
            warnings.Add($"{leaks} flood{(leaks == 1 ? "" : "s")} escaped through an opening in the scan and were discarded; raise void.holeClosing or crop the model.");
        if (voidSet.Count == 0)
            warnings.Add("No enclosed space was found in the point cloud; give a start point inside the cave.");

        // Give back the thickness the shell took, but not the scanned points' own voxels.
        voidSet.Dilate(Math.Max(0, closeR - 1));
        foreach (var (x, y, z) in pointVoxels.Enumerate()) voidSet.Remove(x, y, z);
        return voidSet;

        void Flood(IEnumerable<(int, int, int)> from)
        {
        foreach (var (sx, sy, sz) in from)
        {
            ct.ThrowIfCancellationRequested();
            if (shell.Contains(sx, sy, sz) || voidSet.Contains(sx, sy, sz) || rejected.Contains(sx, sy, sz)) continue;
            var component = new VoxelSet();
            var queue = new Queue<(int, int, int)>();
            component.Add(sx, sy, sz);
            queue.Enqueue((sx, sy, sz));
            bool leaked = false;
            while (queue.Count > 0)
            {
                var (x, y, z) = queue.Dequeue();
                foreach (var (dx, dy, dz) in Face6)
                {
                    int nx = x + dx, ny = y + dy, nz = z + dz;
                    if (!frame.InRange(nx, ny, nz)) { leaked = true; continue; }
                    if (shell.Contains(nx, ny, nz) || component.Contains(nx, ny, nz)) continue;
                    component.Add(nx, ny, nz);
                    queue.Enqueue((nx, ny, nz));
                }
            }
            var target = leaked ? rejected : voidSet;
            foreach (var (x, y, z) in component.Enumerate()) target.Add(x, y, z);
            if (leaked) leaks++;
        }
        }
    }

    private static List<(int, int, int)> LatticeSeeds(VoxelSet shell, Frame frame)
    {
        var starts = new List<(int, int, int)>();
        int step = Math.Max(4, (int)Math.Ceiling(Math.Cbrt((double)frame.MaxX * frame.MaxY * frame.MaxZ / 50_000.0)));
        for (int z = step / 2; z < frame.MaxZ; z += step)
            for (int y = step / 2; y < frame.MaxY; y += step)
                for (int x = step / 2; x < frame.MaxX; x += step)
                    if (!shell.Contains(x, y, z) && Enclosed(shell, frame, x, y, z)) starts.Add((x, y, z));
        return starts;
    }

    private static bool Enclosed(VoxelSet shell, Frame frame, int x, int y, int z)
    {
        foreach (var (dx, dy, dz) in Face6)
        {
            int cx = x, cy = y, cz = z;
            bool hit = false;
            while (frame.InRange(cx, cy, cz))
            {
                cx += dx; cy += dy; cz += dz;
                if (shell.Contains(cx, cy, cz)) { hit = true; break; }
            }
            if (!hit) return false;
        }
        return true;
    }

    private static List<VoidCut> FindCuts(VoxelSet original, VoxelSet opened, VoidGrid openedGrid, int[] label, Frame frame)
    {
        // Each piece the opening removed (26-connected) that touches two or more parts of the opened
        // void was a narrow connection between them.
        var removed = original.Clone();
        removed.Subtract(opened);
        var cuts = new List<VoidCut>();
        var visited = new VoxelSet();
        foreach (var (sx, sy, sz) in removed.Enumerate())
        {
            if (visited.Contains(sx, sy, sz)) continue;
            var touched = new HashSet<int>();
            var sum = CaveVector3.Zero;
            int n = 0;
            var queue = new Queue<(int, int, int)>();
            visited.Add(sx, sy, sz);
            queue.Enqueue((sx, sy, sz));
            while (queue.Count > 0)
            {
                var (x, y, z) = queue.Dequeue();
                sum += frame.Center(x, y, z);
                n++;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy, nz = z + dz;
                            int id = openedGrid.Id(nx, ny, nz);
                            if (id >= 0) touched.Add(label[id]);
                            else if (removed.Contains(nx, ny, nz) && visited.Add(nx, ny, nz)) queue.Enqueue((nx, ny, nz));
                        }
            }
            if (touched.Count >= 2) cuts.Add(new VoidCut(sum / n, n));
        }
        return cuts;
    }
}
