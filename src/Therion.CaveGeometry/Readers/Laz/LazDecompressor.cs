// SPDX-License-Identifier: Apache-2.0
// The LASzip VLR, the chunk table, and the record decompressor that turns a LAZ point stream back
// into LAS point records, chunk by chunk, reading the file forwards (only the chunk table of a file
// with variable-size chunks is read out of order).
//
// Translated to C# for ThIDE from laz-rs (https://github.com/laz-rs/laz-rs), files src/laszip/vlr.rs,
// src/laszip/chunk_table.rs, src/laszip/sequential/decompression.rs and src/record.rs; laz-rs is a
// port of LASzip (https://github.com/LASzip/LASzip). (c) 2007-2022 martin isenburg, rapidlasso;
// (c) 2014 Uday Verma, Hobu, Inc.; (c) 2019-2023 Thomas Montaigu. Licensed under the Apache License,
// Version 2.0 (LICENSE and NOTICE in this folder), not the MPL-2.0 of the rest of this library.
// Changed: translated to C#, decoder side only, no seeking to a point, wave packet items of the
// point-wise compressor refused; chunks can be decoded on their own (from the chunk table) so that
// several are decoded at once.

using System.Buffers.Binary;
using Therion.Cave3D.Parsing;

namespace Therion.CaveGeometry.Laz;

/// <summary>An item of a LAZ record: what it is, its size in bytes, its compressor version.</summary>
internal readonly record struct LazItem(int Type, int Size, int Version)
{
    public const int Byte = 0, Point10 = 6, GpsTime11 = 7, Rgb12 = 8, WavePacket13 = 9,
        Point14 = 10, Rgb14 = 11, RgbNir14 = 12, WavePacket14 = 13, Byte14 = 14;

    public string Name => Type switch
    {
        Byte => "BYTE",
        Point10 => "POINT10",
        GpsTime11 => "GPSTIME11",
        Rgb12 => "RGB12",
        WavePacket13 => "WAVEPACKET13",
        Point14 => "POINT14",
        Rgb14 => "RGB14",
        RgbNir14 => "RGBNIR14",
        WavePacket14 => "WAVEPACKET14",
        Byte14 => "BYTE14",
        _ => $"item type {Type}",
    };
}

/// <summary>The LASzip VLR (user id "laszip encoded", record id 22204).</summary>
internal sealed record LazVlr
{
    public const string UserId = "laszip encoded";
    public const ushort RecordId = 22204;

    /// <summary>0 none, 1 point-wise, 2 point-wise chunked, 3 layered chunked.</summary>
    public required int Compressor { get; init; }
    public required string Version { get; init; }
    /// <summary>Points per chunk; <see cref="uint.MaxValue"/> for variable-size chunks.</summary>
    public required uint ChunkSize { get; init; }
    public required IReadOnlyList<LazItem> Items { get; init; }

    public bool VariableChunks => ChunkSize == uint.MaxValue;

    public int RecordSize => Items.Sum(i => i.Size);

    public static LazVlr Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 34) throw new CaveFileFormatException("LAZ: the LASzip VLR is too short.");
        int compressor = BinaryPrimitives.ReadUInt16LittleEndian(data);
        string version = $"{data[4]}.{data[5]}r{BinaryPrimitives.ReadUInt16LittleEndian(data[6..])}";
        uint chunk = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[32..]);
        if (data.Length < 34 + 6 * count) throw new CaveFileFormatException("LAZ: the LASzip VLR is too short for its items.");
        var items = new LazItem[count];
        for (int i = 0; i < count; i++)
        {
            var s = data[(34 + 6 * i)..];
            items[i] = new LazItem(BinaryPrimitives.ReadUInt16LittleEndian(s), BinaryPrimitives.ReadUInt16LittleEndian(s[2..]), BinaryPrimitives.ReadUInt16LittleEndian(s[4..]));
        }
        return new LazVlr { Compressor = compressor, Version = version, ChunkSize = chunk == 0 ? uint.MaxValue : chunk, Items = items };
    }
}

/// <summary>A chunk of a LAZ file: where its bytes are and how many points it holds.</summary>
internal readonly record struct LazChunk(long Offset, int Bytes, long Points);

/// <summary>Decompresses the point records of a LAZ file in order.</summary>
internal sealed class LazDecompressor
{
    private readonly LazVlr _vlr;
    private readonly LazInput _input;
    private readonly ArithmeticDecoder _pointwiseDecoder;
    private readonly bool _decodeAll;
    private readonly bool _wantColour;
    private readonly long[]? _chunkPoints;
    private PointwiseItem[]? _pointwise;
    private LayeredItem[]? _layered;
    private long _pointsLeftInChunk;
    private int _chunkIndex;

    /// <param name="stream">Seekable, positioned at the start of the point data.</param>
    /// <param name="decodeAll">Decode every field (else the layers of fields the model reader does not
    /// use are skipped, and those fields keep the chunk's first value).</param>
    /// <param name="wantColour">Decode the RGB layer (layered files only).</param>
    /// <param name="oneChunk">The stream holds one chunk's bytes only (see <see cref="ReadChunks"/>), not
    /// the point data with its chunk table offset in front.</param>
    public LazDecompressor(Stream stream, LazVlr vlr, bool decodeAll, bool wantColour = true, bool oneChunk = false)
    {
        _vlr = vlr;
        _decodeAll = decodeAll;
        _wantColour = wantColour || decodeAll;
        if (vlr.Compressor is not (1 or 2 or 3))
            throw new CaveFileFormatException($"LAZ: compressor type {vlr.Compressor} is not supported.");
        foreach (var item in vlr.Items)
        {
            bool pointwise = vlr.Compressor is 1 or 2;
            // Before the version: LASzip writes WAVEPACKET13 as version 1 even in LASzip 2 files.
            if (item.Type == LazItem.WavePacket13)
                throw new CaveFileFormatException("LAZ: point formats 4 and 5 (with waveform packets) are not supported compressed; decompress the file to LAS, or convert it to format 1 or 3.");
            if (pointwise && item.Version != 2 || !pointwise && item.Version is not (3 or 4))
                throw new CaveFileFormatException($"LAZ: {item.Name} version {item.Version} is not supported (LASzip 2 and later write versions 2, 3 and 4).");
        }

        long dataStart = stream.Position;
        if (vlr.Compressor is 2 or 3 && !oneChunk)
        {
            // The offset of the chunk table; only variable-size point-wise chunks need the table.
            Span<byte> b = stackalloc byte[8];
            stream.ReadExactly(b);
            long tableOffset = BinaryPrimitives.ReadInt64LittleEndian(b);
            if (vlr.VariableChunks && vlr.Compressor == 2)
            {
                _chunkPoints = ReadChunkPointCounts(stream, dataStart, tableOffset);
                stream.Position = dataStart + 8;
            }
        }
        _input = new LazInput(stream);
        _pointwiseDecoder = new ArithmeticDecoder(_input);
    }

    /// <summary>LASzip's VLR as read.</summary>
    public LazVlr Vlr => _vlr;

    /// <summary>Decompresses the next record into <paramref name="record"/> (at least the record size).</summary>
    public void Next(Span<byte> record)
    {
        if (_pointsLeftInChunk == 0) StartChunk(record);
        else if (_pointwise is not null)
        {
            int at = 0;
            foreach (var item in _pointwise)
            {
                item.Next(_pointwiseDecoder, record[at..]);
                at += item.Size;
            }
        }
        else
        {
            int context = 0;
            int at = 0;
            foreach (var item in _layered!)
            {
                item.Next(record[at..], ref context);
                at += item.Size;
            }
        }
        _pointsLeftInChunk--;
    }

    private void StartChunk(Span<byte> record)
    {
        if (_vlr.Compressor == 3)
        {
            _layered = _vlr.Items.SelectMany(LayeredItems).ToArray();
            int context = 0;
            int at = 0;
            foreach (var item in _layered)
            {
                item.First(_input, record[at..], ref context);
                at += item.Size;
            }
            _pointsLeftInChunk = _input.ReadUInt32();
            if (_pointsLeftInChunk == 0) throw LazErrors.Corrupt("a chunk of no points");
            foreach (var item in _layered) item.ReadLayerSizes(_input);
            foreach (var item in _layered) item.ReadLayers(_input);
        }
        else
        {
            _pointwise = _vlr.Items.Select(PointwiseItem).ToArray();
            int at = 0;
            foreach (var item in _pointwise)
            {
                item.First(_input, record[at..]);
                at += item.Size;
            }
            _pointwiseDecoder.Init();
            _pointsLeftInChunk = _vlr.Compressor == 1 ? long.MaxValue
                : _chunkPoints is not null
                    ? (_chunkIndex < _chunkPoints.Length ? _chunkPoints[_chunkIndex] : throw LazErrors.Corrupt("more points than the chunk table lists"))
                    : _vlr.ChunkSize;
            if (_pointsLeftInChunk <= 0) throw LazErrors.Corrupt("a chunk of no points");
        }
        _chunkIndex++;
    }

    private PointwiseItem PointwiseItem(LazItem item) => item.Type switch
    {
        LazItem.Point10 => new Point10Item(),
        LazItem.GpsTime11 => new GpsTime11Item(),
        LazItem.Rgb12 => new Rgb12Item(),
        LazItem.Byte => new Byte10Item(item.Size),
        _ => throw new CaveFileFormatException($"LAZ: {item.Name} cannot be in a point-wise compressed file."),
    };

    private IEnumerable<LayeredItem> LayeredItems(LazItem item) => item.Type switch
    {
        LazItem.Point14 => [new Point14Item(item.Version, _decodeAll)],
        LazItem.Rgb14 => [new Rgb14Item(item.Version, _wantColour)],
        LazItem.RgbNir14 => [new Rgb14Item(item.Version, _wantColour), new Nir14Item(item.Version, _decodeAll)],
        LazItem.Byte14 => [new Byte14Item(item.Version, item.Size, _decodeAll)],
        LazItem.WavePacket14 => [new WavePacket14Skipped()],
        _ => throw new CaveFileFormatException($"LAZ: {item.Name} cannot be in a layered compressed file."),
    };

    // The chunk table: a version, a count, then point counts (variable-size chunks only) and byte
    // counts coded as differences.
    private static long[] ReadChunkPointCounts(Stream stream, long dataStart, long tableOffset)
    {
        tableOffset = TableOffset(stream, dataStart, tableOffset) ?? throw MissingTable();
        return ReadChunkTable(stream, tableOffset, variable: true).Points;
    }

    // Where the chunk table is: the offset in front of the point data, or (written by a streaming
    // writer) the copy in the last 8 bytes of the file; null when there is none.
    private static long? TableOffset(Stream stream, long dataStart, long tableOffset)
    {
        if (tableOffset <= dataStart)
        {
            if (stream.Length < dataStart + 16) return null;
            stream.Position = stream.Length - 8;
            Span<byte> b = stackalloc byte[8];
            stream.ReadExactly(b);
            tableOffset = BinaryPrimitives.ReadInt64LittleEndian(b);
            if (tableOffset <= dataStart) return null;
        }
        return tableOffset + 8 > stream.Length ? null : tableOffset;
    }

    private static (long[] Points, long[] Bytes) ReadChunkTable(Stream stream, long tableOffset, bool variable)
    {
        stream.Position = tableOffset;
        var input = new LazInput(stream, 4096);
        input.ReadUInt32(); // version
        uint count = input.ReadUInt32();
        if (count > (stream.Length - tableOffset) * 8) throw LazErrors.Corrupt("the chunk table counts more chunks than it can hold");
        var points = new long[count];
        var bytes = new long[count];
        if (count == 0) return (points, bytes);
        var dec = new ArithmeticDecoder(input);
        dec.Init();
        var ic = new IntegerDecompressor(32, 2);
        int lastPoints = 0, lastBytes = 0;
        for (int i = 0; i < count; i++)
        {
            if (variable) lastPoints = ic.Decompress(dec, lastPoints, 0);
            lastBytes = ic.Decompress(dec, lastBytes, 1);
            points[i] = (uint)lastPoints;
            bytes[i] = (uint)lastBytes;
        }
        return (points, bytes);
    }

    /// <summary>The chunks of the point data that starts at <paramref name="dataStart"/>, from the
    /// chunk table; null when they cannot be told apart (no chunks, no table, or a table that does not
    /// add up to <paramref name="pointCount"/> points), and then the file is read in order.</summary>
    public static IReadOnlyList<LazChunk>? ReadChunks(Stream stream, LazVlr vlr, long dataStart, long pointCount)
    {
        if (vlr.Compressor is not (2 or 3) || pointCount <= 0) return null;
        long saved = stream.Position;
        try
        {
            stream.Position = dataStart;
            Span<byte> b = stackalloc byte[8];
            stream.ReadExactly(b);
            if (TableOffset(stream, dataStart, BinaryPrimitives.ReadInt64LittleEndian(b)) is not { } tableOffset) return null;
            var (points, bytes) = ReadChunkTable(stream, tableOffset, vlr.VariableChunks);
            var chunks = new List<LazChunk>(points.Length);
            long at = dataStart + 8, left = pointCount;
            for (int i = 0; i < points.Length && left > 0; i++)
            {
                long n = vlr.VariableChunks ? points[i] : Math.Min(vlr.ChunkSize, left);
                if (n <= 0 || n > left || bytes[i] <= 0 || bytes[i] > int.MaxValue || at + bytes[i] > tableOffset) return null;
                chunks.Add(new LazChunk(at, (int)bytes[i], n));
                at += bytes[i];
                left -= n;
            }
            return left == 0 ? chunks : null;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or CaveFileFormatException or IndexOutOfRangeException
                                      or ArgumentException or OverflowException or DivideByZeroException)
        {
            return null;
        }
        finally
        {
            stream.Position = saved;
        }
    }

    private static CaveFileFormatException MissingTable()
        => new("LAZ: the chunk table is missing (the file was not finished?); variable-size chunks cannot be read without it.");
}
