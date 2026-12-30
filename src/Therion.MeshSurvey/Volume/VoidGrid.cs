// The void, frozen: every void voxel has an index, and per-voxel facts (distance to the wall, labels)
// are flat arrays over those indices. Lookups from coordinates go through 8×8×8 blocks of indices.
// Immutable once built, so it is safe to query from many threads.

using Therion.Cave3D;

namespace Therion.MeshSurvey.Volume;

public sealed class VoidGrid
{
    private readonly Dictionary<long, int> _blocks;
    private readonly int[] _cells;    // 512 voxel indices (or -1) per block
    private readonly int[] _links;    // per block, its 27 neighbours' block numbers (or -1), itself in the middle
    private readonly (int X, int Y, int Z)[] _corners;  // the first voxel of each block
    private readonly int[] _blockOf;  // the block of each voxel
    private readonly short[] _place;  // and its place there

    // For each of a block's 512 places and each of the 26 neighbours: which of the 27 blocks it falls in,
    // and its place there (block × 512 + place).
    private static readonly short[] Steps26 = BuildSteps();

    private static short[] BuildSteps()
    {
        var steps = new short[512 * 26];
        for (int place = 0; place < 512; place++)
        {
            int k = 26 * place;
            for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        int x = (place & 7) + dx, y = ((place >> 3) & 7) + dy, z = (place >> 6) + dz;
                        int block = (x >> 3) + 1 + 3 * ((y >> 3) + 1) + 9 * ((z >> 3) + 1);
                        steps[k++] = (short)(block * 512 + ((x & 7) | ((y & 7) << 3) | ((z & 7) << 6)));
                    }
        }
        return steps;
    }

    // The face neighbours' positions among the 26: -x, +x, -y, +y, -z, +z.
    private static readonly int[] Faces = [12, 13, 10, 15, 4, 21];

    /// <summary>World position of the corner of voxel (0, 0, 0) (internal frame).</summary>
    public CaveVector3 Origin { get; }

    /// <summary>Voxel edge, metres.</summary>
    public double VoxelSize { get; }

    public int Count => _blockOf.Length;

    /// <summary>Distance from each voxel's centre to the nearest wall, metres (≈ the passage radius on the axis).</summary>
    public float[] Distance { get; }

    /// <summary>Squared distance to the nearest non-void voxel centre, in voxel units (the exact EDT).</summary>
    internal int[] SquaredDistance { get; }

    internal VoidGrid(CaveVector3 origin, double voxelSize, (int X, int Y, int Z)[] voxels, bool distances = true)
    {
        Origin = origin;
        VoxelSize = voxelSize;
        _blocks = new Dictionary<long, int>(Spatial.MixedLongComparer.Instance);
        _blockOf = new int[voxels.Length];
        _place = new short[voxels.Length];
        var keys = new List<long>();
        long lastKey = long.MinValue;
        int last = -1;
        for (int i = 0; i < voxels.Length; i++)
        {
            var (x, y, z) = voxels[i];
            _place[i] = (short)((x & 7) | ((y & 7) << 3) | ((z & 7) << 6));
            long key = VoxelKey.Pack(x >> 3, y >> 3, z >> 3);
            if (key != lastKey)
            {
                if (!_blocks.TryGetValue(key, out last)) { _blocks[key] = last = keys.Count; keys.Add(key); }
                lastKey = key;
            }
            _blockOf[i] = last;
        }
        _cells = new int[512 * keys.Count];
        Array.Fill(_cells, -1);
        for (int i = 0; i < voxels.Length; i++) _cells[512 * _blockOf[i] + _place[i]] = i;
        _corners = new (int, int, int)[keys.Count];
        _links = new int[27 * keys.Count];
        for (int b = 0; b < keys.Count; b++)
        {
            var (bx, by, bz) = VoxelKey.Unpack(keys[b]);
            _corners[b] = (bx << 3, by << 3, bz << 3);
            for (int k = 0; k < 27; k++)
                _links[27 * b + k] = _blocks.TryGetValue(VoxelKey.Pack(bx + k % 3 - 1, by + k / 3 % 3 - 1, bz + k / 9 - 1), out int n) ? n : -1;
        }
        if (!distances)
        {
            SquaredDistance = [];
            Distance = [];
            return;
        }
        SquaredDistance = DistanceTransform.Compute(this);
        Distance = new float[voxels.Length];
        for (int i = 0; i < voxels.Length; i++)
            Distance[i] = (float)(Math.Max(0.5, Math.Sqrt(SquaredDistance[i]) - 0.5) * voxelSize);
    }

    // One block remembered per thread: most lookups land in the block of the previous one. The grid is
    // remembered by a serial number, not a reference, so an old grid is never kept alive by a thread.
    private static int s_serial;
    private readonly int _serial = Interlocked.Increment(ref s_serial);
    [ThreadStatic] private static int t_grid;
    [ThreadStatic] private static long t_key;
    [ThreadStatic] private static int t_block;

    public (int X, int Y, int Z) Coordinates(int id)
    {
        var (x, y, z) = _corners[_blockOf[id]];
        int place = _place[id];
        return (x + (place & 7), y + ((place >> 3) & 7), z + (place >> 6));
    }

    /// <summary>The voxel's index, or -1 when (x, y, z) is not void.</summary>
    public int Id(int x, int y, int z)
    {
        long key = VoxelKey.Pack(x >> 3, y >> 3, z >> 3);
        int block;
        if (t_grid == _serial && t_key == key) block = t_block;
        else
        {
            if (!_blocks.TryGetValue(key, out block)) block = -1;
            t_grid = _serial;
            t_key = key;
            t_block = block;
        }
        return block < 0 ? -1 : _cells[512 * block + ((x & 7) | ((y & 7) << 3) | ((z & 7) << 6))];
    }

    public CaveVector3 Center(int id)
    {
        var (x, y, z) = Coordinates(id);
        return new(Origin.X + (x + 0.5) * VoxelSize, Origin.Y + (y + 0.5) * VoxelSize, Origin.Z + (z + 0.5) * VoxelSize);
    }

    public (int X, int Y, int Z) VoxelOf(CaveVector3 p) => (
        (int)Math.Floor((p.X - Origin.X) / VoxelSize),
        (int)Math.Floor((p.Y - Origin.Y) / VoxelSize),
        (int)Math.Floor((p.Z - Origin.Z) / VoxelSize));

    /// <summary>The void voxel containing <paramref name="p"/>, or -1.</summary>
    public int IdAt(CaveVector3 p)
    {
        var (x, y, z) = VoxelOf(p);
        return Id(x, y, z);
    }

    public bool Contains(CaveVector3 p) => IdAt(p) >= 0;

    /// <summary>Distance to the wall at <paramref name="p"/> (0 when not in the void).</summary>
    public double DistanceAt(CaveVector3 p)
    {
        int id = IdAt(p);
        return id < 0 ? 0 : Distance[id];
    }

    /// <summary>The nearest void voxel to <paramref name="p"/> within <paramref name="maxVoxels"/> voxels
    /// (searched in growing shells), or -1.</summary>
    public int NearestVoid(CaveVector3 p, int maxVoxels)
    {
        var (cx, cy, cz) = VoxelOf(p);
        if (Id(cx, cy, cz) is var direct and >= 0) return direct;
        int best = -1;
        double bestD = double.PositiveInfinity;
        for (int r = 1; r <= maxVoxels; r++)
        {
            for (int dz = -r; dz <= r; dz++)
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) != r) continue;
                        int id = Id(cx + dx, cy + dy, cz + dz);
                        if (id < 0) continue;
                        double d = (Center(id) - p).LengthSquared;
                        if (d < bestD) { bestD = d; best = id; }
                    }
            if (best >= 0) return best;
        }
        return -1;
    }

    /// <summary>The 26 neighbours' indices (or -1) of voxel <paramref name="id"/>, in a fixed order:
    /// dz, dy, dx from -1 to 1, the centre left out.</summary>
    public void Neighbours26(int id, Span<int> result)
    {
        int links = 27 * _blockOf[id];
        var steps = Steps26.AsSpan(26 * _place[id], 26);
        for (int k = 0; k < steps.Length; k++)
        {
            int step = steps[k], block = _links[links + (step >> 9)];
            result[k] = block < 0 ? -1 : _cells[512 * block + (step & 511)];
        }
    }

    /// <summary>One of the 26 neighbours' indices (or -1), numbered as in <see cref="Neighbours26"/>.</summary>
    internal int Neighbour(int id, int k)
    {
        int step = Steps26[26 * _place[id] + k], block = _links[27 * _blockOf[id] + (step >> 9)];
        return block < 0 ? -1 : _cells[512 * block + (step & 511)];
    }

    /// <summary>One bit per voxel, laid out so that <see cref="NeighbourBits"/> can read whole rows; all set.</summary>
    internal ulong[] AllBits()
    {
        var bits = new ulong[8 * _corners.Length];
        for (int i = 0; i < Count; i++) bits[8 * _blockOf[i] + (_place[i] >> 6)] |= 1UL << (_place[i] & 63);
        return bits;
    }

    internal void ClearBit(ulong[] bits, int id) => bits[8 * _blockOf[id] + (_place[id] >> 6)] &= ~(1UL << (_place[id] & 63));

    /// <summary>Which of the 26 neighbours are set, as bits in the order of <see cref="Neighbours26"/>.</summary>
    internal int NeighbourBits(ulong[] bits, int id)
    {
        int place = _place[id], links = 27 * _blockOf[id];
        int x = place & 7, y = (place >> 3) & 7, z = place >> 6;
        int result = 0;
        for (int dz = 0; dz < 3; dz++)
        {
            int cz = z + dz - 1;
            for (int dy = 0; dy < 3; dy++)
            {
                int cy = y + dy - 1;
                int row = links + 3 * ((cy >> 3) + 1) + 9 * ((cz >> 3) + 1);
                int word = cz & 7, shift = 8 * (cy & 7);
                // The row's bits x-1 … x+1, taken from the block beside when they go over the edge.
                int here = _links[row + 1], three = here < 0 ? 0 : (int)(bits[8 * here + word] >> shift & 0xFF) << 1;
                if (x == 0 && _links[row] is var left and >= 0) three |= (int)(bits[8 * left + word] >> shift >> 7 & 1);
                if (x == 7 && _links[row + 2] is var right and >= 0) three |= (int)(bits[8 * right + word] >> shift & 1) << 9;
                result |= (three >> x & 7) << (3 * dy + 9 * dz);
            }
        }
        return (result & 0x1FFF) | (result >> 14 << 13);
    }

    /// <summary>The 6 face neighbours (or -1): -x, +x, -y, +y, -z, +z.</summary>
    public void Neighbours6(int id, Span<int> result)
    {
        int links = 27 * _blockOf[id];
        var steps = Steps26.AsSpan(26 * _place[id], 26);
        for (int k = 0; k < 6; k++)
        {
            int step = steps[Faces[k]], block = _links[links + (step >> 9)];
            result[k] = block < 0 ? -1 : _cells[512 * block + (step & 511)];
        }
    }

    /// <summary>True when every sample along the segment (spacing half a voxel) is void with at least
    /// <paramref name="clearance"/> to the wall, except within the given allowances of each end.</summary>
    public bool SegmentClear(CaveVector3 a, CaveVector3 b, double clearance, double fromAllowance, double toAllowance)
    {
        double length = (b - a).Length;
        int steps = Math.Max(1, (int)Math.Ceiling(length / (0.5 * VoxelSize)));
        for (int i = 0; i <= steps; i++)
        {
            double t = length * i / steps;
            var p = a.Lerp(b, (double)i / steps);
            if (t < fromAllowance || t > length - toAllowance) continue; // an anchored end stands on the rock
            int id = IdAt(p);
            if (id < 0) return false;
            if (Distance[id] < clearance) return false;
        }
        return true;
    }

    /// <summary>The void's volume, m³.</summary>
    public double Volume => Count * VoxelSize * VoxelSize * VoxelSize;
}
