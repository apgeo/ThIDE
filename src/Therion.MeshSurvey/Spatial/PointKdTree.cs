// Nearest point among many, for many queries: a k-d tree over the points (median splits, built once).
// A grid of cells answers "which points are within r" well, but "which point is nearest" costs a
// search outwards ring by ring, and a query far from every point (a wall sample in a wide chamber,
// beside an axis metres away) visits thousands of empty cells. The tree answers it in O(log n).

using Therion.Cave3D;

namespace Therion.MeshSurvey.Spatial;

internal sealed class PointKdTree
{
    private readonly IReadOnlyList<CaveVector3> _points;
    private readonly int[] _order;   // point indices, arranged as an implicit balanced tree
    private readonly byte[] _axis;   // split axis of the node at each position

    public PointKdTree(IReadOnlyList<CaveVector3> points)
    {
        _points = points;
        _order = new int[points.Count];
        for (int i = 0; i < _order.Length; i++) _order[i] = i;
        _axis = new byte[points.Count];
        Build(0, _order.Length);
    }

    public int Count => _order.Length;

    private double Coord(int point, int axis) => axis switch { 0 => _points[point].X, 1 => _points[point].Y, _ => _points[point].Z };

    // Node of [lo, hi) is at the middle; its children are the halves either side.
    private void Build(int lo, int hi)
    {
        var stack = new Stack<(int Lo, int Hi)>();
        stack.Push((lo, hi));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            if (b - a <= 0) continue;
            // Split on the widest extent of this range.
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            for (int i = a; i < b; i++)
            {
                var p = _points[_order[i]];
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
                minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
            }
            double ex = maxX - minX, ey = maxY - minY, ez = maxZ - minZ;
            int axis = ex >= ey && ex >= ez ? 0 : ey >= ez ? 1 : 2;
            int mid = (a + b) >> 1;
            Select(a, b - 1, mid, axis);
            _axis[mid] = (byte)axis;
            stack.Push((a, mid));
            stack.Push((mid + 1, b));
        }
    }

    // Quickselect: puts the k-th smallest (on this axis) at k, smaller before, larger after.
    private void Select(int left, int right, int k, int axis)
    {
        while (right > left)
        {
            double pivot = Coord(_order[(left + right) >> 1], axis);
            int i = left, j = right;
            while (i <= j)
            {
                while (Coord(_order[i], axis) < pivot) i++;
                while (Coord(_order[j], axis) > pivot) j--;
                if (i <= j) { (_order[i], _order[j]) = (_order[j], _order[i]); i++; j--; }
            }
            if (k <= j) right = j;
            else if (k >= i) left = i;
            else return;
        }
    }

    /// <summary>Index of the point nearest <paramref name="q"/> (the lowest index among equals), or -1 when there are none.</summary>
    public int Nearest(CaveVector3 q)
    {
        if (_order.Length == 0) return -1;
        int best = -1;
        double bestD = double.PositiveInfinity;
        var stack = new Stack<(int Lo, int Hi, double Bound)>();
        stack.Push((0, _order.Length, 0));
        while (stack.Count > 0)
        {
            var (lo, hi, bound) = stack.Pop();
            if (hi <= lo || bound > bestD) continue;
            int mid = (lo + hi) >> 1;
            int point = _order[mid];
            double d = (_points[point] - q).LengthSquared;
            if (d < bestD || (d == bestD && point < best)) { bestD = d; best = point; }
            int axis = _axis[mid];
            double diff = (axis == 0 ? q.X : axis == 1 ? q.Y : q.Z) - Coord(point, axis);
            double planeD = diff * diff;
            // Far side first onto the stack, so the near side is searched first.
            if (diff < 0)
            {
                stack.Push((mid + 1, hi, planeD));
                stack.Push((lo, mid, 0));
            }
            else
            {
                stack.Push((lo, mid, planeD));
                stack.Push((mid + 1, hi, 0));
            }
        }
        return best;
    }
}
