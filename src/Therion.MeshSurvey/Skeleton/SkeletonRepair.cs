// The skeleton is only as exact as the grid it was thinned on: near a thin wall an axis point can lie
// in the rock, and a junction, placed at the mean of its voxels, can end up behind a corner from its
// own passages. Against the mesh this is put right: axis points in rock are dropped, and a junction is
// moved to the nearest spot from which it sees down each of its passages.

using Therion.Cave3D;
using Therion.MeshSurvey.Volume;

namespace Therion.MeshSurvey.Skeleton;

internal static class SkeletonRepair
{
    /// <summary>How far down each passage a node must see.</summary>
    private const double Look = 0.75;

    /// <summary>Most places tried for one node.</summary>
    private const int MaxTries = 400;

    public static int Run(SkeletonGraph g, VoidGrid grid, MeshSurveySession session, CancellationToken ct)
    {
        if (session.Bvh is null) return 0;
        var options = new ParallelOptions { CancellationToken = ct };
        var edges = g.LiveEdges.ToList();
        Parallel.ForEach(edges, options, e =>
        {
            if (e.Points.Count <= 2) return;
            var keep = Enumerable.Range(0, e.Points.Count).Where(i => i == 0 || i == e.Points.Count - 1 || session.InVoidInternal(e.Points[i])).ToList();
            if (keep.Count == e.Points.Count) return;
            e.Points = keep.Select(i => e.Points[i]).ToList();
            e.Radii = keep.Select(i => e.Radii[i]).ToList();
        });

        var nodes = g.LiveNodes.Where(n => n.Degree > 0).ToList();
        var better = new CaveVector3?[nodes.Count];
        Parallel.For(0, nodes.Count, options, k => better[k] = Better(nodes[k], grid, session));
        int moved = 0;
        for (int k = 0; k < nodes.Count; k++)
        {
            if (better[k] is not { } p) continue;
            var n = nodes[k];
            n.Position = p;
            n.Radius = Math.Max(grid.DistanceAt(p), 0.5 * grid.VoxelSize);
            foreach (var e in n.Edges)
            {
                if (e.Removed) continue;
                if (e.A == n) e.Points[0] = p;
                if (e.B == n) e.Points[^1] = p;
            }
            moved++;
        }
        return moved;
    }

    private static CaveVector3? Better(SkeletonNode n, VoidGrid grid, MeshSurveySession session)
    {
        var targets = new List<CaveVector3>();
        foreach (var e in n.Edges)
        {
            if (e.Removed) continue;
            if (e.A == n) targets.Add(Ahead(e.Points, forward: true));
            if (e.B == n) targets.Add(Ahead(e.Points, forward: false));
        }
        int Sees(CaveVector3 p) => session.InVoidInternal(p) ? 1 + targets.Count(t => !session.WallBetween(p, t)) : 0;
        int best = Sees(n.Position);
        if (best == targets.Count + 1) return null;
        CaveVector3? result = null;
        double reach = Math.Max(0.5, n.Radius);
        int r = Math.Clamp((int)Math.Ceiling(reach / grid.VoxelSize), 1, 6);
        var (cx, cy, cz) = grid.VoxelOf(n.Position);
        var places = new List<(double D, int Id)>();
        for (int dz = -r; dz <= r; dz++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    int id = grid.Id(cx + dx, cy + dy, cz + dz);
                    if (id >= 0) places.Add(((grid.Center(id) - n.Position).Length, id));
                }
        foreach (var (_, id) in places.OrderBy(x => x.D).ThenBy(x => x.Id).Take(MaxTries))
        {
            var p = grid.Center(id);
            int sees = Sees(p);
            if (sees <= best) continue;
            best = sees;
            result = p;
            if (best == targets.Count + 1) break;
        }
        return result;
    }

    /// <summary>The axis point a little way from one end of an edge.</summary>
    private static CaveVector3 Ahead(List<CaveVector3> points, bool forward)
    {
        double walked = 0;
        for (int i = 1; i < points.Count; i++)
        {
            var a = points[forward ? i - 1 : points.Count - i];
            var b = points[forward ? i : points.Count - 1 - i];
            walked += (b - a).Length;
            if (walked >= Look) return b;
        }
        return forward ? points[^1] : points[0];
    }
}
