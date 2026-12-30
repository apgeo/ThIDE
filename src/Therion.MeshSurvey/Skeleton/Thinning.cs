// Distance-ordered homotopic thinning of the void to a curve skeleton (after Pudney 1998): voxels are
// peeled in order of their distance to the wall, nearest first, and one is removed only if it is
// simple (removing it changes neither the void's parts, its loops nor its cavities — the 26/6
// topological numbers are both 1) and is not the end of a curve. What is left is a one-voxel-thin
// set of curves along the middle of the passages with exactly the void's topology: every real loop
// survives as a loop.

using Therion.MeshSurvey.Volume;

namespace Therion.MeshSurvey.Skeleton;

internal static class Thinning
{
    /// <summary>The skeleton: a flag per void voxel.</summary>
    public static bool[] Run(VoidGrid grid, CancellationToken ct)
    {
        int n = grid.Count;
        var alive = new bool[n];
        Array.Fill(alive, true);
        // A bucket queue on the integer squared distance: O(1) per step, nearest-to-the-wall first,
        // first-in first-out within a bucket (deterministic: the boundary is queued in voxel order).
        int maxD = 0;
        for (int id = 0; id < n; id++) maxD = Math.Max(maxD, grid.SquaredDistance[id]);
        var buckets = new Queue<int>?[maxD + 1];
        var queued = new bool[n];
        int current = int.MaxValue;
        void Push(int id)
        {
            int d = grid.SquaredDistance[id];
            (buckets[d] ??= new Queue<int>()).Enqueue(id);
            queued[id] = true;
            if (d < current) current = d;
        }
        Span<int> n6 = stackalloc int[6];
        for (int id = 0; id < n; id++)
        {
            grid.Neighbours6(id, n6);
            foreach (int k in n6)
                if (k < 0) { Push(id); break; }
        }

        Span<int> n26 = stackalloc int[26];
        int processed = 0;
        while (current <= maxD)
        {
            var bucket = buckets[current];
            if (bucket is null || bucket.Count == 0) { current++; continue; }
            int id = bucket.Dequeue();
            if ((++processed & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            queued[id] = false;
            if (!alive[id]) continue;
            grid.Neighbours26(id, n26);
            int mask = 0, count = 0;
            for (int i = 0; i < 26; i++)
            {
                int k = n26[i];
                if (k >= 0 && alive[k]) { mask |= 1 << i; count++; }
            }
            if (count <= 1) continue; // a curve end or an isolated voxel stays
            if (!SimplePoint.IsSimple(mask)) continue;
            alive[id] = false;
            for (int i = 0; i < 26; i++)
            {
                int k = n26[i];
                if (k >= 0 && alive[k] && !queued[k]) Push(k);
            }
        }
        return alive;
    }

}

/// <summary>The simple-point test for 26-connected objects with a 6-connected background, on the
/// 26-neighbourhood given as a bit mask (bit i = neighbour i in <see cref="VoidGrid.Neighbours26"/>'s
/// order: dz, dy, dx from −1 to 1, the centre left out).</summary>
internal static class SimplePoint
{
    private static readonly (int X, int Y, int Z)[] Offsets = BuildOffsets();
    private static readonly int[] Adjacent26 = BuildAdjacency(26);
    private static readonly int[] Adjacent6 = BuildAdjacency(6);
    private static readonly int Faces = Where(o => Math.Abs(o.X) + Math.Abs(o.Y) + Math.Abs(o.Z) == 1);
    private static readonly int In18 = Where(o => Math.Abs(o.X) + Math.Abs(o.Y) + Math.Abs(o.Z) <= 2);

    private static int Where(Func<(int X, int Y, int Z), bool> test)
    {
        int bits = 0;
        for (int i = 0; i < 26; i++) if (test(Offsets[i])) bits |= 1 << i;
        return bits;
    }

    private static (int, int, int)[] BuildOffsets()
    {
        var list = new List<(int, int, int)>();
        for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (dx != 0 || dy != 0 || dz != 0) list.Add((dx, dy, dz));
        return list.ToArray();
    }

    /// <summary>For each neighbour, the others adjacent to it, as bits.</summary>
    private static int[] BuildAdjacency(int connectivity)
    {
        var offsets = BuildOffsets();
        var result = new int[26];
        for (int i = 0; i < 26; i++)
        {
            int bits = 0;
            for (int j = 0; j < 26; j++)
            {
                if (i == j) continue;
                int dx = Math.Abs(offsets[i].Item1 - offsets[j].Item1);
                int dy = Math.Abs(offsets[i].Item2 - offsets[j].Item2);
                int dz = Math.Abs(offsets[i].Item3 - offsets[j].Item3);
                bool adjacent = connectivity == 26 ? Math.Max(dx, Math.Max(dy, dz)) == 1 : dx + dy + dz == 1;
                if (adjacent) bits |= 1 << j;
            }
            result[i] = bits;
        }
        return result;
    }

    public static bool IsSimple(int mask)
    {
        // T26: the object neighbours form exactly one 26-connected component.
        if (mask == 0 || Flood(mask & -mask, mask, Adjacent26) != mask) return false;

        // T6: the background in the 18-neighbourhood, 6-connected, has exactly one component that
        // touches a face neighbour of the centre.
        int background = In18 & ~mask, faces = background & Faces;
        return faces != 0 && (faces & ~Flood(faces & -faces, background, Adjacent6)) == 0;
    }

    /// <summary>The part of <paramref name="set"/> connected to <paramref name="seed"/> (one bit).</summary>
    private static int Flood(int seed, int set, int[] adjacency)
    {
        int reached = seed, front = seed;
        while (front != 0)
        {
            int next = 0;
            for (int f = front; f != 0; f &= f - 1) next |= adjacency[System.Numerics.BitOperations.TrailingZeroCount(f)];
            front = next & set & ~reached;
            reached |= front;
        }
        return reached;
    }
}
