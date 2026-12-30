// A sparse set of voxels: 8×8×8 blocks of bits, only where the set has members. Caves fill well
// under one percent of their bounding box, so a dense grid is out of the question at the
// resolution a squeeze needs; this keeps one bit per voxel near the void and nothing elsewhere.
// Enumeration is in a fixed order (block key, then position in the block), so everything built
// from it is deterministic.

namespace Therion.MeshSurvey.Volume;

/// <summary>Packed voxel coordinates.</summary>
internal static class VoxelKey
{
    private const int Bits = 21;
    private const int Bias = 1 << 20;
    private const long Mask = (1L << Bits) - 1;

    /// <summary>The largest coordinate magnitude a key can hold.</summary>
    public const int Limit = Bias - 2;

    public static long Pack(int x, int y, int z) =>
        ((long)(x + Bias) << (2 * Bits)) | ((long)(y + Bias) << Bits) | (long)(z + Bias);

    public static (int X, int Y, int Z) Unpack(long key) =>
        ((int)((key >> (2 * Bits)) & Mask) - Bias, (int)((key >> Bits) & Mask) - Bias, (int)(key & Mask) - Bias);
}

internal sealed class VoxelSet
{
    private readonly Dictionary<long, ulong[]> _blocks = new(Spatial.MixedLongComparer.Instance);
    private long _cachedKey = long.MinValue;
    private ulong[]? _cached;

    public long Count { get; private set; }

    public int BlockCount => _blocks.Count;

    private static long BlockKey(int x, int y, int z) => VoxelKey.Pack(x >> 3, y >> 3, z >> 3);

    private static (int Word, int Bit) Local(int x, int y, int z) => (z & 7, (x & 7) | ((y & 7) << 3));

    private ulong[]? Block(long key, bool create)
    {
        if (key == _cachedKey) return _cached;
        if (!_blocks.TryGetValue(key, out var block))
        {
            if (!create) return null;
            _blocks[key] = block = new ulong[8];
        }
        _cachedKey = key;
        _cached = block;
        return block;
    }

    public bool Contains(int x, int y, int z)
    {
        var block = Block(BlockKey(x, y, z), create: false);
        if (block is null) return false;
        var (w, b) = Local(x, y, z);
        return (block[w] & (1UL << b)) != 0;
    }

    /// <summary><see cref="Contains"/> without the remembered block, so many threads may ask at once.</summary>
    public bool ContainsShared(int x, int y, int z)
    {
        if (!_blocks.TryGetValue(BlockKey(x, y, z), out var block)) return false;
        var (w, b) = Local(x, y, z);
        return (block[w] & (1UL << b)) != 0;
    }

    public bool Add(int x, int y, int z)
    {
        var block = Block(BlockKey(x, y, z), create: true)!;
        var (w, b) = Local(x, y, z);
        ulong bit = 1UL << b;
        if ((block[w] & bit) != 0) return false;
        block[w] |= bit;
        Count++;
        return true;
    }

    public bool Remove(int x, int y, int z)
    {
        var block = Block(BlockKey(x, y, z), create: false);
        if (block is null) return false;
        var (w, b) = Local(x, y, z);
        ulong bit = 1UL << b;
        if ((block[w] & bit) == 0) return false;
        block[w] &= ~bit;
        Count--;
        return true;
    }

    public VoxelSet Clone()
    {
        var copy = new VoxelSet();
        foreach (var (key, block) in _blocks) copy._blocks[key] = (ulong[])block.Clone();
        copy.Count = Count;
        return copy;
    }

    /// <summary>Members in a fixed order: by block key, then z, y, x within the block.</summary>
    public IEnumerable<(int X, int Y, int Z)> Enumerate()
    {
        foreach (var key in _blocks.Keys.Order())
        {
            var block = _blocks[key];
            var (bx, by, bz) = VoxelKey.Unpack(key);
            for (int w = 0; w < 8; w++)
            {
                ulong bits = block[w];
                while (bits != 0)
                {
                    int b = System.Numerics.BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                    yield return ((bx << 3) | (b & 7), (by << 3) | (b >> 3), (bz << 3) | w);
                }
            }
        }
    }

    /// <summary>The members as an array (same order as <see cref="Enumerate"/>).</summary>
    public (int X, int Y, int Z)[] ToArray()
    {
        var result = new (int, int, int)[Count];
        int i = 0;
        foreach (var v in Enumerate()) result[i++] = v;
        return result;
    }

    /// <summary>Members with a 6-neighbour outside the set, in the order of <see cref="Enumerate"/>.</summary>
    public IEnumerable<(int X, int Y, int Z)> Boundary()
    {
        var edge = Clone();
        edge.Subtract(Interior());
        return edge.Enumerate();
    }

    /// <summary>Adds every member of <paramref name="other"/>.</summary>
    public void UnionWith(VoxelSet other)
    {
        foreach (var (key, block) in other._blocks)
        {
            var mine = Block(key, create: true)!;
            for (int w = 0; w < 8; w++)
            {
                ulong added = block[w] & ~mine[w];
                if (added == 0) continue;
                mine[w] |= added;
                Count += System.Numerics.BitOperations.PopCount(added);
            }
        }
    }

    /// <summary>Removes every member of <paramref name="other"/>.</summary>
    public void Subtract(VoxelSet other) => Keep(other, inverted: true);

    /// <summary>Removes every member that is not in <paramref name="other"/>.</summary>
    public void IntersectWith(VoxelSet other) => Keep(other, inverted: false);

    private void Keep(VoxelSet other, bool inverted)
    {
        foreach (var (key, mine) in _blocks)
        {
            other._blocks.TryGetValue(key, out var block);
            for (int w = 0; w < 8; w++)
            {
                ulong theirs = block is null ? 0 : block[w];
                ulong gone = mine[w] & (inverted ? theirs : ~theirs);
                if (gone == 0) continue;
                mine[w] &= ~gone;
                Count -= System.Numerics.BitOperations.PopCount(gone);
            }
        }
    }

    private const ulong LowX = 0x0101010101010101, HighX = 0x8080808080808080;

    /// <summary>The six neighbouring blocks' keys: −x, +x, −y, +y, −z, +z.</summary>
    private static readonly long[] BlockSteps =
        [VoxelKey.Pack(-1, 0, 0) - VoxelKey.Pack(0, 0, 0), VoxelKey.Pack(1, 0, 0) - VoxelKey.Pack(0, 0, 0),
         VoxelKey.Pack(0, -1, 0) - VoxelKey.Pack(0, 0, 0), VoxelKey.Pack(0, 1, 0) - VoxelKey.Pack(0, 0, 0),
         VoxelKey.Pack(0, 0, -1) - VoxelKey.Pack(0, 0, 0), VoxelKey.Pack(0, 0, 1) - VoxelKey.Pack(0, 0, 0)];

    /// <summary>The set grown by its neighbours along the chosen axes (64 voxels at a time).</summary>
    private VoxelSet Grown(bool x, bool y, bool z)
    {
        var r = new VoxelSet();
        foreach (var (key, b) in _blocks)
        {
            var o = r.Block(key, create: true)!;
            ulong lowX = 0, highX = 0, lowY = 0, highY = 0;
            for (int w = 0; w < 8; w++)
            {
                ulong v = b[w];
                if (v == 0) continue;
                o[w] |= v;
                if (x) { o[w] |= ((v & ~HighX) << 1) | ((v & ~LowX) >> 1); lowX |= v & LowX; highX |= v & HighX; }
                if (y) { o[w] |= (v << 8) | (v >> 8); lowY |= v & 0xFF; highY |= v >> 56; }
                if (z) { if (w > 0) o[w - 1] |= v; if (w < 7) o[w + 1] |= v; }
            }
            if (lowX != 0) { var n = r.Block(key + BlockSteps[0], create: true)!; for (int w = 0; w < 8; w++) n[w] |= (b[w] & LowX) << 7; }
            if (highX != 0) { var n = r.Block(key + BlockSteps[1], create: true)!; for (int w = 0; w < 8; w++) n[w] |= (b[w] & HighX) >> 7; }
            if (lowY != 0) { var n = r.Block(key + BlockSteps[2], create: true)!; for (int w = 0; w < 8; w++) n[w] |= b[w] << 56; }
            if (highY != 0) { var n = r.Block(key + BlockSteps[3], create: true)!; for (int w = 0; w < 8; w++) n[w] |= b[w] >> 56; }
            if (z && b[0] != 0) r.Block(key + BlockSteps[4], create: true)![7] |= b[0];
            if (z && b[7] != 0) r.Block(key + BlockSteps[5], create: true)![0] |= b[7];
        }
        r.Recount();
        return r;
    }

    private void Recount()
    {
        long n = 0;
        foreach (var block in _blocks.Values)
            foreach (ulong w in block) n += System.Numerics.BitOperations.PopCount(w);
        Count = n;
    }

    /// <summary>The members and their six face neighbours.</summary>
    public VoxelSet WithFaceNeighbours() => Grown(true, true, true);

    /// <summary>The members and their 26 neighbours.</summary>
    public VoxelSet WithNeighbours() => Grown(true, false, false).Grown(false, true, false).Grown(false, false, true);

    /// <summary>The members whose six face neighbours are all members.</summary>
    private VoxelSet Interior()
    {
        var r = new VoxelSet();
        foreach (var (key, b) in _blocks)
        {
            var near = new ulong[6][];
            for (int k = 0; k < 6; k++) near[k] = _blocks.TryGetValue(key + BlockSteps[k], out var n) ? n : Nothing;
            ulong[]? o = null;
            for (int w = 0; w < 8; w++)
            {
                ulong v = b[w];
                if (v == 0) continue;
                v &= ((b[w] & ~HighX) << 1) | ((near[0][w] & HighX) >> 7);
                v &= ((b[w] & ~LowX) >> 1) | ((near[1][w] & LowX) << 7);
                v &= (b[w] << 8) | (near[2][w] >> 56);
                v &= (b[w] >> 8) | (near[3][w] << 56);
                v &= w > 0 ? b[w - 1] : near[4][7];
                v &= w < 7 ? b[w + 1] : near[5][0];
                if (v == 0) continue;
                o ??= r.Block(key, create: true)!;
                o[w] = v;
            }
        }
        r.Recount();
        return r;
    }

    private static readonly ulong[] Nothing = new ulong[8];

    /// <summary>Offsets of a digital ball of the given radius (in voxels).</summary>
    public static (int, int, int)[] Ball(double radius)
    {
        int r = (int)Math.Floor(radius);
        var list = new List<(int, int, int)>();
        double r2 = radius * radius;
        for (int dz = -r; dz <= r; dz++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                    if (dx * dx + dy * dy + dz * dz <= r2) list.Add((dx, dy, dz));
        return list.ToArray();
    }

    /// <summary>Adds every voxel within <paramref name="radius"/> voxels of a member.</summary>
    public void Dilate(double radius)
    {
        if (radius < 1) return;
        var ball = Ball(radius);
        foreach (var (x, y, z) in Boundary())
            foreach (var (dx, dy, dz) in ball) Add(x + dx, y + dy, z + dz);
    }

    /// <summary>Removes every member within <paramref name="radius"/> voxels of a non-member.</summary>
    public void Erode(double radius)
    {
        if (radius < 1) return;
        var ball = Ball(radius);
        // The non-members touching the set.
        var outside = WithFaceNeighbours();
        outside.Subtract(this);
        foreach (var (x, y, z) in outside.Enumerate())
            foreach (var (dx, dy, dz) in ball) Remove(x + dx, y + dy, z + dz);
    }
}
