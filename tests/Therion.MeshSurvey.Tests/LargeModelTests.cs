using System.Diagnostics;
using Therion.Cave3D;
using Therion.MeshSurvey.Plan;
using Therion.MeshSurvey.Skeleton;

namespace Therion.MeshSurvey.Tests;

/// <summary>What a large scanned model brings that the small invented ones do not: nodes at one point,
/// wall samples far from any axis, chambers in a large void.</summary>
public class LargeModelTests
{
    [Fact]
    public void Path_volumes_do_not_depend_on_which_of_two_nodes_at_one_point_comes_first()
    {
        // from → b (5 m), then b → c with no length: c gets the same distance as b, and a lower id.
        var g = new SkeletonGraph();
        var from = g.AddNode(new CaveVector3(0, 0, 0), 1, SkeletonNodeKind.End);
        var c = g.AddNode(new CaveVector3(5, 0, 0), 1, SkeletonNodeKind.Junction);
        var b = g.AddNode(new CaveVector3(5, 0, 0), 1, SkeletonNodeKind.Junction);
        var ab = g.AddEdge(from, b, [from.Position, b.Position], [1, 1]);
        var bc = g.AddEdge(b, c, [b.Position, c.Position], [1, 1]);
        Assert.Equal(0, bc.Length);
        var prev = new Dictionary<SkeletonNode, (SkeletonEdge, SkeletonNode)> { [b] = (ab, from), [c] = (bc, b) };
        var dist = new Dictionary<SkeletonNode, double> { [from] = 0, [b] = 5, [c] = 5 };

        // The order the planner walks them in: by distance, then id (c before b).
        var ordered = dist.Keys.OrderBy(n => dist[n]).ThenBy(n => n.Id).ToList();
        Assert.True(ordered.IndexOf(c) < ordered.IndexOf(b));
        var volume = SurveyPlanner.PathVolumes(from, ordered, prev);
        Assert.Equal(5, volume[b], 9);
        Assert.Equal(5, volume[c], 9);
        Assert.Equal(0, volume[from]);
    }

    [Fact]
    public void The_nearest_point_far_from_all_of_them_is_found_quickly_and_right()
    {
        var random = new Random(3);
        var points = Enumerable.Range(0, 20_000)
            .Select(_ => new CaveVector3(random.NextDouble() * 50, random.NextDouble() * 50, random.NextDouble() * 10)).ToList();
        // Some points twice, and a grid of equal coordinates: ties go to the lowest index.
        points.AddRange(points.Take(500).ToList());
        for (int i = 0; i < 1000; i++) points.Add(new CaveVector3(i % 10, i / 10 % 10, i / 100));
        var index = new PointIndex(points, 1.0);
        var queries = Enumerable.Range(0, 300)
            .Select(_ => new CaveVector3(random.NextDouble() * 400 - 200, random.NextDouble() * 400 - 200, random.NextDouble() * 200 - 100))
            .Concat(Enumerable.Range(0, 300).Select(_ => new CaveVector3(random.NextDouble() * 50, random.NextDouble() * 50, random.NextDouble() * 10)))
            .Concat(points.Take(50)).Concat(points.Skip(20_000).Take(50))
            .ToList();
        var sw = Stopwatch.StartNew();
        int[] found = queries.Select(index.Nearest).ToArray();
        var elapsed = sw.Elapsed;
        for (int k = 0; k < queries.Count; k++)
        {
            var q = queries[k];
            int expected = 0;
            for (int i = 1; i < points.Count; i++)
                if ((points[i] - q).LengthSquared < (points[expected] - q).LengthSquared) expected = i;
            Assert.Equal(expected, found[k]);
        }
        // A search outwards cell by cell took minutes for queries 60+ cells from every point.
        Assert.True(elapsed < TimeSpan.FromSeconds(5), elapsed.ToString());
        Assert.Equal(-1, new PointIndex([], 1.0).Nearest(CaveVector3.Zero));
    }

    [Fact]
    public void A_path_search_that_runs_too_long_gives_up()
    {
        var (_, cave) = PlanTests.Prepare("straight");
        // Two voxels at the ends of the passage (the grid is in the session's internal frame).
        var grid = cave.Grid;
        var ids = Enumerable.Range(0, grid.Count).OrderBy(i => grid.Center(i).X).ToList();
        var a = grid.Center(ids[0]);
        var b = grid.Center(ids[^1]);
        Assert.NotEmpty(Chambers.VoxelPath(cave.Grid, a, b));
        Assert.Empty(Chambers.VoxelPath(cave.Grid, a, b, maxVoxels: 10));
    }
}
