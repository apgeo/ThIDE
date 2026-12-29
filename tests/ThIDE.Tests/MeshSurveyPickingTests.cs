// Pointing at the model to place guide points: the dialog shows the model alone in the 3-D viewer, a
// click on the walls adds a point (snapped onto the passage side) joined to the one before, the crosshair button moves a
// point to the next click, clicks on another model are ignored, the guide's points are marked on the
// model, and the viewer page is told to pick and to mark. Invented models only.

using System.Text.Json;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;
using Therion.CaveGeometry.Writers;
using Therion.MeshSurvey;
using Therion.MeshSurvey.Plan;
using Therion.MeshSurvey.Tests.Synthetic;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public class MeshSurveyPickingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("thide-meshpick-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private sealed class FakeViewer : IMeshSurveyViewer
    {
        public readonly List<string> Shown = [];
        public IReadOnlyList<Model3DPointMarker> Markers = [];
        public string? ShownPath { get; set; }
        public bool Picking { get; set; }
        public event EventHandler<Model3DSurfacePoint>? Picked;
        public void Show(string path) { Shown.Add(path); ShownPath = path; }
        public void SetMarkers(IReadOnlyList<Model3DPointMarker> markers) => Markers = markers;
        public void Click(double x, double y, double z, string? path = null) =>
            Picked?.Invoke(this, new Model3DSurfacePoint(x, y, z, "scraps", path ?? ShownPath));
    }

    private async Task<(MeshSurveyViewModel Vm, FakeViewer Viewer)> OpenedAsync()
    {
        var path = Path.Combine(_dir, "bend.stl");
        StlWriter.WriteFile(SyntheticCave.Bend().Mesh(0.25), path);
        var viewer = new FakeViewer();
        var vm = new MeshSurveyViewModel(null, null, null, null, TimeSpan.Zero, viewer) { ModelPath = path };
        await vm.OpenModelAsync();
        Assert.True(vm.HasModel, vm.ErrorMessage);
        return (vm, viewer);
    }

    [Fact]
    public async Task Turning_picking_on_shows_the_model_alone_in_the_viewer()
    {
        var (vm, viewer) = await OpenedAsync();
        Assert.True(vm.CanPick);
        vm.IsPicking = true;
        await WaitAsync(() => viewer.Shown.Count == 1);
        Assert.True(viewer.Picking);
        var model = LoxReader.ReadFile(viewer.Shown[0]);
        Assert.NotEmpty(model.Scraps);
        // One named station; the other two are the corners that give the viewer the model's size.
        Assert.Single(model.Stations, st => st.Name.Length > 0);
        Assert.Equal(2, model.Shots.Count);
        Assert.Equal(vm.ModelPreviewPath, viewer.Shown[0]);

        // Already showing it: turning picking off and on again does not load it again.
        vm.IsPicking = false;
        Assert.False(viewer.Picking);
        vm.IsPicking = true;
        Assert.Single(viewer.Shown);
    }

    [Fact]
    public async Task Clicks_on_the_walls_add_points_joined_by_legs_that_are_checked_inside_the_passage()
    {
        var (vm, viewer) = await OpenedAsync();
        await vm.ShowModelAsync();
        vm.IsPicking = true;
        // The floor of the 1.2 m passage at x = 3 and x = 11, as clicks on it give them.
        viewer.Click(3, 0, -1.2);
        viewer.Click(11, 0, -1.2);
        Assert.Equal(2, vm.Points.Count);
        Assert.All(vm.Points, p => Assert.Equal(GuideSnap.Surface, p.Snap));
        var leg = Assert.Single(vm.Legs);
        Assert.Equal((vm.Points[0].Name, vm.Points[1].Name), (leg.From, leg.To));
        await vm.WaitForLegChecksAsync();
        Assert.NotEqual(LegCheckStatus.Blocked, leg.Check?.Status);
        Assert.Equal(2, viewer.Markers.Count);
        Assert.Equal(vm.Points.Select(p => p.Name), viewer.Markers.Select(m => m.Label));

        // Without joining, the next point stands alone.
        vm.ConnectPicked = false;
        viewer.Click(6, 0, 1.2);
        Assert.Equal(3, vm.Points.Count);
        Assert.Single(vm.Legs);
    }

    [Fact]
    public async Task The_pick_button_moves_that_point_to_the_next_click_and_the_start_point_too()
    {
        var (vm, viewer) = await OpenedAsync();
        await vm.ShowModelAsync();
        vm.AddPoint();
        var row = vm.Points[0];
        vm.PickInto(row);
        Assert.True(vm.IsPicking);
        Assert.Same(row, vm.PickTarget);
        viewer.Click(4, 1.2, 0);
        Assert.Single(vm.Points);
        Assert.True(row.TryGetPosition(out var p));
        Assert.Equal(new CaveVector3(4, 1.2, 0), p);
        Assert.Equal(GuideSnap.Surface, row.Snap);
        Assert.Null(vm.PickTarget);

        Assert.True(vm.StartAutomatic);
        vm.PickInto(vm.StartPoint);
        Assert.False(vm.StartAutomatic);
        viewer.Click(1, 0, 1.2);
        Assert.True(vm.StartPoint.TryGetPosition(out var s));
        Assert.Equal(new CaveVector3(1, 0, 1.2), s);
        Assert.Contains(viewer.Markers, m => m.Id == "start" && m.X == 1 && m.Z == 1.2);
    }

    [Fact]
    public async Task A_click_on_another_model_or_with_picking_off_places_nothing()
    {
        var (vm, viewer) = await OpenedAsync();
        await vm.ShowModelAsync();
        viewer.Click(3, 0, -1.2);
        Assert.Empty(vm.Points);
        vm.IsPicking = true;
        viewer.Click(3, 0, -1.2, path: Path.Combine(_dir, "other.lox"));
        Assert.Empty(vm.Points);
        Assert.NotEmpty(vm.PickStatus);
    }

    [Fact]
    public async Task Points_are_given_in_the_file_s_own_coordinates_when_the_guide_uses_them()
    {
        var path = Path.Combine(_dir, "rotated.stl");
        var mesh = SyntheticCave.Straight(30, 1.5).Mesh(0.25);
        // The file's +Y points east: with north rotation 90, model (10, 0, 0) is the file's (0, 10, 0).
        StlWriter.WriteFile(mesh with { Vertices = mesh.Vertices.Select(v => new CaveVector3(-v.Y, v.X, v.Z)).ToList() }, path);
        var viewer = new FakeViewer();
        var vm = new MeshSurveyViewModel(null, null, null, null, TimeSpan.Zero, viewer) { ModelPath = path };
        vm.NorthRotation = "90";
        vm.Units = ModelLengthUnit.Metres;
        await vm.OpenModelAsync();
        Assert.True(vm.HasModel, vm.ErrorMessage);
        vm.GuideFrame = GuideFrame.Source;
        await vm.ShowModelAsync();
        vm.IsPicking = true;
        viewer.Click(10, 0, 0);
        Assert.True(vm.Points[0].TryGetPosition(out var p));
        Assert.True((p - new CaveVector3(0, 10, 0)).Length < 1e-6, p.ToString());
        // The marker is in model coordinates, where it was clicked.
        var m = Assert.Single(viewer.Markers);
        Assert.True(Math.Abs(m.X - 10) < 1e-6 && Math.Abs(m.Y) < 1e-6, $"{m.X} {m.Y}");
    }

    [Fact]
    public async Task Closing_the_dialog_stops_picking_and_takes_the_markers_away()
    {
        var (vm, viewer) = await OpenedAsync();
        await vm.ShowModelAsync();
        vm.IsPicking = true;
        viewer.Click(3, 0, -1.2);
        Assert.NotEmpty(viewer.Markers);
        vm.DetachViewer();
        Assert.False(viewer.Picking);
        Assert.Empty(viewer.Markers);
        viewer.Click(8, 0, -1.2);
        Assert.Single(vm.Points);
    }

    [Fact]
    public void Without_a_viewer_there_is_no_picking()
    {
        var vm = new MeshSurveyViewModel(null, null, null, null, TimeSpan.Zero);
        Assert.False(vm.CanPick);
        vm.IsPicking = true;
        Assert.False(vm.IsPicking);
    }

    [Fact]
    public void The_viewer_page_is_told_to_pick_and_to_mark_and_reports_clicks_only_while_picking()
    {
        var vm = new Model3DViewerViewModel(new FakeHost(), new StationSourceResolver(), new NullDocumentService(), new FakeShell());
        var scripts = new List<string>();
        vm.ScriptRequested += (_, js) => scripts.Add(js);
        var picks = new List<Model3DSurfacePoint>();
        vm.SurfacePicked += (_, p) => picks.Add(p);

        vm.SurfacePicking = true;
        vm.SetPointMarkers([new Model3DPointMarker("a", "p1", 1.5, -2, 3.25, "#ef6c00")]);
        Assert.Empty(scripts);   // the page is not ready yet
        vm.OnWebMessage("""{"type":"ready"}""");
        Assert.Contains("cvSetSurfacePicking(true)", scripts);
        var markers = scripts.Last(s => s.StartsWith("cvSetPointMarkers(", StringComparison.Ordinal));
        var list = JsonDocument.Parse(markers["cvSetPointMarkers(".Length..^1]).RootElement;
        Assert.Equal("p1", list[0].GetProperty("label").GetString());
        Assert.Equal(3.25, list[0].GetProperty("z").GetDouble());

        vm.OnWebMessage("""{"type":"surface","x":1,"y":2,"z":-3.5,"feature":"scraps"}""");
        var pick = Assert.Single(picks);
        Assert.Equal((1.0, 2.0, -3.5, "scraps"), (pick.X, pick.Y, pick.Z, pick.Feature));

        vm.SurfacePicking = false;
        Assert.Equal("cvSetSurfacePicking(false)", scripts[^1]);
        vm.OnWebMessage("""{"type":"surface","x":1,"y":2,"z":3}""");
        Assert.Single(picks);

        // A link takes its markers and picking away when it is done with.
        var link = new Model3DViewerLink(vm, _ => { });
        link.Picking = true;
        link.SetMarkers([new Model3DPointMarker("b", "p2", 0, 0, 0)]);
        link.Dispose();
        Assert.False(vm.SurfacePicking);
        Assert.Empty(vm.PointMarkers);
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (int i = 0; i < 600 && !done(); i++) await Task.Delay(50);
        Assert.True(done());
    }

    private sealed class FakeHost : ICaveview3DAssetHost
    {
        public bool IsAvailable => true;
        public bool IsListening => true;
        public bool TryStart() => true;
        public string? ViewerUrl => "http://127.0.0.1:1/viewer.html";
        public string? StageModel(string modelPath) => "m1.lox";
        public void Dispose() { }
    }

    private sealed class FakeShell : Therion.Build.IShellOpener
    {
        public bool Open(string path) => true;
        public bool RevealInFileManager(string path) => true;
    }
}
