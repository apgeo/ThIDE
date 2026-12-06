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
// point-wise compressor refused.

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
    public LazDecompressor(Stream stream, LazVlr vlr, bool decodeAll, bool wantColour = true)
    {
        _vlr = vlr;
        _decodeAll = decodeAll;
        _wantColour = wantColour || decodeAll;
        if (vlr.Compressor is not (1 or 2 or 3))
            throw new CaveFileFormatException($"LAZ: compressor type {vlr.Compressor} is not supported.");
        foreach (var item in vlr.Items)
        {
            bool pointwise = vlr.Compressor is 1 or 2;
            if (pointwise && item.Version != 2 || !pointwise && item.Version is not (3 or 4))
                throw new CaveFileFormatException($"LAZ: {item.Name} version {item.Version} is not supported (LASzip 2 and later write versions 2, 3 and 4).");
            if (item.Type == LazItem.WavePacket13)
                throw new CaveFileFormatException("LAZ: point formats 4 and 5 (with waveform packets) are not supported compressed; decompress the file to LAS, or convert it to format 1 or 3.");
        }

        long dataStart = stream.Position;
        if (vlr.Compressor is 2 or 3)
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

    // The chunk table: a version, a count, then point and byte counts coded as differences.
    private static long[] ReadChunkPointCounts(Stream stream, long dataStart, long tableOffset)
    {
        if (tableOffset <= dataStart)
        {
            // Written by a streaming writer: the offset is repeated in the last 8 bytes of the file.
            if (stream.Length < dataStart + 16) throw MissingTable();
            stream.Position = stream.Length - 8;
            Span<byte> b = stackalloc byte[8];
            stream.ReadExactly(b);
            tableOffset = BinaryPrimitives.ReadInt64LittleEndian(b);
            if (tableOffset <= dataStart) throw MissingTable();
        }
        if (tableOffset + 8 > stream.Length) throw MissingTable();
        stream.Position = tableOffset;
        var input = new LazInput(stream, 4096);
        input.ReadUInt32(); // version
        uint count = input.ReadUInt32();
        if (count > (stream.Length - tableOffset) * 8) throw LazErrors.Corrupt("the chunk table counts more chunks than it can hold");
        var points = new long[count];
        if (count == 0) return points;
        var dec = new ArithmeticDecoder(input);
        dec.Init();
        var ic = new IntegerDecompressor(32, 2);
        int lastPoints = 0, lastBytes = 0;
        for (int i = 0; i < count; i++)
        {
            lastPoints = ic.Decompress(dec, lastPoints, 0);
            lastBytes = ic.Decompress(dec, lastBytes, 1);
            points[i] = (uint)lastPoints;
        }
        return points;
    }

    private static CaveFileFormatException MissingTable()
        => new("LAZ: the chunk table is missing (the file was not finished?); variable-size chunks cannot be read without it.");
}
