// A cheap identity for a file's text: lets the workspace tell "the same text again" (a save of the
// buffer it already parsed, a touch, a chmod) from a real change without keeping the text itself.

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Therion.Workspace;

/// <summary>The length and a 64-bit hash of a text. Equal texts always match; different ones practically never.</summary>
internal readonly record struct TextFingerprint(int Length, ulong Hash)
{
    public static TextFingerprint Of(string text) => new(text.Length, HashOf(MemoryMarshal.AsBytes(text.AsSpan())));

    public static ulong HashOf(ReadOnlySpan<byte> bytes)
    {
        ulong h = 0x9E3779B97F4A7C15UL ^ (ulong)bytes.Length;
        int i = 0;
        for (; i + 8 <= bytes.Length; i += 8)
            h = Mix(h, BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i, 8)));
        if (i < bytes.Length)
        {
            ulong tail = 0;
            for (int shift = 0; i < bytes.Length; i++, shift += 8) tail |= (ulong)bytes[i] << shift;
            h = Mix(h, tail);
        }
        // Final avalanche (the 64-bit finalizer of MurmurHash3).
        h ^= h >> 33; h *= 0xFF51AFD7ED558CCDUL;
        h ^= h >> 33; h *= 0xC4CEB9FE1A85EC53UL;
        h ^= h >> 33;
        return h;
    }

    private static ulong Mix(ulong h, ulong k)
    {
        k *= 0x87C37B91114253D5UL;
        k = (k << 31) | (k >> 33);
        k *= 0x4CF5AD432745937FUL;
        h ^= k;
        h = (h << 27) | (h >> 37);
        return h * 5 + 0x52DCE729;
    }
}
