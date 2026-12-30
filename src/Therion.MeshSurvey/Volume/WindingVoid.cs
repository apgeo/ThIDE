// The void of a mesh. The voxels near the surface are joined into patches: two face neighbours belong
// together when the segment between their centres crosses no wall. A patch is all air or all rock, so
// one look at the winding number decides it, whatever the order it is reached in; the space between
// the patches is then filled from the air ones. Holes in the model (entrances, gaps in a scan) are
// covered with a skin for this step only, so the void ends there instead of spilling outside.

using Therion.Cave3D;
using Therion.CaveGeometry;
using Therion.MeshSurvey.Model;
using Therion.MeshSurvey.Spatial;

namespace Therion.MeshSurvey.Volume;

internal static class WindingVoid
{
    /// <summary>Voxels of one patch asked for their winding number before it is trusted as a whole.</summary>
    private const int PatchSamples = 15;

    public static VoxelSet Build(MeshSurveySession session, VoidBuilder.Frame frame, CancellationToken ct, out int evaluations)
    {
        var mesh = session.Model.Mesh!;
        var bvh = session.Bvh!;
        var winding = session.Winding!;
        var skin = Skin(mesh);
        var skinBvh = skin is null ? null : new TriangleBvh(skin);

        // Every voxel the surface passes through (and the skin over its holes), and their neighbours.
        // A segment between two centres can only cross the surface inside one of its two voxels.
        var surface = SurfaceVoxels(mesh, frame, ct);
        if (skin is not null) surface.UnionWith(SurfaceVoxels(skin, frame, ct));
        var near = new VoidGrid(frame.Origin, frame.H, surface.WithFaceNeighbours().ToArray(), distances: false);
        int n = near.Count;
        var onSurface = new bool[n];
        For(n, ct, id => { var (x, y, z) = near.Coordinates(id); onSurface[id] = surface.ContainsShared(x, y, z); });

        // Which of the three positive neighbours each voxel is joined to.
        var joined = new byte[n];
        For(n, ct, id =>
        {
            Span<int> six = stackalloc int[6];
            near.Neighbours6(id, six);
            byte bits = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                int other = six[2 * axis + 1];
                if (other < 0) continue;
                bool open = true;
                if (onSurface[id] || onSurface[other])
                {
                    var a = near.Center(id);
                    var b = near.Center(other);
                    open = !bvh.SegmentHits(a, b) && !(skinBvh?.SegmentHits(a, b) ?? false);
                }
                if (open) bits |= (byte)(1 << axis);
            }
            joined[id] = bits;
        });

        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        var six = new int[6];
        for (int id = 0; id < n; id++)
        {
            if ((id & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (joined[id] == 0) continue;
            near.Neighbours6(id, six);
            for (int axis = 0; axis < 3; axis++)
            {
                if ((joined[id] & (1 << axis)) == 0) continue;
                int a = Find(id), b = Find(six[2 * axis + 1]);
                if (a < b) parent[b] = a; else parent[a] = b;
            }
        }

        // The members of each patch, one after the other.
        var patch = new int[n];
        int patches = 0;
        for (int id = 0; id < n; id++)
        {
            int root = Find(id);
            patch[id] = root == id ? patches++ : patch[root];
        }
        var first = new int[patches + 1];
        for (int id = 0; id < n; id++) first[patch[id] + 1]++;
        for (int k = 0; k < patches; k++) first[k + 1] += first[k];
        var members = new int[n];
        var next = first.AsSpan(0, patches).ToArray();
        for (int id = 0; id < n; id++) members[next[patch[id]]++] = id;

        // Air or rock. A patch whose samples disagree got round a wall somewhere (a hole whose rim is
        // too broken to cover): each of its voxels is asked by itself.
        var air = new bool[n];
        int asked = 0;
        For(patches, ct, k =>
        {
            int from = first[k], size = first[k + 1] - from;
            int samples = Math.Min(size, PatchSamples), inside = 0;
            for (int i = 0; i < samples; i++)
                if (winding.IsInside(near.Center(members[from + (int)((long)i * (size - 1) / Math.Max(1, samples - 1))]))) inside++;
            Interlocked.Add(ref asked, samples);
            if (inside == samples) for (int i = 0; i < size; i++) air[members[from + i]] = true;
            else if (inside > 0)
            {
                Interlocked.Add(ref asked, size);
                For(size, ct, i => { int id = members[from + i]; air[id] = winding.IsInside(near.Center(id)); });
            }
        });

        var result = new VoxelSet();
        for (int id = 0; id < n; id++)
            if (air[id]) { var (x, y, z) = near.Coordinates(id); result.Add(x, y, z); }
        asked += FillBetween(result, near, air, onSurface, frame, winding, ct);
        evaluations = asked;
        return result;
    }

    /// <summary>Adds the voxels away from the surface that the air ones enclose.</summary>
    private static int FillBetween(VoxelSet result, VoidGrid near, bool[] air, bool[] onSurface, VoidBuilder.Frame frame, FastWindingNumber winding, CancellationToken ct)
    {
        int asked = 0, steps = 0;
        var refused = new VoxelSet();
        var queue = new Queue<(int, int, int)>();
        var region = new List<(int, int, int)>();
        for (int s = 0; s < near.Count; s++)
        {
            if (!air[s] || onSurface[s]) continue;
            var (sx, sy, sz) = near.Coordinates(s);
            foreach (var (ex, ey, ez) in VoidBuilder.Face6)
            {
                int bx = sx + ex, by = sy + ey, bz = sz + ez;
                if (near.Id(bx, by, bz) >= 0 || result.Contains(bx, by, bz) || refused.Contains(bx, by, bz)) continue;
                // One region between patches. Touching a rock patch or the edge of the model means it is
                // not enclosed: it is walked again, asking at every voxel.
                region.Clear();
                if (Walk(bx, by, bz, ask: false)) continue;
                foreach (var (x, y, z) in region) result.Remove(x, y, z);
                Walk(bx, by, bz, ask: true);
            }
        }
        return asked;

        bool Walk(int x0, int y0, int z0, bool ask)
        {
            queue.Clear();
            if (!Take(x0, y0, z0, ask)) return true;
            while (queue.TryDequeue(out var v))
            {
                if ((++steps & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                foreach (var (dx, dy, dz) in VoidBuilder.Face6)
                {
                    int x = v.Item1 + dx, y = v.Item2 + dy, z = v.Item3 + dz;
                    int id = near.Id(x, y, z);
                    if (id >= 0)
                    {
                        if (!ask && !air[id] && !onSurface[id]) return false;
                        continue;
                    }
                    if (!frame.InRange(x, y, z)) { if (!ask) return false; continue; }
                    if (!result.Contains(x, y, z) && !refused.Contains(x, y, z)) Take(x, y, z, ask);
                }
            }
            return true;
        }

        bool Take(int x, int y, int z, bool ask)
        {
            if (ask)
            {
                asked++;
                if (!winding.IsInside(frame.Center(x, y, z))) { refused.Add(x, y, z); return false; }
            }
            result.Add(x, y, z);
            if (!ask) region.Add((x, y, z));
            queue.Enqueue((x, y, z));
            return true;
        }
    }

    /// <summary>A fan of triangles over every hole of the mesh, or null when it has none.</summary>
    private static CaveMesh? Skin(CaveMesh mesh)
    {
        var loops = MeshTopology.BoundaryLoops(mesh.Vertices, mesh.Triangles);
        if (loops.Count == 0) return null;
        var vertices = new List<CaveVector3>();
        var triangles = new List<CaveTriangle>();
        foreach (var loop in loops)
        {
            uint centre = (uint)vertices.Count, count = (uint)loop.Vertices.Count;
            vertices.Add(loop.Centroid);
            foreach (int v in loop.Vertices) vertices.Add(mesh.Vertices[v]);
            for (uint i = 0; i < count; i++) triangles.Add(new CaveTriangle(centre, centre + 1 + i, centre + 1 + (i + 1) % count));
        }
        return new CaveMesh { Vertices = vertices, Triangles = triangles };
    }

    /// <summary>The voxels the triangles pass through (sampled at a third of a voxel).</summary>
    private static VoxelSet SurfaceVoxels(CaveMesh mesh, VoidBuilder.Frame frame, CancellationToken ct)
    {
        double step = frame.H / 3;
        int count = mesh.Triangles.Count, parts = Math.Clamp(count / 2000, 1, 64);
        var sets = new VoxelSet[parts];
        Parallel.For(0, parts, new ParallelOptions { CancellationToken = ct }, part =>
        {
            var set = new VoxelSet();
            int end = (int)((long)count * (part + 1) / parts);
            for (int k = (int)((long)count * part / parts); k < end; k++)
            {
                var t = mesh.Triangles[k];
                var a = mesh.Vertices[(int)t.A]; var b = mesh.Vertices[(int)t.B]; var c = mesh.Vertices[(int)t.C];
                double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
                int n = Math.Max(1, (int)Math.Ceiling(longest / step));
                var last = (int.MinValue, 0, 0);
                for (int i = 0; i <= n; i++)
                    for (int j = 0; i + j <= n; j++)
                    {
                        var v = frame.Voxel(a + (b - a) * ((double)i / n) + (c - a) * ((double)j / n));
                        if (v == last) continue;
                        last = v;
                        set.Add(v.Item1, v.Item2, v.Item3);
                    }
            }
            sets[part] = set;
        });
        var all = sets[0];
        for (int k = 1; k < parts; k++) all.UnionWith(sets[k]);
        return all;
    }

    private static void For(int count, CancellationToken ct, Action<int> body)
    {
        if (count == 0) return;
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, Math.Max(1, Math.Min(16384, count / 64 + 1))),
            new ParallelOptions { CancellationToken = ct }, range => { for (int i = range.Item1; i < range.Item2; i++) body(i); });
    }
}
