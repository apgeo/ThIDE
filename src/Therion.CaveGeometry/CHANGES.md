# Therion.CaveGeometry — changes for consumers

## 2026-12-27 — LAZ point formats 4 and 5

- `LasReader` reads LAZ files in point formats 4 and 5 (points linked to lidar waveforms, item
  WAVEPACKET13), which it refused before. The points, colours and flags are read; the waveform links
  are decoded and dropped, with the warning "waveform packets are not read", as for uncompressed LAS.
  Every LAS point format (0–10) now reads both as LAS and as LAZ.
- Still refused: LAZ files from LASzip 1 (2011–2012, version 1 items). The message now says to
  compress them again with a current LASzip.
- Migration: none.

## 2026-12 — built for .NET 10 as well as .NET 8

### Build change
- The library now builds for `net10.0` and `net8.0` (it was `net8.0` only). A consumer on .NET 10
  gets the `net10.0` build; one on .NET 8 or 9 still gets the `net8.0` build. The public API, the
  type names and the behaviour are the same in both.
- Migration: none in code. A consumer that builds the library from source (a `ProjectReference`)
  compiles the `net10.0` build from now on, and its restore also covers the `net8.0` one. A
  consumer that audits packages sees the graph of the `net10.0` build: packages that .NET 10
  already contains are left out of it.

## 2026-12-06 — LAS and LAZ point clouds

Additive only.
- **`LasReader`**: ASPRS LAS 1.0–1.4, point formats 0–10, and LAZ (LASzip-compressed LAS), into a
  `CavePointCloud`. Streams the file (a multi-GB scan is never held whole); scale and offset
  applied; points classified as noise (7, 18) and withheld points dropped unless
  `ModelReadOptions.KeepNoise` / `KeepWithheld`; colours (formats 2, 3, 5, 7, 8, 10) to 8 bits (16-bit
  values shifted, 8-bit values stored in the 16-bit fields kept); up is +Z. Waveform packets are not
  read.
- **LAZ** (`Readers/Laz/`, **Apache-2.0**, a translation of laz-rs/LASzip's decompressor): point-wise
  compressor version 2 (POINT10, GPSTIME11, RGB12, BYTE) and layered versions 3 and 4 (POINT14,
  RGB14, RGBNIR14, BYTE14; WAVEPACKET14 skipped); fixed and variable-size chunks, the chunk table
  (read to find the chunks for parallel decoding; required for variable point-wise chunks). Bit-exact with LASzip; layers the reader does
  not use (intensity, scan angle, user data, point source, GPS time, NIR, extra bytes) are skipped.
- **CRS**: an OGC WKT (1 or 2, compound systems by their horizontal part) or GeoTIFF GeoKeyDirectory
  VLR/EVLR gives the EPSG code and the length unit (metre, foot, US survey foot).
- **`ModelFile`**: `MetresPerUnit` (the unit the file states, LAS/LAZ), `CoordinateSystem`
  ("EPSG:32634", when declared and projected), `Las` (**`LasFileInfo`**: version, point format,
  record length, compression, header count, scale, offset, header bounds, CRS, unit, and the counts
  read, dropped as noise, withheld, thinned and kept). `UnitsKnown` is true for a LAS/LAZ whose CRS
  states the unit. `ModelFileFormat.Las`, `ModelFileFormat.Laz`.
- **`ModelReadOptions`** and `ModelReader.Read(path, options)`, `Read(stream, format, options)`:
  `PointSpacing` (metres; keep the first point of each cube of that edge — LAS/LAZ while reading,
  other point clouds after), `MetresPerUnit` (the unit for that spacing when the file states none),
  `KeepNoise`, `KeepWithheld`, `ReadColors`, `DecodeThreads` (LAZ: chunks decompressed at once, 0 = one
  per processor, 1 = in order). `ModelReader.KnownFormats`.
- **Parallel LAZ**: a LAZ whose chunk table lists its chunks (fixed or variable size, point-wise or
  layered) is decompressed several chunks at once, and thinned at once (each cell owned by one shard,
  walked in file order), so the points are exactly what reading in order gives. Measured on an
  invented 20 M-point layered file: 0.86 → 4.5 M points/s unthinned, 0.67 → 3.8 M points/s at 2 cm.
  A file without a usable chunk table is read in order as before.
- **`ModelReader.TryDetectFormat`**: the `LASF` signature (LAZ when the point format byte has bit 7
  or 6 set); `.las`/`.laz` as the extension fallback.
- Truncated or malformed LAS/LAZ (a count the file cannot hold, a missing chunk table for variable
  chunks, a compressed format without the LASzip VLR) throws `CaveFileFormatException`.

## 2026-12-04 — the dates of one model on the legs of another; priority within the count

### Additive API
- **`SurveyLegDates`**: the dated legs of one model of a cave (a `.3d`), to look up by the positions
  of a leg's two stations, to the centimetre either way, in either direction; splays, surface legs
  and duplicates left out, a leg surveyed twice at its earliest date. `DateOf(from, to)`,
  `DatesOf(from, to)`, `Count`, and `SurveyLegDates.CopyDates(shots, dated, out matched)`: the legs
  with the dates of the dated model on those that have none. The reveal by date
  (`RevealOptions.Dates`) matches its legs by it, as it did before.
- **`TourOptions.Priority`**: branch ids, the most wanted first. When more side systems are long
  enough than `MaxCount` takes, those named are chosen first, in the list's order; the places left
  go by rank.

## 2026-11-27 — model readers

Additive only. Readers for 3-D model files, in `Therion.CaveGeometry` (`Readers/`). Coordinates come
back exactly as stored: no axis swap, no unit scaling, no recentring.

- **`ModelReader`**: `Read(path)`, `Read(stream, format)`, `TryDetectFormat(path, out format)`
  (content first: binary STL by exact size, "solid" + "facet", a `ply` line, the `glTF` magic, OBJ
  vertex lines; extension as the fallback).
- **`ModelFile`**: `Format`, `Mesh` or `Points` (exactly one), `IsPointCloud`, `UpAxisHint`
  (`ModelUpAxis.Y` for glb, `Z` otherwise), `UnitsKnown` (glb only: metres), `Warnings`.
  `ModelFileFormat` (`Stl, Ply, Obj, Glb, Xyz`), `ModelUpAxis` (`Z, Y`).
- **`CavePointCloud`**: `Points`, optional `Normals` and `Colors`, `Bounds`, `IsEmpty`, `Empty`.
- **`StlReader`**, **`PlyReader`**, **`ObjReader`**, **`GlbReader`**, **`XyzReader`**: each has
  `Read(Stream)`. STL welds equal vertices; PLY reads colours, `s/t` and the `reveal` property
  the PLY writer emits; glb applies node transforms.
- Malformed input (truncated data, a count the data cannot hold, an index out of range, a bad
  magic, a required glTF extension such as Draco, meshopt or quantization) throws
  `Therion.Cave3D.Parsing.CaveFileFormatException`.

## 2026-11-27 — the walls in parts

- **`WallParts.Split(geometry)`**: the walls as `WallPart`s (`Index`, `Mesh`, `Bounds`, `Branches`,
  `TriangleCount`), tubes by branch of the reduced graph (grown to `PartLength`, 400 m of passage),
  scrap walls by a `GridSize` (100 m) grid; positions, colours, texture coordinates and reveal
  values kept. `IsLarge(geometry)`, `Subset(mesh, triangles)`.
- **`GeometryResult.TriangleLegs`**: the leg of every triangle of synthesized tubes (empty for scrap
  walls). The tubes are built with it always; their mesh is unchanged.

## 2026-11-26 (later) — tours: the main passage, what hangs on it, and which of it to visit

### Additive API
- **`TourPlanner.Plan(graph, model, options?, leads?)`** gives a **`TourPlan`**: a tour of a cave as
  far as the passage network alone decides it. No camera and no time; pure and deterministic (ties
  go to the lower station index, and the legs' order in the file does not matter).
- **The trunk** (`TourOptions.Trunk`, `TourTrunkKind`): `Longest` (the longest passage, begun at
  the end nearer the start), `Farthest` (from the start to the station farthest along the
  passages), `Deepest` (to the lowest station), `Through` (to another entrance, or to
  `TourOptions.End`), `Via` (through `TourOptions.Via`, to `End`). `Auto` is `Farthest` when there
  is a start (`TourOptions.Start`, or the first station flagged as an entrance), else `Longest`.
  The trunk is a simple path in the start's part of the cave: `TourPlan.TrunkStations`,
  `TrunkLength`, `TrunkLeads`, `Component`; the other parts are counted
  (`OtherComponents`, `OtherComponentsLength`).
- **Side systems** (`TourPlan.Branches`, each a **`TourBranch`**): the trunk's legs taken out, every
  connected remainder is one. `Kind` is `Branch` (it hangs on the trunk at one station;
  `Stations` is the way from `Junction` to its farthest station) or `Bypass` (at two or more;
  `Stations` runs from the first to the last, `Rejoins`). A leg between two trunk stations that is
  not the trunk's own is a bypass of one leg. Each has `Id` ("B1" … in tour order: along the
  trunk, at one junction the shorter first; the ids do not depend on the choice), `JunctionAt`,
  `Length` (all its legs), `RouteLength`, `Reach`, `DepthChange`, `MeanWidth` (left + right of the
  legs' shots, weighted by length; null without them), `Leads`, `Surveys`, `Rank` (by reach, then
  length) and `Choice`.
- **The choice** (`TourChoice`: `ByRank`, `Included`, `Lead`, `Short`, `OverCount`, `Excluded`;
  `TourBranch.Chosen`): `TourOptions.MinLength` (null: the greater of `DefaultMinLength` 50 m and
  `MinLengthTrunkShare` 2 % of the trunk), `MaxCount` (12), `WithLeads` (a side system with a
  lead is chosen whatever its length), `Include` and `Exclude` (branch ids, station names, survey
  names; a choice by hand wins over every rule, and `TourPlan.Unmatched` lists the entries that
  named nothing), `Depth` (2 also lists what hangs on the chosen branches' own ways, "B3.1", with
  `Parent` and `Depth`).
- **Leads** are the stations given by index, or the stations the model flags as continuations.
- An option that cannot be met is an `ArgumentException` whose parameter name is the option's
  (`tour.start`, `tour.via[1]`, `tour.end`, `tour.trunk`): a station that is not in the model, in
  more than one survey (`name@survey` tells them apart) or on no leg; no second entrance; stations
  in parts that are not joined; a way that would pass a station twice.

## 2026-11-26 — shortest paths as stations

### Additive API
- **`CenterlineGraph.ShortestPath(from, to)`**: the station indices of the shortest way along the
  legs (in metres) between two stations, both ends included; `[from]` for the same station, empty
  when no leg joins them. Deterministic.

## 2026-11-25 — reveal values on the vertices of a mesh

### Additive API
- **`RevealField`** works out a number for every leg of a cave, at its two ends, which an
  animated threshold is compared with to show the cave part by part (`RevealLeg`, in the order
  and with the legs of `TubeMesher.Legs`: no splays, surface legs or duplicates). Three sources
  (`RevealSource`, `RevealOptions`):
  - `Date`: the day the leg was surveyed (`CaveShot.DateFrom`), as a decimal year
    (`RevealField.DecimalYear`), the same at both ends. A model without dates can take them from
    a second model of the same cave (`RevealOptions.Dates`: a `.lox` has the walls, the `.3d`
    the dates): legs are matched by where their two stations are, to the centimetre, in the
    files' own coordinates. A leg without a date has the earliest one (`LegsWithoutDate` counts
    them); a model without a single date has no field (`Build` returns null).
  - `Order`: leg *i* runs from *i* to *i* + 1, from its end that is already there to its new one.
  - `Distance`: metres along the passages from the entrances, or from `FromStation`; a part of
    the cave that is joined to nothing starts at its own entrances, or at the first station of
    its first leg (`Starts` names them all). A station the model has not, or one on no leg, is an
    `ArgumentException`.
- **`GeometryOptions.Reveal`** makes the geometry stage build the field
  (`GeometryResult.Reveal`) and give the wall mesh its values (**`CaveMesh.Reveal`**,
  `HasReveal`; `Combine` keeps them only when every part has them):
  - tubes: every vertex has the value of the end of the leg its ring stands at
    (`RevealField.OnTubes`);
  - surveyed walls (scraps): every vertex has the value of the nearest place on the centreline,
    looked for at every metre of every leg (`RevealField.OnWalls`).
- **`PlyWriter`** writes the values as the float vertex property `reveal`
  (`PlyWriter.RevealProperty`), after the colours and the texture coordinates; Blender's PLY
  importer (4.2, 4.5, 5.0) keeps it as a mesh attribute of that name. **`GlbWriter`** writes them
  as the float `SCALAR` attribute `_REVEAL` (`GlbWriter.RevealAttribute`), between the positions
  and the indices in the buffer. STL and OBJ leave them out.

### Behaviour to know
- **With values, a tube mesh can have more vertices than without.** Where two legs that share a
  ring of vertices at a station have different values there (a leg of 1987 meets one of 2003; a
  junction in a reveal by order), the ring is written once for each, so that no triangle lies
  across two dates and neither leg shows before its time. The triangles, and where every corner
  of them is, are the same. A reveal by distance never needs it. Without
  `GeometryOptions.Reveal` the mesh is, byte for byte, what it was.

## 2026-11-20 — recentring moves surfaces too

### Behaviour change
- **`GeometryResult.RecenteredModel.Surfaces` and `.SurfaceBitmaps` are in the local frame**, like
  stations, shots and scraps: the recentre offset is subtracted from each grid's calibration
  origin and heights, and from each bitmap's calibration origin (so an image still lands on its
  grid). They used to be passed through in world coordinates. Surfaces still do not count toward
  `OriginalBounds`/`LocalBounds` or the offset: a terrain tile is usually much larger than the cave.
  Migration: code that meshed `RecenteredModel.Surfaces` with `TerrainMesher.Build(grid, offset)`
  passes `CaveVector3.Zero` as the offset now; code that meshes the source model's surfaces with
  `geometry.Offset` (as `CaveConversionPipeline` does) changes nothing.
- `RecenteredModel` keeps the source model's `UnknownChunkTypes`.

## 2026-11-18 — terrain mesher and texture coordinates

### Additive API
- `TerrainMesher.Build(grid, offset, image?, maxVertices?)` meshes a `CaveSurfaceGrid` into a
  `TerrainMesh` (`Mesh`, `Stride`) in the model's local frame (world − offset; the geometry stage
  leaves surfaces in world coordinates), two up-facing triangles per grid cell whatever way the
  calibration runs. Points with a non-finite height are left out of the triangles. A grid of more
  than `DefaultMaxVertices` (512 × 512) points is thinned with the smallest stride that fits
  (`StrideFor`), always keeping the last row and column. Returns null for a grid it cannot mesh.
- With a `SurfaceImage`, every vertex gets the texture coordinate of its world X/Y: the image
  calibration inverted, pixel origin at the image's bottom-left corner, as Therion and Loch use it.
  `SurfaceImage.TryRead(bitmap)` reads a PNG's or JPEG's size and extension from its header.
- `CaveMesh.TextureCoordinates` (`CaveUv`, optional) and `HasTextureCoordinates`; `Combine` keeps
  them only when every part has them. `PlyWriter` writes them as float `s`/`t` vertex
  properties, which Blender's PLY importer (4.2, 4.5, 5.0) turns into a UV map; it ignores `u`/`v`.
  The other writers leave them out.

## 2026-11-18 — `GlbWriter` writes Y up

### Behaviour change
- **`GlbWriter` writes glTF's own axes, Y up**: a mesh vertex (x, y, z), Z up, is written as
  (x, z, −y). Its files used to keep the mesh's Z up, so every glTF reader (Blender, three.js,
  Cesium, model viewers) showed the cave lying on its side. The rotation keeps triangle winding,
  so faces still point the same way.

  Migration: a reader that turned ThIDE's GLB files upright itself must stop doing so; code
  that read the positions back as (x, y, z) reads (x, −z, y) now.

## 2026-11-17 — split out of Therion.Blender

This assembly was part of `Therion.Blender` until 2026-11-17. Its history before then, and the
migration note for the split (old → new namespaces, project references), are in
[../Therion.Blender/CHANGES.md](../Therion.Blender/CHANGES.md).
