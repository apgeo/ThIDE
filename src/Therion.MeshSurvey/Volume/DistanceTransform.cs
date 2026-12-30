// Exact Euclidean distance transform of the sparse void: for every void voxel, the squared distance
// (voxel units) to the nearest non-void voxel centre. Separable (Felzenszwalb & Huttenlocher 2012),
// one pass per axis. The void is sparse, so each pass works on runs of consecutive void voxels along
// its axis: the non-void voxel just beyond each end of a run has value 0, and no site farther out can
// beat it, so a run's lower envelope needs only its own voxels and those two ends. Linear in the
// number of void voxels, plus three sorts.

namespace Therion.MeshSurvey.Volume;

internal static class DistanceTransform
{
    public static int[] Compute(VoidGrid grid)
    {
        int n = grid.Count;
        var f = new long[n];
        if (n == 0) return [];

        var orders = new int[3][];
        Parallel.For(0, 3, axis => orders[axis] = SortedBy(grid, axis));

        // Pass along x: distance to the nearest gap in the row.
        ForEachRun(grid, orders[0], axis: 0, (ids, start, count, first, _) =>
        {
            for (int k = 0; k < count; k++)
            {
                long d = Math.Min(k + 1, count - k);
                f[ids[start + k]] = d * d;
            }
        });

        // Passes along y and z: lower envelope of parabolas over each run plus its two zero ends.
        foreach (int axis in (int[])[1, 2])
        {
            var before = f;
            var g = new long[n];
            ForEachRun(grid, orders[axis], axis, (ids, start, count, first, envelope) =>
            {
                int m = count + 2;
                envelope.Reserve(m);
                var (pos, val) = (envelope.Position, envelope.Value);
                pos[0] = first - 1; val[0] = 0;
                for (int k = 0; k < count; k++) { pos[k + 1] = first + k; val[k + 1] = before[ids[start + k]]; }
                pos[m - 1] = first + count; val[m - 1] = 0;
                envelope.Solve(m, first, count);
                for (int k = 0; k < count; k++) g[ids[start + k]] = envelope.Result[k];
            });
            f = g;
        }

        var result = new int[n];
        for (int i = 0; i < n; i++) result[i] = (int)Math.Min(int.MaxValue, f[i]);
        return result;
    }

    /// <summary>Voxel indices sorted so that runs along <paramref name="axis"/> are contiguous:
    /// by the other two coordinates, then by the axis coordinate.</summary>
    private static int[] SortedBy(VoidGrid grid, int axis)
    {
        int n = grid.Count;
        var keys = new long[n];
        var ids = new int[n];
        for (int i = 0; i < n; i++)
        {
            var (x, y, z) = grid.Coordinates(i);
            keys[i] = axis switch
            {
                0 => VoxelKey.Pack(z, y, x),
                1 => VoxelKey.Pack(z, x, y),
                _ => VoxelKey.Pack(y, x, z),
            };
            ids[i] = i;
        }
        Array.Sort(keys, ids);
        return ids;
    }

    private delegate void RunAction(int[] ids, int start, int count, int first, Envelope envelope);

    private static int Along(VoidGrid grid, int id, int axis)
    {
        var (x, y, z) = grid.Coordinates(id);
        return axis == 0 ? x : axis == 1 ? y : z;
    }

    private static (int, int) Across(VoidGrid grid, int id, int axis)
    {
        var (x, y, z) = grid.Coordinates(id);
        return axis == 0 ? (y, z) : axis == 1 ? (x, z) : (x, y);
    }

    /// <summary>Calls <paramref name="action"/> for every run of consecutive voxels along an axis, on many
    /// threads: runs share no voxel, so the order does not matter.</summary>
    private static void ForEachRun(VoidGrid grid, int[] order, int axis, RunAction action)
    {
        int n = order.Length;
        bool Starts(int i) => i == 0 || Along(grid, order[i], axis) != Along(grid, order[i - 1], axis) + 1
            || Across(grid, order[i], axis) != Across(grid, order[i - 1], axis);
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, n), () => new Envelope(), (range, _, envelope) =>
        {
            // The runs that start in this range, the last one to its end.
            int i = range.Item1;
            while (i < range.Item2 && !Starts(i)) i++;
            while (i < range.Item2)
            {
                int start = i++;
                while (i < n && !Starts(i)) i++;
                action(order, start, i - start, Along(grid, order[start], axis), envelope);
            }
            return envelope;
        }, _ => { });
    }

    /// <summary>Room for one lower envelope, kept from run to run.</summary>
    private sealed class Envelope
    {
        public long[] Position = [], Value = [], Result = [];
        private int[] _v = [];
        private double[] _z = [];

        public void Reserve(int m)
        {
            if (Position.Length >= m) return;
            int size = Math.Max(64, 2 * m);
            Position = new long[size]; Value = new long[size]; Result = new long[size];
            _v = new int[size]; _z = new double[size + 1];
        }

        /// <summary>For q = first … first+count-1: min over the first <paramref name="m"/> sites of (q − pos)² + val.</summary>
        public void Solve(int m, int first, int count)
        {
            var (pos, val, v, z) = (Position, Value, _v, _z);
            int k = 0;
            v[0] = 0;
            z[0] = double.NegativeInfinity;
            z[1] = double.PositiveInfinity;
            for (int q = 1; q < m; q++)
            {
                double s = Intersect(pos, val, q, v[k]);
                while (s <= z[k])
                {
                    k--;
                    s = Intersect(pos, val, q, v[k]);
                }
                k++;
                v[k] = q;
                z[k] = s;
                z[k + 1] = double.PositiveInfinity;
            }
            int j = 0;
            for (int i = 0; i < count; i++)
            {
                long q = first + i;
                while (z[j + 1] < q) j++;
                long d = q - pos[v[j]];
                Result[i] = d * d + val[v[j]];
            }
        }
    }

    private static double Intersect(long[] pos, long[] val, int q, int p) =>
        ((val[q] + pos[q] * (double)pos[q]) - (val[p] + pos[p] * (double)pos[p])) / (2.0 * (pos[q] - pos[p]));
}
