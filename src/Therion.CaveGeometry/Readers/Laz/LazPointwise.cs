// SPDX-License-Identifier: Apache-2.0
// The point-wise LAZ items of compressor version 2 (LAS point formats 0-5): POINT10, GPSTIME11, RGB12
// and BYTE, and WAVEPACKET13 (formats 4 and 5), which has only a version 1. All of a point's items share one arithmetic decoder, so each must be decoded in full.
// Each item writes its part of the LAS point record exactly as an uncompressed file stores it.
//
// Translated to C# for ThIDE from laz-rs (https://github.com/laz-rs/laz-rs), files src/las/point0.rs,
// src/las/gps.rs, src/las/rgb.rs, src/las/extra_bytes.rs (the v2 decompressors) and
// src/las/wavepacket.rs (the v1 decompressor); laz-rs is a port
// of LASzip (https://github.com/LASzip/LASzip). (c) 2007-2022 martin isenburg, rapidlasso; (c) 2014
// Uday Verma, Hobu, Inc.; (c) 2019-2023 Thomas Montaigu. Licensed under the Apache License,
// Version 2.0 (LICENSE and NOTICE in this folder), not the MPL-2.0 of the rest of this library.
// Changed: translated to C#, decoder side only, fields read and written in the LAS record directly.

using System.Buffers.Binary;

namespace Therion.CaveGeometry.Laz;

/// <summary>One item of a point-wise compressed record.</summary>
internal abstract class PointwiseItem
{
    public abstract int Size { get; }

    /// <summary>The first point of a chunk is stored raw.</summary>
    public abstract void First(LazInput input, Span<byte> record);

    public abstract void Next(ArithmeticDecoder dec, Span<byte> record);
}

/// <summary>POINT10 version 2: the 20 bytes common to point formats 0-5.</summary>
internal sealed class Point10Item : PointwiseItem
{
    private int _x, _y, _z;
    private ushort _intensity;
    private byte _bits, _classification, _userData;
    private sbyte _scanAngle;
    private ushort _sourceId;

    private readonly ushort[] _lastIntensity = new ushort[16];
    private readonly StreamingMedian5[] _xMedian = new StreamingMedian5[16];
    private readonly StreamingMedian5[] _yMedian = new StreamingMedian5[16];
    private readonly int[] _lastHeight = new int[8];

    private readonly ArithmeticModel _changed = new(64);
    private readonly ArithmeticModel[] _scanAngleModels = [new(256), new(256)];
    private readonly ArithmeticModel?[] _bitByte = new ArithmeticModel?[256];
    private readonly ArithmeticModel?[] _classModels = new ArithmeticModel?[256];
    private readonly ArithmeticModel?[] _userDataModels = new ArithmeticModel?[256];

    private readonly IntegerDecompressor _icIntensity = new(16, 4);
    private readonly IntegerDecompressor _icSourceId = new(16);
    private readonly IntegerDecompressor _icDx = new(32, 2);
    private readonly IntegerDecompressor _icDy = new(32, 22);
    private readonly IntegerDecompressor _icZ = new(32, 20);

    public override int Size => 20;

    private static ArithmeticModel Lazy(ArithmeticModel?[] models, byte index) => models[index] ??= new ArithmeticModel(256);

    public override void First(LazInput input, Span<byte> r)
    {
        input.ReadExactly(r[..20]);
        _x = BinaryPrimitives.ReadInt32LittleEndian(r);
        _y = BinaryPrimitives.ReadInt32LittleEndian(r[4..]);
        _z = BinaryPrimitives.ReadInt32LittleEndian(r[8..]);
        _intensity = 0; // LASzip starts the intensity prediction from zero, whatever the first point has
        _bits = r[14];
        _classification = r[15];
        _scanAngle = (sbyte)r[16];
        _userData = r[17];
        _sourceId = BinaryPrimitives.ReadUInt16LittleEndian(r[18..]);
    }

    public override void Next(ArithmeticDecoder dec, Span<byte> r)
    {
        uint changed = dec.DecodeSymbol(_changed);
        int n, m, l;
        if (changed != 0)
        {
            if ((changed & 32) != 0) _bits = (byte)dec.DecodeSymbol(Lazy(_bitByte, _bits));
            int ret = _bits & 7;
            n = (_bits >> 3) & 7;
            m = LazTables.NumberReturnMap[n, ret];
            l = LazTables.NumberReturnLevel[n, ret];
            if ((changed & 16) != 0)
            {
                _intensity = (ushort)_icIntensity.Decompress(dec, _lastIntensity[m], m < 3 ? (uint)m : 3);
                _lastIntensity[m] = _intensity;
            }
            else
            {
                _intensity = _lastIntensity[m];
            }
            if ((changed & 8) != 0) _classification = (byte)dec.DecodeSymbol(Lazy(_classModels, _classification));
            if ((changed & 4) != 0)
                _scanAngle = unchecked((sbyte)(_scanAngle + (sbyte)dec.DecodeSymbol(_scanAngleModels[(_bits >> 6) & 1])));
            if ((changed & 2) != 0) _userData = (byte)dec.DecodeSymbol(Lazy(_userDataModels, _userData));
            if ((changed & 1) != 0) _sourceId = (ushort)_icSourceId.Decompress(dec, _sourceId, 0);
        }
        else
        {
            int ret = _bits & 7;
            n = (_bits >> 3) & 7;
            m = LazTables.NumberReturnMap[n, ret];
            l = LazTables.NumberReturnLevel[n, ret];
        }

        uint single = n == 1 ? 1u : 0u;
        int diff = _icDx.Decompress(dec, _xMedian[m].Get(), single);
        _x = unchecked(_x + diff);
        _xMedian[m].Add(diff);

        uint k = _icDx.K;
        diff = _icDy.Decompress(dec, _yMedian[m].Get(), single + (k < 20 ? k & ~1u : 20));
        _y = unchecked(_y + diff);
        _yMedian[m].Add(diff);

        k = (_icDx.K + _icDy.K) / 2;
        _z = _icZ.Decompress(dec, _lastHeight[l], single + (k < 18 ? k & ~1u : 18));
        _lastHeight[l] = _z;

        BinaryPrimitives.WriteInt32LittleEndian(r, _x);
        BinaryPrimitives.WriteInt32LittleEndian(r[4..], _y);
        BinaryPrimitives.WriteInt32LittleEndian(r[8..], _z);
        BinaryPrimitives.WriteUInt16LittleEndian(r[12..], _intensity);
        r[14] = _bits;
        r[15] = _classification;
        r[16] = (byte)_scanAngle;
        r[17] = _userData;
        BinaryPrimitives.WriteUInt16LittleEndian(r[18..], _sourceId);
    }
}

/// <summary>GPSTIME11 version 2: the GPS time as a double, coded as integer steps of its bit pattern.</summary>
internal sealed class GpsTime11Item : PointwiseItem
{
    private const int Multi = 500;
    private const int MultiMinus = -10;
    private const int MultiUnchanged = Multi - MultiMinus + 1;
    private const int MultiCodeFull = Multi - MultiMinus + 2;
    private const int MultiTotal = Multi - MultiMinus + 6;
    internal const int MaxSequenceSwitches = 3;

    private readonly ArithmeticModel _multi = new(MultiTotal);
    private readonly ArithmeticModel _zeroDiff = new(6);
    private readonly IntegerDecompressor _ic = new(32, 9);
    private int _last, _next;
    private readonly long[] _times = new long[4];
    private readonly int[] _diffs = new int[4];
    private readonly int[] _extremes = new int[4];

    public override int Size => 8;

    public override void First(LazInput input, Span<byte> r)
    {
        input.ReadExactly(r[..8]);
        _times[0] = BinaryPrimitives.ReadInt64LittleEndian(r);
    }

    public override void Next(ArithmeticDecoder dec, Span<byte> r)
    {
        for (int i = 0; i <= MaxSequenceSwitches; i++)
        {
            if (!DecodeOrSwitch(dec))
            {
                BinaryPrimitives.WriteInt64LittleEndian(r, _times[_last]);
                return;
            }
        }
        throw LazErrors.Corrupt("too many GPS time sequence switches");
    }

    private void ReadFull(ArithmeticDecoder dec)
    {
        _next = (_next + 1) & 3;
        long high = _ic.Decompress(dec, (int)(_times[_last] >> 32), 8);
        _times[_next] = high << 32 | dec.ReadInt();
        _last = _next;
        _diffs[_last] = 0;
        _extremes[_last] = 0;
    }

    private void CountExtreme(int diff)
    {
        if (++_extremes[_last] > 3)
        {
            _diffs[_last] = diff;
            _extremes[_last] = 0;
        }
    }

    // True when the point switched to another of the four time sequences and must be decoded again.
    private bool DecodeOrSwitch(ArithmeticDecoder dec)
    {
        if (_diffs[_last] == 0)
        {
            int multi = (int)dec.DecodeSymbol(_zeroDiff);
            if (multi == 1)
            {
                _diffs[_last] = _ic.Decompress(dec, 0, 0);
                _times[_last] += _diffs[_last];
                _extremes[_last] = 0;
            }
            else if (multi == 2)
            {
                ReadFull(dec);
            }
            else if (multi > 2)
            {
                _last = (_last + multi - 2) & 3;
                return true;
            }
            return false;
        }

        int code = (int)dec.DecodeSymbol(_multi);
        if (code == 1)
        {
            _times[_last] += _ic.Decompress(dec, _diffs[_last], 1);
            _extremes[_last] = 0;
        }
        else if (code < MultiUnchanged)
        {
            int diff;
            if (code == 0)
            {
                diff = _ic.Decompress(dec, 0, 7);
                CountExtreme(diff);
            }
            else if (code < Multi)
            {
                diff = _ic.Decompress(dec, unchecked(code * _diffs[_last]), code < 10 ? 2u : 3u);
            }
            else if (code == Multi)
            {
                diff = _ic.Decompress(dec, unchecked(Multi * _diffs[_last]), 4);
                CountExtreme(diff);
            }
            else
            {
                int multi = Multi - code;
                if (multi > MultiMinus)
                {
                    diff = _ic.Decompress(dec, unchecked(multi * _diffs[_last]), 5);
                }
                else
                {
                    diff = _ic.Decompress(dec, unchecked(MultiMinus * _diffs[_last]), 6);
                    CountExtreme(diff);
                }
            }
            _times[_last] += diff;
        }
        else if (code == MultiCodeFull)
        {
            ReadFull(dec);
        }
        else if (code > MultiCodeFull)
        {
            _last = (_last + code - MultiCodeFull) & 3;
            return true;
        }
        return false;
    }
}

/// <summary>RGB12 version 2: three 16-bit colour channels, coded byte by byte.</summary>
internal sealed class Rgb12Item : PointwiseItem
{
    private readonly RgbModels _models = new();
    private Rgb _last;

    public override int Size => 6;

    public override void First(LazInput input, Span<byte> r)
    {
        input.ReadExactly(r[..6]);
        _last = Rgb.Read(r);
    }

    public override void Next(ArithmeticDecoder dec, Span<byte> r)
    {
        _last = RgbModels.Decode(dec, _models, _last);
        _last.Write(r);
    }
}

/// <summary>WAVEPACKET13: the 29 bytes that link a point of format 4 or 5 to its waveform (descriptor
/// index, byte offset and size of the packet, return point location, and the pulse direction). Nothing
/// uses them here, but they share the decoder with the point, so they must be decoded to reach the next.</summary>
internal sealed class WavePacket13Item : PointwiseItem
{
    private ulong _offset;
    private uint _packetSize;
    private int _offsetDiff;
    private uint _offsetSymbol;
    // Floats, coded as the integers with the same bits: the return point, then dx, dy, dz.
    private int _returnPoint;
    private readonly int[] _direction = new int[3];

    private readonly ArithmeticModel _index = new(256);
    private readonly ArithmeticModel[] _offsetSymbols = [new(4), new(4), new(4), new(4)];
    private readonly IntegerDecompressor _icOffset = new(32);
    private readonly IntegerDecompressor _icSize = new(32);
    private readonly IntegerDecompressor _icReturnPoint = new(32);
    private readonly IntegerDecompressor _icDirection = new(32, 3);

    public override int Size => 29;

    public override void First(LazInput input, Span<byte> r)
    {
        input.ReadExactly(r[..29]);
        _offset = BinaryPrimitives.ReadUInt64LittleEndian(r[1..]);
        _packetSize = BinaryPrimitives.ReadUInt32LittleEndian(r[9..]);
        _returnPoint = BinaryPrimitives.ReadInt32LittleEndian(r[13..]);
        for (int i = 0; i < 3; i++) _direction[i] = BinaryPrimitives.ReadInt32LittleEndian(r[(17 + 4 * i)..]);
    }

    public override void Next(ArithmeticDecoder dec, Span<byte> r)
    {
        r[0] = (byte)dec.DecodeSymbol(_index);
        _offsetSymbol = dec.DecodeSymbol(_offsetSymbols[_offsetSymbol]);
        switch (_offsetSymbol)
        {
            case 0: // the same packet
                break;
            case 1: // the packet after the last one
                _offset = unchecked(_offset + _packetSize);
                break;
            case 2:
                _offsetDiff = _icOffset.Decompress(dec, _offsetDiff, 0);
                _offset = unchecked(_offset + (ulong)(long)_offsetDiff);
                break;
            default:
                _offset = dec.ReadInt64();
                break;
        }
        _packetSize = unchecked((uint)_icSize.Decompress(dec, (int)_packetSize, 0));
        _returnPoint = _icReturnPoint.Decompress(dec, _returnPoint, 0);
        for (int i = 0; i < 3; i++) _direction[i] = _icDirection.Decompress(dec, _direction[i], (uint)i);

        BinaryPrimitives.WriteUInt64LittleEndian(r[1..], _offset);
        BinaryPrimitives.WriteUInt32LittleEndian(r[9..], _packetSize);
        BinaryPrimitives.WriteInt32LittleEndian(r[13..], _returnPoint);
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteInt32LittleEndian(r[(17 + 4 * i)..], _direction[i]);
    }
}

/// <summary>BYTE version 2: the extra bytes of a record, each a difference to the last point's.</summary>
internal sealed class Byte10Item(int count) : PointwiseItem
{
    private readonly byte[] _last = new byte[count];
    private readonly ArithmeticModel[] _models = Enumerable.Range(0, count).Select(_ => new ArithmeticModel(256)).ToArray();

    public override int Size => count;

    public override void First(LazInput input, Span<byte> r)
    {
        input.ReadExactly(r[..count]);
        r[..count].CopyTo(_last);
    }

    public override void Next(ArithmeticDecoder dec, Span<byte> r)
    {
        for (int i = 0; i < count; i++) _last[i] = unchecked((byte)(_last[i] + dec.DecodeSymbol(_models[i])));
        _last.CopyTo(r);
    }
}

/// <summary>A colour as LAS stores it: three 16-bit channels.</summary>
internal struct Rgb
{
    public ushort R, G, B;

    public static Rgb Read(ReadOnlySpan<byte> s) => new()
    {
        R = BinaryPrimitives.ReadUInt16LittleEndian(s),
        G = BinaryPrimitives.ReadUInt16LittleEndian(s[2..]),
        B = BinaryPrimitives.ReadUInt16LittleEndian(s[4..]),
    };

    public readonly void Write(Span<byte> s)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(s, R);
        BinaryPrimitives.WriteUInt16LittleEndian(s[2..], G);
        BinaryPrimitives.WriteUInt16LittleEndian(s[4..], B);
    }
}

/// <summary>The models of the RGB coder (shared by RGB12 v2 and the layered RGB14).</summary>
internal sealed class RgbModels
{
    private readonly ArithmeticModel _byteUsed = new(128);
    private readonly ArithmeticModel _redLow = new(256), _redHigh = new(256);
    private readonly ArithmeticModel _greenLow = new(256), _greenHigh = new(256);
    private readonly ArithmeticModel _blueLow = new(256), _blueHigh = new(256);

    private static int Lo(ushort v) => v & 0xFF;

    private static int Hi(ushort v) => v >> 8;

    public static Rgb Decode(ArithmeticDecoder dec, RgbModels m, Rgb last)
    {
        uint sym = dec.DecodeSymbol(m._byteUsed);
        var v = new Rgb();
        int red = (sym & 1) != 0 ? (byte)(dec.DecodeSymbol(m._redLow) + Lo(last.R)) : Lo(last.R);
        red |= ((sym & 2) != 0 ? (byte)(dec.DecodeSymbol(m._redHigh) + Hi(last.R)) : Hi(last.R)) << 8;
        v.R = (ushort)red;
        if ((sym & 64) != 0)
        {
            int diff = Lo(v.R) - Lo(last.R);
            int green = (sym & 4) != 0
                ? (byte)(dec.DecodeSymbol(m._greenLow) + LazTables.ClampByte(diff + Lo(last.G)))
                : Lo(last.G);
            int blue;
            if ((sym & 16) != 0)
            {
                uint corr = dec.DecodeSymbol(m._blueLow);
                diff = (diff + green - Lo(last.G)) / 2;
                blue = (byte)(corr + LazTables.ClampByte(diff + Lo(last.B)));
            }
            else
            {
                blue = Lo(last.B);
            }
            diff = Hi(v.R) - Hi(last.R);
            int greenHigh = (sym & 8) != 0
                ? (byte)(dec.DecodeSymbol(m._greenHigh) + LazTables.ClampByte(diff + Hi(last.G)))
                : Hi(last.G);
            green |= greenHigh << 8;
            if ((sym & 32) != 0)
            {
                uint corr = dec.DecodeSymbol(m._blueHigh);
                diff = (diff + greenHigh - Hi(last.G)) / 2;
                blue |= (byte)(corr + LazTables.ClampByte(diff + Hi(last.B))) << 8;
            }
            else
            {
                blue |= Hi(last.B) << 8;
            }
            v.G = (ushort)green;
            v.B = (ushort)blue;
        }
        else
        {
            v.G = v.R;
            v.B = v.R;
        }
        return v;
    }
}
