#!/usr/bin/env python3
"""Writes the LAS/LAZ test fixtures next to this script, from invented points only.

Every fixture is a synthetic passage (a wobbly tube sampled in scan order) with invented
attributes: returns, intensities, classes (noise 7 and 18 included), withheld flags, scanner
channels, GPS times with jumps, RGB and NIR. Each LAZ is the exact same point records as its LAS
twin, compressed with lazrs (the Rust LASzip port), and is checked to decompress back to them.

Needs laspy, lazrs, laszip: python3 -m venv v && v/bin/pip install 'laspy[lazrs,laszip]' numpy
Run:                    v/bin/python make_fixtures.py
The output is deterministic for a given laspy/lazrs; the tests compare the C# decoder with the
LAS twins, not with stored bytes, so regenerating with other versions is fine.
"""

import io
import os
import struct
import sys

import laspy
import lazrs
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
LASZIP_USER_ID = b"laszip encoded"
LASZIP_RECORD_ID = 22204

# An invented local frame: no real place, no real projection.
OFFSET = (5000.0, 7000.0, 400.0)


def wkt_metres():
    # A made-up projected CRS; the EPSG authority code is what the reader looks for.
    return (
        'PROJCS["Invented grid",GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563]],'
        'PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]],PROJECTION["Transverse_Mercator"],'
        'PARAMETER["central_meridian",21],PARAMETER["scale_factor",0.9996],PARAMETER["false_easting",500000],'
        'PARAMETER["false_northing",0],UNIT["metre",1,AUTHORITY["EPSG","9001"]],AUTHORITY["EPSG","32634"]]'
    )


def tube(n, seed, length=20.0, radius=1.5):
    rng = np.random.default_rng(seed)
    t = np.sort(rng.uniform(0.0, length, n))
    th = rng.uniform(0.0, 2 * np.pi, n)
    r = radius + 0.2 * np.sin(t) + rng.normal(0.0, 0.01, n)
    x = OFFSET[0] + t
    y = OFFSET[1] + r * np.cos(th)
    z = OFFSET[2] + r * np.sin(th) + 0.1 * np.sin(0.7 * t)
    return rng, x, y, z


def fill_attributes(las, rng, n, fmt, legacy):
    las.intensity = rng.integers(0, 65535, n, dtype=np.uint16)
    # Runs of returns: mostly singles, some multi-return pulses.
    max_returns = 5 if not legacy else 3
    nr = np.where(rng.random(n) < 0.8, 1, rng.integers(1, max_returns + 1, n))
    rn = np.minimum(rng.integers(1, max_returns + 1, n), nr)
    las.number_of_returns = nr
    las.return_number = rn
    las.scan_direction_flag = (rng.random(n) < 0.1).astype(np.uint8)
    las.edge_of_flight_line = (rng.random(n) < 0.02).astype(np.uint8)
    classes = [1, 2, 3, 4, 5, 6, 7] if legacy else [1, 2, 3, 4, 5, 6, 7, 18]
    probs = [0.5, 0.2, 0.05, 0.05, 0.05, 0.05, 0.1] if legacy else [0.45, 0.2, 0.05, 0.05, 0.05, 0.05, 0.1, 0.05]
    cls = rng.choice(classes, n, p=probs)
    # Runs of the same class, as scans have.
    runs = rng.random(n) < 0.7
    for i in range(1, n):
        if runs[i]:
            cls[i] = cls[i - 1]
    las.classification = cls
    las.withheld = (rng.random(n) < 0.03).astype(np.uint8)
    las.synthetic = (rng.random(n) < 0.02).astype(np.uint8)
    las.key_point = (rng.random(n) < 0.02).astype(np.uint8)
    las.user_data = rng.integers(0, 256, n, dtype=np.uint8)
    if legacy:
        las.scan_angle_rank = rng.integers(-90, 91, n, dtype=np.int8)
    else:
        las.scan_angle = rng.integers(-15000, 15000, n, dtype=np.int16)
        las.overlap = (rng.random(n) < 0.02).astype(np.uint8)
        # Scanner channels in runs, so the decoder switches contexts back and forth.
        ch = np.zeros(n, dtype=np.uint8)
        c = 0
        for i in range(n):
            if rng.random() < 0.01:
                c = int(rng.integers(0, 4))
            ch[i] = c
        las.scanner_channel = ch
    psid = np.zeros(n, dtype=np.uint16)
    p = 17
    for i in range(n):
        if rng.random() < 0.02:
            p = int(rng.integers(0, 65535))
        psid[i] = p
    las.point_source_id = psid
    if "gps_time" in las.point_format.dimension_names:
        steps = rng.choice([0.0, 1e-5, 2e-5, 3e-5, 0.5, -3.0], n, p=[0.1, 0.6, 0.15, 0.1, 0.03, 0.02])
        las.gps_time = 1.0e8 + np.cumsum(steps)
    if "red" in las.point_format.dimension_names:
        base = (127 + 100 * np.sin(np.linspace(0, 12, n))).astype(np.int64)
        grey = rng.random(n) < 0.3
        r = np.clip(base + rng.integers(-20, 20, n), 0, 255)
        g = np.where(grey, r, np.clip(base + rng.integers(-30, 30, n), 0, 255))
        b = np.where(grey, r, np.clip(base + rng.integers(-40, 40, n), 0, 255))
        las.red = (r * 257).astype(np.uint16)
        las.green = (g * 257).astype(np.uint16)
        las.blue = (b * 257).astype(np.uint16)
    if "nir" in las.point_format.dimension_names:
        las.nir = rng.integers(0, 65535, n, dtype=np.uint16)
    if "wavepacket_index" in las.point_format.dimension_names:
        # Links to waveform packets that are not in the file: the same packet again, the next one, a
        # short jump, and a jump beyond 32 bits, so the decoder meets every way to code an offset.
        offset, size = 60, 256
        index, offsets, sizes = np.zeros(n, np.uint8), np.zeros(n, np.uint64), np.zeros(n, np.uint32)
        for i in range(n):
            kind = rng.choice(4, p=[0.2, 0.5, 0.2, 0.1])
            if kind == 1:
                offset += size
            elif kind == 2:
                offset += int(rng.integers(-50, 5000))
            elif kind == 3:
                offset = int(rng.integers(0, 2**40))
            offset = max(offset, 60)
            if rng.random() < 0.2:
                size = int(rng.integers(1, 2000))
            index[i], offsets[i], sizes[i] = rng.integers(0, 4), offset, size
        las.wavepacket_index = index
        las.wavepacket_offset = offsets
        las.wavepacket_size = sizes
        las.return_point_wave_location = rng.uniform(0, 5000, n).astype(np.float32)
        las.x_t = rng.normal(0, 1e-4, n).astype(np.float32)
        las.y_t = rng.normal(0, 1e-4, n).astype(np.float32)
        las.z_t = rng.normal(-1.5e-4, 1e-6, n).astype(np.float32)


def make_las(fmt, version, n, seed, extra_bytes=0, wkt=None):
    header = laspy.LasHeader(point_format=fmt, version=version)
    header.scales = np.array([0.001, 0.001, 0.001])
    header.offsets = np.array(OFFSET)
    if extra_bytes:
        header.add_extra_dim(laspy.ExtraBytesParams(name="tag", type=f"{extra_bytes}u1"))
    if wkt is not None:
        header.vlrs.append(laspy.vlrs.known.WktCoordinateSystemVlr(wkt))
        header.global_encoding.wkt = True
    las = laspy.LasData(header)
    rng, x, y, z = tube(n, seed)
    las.x = x
    las.y = y
    las.z = z
    fill_attributes(las, rng, n, fmt, legacy=fmt < 6)
    if extra_bytes:
        las.tag = rng.integers(0, 256, (n, extra_bytes), dtype=np.uint8)
    buf = io.BytesIO()
    las.write(buf, do_compress=False)
    return buf.getvalue()


def to_laz(las_bytes, chunk_size=None, variable_chunks=None):
    """The LAS bytes as LAZ: same header and VLRs plus the LASzip VLR, the point records
    compressed by lazrs with the given fixed chunk size or the given variable chunk lengths."""
    header_size, offset, num_vlrs = struct.unpack_from("<HII", las_bytes, 94)
    fmt = las_bytes[104]
    rec_len, legacy_count = struct.unpack_from("<HI", las_bytes, 105)
    minor = las_bytes[25]
    count = legacy_count
    if minor >= 4:
        count = struct.unpack_from("<Q", las_bytes, 247)[0]
    base = {0: 20, 1: 28, 2: 26, 3: 34, 4: 57, 5: 63, 6: 30, 7: 36, 8: 38}[fmt]
    points = las_bytes[offset:offset + count * rec_len]
    evlrs = las_bytes[offset + count * rec_len:]

    vlr = lazrs.LazVlr.new_for_compression(fmt, rec_len - base, variable_chunks is not None)
    rec = bytearray(vlr.record_data())
    if chunk_size is not None:
        struct.pack_into("<I", rec, 12, chunk_size)
    vlr = lazrs.LazVlr(bytes(rec))
    vlr_header = struct.pack("<H16sHH32s", 0, LASZIP_USER_ID, LASZIP_RECORD_ID, len(rec), b"by make_fixtures.py")

    head = bytearray(las_bytes[:header_size])
    head[104] = fmt | 0x80
    struct.pack_into("<I", head, 96, offset + len(vlr_header) + len(rec))
    struct.pack_into("<I", head, 100, num_vlrs + 1)
    out = io.BytesIO()
    out.write(head)
    out.write(las_bytes[header_size:offset])
    out.write(vlr_header)
    out.write(rec)
    comp = lazrs.LasZipCompressor(out, vlr)
    if variable_chunks is not None:
        chunks, start = [], 0
        for length in variable_chunks:
            chunks.append(points[start * rec_len:(start + length) * rec_len])
            start += length
        assert start == count
        comp.compress_chunks(chunks)
    else:
        comp.compress_many(points)
    comp.done()
    data = bytearray(out.getvalue())
    if evlrs:
        struct.pack_into("<Q", data, 235, len(data))
        data += evlrs
    # The LAZ must decompress, with lazrs, to exactly the LAS twin's records.
    back = laspy.read(io.BytesIO(bytes(data)))
    assert back.header.point_count == count
    assert bytes(back.points.array.tobytes()) == bytes(points), "lazrs round trip differs"
    return bytes(data)


def laszip_laz(las_bytes):
    """The LAS bytes as LAZ written by LASzip itself (which labels WAVEPACKET13 version 1)."""
    buf = io.BytesIO()
    laspy.read(io.BytesIO(las_bytes)).write(buf, do_compress=True, laz_backend=laspy.LazBackend.Laszip)
    return buf.getvalue()


def write(name, data):
    with open(os.path.join(HERE, name), "wb") as f:
        f.write(data)
    print(f"{name:28} {len(data):8,d} bytes")


def passage(n_rings=110, per_ring=60, length=11.0, radius=1.4):
    """A closed capsule passage sampled ring by ring, as a scanner walking through it would."""
    pts = []
    rng = np.random.default_rng(42)
    for i in range(n_rings + 1):
        t = length * i / n_rings
        for j in range(per_ring):
            th = 2 * np.pi * (j + 0.5 * (i % 2)) / per_ring
            pts.append((t, radius * np.cos(th), radius * np.sin(th)))
    # Hemispherical caps.
    for end, sign in ((0.0, -1.0), (length, 1.0)):
        for k in range(1, 12):
            phi = (np.pi / 2) * k / 12
            ring_r = radius * np.cos(phi)
            m = max(6, int(per_ring * np.cos(phi)))
            for j in range(m):
                th = 2 * np.pi * j / m
                pts.append((end + sign * radius * np.sin(phi), ring_r * np.cos(th), ring_r * np.sin(th)))
        pts.append((end + sign * radius, 0.0, 0.0))
    p = np.array(pts) + rng.normal(0.0, 0.003, (len(pts), 3))
    header = laspy.LasHeader(point_format=6, version="1.4")
    header.scales = np.array([0.001, 0.001, 0.001])
    header.offsets = np.array(OFFSET)
    las = laspy.LasData(header)
    las.x = p[:, 0] + OFFSET[0]
    las.y = p[:, 1] + OFFSET[1]
    las.z = p[:, 2] + OFFSET[2]
    las.classification = np.full(len(p), 1, dtype=np.uint8)
    las.return_number = np.ones(len(p), dtype=np.uint8)
    las.number_of_returns = np.ones(len(p), dtype=np.uint8)
    las.gps_time = np.arange(len(p)) * 1e-5
    buf = io.BytesIO()
    las.write(buf, do_compress=False)
    return buf.getvalue()


def main():
    pairs = [
        ("las12-f0", 0, "1.2", 0, None, dict(chunk_size=150)),
        ("las12-f1", 1, "1.2", 3, None, dict(chunk_size=150)),
        ("las12-f2", 2, "1.2", 0, None, dict()),
        ("las13-f3", 3, "1.3", 0, None, dict(chunk_size=150)),
        ("las14-f6", 6, "1.4", 0, wkt_metres(), dict(chunk_size=150)),
        ("las14-f7", 7, "1.4", 2, None, dict(chunk_size=150)),
        ("las14-f8", 8, "1.4", 0, None, dict(chunk_size=150)),
    ]
    n = 400
    for i, (name, fmt, version, extra, wkt, laz_args) in enumerate(pairs):
        las = make_las(fmt, version, n, seed=100 + i, extra_bytes=extra, wkt=wkt)
        write(name + ".las", las)
        write(name + ".laz", to_laz(las, **laz_args))
    # Variable-size chunks, point-wise (format 3) and layered (format 7).
    write("las13-f3-varchunks.laz", to_laz(make_las(3, "1.3", n, seed=103), variable_chunks=[50, 170, 1, 179]))
    write("las14-f7-varchunks.laz", to_laz(make_las(7, "1.4", n, seed=105, extra_bytes=2), variable_chunks=[120, 30, 250]))
    write("passage.laz", to_laz(passage()))
    # Waveform links (formats 4 and 5), compressed by lazrs and by LASzip.
    for name, fmt, extra, seed in (("las13-f4", 4, 0, 120), ("las13-f5", 5, 2, 121)):
        las = make_las(fmt, "1.3", n, seed=seed, extra_bytes=extra)
        write(name + ".las", las)
        write(name + ".laz", to_laz(las, chunk_size=150))
        write(name + "-laszip.laz", laszip_laz(las))


if __name__ == "__main__":
    sys.exit(main())
