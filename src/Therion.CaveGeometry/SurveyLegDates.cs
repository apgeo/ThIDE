// The survey dates of one model of a cave, found for the legs of another model of the same cave by
// where their two stations are. A Therion .lox has the walls and no dates; the Survex .3d of the
// same survey has the dates: its legs are matched to the .lox's by their ends, to the centimetre,
// in the coordinates of the files. The reveal by date (RevealField) uses it, and so can whoever
// wants the dates on the legs themselves.

using Therion.Cave3D;

namespace Therion.CaveGeometry;

/// <summary>
/// The dated legs of a model of a cave (a <c>.3d</c>), to look up by the positions of a leg's two
/// stations. A <c>.3d</c> file holds its coordinates in whole centimetres, so a place is the
/// centimetre it rounds to, and one centimetre to either side in each axis is taken for the same
/// place. The direction of a leg does not matter. Only the legs of the cave itself count: splays,
/// surface legs and duplicates are left out. A leg surveyed twice has its earliest date.
/// </summary>
public sealed class SurveyLegDates
{
    private readonly Dictionary<(long, long, long), int> _places = [];
    private readonly Dictionary<(int, int), (DateOnly From, DateOnly To)> _dates = [];

    /// <param name="dated">The model whose legs have the dates (<see cref="CaveShot.DateFrom"/>).</param>
    public SurveyLegDates(CaveModel dated)
    {
        ArgumentNullException.ThrowIfNull(dated);
        foreach (var shot in dated.Shots)
        {
            if (shot.DateFrom is not { } day || !TubeMesher.IsMeshed(shot)) continue;
            var key = Pair(Place(shot.FromPosition, add: true), Place(shot.ToPosition, add: true));
            var dates = (day, shot.DateTo is { } to && to >= day ? to : day);
            // A leg that was surveyed twice was found the first time.
            if (!_dates.TryGetValue(key, out var earlier) || day < earlier.From) _dates[key] = dates;
        }
    }

    /// <summary>How many dated legs there are to match.</summary>
    public int Count => _dates.Count;

    /// <summary>The day the leg from <paramref name="from"/> to <paramref name="to"/> (or back) was
    /// surveyed, in the coordinates of the dated model; null when no dated leg has those ends.</summary>
    public DateOnly? DateOf(CaveVector3 from, CaveVector3 to) => DatesOf(from, to)?.From;

    /// <summary>As <see cref="DateOf"/>, with the end of the survey's date range as well (the same
    /// day when the file gives one day).</summary>
    public (DateOnly From, DateOnly To)? DatesOf(CaveVector3 from, CaveVector3 to)
    {
        int a = Place(from, add: false), b = Place(to, add: false);
        return a >= 0 && b >= 0 && _dates.TryGetValue(Pair(a, b), out var dates) ? dates : null;
    }

    /// <summary>
    /// The legs <paramref name="shots"/> (of a model without dates, a <c>.lox</c>'s) with the
    /// dates of <paramref name="dated"/> on those that have none and whose two ends a dated leg
    /// has (<see cref="CaveShot.DateFrom"/> and <see cref="CaveShot.DateTo"/>); the other legs as
    /// they were, in the same order. Both are in the coordinates of their files. Build the dated
    /// model with them in place of its own <see cref="CaveModel.Shots"/>.
    /// </summary>
    /// <param name="matched">How many legs were given a date.</param>
    public static IReadOnlyList<CaveShot> CopyDates(IReadOnlyList<CaveShot> shots, CaveModel dated, out int matched)
    {
        ArgumentNullException.ThrowIfNull(shots);
        var known = new SurveyLegDates(dated);
        int count = 0;
        var copied = shots.Select(shot =>
        {
            if (shot.DateFrom is not null || known.DatesOf(shot.FromPosition, shot.ToPosition) is not { } dates) return shot;
            count++;
            return shot with { DateFrom = dates.From, DateTo = dates.To };
        }).ToList();
        matched = count;
        return copied;
    }

    private static (int, int) Pair(int a, int b) => a <= b ? (a, b) : (b, a);

    private int Place(CaveVector3 p, bool add)
    {
        var cell = ((long)Math.Round(p.X * 100.0), (long)Math.Round(p.Y * 100.0), (long)Math.Round(p.Z * 100.0));
        if (_places.TryGetValue(cell, out int place)) return place;
        for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
                for (long dz = -1; dz <= 1; dz++)
                    if (_places.TryGetValue((cell.Item1 + dx, cell.Item2 + dy, cell.Item3 + dz), out place)) return place;
        if (!add) return -1;
        _places[cell] = _places.Count;
        return _places.Count - 1;
    }
}
