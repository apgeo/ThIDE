// SPDX-License-Identifier: Apache-2.0
// The entropy decoder of LAZ: the arithmetic decoder, its adaptive symbol and bit models, the integer
// decompressor that codes corrections to a prediction, the five-value streaming median, the return
// tables, and a small byte input (a buffered stream, or one layer of a chunk in memory).
//
// Translated to C# for ThIDE from laz-rs (https://github.com/laz-rs/laz-rs), files src/decoders.rs,
// src/models.rs, src/decompressors.rs and src/las/utils.rs; laz-rs is a port of LASzip
// (https://github.com/LASzip/LASzip). (c) 2007-2022 martin isenburg, rapidlasso; (c) 2014 Uday Verma,
// Hobu, Inc.; (c) 2019-2023 Thomas Montaigu. Licensed under the Apache License, Version 2.0 (LICENSE
// and NOTICE in this folder), not the MPL-2.0 of the rest of this library.
// Changed: translated to C#, decoder side only, errors as exceptions of this library.

using Therion.Cave3D.Parsing;

namespace Therion.CaveGeometry.Laz;

/// <summary>Bytes for the arithmetic decoder and the raw fields: a buffered stream, or a layer held
/// in memory. Running out throws <see cref="EndOfStreamException"/>.</summary>
internal sealed class LazInput
{
    private readonly Stream? _stream;
    private byte[] _buffer;
    private int _pos;
    private int _end;

    /// <summary>Buffered reads from <paramref name="stream"/>'s current position.</summary>
    public LazInput(Stream stream, int bufferSize = 1 << 16)
    {
        _stream = stream;
        _buffer = new byte[bufferSize];
    }

    /// <summary>An empty in-memory input, filled by <see cref="Load"/>.</summary>
    public LazInput() => _buffer = [];

    /// <summary>Replaces the contents with <paramref name="count"/> bytes read from <paramref name="source"/>.</summary>
    public void Load(LazInput source, int count)
    {
        if (_buffer.Length < count) _buffer = new byte[Math.Max(count, _buffer.Length * 2)];
        source.ReadExactly(_buffer.AsSpan(0, count));
        _pos = 0;
        _end = count;
    }

    /// <summary>Empties an in-memory input.</summary>
    public void Clear() => _pos = _end = 0;

    /// <summary>Bytes left: buffered plus, for a stream, what follows in it.</summary>
    public long Remaining => (_end - _pos) + (_stream is null ? 0 : _stream.Length - _stream.Position);

    /// <summary>Where the next byte comes from in the underlying stream.</summary>
    public long StreamPosition => _stream is null ? _pos : _stream.Position - (_end - _pos);

    /// <summary>Drops what is buffered (after the underlying stream was moved).</summary>
    public void Discard() => _pos = _end = 0;

    public byte ReadByte()
    {
        if (_pos < _end) return _buffer[_pos++];
        Refill();
        return _buffer[_pos++];
    }

    private void Refill()
    {
        if (_stream is null) throw new EndOfStreamException();
        _end = _stream.Read(_buffer, 0, _buffer.Length);
        _pos = 0;
        if (_end <= 0)
        {
            _end = 0;
            throw new EndOfStreamException();
        }
    }

    public void ReadExactly(Span<byte> destination)
    {
        while (destination.Length > 0)
        {
            if (_pos >= _end) Refill();
            int n = Math.Min(destination.Length, _end - _pos);
            _buffer.AsSpan(_pos, n).CopyTo(destination);
            _pos += n;
            destination = destination[n..];
        }
    }

    public uint ReadUInt32()
    {
        Span<byte> b = stackalloc byte[4];
        ReadExactly(b);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b);
    }

    public void Skip(long count)
    {
        while (count > 0)
        {
            if (_pos >= _end)
            {
                if (_stream is { CanSeek: true } s && count > _buffer.Length)
                {
                    if (s.Position + count > s.Length) throw new EndOfStreamException();
                    s.Seek(count, SeekOrigin.Current);
                    return;
                }
                Refill();
            }
            int n = (int)Math.Min(count, _end - _pos);
            _pos += n;
            count -= n;
        }
    }
}

/// <summary>An adaptive model of <c>symbols</c> symbols (2 to 2048), as LASzip's decoder builds it.</summary>
internal sealed class ArithmeticModel
{
    public const int LengthShift = 15;
    private const uint MaxCount = 1u << LengthShift;

    public readonly uint Symbols;
    public readonly uint LastSymbol;
    public readonly uint[] Distribution;
    public readonly uint[] SymbolCount;
    public readonly uint[]? DecoderTable;
    public readonly int TableShift;
    private readonly uint _tableSize;
    private uint _totalCount;
    private uint _updateCycle;
    public uint SymbolsUntilUpdate;

    public ArithmeticModel(uint symbols)
    {
        if (symbols < 2 || symbols > 1 << 11) throw new ArgumentOutOfRangeException(nameof(symbols));
        Symbols = symbols;
        LastSymbol = symbols - 1;
        if (symbols > 16)
        {
            int tableBits = 3;
            while (symbols > 1u << (tableBits + 2)) tableBits++;
            _tableSize = 1u << tableBits;
            TableShift = LengthShift - tableBits;
            DecoderTable = new uint[_tableSize + 2];
        }
        Distribution = new uint[symbols];
        SymbolCount = new uint[symbols];
        Array.Fill(SymbolCount, 1u);
        _updateCycle = symbols;
        Update();
        SymbolsUntilUpdate = _updateCycle = (symbols + 6) >> 1;
    }

    public void Update()
    {
        _totalCount += _updateCycle;
        if (_totalCount > MaxCount)
        {
            _totalCount = 0;
            for (int k = 0; k < SymbolCount.Length; k++)
            {
                SymbolCount[k] = (SymbolCount[k] + 1) >> 1;
                _totalCount += SymbolCount[k];
            }
        }
        uint sum = 0;
        uint scale = 0x8000_0000u / _totalCount;
        if (DecoderTable is null)
        {
            for (int k = 0; k < Distribution.Length; k++)
            {
                Distribution[k] = (scale * sum) >> (31 - LengthShift);
                sum += SymbolCount[k];
            }
        }
        else
        {
            var table = DecoderTable;
            uint s = 0;
            for (uint k = 0; k < Symbols; k++)
            {
                Distribution[k] = (scale * sum) >> (31 - LengthShift);
                sum += SymbolCount[k];
                uint w = Distribution[k] >> TableShift;
                while (s < w) table[++s] = k - 1;
            }
            table[0] = 0;
            while (s <= _tableSize) table[++s] = Symbols - 1;
        }
        _updateCycle = (5 * _updateCycle) >> 2;
        uint maxCycle = (Symbols + 6) << 3;
        if (_updateCycle > maxCycle) _updateCycle = maxCycle;
        SymbolsUntilUpdate = _updateCycle;
    }
}

/// <summary>An adaptive model of one bit.</summary>
internal sealed class ArithmeticBitModel
{
    public const int LengthShift = 13;
    private const uint MaxCount = 1u << LengthShift;

    public uint Bit0Count = 1;
    private uint _bitCount = 2;
    public uint Bit0Probability = 1u << (LengthShift - 1);
    public uint BitsUntilUpdate = 4;
    private uint _updateCycle = 4;

    public void Update()
    {
        _bitCount += _updateCycle;
        if (_bitCount > MaxCount)
        {
            _bitCount = (_bitCount + 1) >> 1;
            Bit0Count = (Bit0Count + 1) >> 1;
            if (Bit0Count == _bitCount) _bitCount++;
        }
        uint scale = 0x8000_0000u / _bitCount;
        Bit0Probability = (Bit0Count * scale) >> (31 - LengthShift);
        _updateCycle = (5 * _updateCycle) >> 2;
        if (_updateCycle > 64) _updateCycle = 64;
        BitsUntilUpdate = _updateCycle;
    }
}

/// <summary>LASzip's arithmetic decoder (after Amir Said's FastAC).</summary>
internal sealed class ArithmeticDecoder
{
    private const uint MinLength = 0x0100_0000;
    private const uint MaxLength = 0xFFFF_FFFF;

    private LazInput _in;
    private uint _value;
    private uint _length = MaxLength;

    public ArithmeticDecoder(LazInput input) => _in = input;

    public LazInput Input => _in;

    /// <summary>Starts decoding: the first four bytes of the stream.</summary>
    public void Init()
    {
        _value = (uint)_in.ReadByte() << 24 | (uint)_in.ReadByte() << 16 | (uint)_in.ReadByte() << 8 | _in.ReadByte();
        _length = MaxLength;
        if (_value >= _length) throw LazErrors.Corrupt("the arithmetic decoder starts out of range");
    }

    public uint DecodeBit(ArithmeticBitModel m)
    {
        uint x = m.Bit0Probability * (_length >> ArithmeticBitModel.LengthShift);
        uint sym;
        if (_value < x)
        {
            sym = 0;
            _length = x;
            m.Bit0Count++;
        }
        else
        {
            sym = 1;
            _value -= x;
            _length -= x;
        }
        if (_length < MinLength) Renormalize();
        if (--m.BitsUntilUpdate == 0) m.Update();
        return sym;
    }

    public uint DecodeSymbol(ArithmeticModel m)
    {
        uint sym, x, y = _length;
        var distribution = m.Distribution;
        if (m.DecoderTable is { } table)
        {
            _length >>= ArithmeticModel.LengthShift;
            if (_length == 0) throw LazErrors.Corrupt("the arithmetic decoder's interval is empty");
            uint dv = _value / _length;
            uint t = dv >> m.TableShift;
            sym = table[t];
            uint n = table[t + 1] + 1;
            while (n > sym + 1)
            {
                uint k = (sym + n) >> 1;
                if (distribution[k] > dv) n = k;
                else sym = k;
            }
            x = distribution[sym] * _length;
            if (sym != m.LastSymbol) y = distribution[sym + 1] * _length;
        }
        else
        {
            x = sym = 0;
            _length >>= ArithmeticModel.LengthShift;
            uint n = m.Symbols;
            uint k = n >> 1;
            do
            {
                uint z = _length * distribution[k];
                if (z > _value)
                {
                    n = k;
                    y = z;
                }
                else
                {
                    sym = k;
                    x = z;
                }
                k = (sym + n) >> 1;
            }
            while (k != sym);
        }
        _value -= x;
        _length = y - x;
        if (_length < MinLength) Renormalize();
        m.SymbolCount[sym]++;
        if (--m.SymbolsUntilUpdate == 0) m.Update();
        return sym;
    }

    public uint ReadBits(int bits)
    {
        if (bits > 19)
        {
            uint low = ReadShort();
            return ReadBits(bits - 16) << 16 | low;
        }
        _length >>= bits;
        uint sym = _value / _length;
        _value -= _length * sym;
        if (_length < MinLength) Renormalize();
        return sym;
    }

    private uint ReadShort()
    {
        _length >>= 16;
        uint sym = _value / _length;
        _value -= _length * sym;
        if (_length < MinLength) Renormalize();
        if (sym >= 1u << 16) throw LazErrors.Corrupt("a 16-bit value out of range");
        return sym;
    }

    public ulong ReadInt64()
    {
        ulong low = ReadInt();
        ulong high = ReadInt();
        return high << 32 | low;
    }

    public uint ReadInt()
    {
        uint low = ReadShort();
        uint high = ReadShort();
        return high << 16 | low;
    }

    private void Renormalize()
    {
        do
        {
            _value = _value << 8 | _in.ReadByte();
            _length <<= 8;
        }
        while (_length < MinLength);
    }
}

/// <summary>Decodes integers coded as a correction to a prediction, in one of several contexts.</summary>
internal sealed class IntegerDecompressor
{
    private readonly int _contexts;
    private readonly int _bitsHigh;
    private readonly int _corrBits;
    private readonly int _corrRange;
    private readonly int _corrMin;
    private ArithmeticModel[]? _bitModels;
    private ArithmeticModel[]? _correctors;
    private readonly ArithmeticBitModel _corrector0 = new();

    public IntegerDecompressor(int bits = 16, int contexts = 1, int bitsHigh = 8, bool init = true)
    {
        _contexts = contexts;
        _bitsHigh = bitsHigh;
        if (bits != 0 && bits < 32)
        {
            _corrBits = bits;
            _corrRange = 1 << bits;
            _corrMin = -(_corrRange / 2);
        }
        else
        {
            _corrBits = 32;
            _corrRange = 0;
            _corrMin = int.MinValue;
        }
        if (init) Init();
    }

    /// <summary>The number of bits of the last correction's magnitude class.</summary>
    public uint K { get; private set; }

    public void Init()
    {
        if (_bitModels is not null) return;
        _bitModels = new ArithmeticModel[_contexts];
        for (int i = 0; i < _contexts; i++) _bitModels[i] = new ArithmeticModel((uint)_corrBits + 1);
        _correctors = new ArithmeticModel[_corrBits];
        for (int i = 1; i <= _corrBits; i++)
            _correctors[i - 1] = new ArithmeticModel(i <= _bitsHigh ? 1u << i : 1u << _bitsHigh);
    }

    public int Decompress(ArithmeticDecoder dec, int prediction, uint context)
    {
        uint k = dec.DecodeSymbol(_bitModels![context]);
        K = k;
        int c;
        if (k != 0)
        {
            if (k < 32)
            {
                if (k <= _bitsHigh)
                {
                    c = (int)dec.DecodeSymbol(_correctors![k - 1]);
                }
                else
                {
                    int k1 = (int)k - _bitsHigh;
                    c = (int)dec.DecodeSymbol(_correctors![k - 1]);
                    c = c << k1 | (int)dec.ReadBits(k1);
                }
                if (c >= (int)(1u << ((int)k - 1))) c = unchecked(c + 1);
                else c -= (int)((1u << (int)k) - 1);
            }
            else
            {
                c = _corrMin;
            }
        }
        else
        {
            c = (int)dec.DecodeBit(_corrector0);
        }
        int real = unchecked(prediction + c);
        if (real < 0) real += _corrRange;
        else if (real >= _corrRange) real -= _corrRange;
        return real;
    }
}

/// <summary>The median of the last five values added (LASzip's StreamingMedian5).</summary>
internal struct StreamingMedian5
{
    private int _v0, _v1, _v2, _v3, _v4;
    private bool _low;

    public readonly int Get() => _v2;

    public void Add(int v)
    {
        if (!_low)
        {
            if (v < _v2)
            {
                _v4 = _v3;
                _v3 = _v2;
                if (v < _v0)
                {
                    _v2 = _v1;
                    _v1 = _v0;
                    _v0 = v;
                }
                else if (v < _v1)
                {
                    _v2 = _v1;
                    _v1 = v;
                }
                else
                {
                    _v2 = v;
                }
            }
            else
            {
                if (v < _v3)
                {
                    _v4 = _v3;
                    _v3 = v;
                }
                else
                {
                    _v4 = v;
                }
                _low = true;
            }
        }
        else
        {
            if (_v2 < v)
            {
                _v0 = _v1;
                _v1 = _v2;
                if (_v4 < v)
                {
                    _v2 = _v3;
                    _v3 = _v4;
                    _v4 = v;
                }
                else if (_v3 < v)
                {
                    _v2 = _v3;
                    _v3 = v;
                }
                else
                {
                    _v2 = v;
                }
            }
            else
            {
                if (_v1 < v)
                {
                    _v0 = _v1;
                    _v1 = v;
                }
                else
                {
                    _v0 = v;
                }
                _low = false;
            }
        }
    }
}

/// <summary>The return-number context tables of LASzip.</summary>
internal static class LazTables
{
    public static readonly byte[,] NumberReturnMap =
    {
        { 15, 14, 13, 12, 11, 10, 9, 8 },
        { 14, 0, 1, 3, 6, 10, 10, 9 },
        { 13, 1, 2, 4, 7, 11, 11, 10 },
        { 12, 3, 4, 5, 8, 12, 12, 11 },
        { 11, 6, 7, 8, 9, 13, 13, 12 },
        { 10, 10, 11, 12, 13, 14, 14, 13 },
        { 9, 10, 11, 12, 13, 14, 15, 14 },
        { 8, 9, 10, 11, 12, 13, 14, 15 },
    };

    public static readonly byte[,] NumberReturnLevel =
    {
        { 0, 1, 2, 3, 4, 5, 6, 7 },
        { 1, 0, 1, 2, 3, 4, 5, 6 },
        { 2, 1, 0, 1, 2, 3, 4, 5 },
        { 3, 2, 1, 0, 1, 2, 3, 4 },
        { 4, 3, 2, 1, 0, 1, 2, 3 },
        { 5, 4, 3, 2, 1, 0, 1, 2 },
        { 6, 5, 4, 3, 2, 1, 0, 1 },
        { 7, 6, 5, 4, 3, 2, 1, 0 },
    };

    public static readonly byte[,] NumberReturnMap6Ctx =
    {
        { 0, 1, 2, 3, 4, 5, 3, 4, 4, 5, 5, 5, 5, 5, 5, 5 },
        { 1, 0, 1, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3 },
        { 2, 1, 2, 4, 4, 4, 4, 4, 4, 4, 4, 3, 3, 3, 3, 3 },
        { 3, 3, 4, 5, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4 },
        { 4, 3, 4, 4, 5, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4 },
        { 5, 3, 4, 4, 4, 5, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4 },
        { 3, 3, 4, 4, 4, 4, 5, 4, 4, 4, 4, 4, 4, 4, 4, 4 },
        { 4, 3, 4, 4, 4, 4, 4, 5, 4, 4, 4, 4, 4, 4, 4, 4 },
        { 4, 3, 4, 4, 4, 4, 4, 4, 5, 4, 4, 4, 4, 4, 4, 4 },
        { 5, 3, 4, 4, 4, 4, 4, 4, 4, 5, 4, 4, 4, 4, 4, 4 },
        { 5, 3, 4, 4, 4, 4, 4, 4, 4, 4, 5, 4, 4, 4, 4, 4 },
        { 5, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5, 4, 4, 4 },
        { 5, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5, 5, 4, 4 },
        { 5, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5, 5, 4 },
        { 5, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5, 5 },
        { 5, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5 },
    };

    /// <summary>|n − r| capped at 7.</summary>
    public static int NumberReturnLevel8(int n, int r) => Math.Min(Math.Abs(n - r), 7);

    /// <summary>A byte clamped to 0–255.</summary>
    public static byte ClampByte(int v) => (byte)Math.Clamp(v, 0, 255);
}

internal static class LazErrors
{
    public static CaveFileFormatException Corrupt(string what) => new($"LAZ: the compressed data is corrupt ({what}).");
}
