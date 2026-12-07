// The surface of the void, as triangles: the faces between void and solid voxels. A point cloud has
// no surface of its own to show or to point at; this is the one the survey is derived from. Large
// voids are shown coarser (blocks of 2, 4, … voxels) so the mesh stays a size a viewer handles.

using Therion.Cave3D;
using Therion.MeshSurvey.Volume;

namespace Therion.MeshSurvey.Output;

public static class VoidSurface
{
    /// <summary>Default cap on the triangles of the surface.</summary>
    public const int DefaultMaxTriangles = 1_500_000;

    /// <summary>The faces of the void's boundary in model coordinates, coarsened until there are at most
    /// <paramref name="maxTriangles"/> triangles. Faces point out of the void.</summary>
    public static CaveScrap Build(VoidGrid grid, MeshSurveySession session, uint id = 0, uint surveyId = 1,
        int maxTriangles = DefaultMaxTriangles)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(session);
        int k = 1;
        HashSet<(int, int, int)> cells;
        while (true)
        {
            cells = Cells(grid, k);
            if (CountFaces(cells) * 2L <= maxTriangles || k >= 64) break;
            k *= 2;
        }
        var points = new List<CaveVector3>();
        var triangles = new List<CaveTriangle>();
        var corners = new Dictionary<(int, int, int), uint>();
        double size = grid.VoxelSize * k;
        uint Corner(int x, int y, int z)
        {
            if (corners.TryGetValue((x, y, z), out uint i)) return i;
            i = (uint)points.Count;
            var p = new CaveVector3(grid.Origin.X + x * size, grid.Origin.Y + y * size, grid.Origin.Z + z * size);
            points.Add(session.Model.ToModel(p));
            corners[(x, y, z)] = i;
            return i;
        }
        // In a fixed order, so the same void always gives the same mesh.
        foreach (var (x, y, z) in cells.OrderBy(c => c.Item3).ThenBy(c => c.Item2).ThenBy(c => c.Item1))
        {
            foreach (var (dx, dy, dz) in Directions)
            {
                if (cells.Contains((x + dx, y + dy, z + dz))) continue;
                // The four corners of the face on that side, counter-clockwise seen from outside.
                var q = Face(x, y, z, dx, dy, dz);
                uint a = Corner(q[0].X, q[0].Y, q[0].Z), b = Corner(q[1].X, q[1].Y, q[1].Z);
                uint c = Corner(q[2].X, q[2].Y, q[2].Z), d = Corner(q[3].X, q[3].Y, q[3].Z);
                triangles.Add(new CaveTriangle(a, b, c));
                triangles.Add(new CaveTriangle(a, c, d));
            }
        }
        return new CaveScrap { Id = id, SurveyId = surveyId, Points = points, Triangles = triangles };
    }

    private static readonly (int, int, int)[] Directions = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)];

    private static HashSet<(int, int, int)> Cells(VoidGrid grid, int k)
    {
        var cells = new HashSet<(int, int, int)>();
        for (int i = 0; i < grid.Count; i++)
        {
            var (x, y, z) = grid.Coordinates(i);
            cells.Add((FloorDiv(x, k), FloorDiv(y, k), FloorDiv(z, k)));
        }
        return cells;
    }

    private static int FloorDiv(int a, int k) => (int)Math.Floor(a / (double)k);

    private static long CountFaces(HashSet<(int, int, int)> cells)
    {
        long n = 0;
        foreach (var (x, y, z) in cells)
            foreach (var (dx, dy, dz) in Directions)
                if (!cells.Contains((x + dx, y + dy, z + dz))) n++;
        return n;
    }

    // Corners of the face of cell (x, y, z) towards (dx, dy, dz), ordered so the normal (right hand)
    // points that way, out of the void.
    private static (int X, int Y, int Z)[] Face(int x, int y, int z, int dx, int dy, int dz)
    {
        if (dx != 0)
        {
            int fx = dx > 0 ? x + 1 : x;
            var f = new[] { (fx, y, z), (fx, y + 1, z), (fx, y + 1, z + 1), (fx, y, z + 1) };
            return dx > 0 ? f : [f[0], f[3], f[2], f[1]];
        }
        if (dy != 0)
        {
            int fy = dy > 0 ? y + 1 : y;
            var f = new[] { (x, fy, z), (x, fy, z + 1), (x + 1, fy, z + 1), (x + 1, fy, z) };
            return dy > 0 ? f : [f[0], f[3], f[2], f[1]];
        }
        int fz = dz > 0 ? z + 1 : z;
        var g = new[] { (x, y, fz), (x + 1, y, fz), (x + 1, y + 1, fz), (x, y + 1, fz) };
        return dz > 0 ? g : [g[0], g[3], g[2], g[1]];
    }
}
