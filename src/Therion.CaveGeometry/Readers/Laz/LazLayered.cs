// SPDX-License-Identifier: Apache-2.0
// The layered LAZ items of compressor versions 3 and 4 (LAS point formats 6-10): POINT14, RGB14,
// RGBNIR14, BYTE14, and WAVEPACKET14 (skipped). Each field group has its own arithmetic decoder over
// its own layer of the chunk, so a layer nobody needs can be skipped without decoding it. Up to four
// scanner channels each keep their own context. Version 4 differs from 3 only in which context the
// colour, NIR and extra-byte items use after a channel switch.
//
// Translated to C# for ThIDE from laz-rs (https://github.com/laz-rs/laz-rs), files src/las/point6.rs,
// src/las/rgb.rs, src/las/nir.rs, src/las/extra_bytes.rs, src/las/wavepacket.rs (the v3/v4
// decompressors) and src/record.rs; laz-rs is a port of LASzip (https://github.com/LASzip/LASzip).
// (c) 2007-2022 martin isenburg, rapidlasso; (c) 2014 Uday Verma, Hobu, Inc.; (c) 2019-2023 Thomas
// Montaigu. Licensed under the Apache License, Version 2.0 (LICENSE and NOTICE in this folder), not
// the MPL-2.0 of the rest of this library.
// Changed: translated to C#, decoder side only, wave packets skipped rather than decoded.

using System.Buffers.Binary;

namespace Therion.CaveGeometry.Laz;

/// <summary>One item of a layered compressed record.</summary>
internal abstract class LayeredItem
{
    public abstract int Size { get; }

    /// <summary>The first point of a chunk is stored raw; POINT14 sets the context from its channel.</summary>
    public abstract void First(LazInput input, Span<byte> record, ref int context);

    public abstract void ReadLayerSizes(LazInput input);

    public abstract void ReadLayers(LazInput input);

    public abstract void Next(Span<byte> record, ref int context);

    /// <summary>Loads a layer into its decoder: false (and skipped) when it is empty or not wanted.</summary>
    protected static bool LoadLayer(LazInput source, uint size, bool wanted, ArithmeticDecoder dec)
    {
        if (!wanted)
        {
            source.Skip(size);
            return false;
        }
        if (size == 0)
        {
            dec.Input.Clear();
            return false;
        }
        if (size > source.Remaining) throw new EndOfStreamException();
        dec.Input.Load(source, (int)size);
        dec.Init();
        return true;
    }

    protected static ArithmeticDecoder NewDecoder() => new(new LazInput());
}

/// <summary>POINT14 versions 3 and 4: the 30 bytes common to point formats 6-10.</summary>
internal sealed class Point14Item(int version, bool decodeAll) : LayeredItem
{
    private const int Multi = 500;
    private const int MultiMinus = -10;
    private const int MultiCodeFull = Multi - MultiMinus + 1;
    private const int MultiTotal = Multi - MultiMinus + 5;

    // The layers, in file order.
    private const int XyLayer = 0, ZLayer = 1, ClassLayer = 2, FlagsLayer = 3, IntensityLayer = 4,
        ScanAngleLayer = 5, UserDataLayer = 6, SourceLayer = 7, GpsLayer = 8, LayerCount = 9;

    private readonly ArithmeticDecoder[] _dec = Enumerable.Range(0, LayerCount).Select(_ => NewDecoder()).ToArray();
    private readonly uint[] _sizes = new uint[LayerCount];
    private readonly bool[] _active = new bool[LayerCount];
    private readonly Context?[] _contexts = new Context?[4];
    private int _current;

    public override int Size => 30;

    private sealed class Point
    {
        public int X, Y, Z;
        public ushort Intensity;
        public byte Returns; // return number low nibble, number of returns high nibble
        public byte Flags;   // classification flags 0-3, scanner channel 4-5, scan direction 6, edge 7
        public byte Classification, UserData;
        public short ScanAngle;
        public ushort SourceId;
        public long GpsTime;
        public bool GpsTimeChanged;

        public int ReturnNumber => Returns & 15;
        public int NumberOfReturns => Returns >> 4;
        public int Channel => (Flags >> 4) & 3;

        public Point Clone() => (Point)MemberwiseClone();

        public static Point Read(ReadOnlySpan<byte> r) => new()
        {
            X = BinaryPrimitives.ReadInt32LittleEndian(r),
            Y = BinaryPrimitives.ReadInt32LittleEndian(r[4..]),
            Z = BinaryPrimitives.ReadInt32LittleEndian(r[8..]),
            Intensity = BinaryPrimitives.ReadUInt16LittleEndian(r[12..]),
            Returns = r[14],
            Flags = r[15],
            Classification = r[16],
            UserData = r[17],
            ScanAngle = BinaryPrimitives.ReadInt16LittleEndian(r[18..]),
            SourceId = BinaryPrimitives.ReadUInt16LittleEndian(r[20..]),
            GpsTime = BinaryPrimitives.ReadInt64LittleEndian(r[22..]),
        };

        public void Write(Span<byte> r)
        {
            BinaryPrimitives.WriteInt32LittleEndian(r, X);
            BinaryPrimitives.WriteInt32LittleEndian(r[4..], Y);
            BinaryPrimitives.WriteInt32LittleEndian(r[8..], Z);
            BinaryPrimitives.WriteUInt16LittleEndian(r[12..], Intensity);
            r[14] = Returns;
            r[15] = Flags;
            r[16] = Classification;
            r[17] = UserData;
            BinaryPrimitives.WriteInt16LittleEndian(r[18..], ScanAngle);
            BinaryPrimitives.WriteUInt16LittleEndian(r[20..], SourceId);
            BinaryPrimitives.WriteInt64LittleEndian(r[22..], GpsTime);
        }
    }

    // Everything one scanner channel remembers.
    private sealed class Context
    {
        public readonly Point Last;
        public readonly ushort[] LastIntensity = new ushort[8];
        public readonly StreamingMedian5[] XMedian = new StreamingMedian5[12];
        public readonly StreamingMedian5[] YMedian = new StreamingMedian5[12];
        public readonly int[] LastZ = new int[8];

        public readonly ArithmeticModel[] Changed = Enumerable.Range(0, 8).Select(_ => new ArithmeticModel(128)).ToArray();
        public readonly ArithmeticModel Channel = new(3);
        public readonly ArithmeticModel?[] NumberOfReturns = new ArithmeticModel?[16];
        public readonly ArithmeticModel?[] ReturnNumber = new ArithmeticModel?[16];
        public readonly ArithmeticModel ReturnNumberGpsSame = new(13);
        public readonly ArithmeticModel?[] Classification = new ArithmeticModel?[64];
        public readonly ArithmeticModel?[] ClassificationFlags = new ArithmeticModel?[64];
        public readonly ArithmeticModel?[] UserData = new ArithmeticModel?[64];
        public readonly ArithmeticModel GpsMulti = new(MultiTotal);
        public readonly ArithmeticModel GpsNoDiff = new(5);

        public readonly IntegerDecompressor Dx = new(32, 2);
        public readonly IntegerDecompressor Dy = new(32, 22);
        public readonly IntegerDecompressor Z = new(32, 20);
        public readonly IntegerDecompressor Intensity = new(16, 4);
        public readonly IntegerDecompressor ScanAngle = new(16, 2);
        public readonly IntegerDecompressor SourceId = new(16);
        public readonly IntegerDecompressor Gps = new(32, 9);

        public int GpsLast, GpsNext;
        public readonly long[] GpsTimes = new long[4];
        public readonly int[] GpsDiffs = new int[4];
        public readonly int[] GpsExtremes = new int[4];

        public Context(Point from)
        {
            Last = from.Clone();
            Last.GpsTimeChanged = false;
            Array.Fill(LastIntensity, from.Intensity);
            Array.Fill(LastZ, from.Z);
            GpsTimes[0] = from.GpsTime;
        }
    }

    private static ArithmeticModel Lazy(ArithmeticModel?[] models, int index, uint symbols) => models[index] ??= new ArithmeticModel(symbols);

    public override void First(LazInput input, Span<byte> record, ref int context)
    {
        input.ReadExactly(record[..30]);
        var p = Point.Read(record);
        Array.Clear(_contexts);
        _current = p.Channel;
        context = _current;
        _contexts[_current] = new Context(p);
    }

    public override void ReadLayerSizes(LazInput input)
    {
        for (int i = 0; i < LayerCount; i++) _sizes[i] = input.ReadUInt32();
    }

    public override void ReadLayers(LazInput input)
    {
        for (int i = 0; i < LayerCount; i++)
        {
            // Position, returns and channel are always needed; z, classification and flags are what
            // the reader uses; the rest only when everything is wanted (the tests compare records).
            bool wanted = i <= FlagsLayer || decodeAll;
            _active[i] = LoadLayer(input, _sizes[i], wanted, _dec[i]);
        }
    }

    public override void Next(Span<byte> record, ref int context)
    {
        var xy = _dec[XyLayer];
        var c = _contexts[_current]!;
        var last = c.Last;
        int lpr = (last.ReturnNumber == 1 ? 1 : 0) + (last.ReturnNumber >= last.NumberOfReturns ? 2 : 0) + (last.GpsTimeChanged ? 4 : 0);
        uint changed = xy.DecodeSymbol(c.Changed[lpr]);

        if ((changed & 64) != 0)
        {
            uint diff = xy.DecodeSymbol(c.Channel);
            int channel = (int)((_current + diff + 1) % 4);
            _contexts[channel] ??= new Context(c.Last);
            _current = channel;
            if (version == 3) context = _current;
            c = _contexts[_current]!;
            last = c.Last;
            last.Flags = (byte)((last.Flags & ~0x30) | (channel << 4));
        }
        if (version >= 4) context = _current;

        bool sourceChanged = (changed & 32) != 0;
        bool gpsChanged = (changed & 16) != 0;
        bool scanAngleChanged = (changed & 8) != 0;

        int lastN = last.NumberOfReturns, lastR = last.ReturnNumber;
        int n = (changed & 4) != 0 ? (int)xy.DecodeSymbol(Lazy(c.NumberOfReturns, lastN, 16)) : lastN;
        int r = (changed & 3) switch
        {
            0 => lastR,
            1 => (lastR + 1) % 16,
            2 => (lastR + 15) % 16,
            _ => gpsChanged
                ? (int)xy.DecodeSymbol(Lazy(c.ReturnNumber, lastR, 16))
                : (lastR + (int)xy.DecodeSymbol(c.ReturnNumberGpsSame) + 2) % 16,
        };
        last.Returns = (byte)((n << 4) | r);

        int m = LazTables.NumberReturnMap6Ctx[n, r];
        int l = LazTables.NumberReturnLevel8(n, r);
        int cpr = (r == 1 ? 2 : 0) + (r >= n ? 1 : 0);
        uint single = n == 1 ? 1u : 0u;
        int idx = (m << 1) | (gpsChanged ? 1 : 0);

        int d = c.Dx.Decompress(xy, c.XMedian[idx].Get(), single);
        last.X = unchecked(last.X + d);
        c.XMedian[idx].Add(d);
        uint k = c.Dx.K;
        d = c.Dy.Decompress(xy, c.YMedian[idx].Get(), single + (k < 20 ? k & ~1u : 20));
        last.Y = unchecked(last.Y + d);
        c.YMedian[idx].Add(d);

        if (_active[ZLayer])
        {
            k = (c.Dx.K + c.Dy.K) / 2;
            last.Z = c.Z.Decompress(_dec[ZLayer], c.LastZ[l], single + (k < 18 ? k & ~1u : 18));
            c.LastZ[l] = last.Z;
        }
        if (_active[ClassLayer])
        {
            int ccc = ((last.Classification & 0x1F) << 1) + (cpr == 3 ? 1 : 0);
            last.Classification = (byte)_dec[ClassLayer].DecodeSymbol(Lazy(c.Classification, ccc, 256));
        }
        if (_active[FlagsLayer])
        {
            int lastFlags = ((last.Flags >> 7) << 5) | (((last.Flags >> 6) & 1) << 4) | (last.Flags & 0x0F);
            uint f = _dec[FlagsLayer].DecodeSymbol(Lazy(c.ClassificationFlags, lastFlags, 64));
            last.Flags = (byte)(((f >> 5) & 1) << 7 | ((f >> 4) & 1) << 6 | (uint)(last.Flags & 0x30) | (f & 0x0F));
        }
        if (_active[IntensityLayer])
        {
            int ii = (cpr << 1) | (gpsChanged ? 1 : 0);
            last.Intensity = (ushort)c.Intensity.Decompress(_dec[IntensityLayer], c.LastIntensity[ii], (uint)cpr);
            c.LastIntensity[ii] = last.Intensity;
        }
        if (_active[ScanAngleLayer] && scanAngleChanged)
            last.ScanAngle = unchecked((short)c.ScanAngle.Decompress(_dec[ScanAngleLayer], last.ScanAngle, gpsChanged ? 1u : 0u));
        if (_active[UserDataLayer])
            last.UserData = (byte)_dec[UserDataLayer].DecodeSymbol(Lazy(c.UserData, last.UserData / 4, 256));
        if (_active[SourceLayer] && sourceChanged)
            last.SourceId = (ushort)c.SourceId.Decompress(_dec[SourceLayer], last.SourceId, 0);
        last.GpsTimeChanged = gpsChanged;
        if (_active[GpsLayer] && gpsChanged)
        {
            ReadGpsTime(c);
            last.GpsTime = c.GpsTimes[c.GpsLast];
        }
        last.Write(record);
    }

    private void ReadGpsTime(Context c)
    {
        for (int i = 0; i <= GpsTime11Item.MaxSequenceSwitches; i++)
            if (!GpsOrSwitch(c)) return;
        throw LazErrors.Corrupt("too many GPS time sequence switches");
    }

    private bool GpsOrSwitch(Context c)
    {
        var dec = _dec[GpsLayer];
        if (c.GpsDiffs[c.GpsLast] == 0)
        {
            int multi = (int)dec.DecodeSymbol(c.GpsNoDiff);
            if (multi == 0)
            {
                c.GpsDiffs[c.GpsLast] = c.Gps.Decompress(dec, 0, 0);
                c.GpsTimes[c.GpsLast] += c.GpsDiffs[c.GpsLast];
                c.GpsExtremes[c.GpsLast] = 0;
            }
            else if (multi == 1)
            {
                ReadFullGps(c, dec);
            }
            else
            {
                c.GpsLast = (c.GpsLast + multi - 1) & 3;
                return true;
            }
            return false;
        }

        int code = (int)dec.DecodeSymbol(c.GpsMulti);
        if (code == 1)
        {
            c.GpsTimes[c.GpsLast] += c.Gps.Decompress(dec, c.GpsDiffs[c.GpsLast], 1);
            c.GpsExtremes[c.GpsLast] = 0;
        }
        else if (code < MultiCodeFull)
        {
            int diff;
            if (code == 0)
            {
                diff = c.Gps.Decompress(dec, 0, 7);
                CountExtreme(c, diff);
            }
            else if (code < Multi)
            {
                diff = c.Gps.Decompress(dec, unchecked(code * c.GpsDiffs[c.GpsLast]), code < 10 ? 2u : 3u);
            }
            else if (code == Multi)
            {
                diff = c.Gps.Decompress(dec, unchecked(Multi * c.GpsDiffs[c.GpsLast]), 4);
                CountExtreme(c, diff);
            }
            else
            {
                int multi = Multi - code;
                if (multi > MultiMinus)
                {
                    diff = c.Gps.Decompress(dec, unchecked(multi * c.GpsDiffs[c.GpsLast]), 5);
                }
                else
                {
                    diff = c.Gps.Decompress(dec, unchecked(MultiMinus * c.GpsDiffs[c.GpsLast]), 6);
                    CountExtreme(c, diff);
                }
            }
            c.GpsTimes[c.GpsLast] += diff;
        }
        else if (code == MultiCodeFull)
        {
            ReadFullGps(c, dec);
        }
        else
        {
            c.GpsLast = (c.GpsLast + code - MultiCodeFull) & 3;
            return true;
        }
        return false;
    }

    private static void ReadFullGps(Context c, ArithmeticDecoder dec)
    {
        c.GpsNext = (c.GpsNext + 1) & 3;
        long high = c.Gps.Decompress(dec, (int)(c.GpsTimes[c.GpsLast] >> 32), 8);
        c.GpsTimes[c.GpsNext] = high << 32 | dec.ReadInt();
        c.GpsLast = c.GpsNext;
        c.GpsDiffs[c.GpsLast] = 0;
        c.GpsExtremes[c.GpsLast] = 0;
    }

    private static void CountExtreme(Context c, int diff)
    {
        if (++c.GpsExtremes[c.GpsLast] > 3)
        {
            c.GpsDiffs[c.GpsLast] = diff;
            c.GpsExtremes[c.GpsLast] = 0;
        }
    }
}

/// <summary>The bookkeeping the RGB14, NIR14 and BYTE14 items share: which channel context each
/// uses, created on first use from the last one used.</summary>
internal abstract class ContextualItem<T>(int version) : LayeredItem
{
    protected readonly T[] LastValues = new T[4];
    protected readonly bool[] Unused = new bool[4];
    protected int LastContext;

    protected abstract void OnFirstUse(int context, int from);

    /// <summary>The index of the last value to decode from, after following a channel switch.</summary>
    protected int Follow(int context)
    {
        int lastIndex = LastContext;
        if (LastContext != context)
        {
            LastContext = context;
            if (Unused[context])
            {
                OnFirstUse(context, lastIndex);
                Unused[context] = false;
                if (version == 3) lastIndex = context;
            }
            if (version >= 4) lastIndex = context;
        }
        return lastIndex;
    }

    protected void StartChunk(int context, T first)
    {
        Array.Fill(Unused, true);
        LastValues[context] = first;
        Unused[context] = false;
        LastContext = context;
    }
}

/// <summary>RGB14 versions 3 and 4.</summary>
internal sealed class Rgb14Item(int version, bool wanted) : ContextualItem<Rgb>(version)
{
    private readonly ArithmeticDecoder _dec = NewDecoder();
    private readonly RgbModels[] _models = [new(), new(), new(), new()];
    private uint _size;
    private bool _active;

    public override int Size => 6;

    public override void First(LazInput input, Span<byte> record, ref int context)
    {
        input.ReadExactly(record[..6]);
        StartChunk(context, Rgb.Read(record));
    }

    protected override void OnFirstUse(int context, int from) => LastValues[context] = LastValues[from];

    public override void ReadLayerSizes(LazInput input) => _size = input.ReadUInt32();

    public override void ReadLayers(LazInput input) => _active = LoadLayer(input, _size, wanted, _dec);

    public override void Next(Span<byte> record, ref int context)
    {
        int lastIndex = Follow(context);
        if (_active) LastValues[lastIndex] = RgbModels.Decode(_dec, _models[LastContext], LastValues[lastIndex]);
        LastValues[lastIndex].Write(record);
    }
}

/// <summary>The NIR half of RGBNIR14, versions 3 and 4.</summary>
internal sealed class Nir14Item(int version, bool wanted) : ContextualItem<ushort>(version)
{
    private readonly ArithmeticDecoder _dec = NewDecoder();
    private readonly ArithmeticModel[] _used = [new(4), new(4), new(4), new(4)];
    private readonly ArithmeticModel[] _low = [new(256), new(256), new(256), new(256)];
    private readonly ArithmeticModel[] _high = [new(256), new(256), new(256), new(256)];
    private uint _size;
    private bool _active;

    public override int Size => 2;

    public override void First(LazInput input, Span<byte> record, ref int context)
    {
        input.ReadExactly(record[..2]);
        StartChunk(context, BinaryPrimitives.ReadUInt16LittleEndian(record));
    }

    protected override void OnFirstUse(int context, int from) => LastValues[context] = LastValues[from];

    public override void ReadLayerSizes(LazInput input) => _size = input.ReadUInt32();

    public override void ReadLayers(LazInput input) => _active = LoadLayer(input, _size, wanted, _dec);

    public override void Next(Span<byte> record, ref int context)
    {
        int lastIndex = Follow(context);
        if (_active)
        {
            int ctx = LastContext;
            ushort last = LastValues[lastIndex];
            uint sym = _dec.DecodeSymbol(_used[ctx]);
            int v = (sym & 1) != 0 ? (byte)(_dec.DecodeSymbol(_low[ctx]) + (last & 0xFF)) : last & 0xFF;
            v |= ((sym & 2) != 0 ? (byte)(_dec.DecodeSymbol(_high[ctx]) + (last >> 8)) : last >> 8) << 8;
            LastValues[lastIndex] = (ushort)v;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(record, LastValues[lastIndex]);
    }
}

/// <summary>BYTE14 versions 3 and 4: each extra byte in its own layer.</summary>
internal sealed class Byte14Item(int version, int count, bool wanted) : ContextualItem<byte[]>(version)
{
    private readonly ArithmeticDecoder[] _dec = Enumerable.Range(0, count).Select(_ => NewDecoder()).ToArray();
    private readonly uint[] _sizes = new uint[count];
    private readonly bool[] _active = new bool[count];
    private readonly ArithmeticModel[]?[] _models = new ArithmeticModel[]?[4];

    public override int Size => count;

    private ArithmeticModel[] NewModels() => Enumerable.Range(0, count).Select(_ => new ArithmeticModel(256)).ToArray();

    public override void First(LazInput input, Span<byte> record, ref int context)
    {
        input.ReadExactly(record[..count]);
        for (int i = 0; i < 4; i++) LastValues[i] ??= new byte[count];
        Array.Clear(_models);
        StartChunk(context, LastValues[context]);
        record[..count].CopyTo(LastValues[context]);
        _models[context] = NewModels();
    }

    protected override void OnFirstUse(int context, int from)
    {
        _models[context] = NewModels();
        LastValues[from].CopyTo(LastValues[context], 0);
    }

    public override void ReadLayerSizes(LazInput input)
    {
        for (int i = 0; i < count; i++) _sizes[i] = input.ReadUInt32();
    }

    public override void ReadLayers(LazInput input)
    {
        for (int i = 0; i < count; i++) _active[i] = LoadLayer(input, _sizes[i], wanted, _dec[i]);
    }

    public override void Next(Span<byte> record, ref int context)
    {
        int lastIndex = Follow(context);
        var bytes = LastValues[lastIndex];
        var models = _models[context] ?? throw LazErrors.Corrupt("extra bytes in a channel never started");
        for (int i = 0; i < count; i++)
            if (_active[i]) bytes[i] = unchecked((byte)(bytes[i] + _dec[i].DecodeSymbol(models[i])));
        bytes.CopyTo(record);
    }
}

/// <summary>WAVEPACKET14: its layer is skipped; every point keeps the chunk's first wave packet
/// descriptor (the readers here never use it).</summary>
internal sealed class WavePacket14Skipped : LayeredItem
{
    private readonly byte[] _first = new byte[29];
    private uint _size;

    public override int Size => 29;

    public override void First(LazInput input, Span<byte> record, ref int context)
    {
        input.ReadExactly(record[..29]);
        record[..29].CopyTo(_first);
    }

    public override void ReadLayerSizes(LazInput input) => _size = input.ReadUInt32();

    public override void ReadLayers(LazInput input) => input.Skip(_size);

    public override void Next(Span<byte> record, ref int context) => _first.CopyTo(record);
}
