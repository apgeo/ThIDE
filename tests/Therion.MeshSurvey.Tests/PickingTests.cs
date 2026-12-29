using Therion.Cave3D;
using Therion.Cave3D.Parsing;
using Therion.CaveGeometry;
using Therion.MeshSurvey.Model;
using Therion.MeshSurvey.Output;
using Therion.MeshSurvey.Plan;
using Therion.MeshSurvey.Tests.Synthetic;

namespace Therion.MeshSurvey.Tests;

/// <summary>Pointing at the model in a viewer: the model shown alone, a point cloud's void as a surface,
/// and a point picked on that surface moved into the passage.</summary>
public class PickingTests
{
    [Fact]
    public void A_mesh_is_shown_alone_as_one_scrap_with_a_station_in_its_middle_and_its_bounds()
    {
        var (session, _) = PlanTests.Prepare("straight");
        var model = PreviewModel.ModelOnly(session, name: "straight");
        var scrap = Assert.Single(model.Scraps);
        Assert.Equal(session.Model.Mesh!.Triangles.Count, scrap.Triangles.Count);
        var middle = Assert.Single(model.Stations, s => s.Name.Length > 0).Position;
        var box = BoundingBox.FromPoints(scrap.Points);
        Assert.True((middle - (box.Min + box.Max) / 2.0).Length < 1e-9);
        // The viewer sizes the model by its stations: with a single one, the first drag blanked the view.
        var extent = BoundingBox.FromPoints(model.Stations.Select(s => s.Position));
        Assert.True((extent.Min - box.Min).Length < 1e-9 && (extent.Max - box.Max).Length < 1e-9);
        Assert.All(model.Shots, s => Assert.Equal(CaveShotFlags.Splay, s.Flags));

        // The .lox writer takes it, and the reader gives the same walls back.
        var path = Path.Combine(Path.GetTempPath(), "thide-picking-" + Guid.NewGuid().ToString("N")[..8] + ".lox");
        try
        {
            LoxWriter.WriteFile(model, path);
            var back = LoxReader.ReadFile(path);
            Assert.Equal(scrap.Triangles.Count, back.Scraps.Sum(s => s.Triangles.Count));
            Assert.Equal(3, back.Stations.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_surface_of_a_void_is_closed_and_faces_out_of_it()
    {
        var (session, cave) = PlanTests.Prepare("y");
        var grid = cave.Grid;
        var scrap = VoidSurface.Build(grid, session);
        Assert.NotEmpty(scrap.Triangles);

        // Closed: every edge is shared by exactly two triangles, once each way.
        var edges = new Dictionary<(uint, uint), int>();
        foreach (var t in scrap.Triangles)
            foreach (var e in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                edges[e] = edges.GetValueOrDefault(e) + 1;
        Assert.All(edges, e => Assert.Equal(1, e.Value));
        Assert.All(edges.Keys, e => Assert.True(edges.ContainsKey((e.Item2, e.Item1))));

        // Out of the void: a step along the normal leaves it, a step back stays in it.
        int checkedFaces = 0;
        foreach (var t in scrap.Triangles.Where((_, i) => i % 97 == 0))
        {
            var a = session.Model.ToInternal(scrap.Points[(int)t.A]);
            var b = session.Model.ToInternal(scrap.Points[(int)t.B]);
            var c = session.Model.ToInternal(scrap.Points[(int)t.C]);
            var centre = (a + b + c) / 3.0;
            var n = (b - a).Cross(c - a).Normalized();
            double step = grid.VoxelSize * 0.25;
            Assert.False(grid.Contains(centre + n * step));
            Assert.True(grid.Contains(centre - n * step));
            checkedFaces++;
        }
        Assert.True(checkedFaces > 10);
    }

    [Fact]
    public void A_large_void_is_shown_coarser_and_stays_closed()
    {
        var (session, cave) = PlanTests.Prepare("y");
        int fine = VoidSurface.Build(cave.Grid, session).Triangles.Count;
        var coarse = VoidSurface.Build(cave.Grid, session, maxTriangles: fine / 3);
        Assert.InRange(coarse.Triangles.Count, 1, fine / 3);
        var edges = new HashSet<(uint, uint)>();
        foreach (var t in coarse.Triangles)
            foreach (var e in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                Assert.True(edges.Add(e));
        Assert.All(edges, e => Assert.Contains((e.Item2, e.Item1), edges));
    }

    [Fact]
    public void A_point_cloud_is_shown_by_its_void_and_a_point_picked_on_it_is_moved_into_the_passage()
    {
        var cave = SyntheticCave.YJunction();
        var o = PlanTests.Base with { Void = PlanTests.Base.Void with { HoleClosing = 0.2 } };
        var session = MeshSurveySession.Open(new RawModel(null, RobustnessTests.Cloud(cave), false, true, "cloud"), o.Input);
        var grid = session.VoidForPreview(o);
        Assert.Same(grid, session.VoidForPreview(o));
        var model = PreviewModel.ModelOnly(session, grid, "cloud");
        var scrap = Assert.Single(model.Scraps);
        Assert.NotEmpty(scrap.Triangles);

        // A point of that surface on the wall of the main passage (the void's boundary below the axis
        // at x = 10), as a click would give it, is moved into the void.
        var wall = scrap.Points
            .Where(p => Math.Abs(p.X - 10) < 0.3 && Math.Abs(p.Y) < 0.3 && p.Z < 0)
            .OrderBy(p => p.Z).First();
        Assert.False(session.IsInVoid(wall + new CaveVector3(0, 0, -0.05)));
        var guide = new SurveyGuide { Start = new GuidePoint { Name = "a", Position = wall, Snap = GuideSnap.Surface } };
        var prepared = session.Prepare(o, guide);
        var s = session.Plan(prepared, o, guide);
        var start = s.Stations[s.StartStation].Position;
        Assert.True(prepared.Grid.Contains(session.Model.ToInternal(start)), start.ToString());
        Assert.True((start - wall).Length < 0.5, (start - wall).Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_point_cloud_run_with_a_point_picked_on_the_wall_finds_its_void_even_before_one_was_shown()
    {
        var cave = SyntheticCave.YJunction();
        var o = PlanTests.Base with { Void = PlanTests.Base.Void with { HoleClosing = 0.2 } };
        var cloud = RobustnessTests.Cloud(cave);
        // A point of the void's surface, from another session (the dialog's preview of the same cloud).
        var shown = MeshSurveySession.Open(new RawModel(null, cloud, false, true, "shown"), o.Input);
        var wall = VoidSurface.Build(shown.VoidForPreview(o), shown).Points
            .Where(p => Math.Abs(p.X - 10) < 0.3 && Math.Abs(p.Y) < 0.3 && p.Z < 0).OrderBy(p => p.Z).First();

        var session = MeshSurveySession.Open(new RawModel(null, cloud, false, true, "cloud"), o.Input);
        var guide = new SurveyGuide { Start = new GuidePoint { Name = "a", Position = wall, Snap = GuideSnap.Surface } };
        var prepared = session.Prepare(o, guide);
        Assert.Equal(1, prepared.VoidReport.Components);
        var s = session.Plan(prepared, o, guide);
        Assert.True(prepared.Grid.Contains(session.Model.ToInternal(s.Stations[s.StartStation].Position)));
        // The same guide again is the same preparation, though the point now snaps into a void.
        Assert.Same(prepared, session.Prepare(o, guide));
    }

    [Fact]
    public void A_point_cloud_start_point_outside_the_cave_does_not_lose_the_void()
    {
        var cave = SyntheticCave.YJunction();
        var o = PlanTests.Base with { Void = PlanTests.Base.Void with { HoleClosing = 0.2 } };
        var session = MeshSurveySession.Open(new RawModel(null, RobustnessTests.Cloud(cave), false, true, "cloud"), o.Input);
        var guide = new SurveyGuide { Start = new GuidePoint { Name = "a", Position = new CaveVector3(10, 0, 4) } };
        var prepared = session.Prepare(o, guide);
        Assert.Equal(1, prepared.VoidReport.Components);
        Assert.Contains(prepared.VoidReport.Warnings, w => w.Contains("No start point given was inside the cave", StringComparison.Ordinal));
    }
}
