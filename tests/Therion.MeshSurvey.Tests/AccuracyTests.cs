// How close a derived line comes to the axis of a gallery whose axis is known: the discrete Fréchet
// distance between the two (the longest leash two walkers need, each keeping to their own line), over
// the hydraulic diameter of the passage, as Racine et al. compare centrelines of cave conduits. Two
// lines are measured: the axis the stations are chosen from, and the legs themselves, which cut every
// bend a little by design. And how square the rings of splays are to the passage.

using System.Collections.Concurrent;
using Therion.Cave3D;
using Therion.MeshSurvey.Model;
using Therion.MeshSurvey.Plan;
using Therion.MeshSurvey.Tests.Synthetic;

namespace Therion.MeshSurvey.Tests;

public class AccuracyTests
{
    private const double Step = 0.1;

    private static readonly ConcurrentDictionary<string, Lazy<(Tube Tube, MeshSurveySession Session, PreparedCave Cave)>> Galleries = new();

    private static (Tube Tube, MeshSurveySession Session, PreparedCave Cave) Prepare(string name) => Galleries.GetOrAdd(name, n => new(() => Build(n))).Value;

    private static (Tube Tube, MeshSurveySession Session, PreparedCave Cave) Build(string name)
    {
        var tube = SyntheticCave.Gallery(name);
        var session = MeshSurveySession.Open(new RawModel(new SyntheticCave().Add(tube).Mesh(0.2), null, false, true, name), PlanTests.Base.Input);
        return (tube, session, session.Prepare(PlanTests.Base));
    }

    [Theory]
    [InlineData("cylinder", 0.04, 0.08)]
    [InlineData("ellipse", 0.04, 0.08)]
    [InlineData("rough", 0.08, 0.10)]
    [InlineData("winding", 0.05, 0.40)]
    [InlineData("meander", 0.05, 0.40)]
    [InlineData("rough meander", 0.18, 0.45)]
    [InlineData("wide", 0.05, 0.40)]
    [InlineData("spiral", 0.05, 0.40)]
    public void The_line_keeps_to_the_axis_of_the_gallery(string name, double axisLimit, double legsLimit)
    {
        var (tube, session, cave) = Prepare(name);
        var edge = Assert.Single(cave.Skeleton.Graph.LiveEdges);
        var axis = AxisPath.From(edge.Points, cave.Grid, 0.25, (o, d) => Anchoring.Cast(session, o, d, 50, out var hit) ? (hit - o).Length : null);
        var survey = session.Plan(cave, PlanTests.Base);
        double centred = Gap(tube, axis.Points.Select(session.Model.ToModel));
        double legs = Gap(tube, survey.Branches[0].Stations.Select(i => survey.Stations[i].Position));
        Assert.True(centred < axisLimit, $"the axis strays {centred:0.000} hydraulic diameters");
        Assert.True(legs < legsLimit, $"the legs stray {legs:0.000} hydraulic diameters");
    }

    [Theory]
    [InlineData("cylinder", 1, 2)]
    [InlineData("ellipse", 1, 2)]
    [InlineData("rough", 2, 4)]
    [InlineData("winding", 2.5, 5)]
    [InlineData("meander", 3.5, 7)]
    [InlineData("rough meander", 7, 14)]
    [InlineData("wide", 2.5, 5)]
    [InlineData("spiral", 2.5, 5)]
    public void Rings_stand_square_to_the_passage(string name, double meanLimit, double maxLimit)
    {
        var (tube, session, cave) = Prepare(name);
        var angles = OffSquare(tube, session, cave, squareToPassage: true);
        Assert.True(angles.Average() < meanLimit && angles.Max() < maxLimit, $"off square: mean {angles.Average():0.0}°, most {angles.Max():0.0}°");
    }

    [Fact]
    public void Rings_square_to_the_legs_can_be_asked_for()
    {
        var (tube, session, cave) = Prepare("meander");
        Assert.True(OffSquare(tube, session, cave, squareToPassage: false).Average() > 2 * OffSquare(tube, session, cave, squareToPassage: true).Average());
    }

    /// <summary>By how many degrees each ring is off square to the gallery's true axis.</summary>
    private static List<double> OffSquare(Tube tube, MeshSurveySession session, PreparedCave cave, bool squareToPassage)
    {
        var survey = session.Plan(cave, PlanTests.Base with { Splays = new SplayOptions { Mode = SplayMode.Ring, Count = 8, ForeBack = false, ScaleBySize = false, RingSquareToPassage = squareToPassage } });
        var angles = new List<double>();
        var truth = Dense(tube.Axis);
        foreach (var station in survey.Stations)
        {
            int k = Nearest(truth, station.Position);
            if (k * Step < End(tube) || (truth.Count - 1 - k) * Step < End(tube)) continue;
            var along = (truth[k + 1] - truth[k - 1]).Normalized();
            var shots = survey.Splays.Where(s => s.Station == station.Index).Select(s => (s.End - station.Position).Normalized()).ToList();
            if (shots.Count < 3) continue;
            var normal = CaveVector3.Zero;
            for (int i = 0; i < shots.Count; i++) normal += shots[i].Cross(shots[(i + 1) % shots.Count]);
            normal = normal.Normalized();
            angles.Add(Math.Acos(Math.Min(1, Math.Abs(normal.Dot(along)))) * 180 / Math.PI);
        }
        Assert.NotEmpty(angles);
        return angles;
    }

    [Theory]
    [InlineData(0.35, false, true)]
    [InlineData(0.35, true, true)]
    [InlineData(1.0, false, false)]
    [InlineData(1.0, true, false)]
    public void The_roomiest_route_goes_round_a_squeeze_but_not_round_a_slightly_lower_gallery(double narrow, bool squeezeBefore, bool round)
    {
        var o = PlanTests.Base with { Void = new VoidOptions { VoxelSize = 0.15 } };
        var session = MeshSurveySession.Open(new RawModel(SyntheticCave.TwoWays(narrow, squeezeBefore).Mesh(0.15), null, false, true, "two ways"), o.Input);
        var cave = session.Prepare(o);
        DerivedSurvey Line(MainlineStrategy strategy) => session.Plan(cave, o with { Mainline = new MainlineOptions { Strategy = strategy }, Laterals = new LateralOptions { MaxDepth = 0 } });
        bool GoesRound(DerivedSurvey s) => s.Branches[0].Stations.Max(i => s.Stations[i].Position.Y) > 10;
        var longest = Line(MainlineStrategy.Longest);
        var roomiest = Line(MainlineStrategy.Roomiest);
        Assert.False(GoesRound(longest));
        Assert.Equal(round, GoesRound(roomiest));
        // The same two ends either way.
        CaveVector3 End(DerivedSurvey s) => s.Stations[s.Branches[0].Stations[^1]].Position;
        Assert.True((End(longest) - End(roomiest)).Length < 0.5);
        Assert.Equal(0, roomiest.Report.Plan.BlockedLegs);
    }

    /// <summary>The ends are left out: a line may stop anywhere in the rounded end of a tube.</summary>
    private static double End(Tube t) => 1.5 * Math.Max(t.HalfWidth, t.HalfHeight);

    private static double Gap(Tube tube, IEnumerable<CaveVector3> line)
    {
        var truth = Dense(tube.Axis);
        var other = Dense(line.ToList());
        if ((other[0] - truth[0]).Length > (other[^1] - truth[0]).Length) other.Reverse();
        int cut = (int)Math.Ceiling(End(tube) / Step);
        var from = truth[cut];
        var to = truth[^(cut + 1)];
        int a = Nearest(other, from), b = Nearest(other, to);
        return Frechet(truth.GetRange(cut, truth.Count - 2 * cut), other.GetRange(a, b - a + 1)) / tube.HydraulicDiameter;
    }

    private static int Nearest(List<CaveVector3> line, CaveVector3 p) =>
        Enumerable.Range(0, line.Count).MinBy(i => (line[i] - p).LengthSquared);

    /// <summary>The line as points <see cref="Step"/> apart along it.</summary>
    private static List<CaveVector3> Dense(IReadOnlyList<CaveVector3> line)
    {
        var result = new List<CaveVector3> { line[0] };
        double left = Step;
        for (int i = 1; i < line.Count; i++)
        {
            double length = (line[i] - line[i - 1]).Length, at = left;
            for (; at <= length; at += Step) result.Add(line[i - 1].Lerp(line[i], at / length));
            left = at - length;
        }
        return result;
    }

    private static double Frechet(List<CaveVector3> p, List<CaveVector3> q)
    {
        var row = new double[q.Count];
        for (int i = 0; i < p.Count; i++)
        {
            double diagonal = 0;
            for (int j = 0; j < q.Count; j++)
            {
                double before = i == 0 ? (j == 0 ? 0 : row[j - 1]) : j == 0 ? row[0] : Math.Min(row[j], Math.Min(row[j - 1], diagonal));
                diagonal = row[j];
                row[j] = Math.Max(before, (p[i] - q[j]).Length);
            }
        }
        return row[^1];
    }
}
