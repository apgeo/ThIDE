# Therion.MeshSurvey — changes for consumers

## 2026-12 — the roomiest route

### Added
- **`MainlineStrategy.Roomiest`**: the mainline goes to the same end as with `Longest`, but round a squeeze when a
  roomier way is not much longer (a metre narrower than the cave's median passage counts (median radius / radius)²
  times). Not the default. Code that switches over every `MainlineStrategy` value needs a case for it.

## 2026-12 — rings square to the passage

### Behaviour change
- **`SplayMode.Ring`** (the default) shoots its ring square to the passage's own axis, no longer to the mean
  direction of the station's legs, which cut the bends. At a junction and in a chamber it still goes by the legs.
  Stations, legs, LRUD and the other splay modes are the same as before.
- **`SplayOptions.RingSquareToPassage`** (new, true) switches it: false brings back the ring square to the legs.
- Migration: none in code; ring splays end elsewhere on the wall than before, most of all in bends. Set
  `RingSquareToPassage` to false for the earlier splays.

## 2026-12 — tuned on a large real cave

The same model gives another survey than before; no type or member was removed or renamed.

### Behaviour change
- The void of an open mesh no longer spills out of its entrance or holes (it could be several times too large).
- Passages the model shows blocked by a wall are left out when the cave stays connected without them, junctions
  are moved to where they see down their passages, and lines are placed as a whole: fewer blocked and very
  short legs. `PlanReport.BlockedLegs` now also counts legs with an end in rock.
- **`LateralOptions.MinLoopLength`** (new, 20 m): shorter loops are not surveyed. 0 brings back every loop.
- **`VoidOptions.MaxVoxels`** defaults to 30 million (was 150 million); the size estimate no longer comes out
  many times too large for a mesh with holes, so a large cave now gets *smaller* voxels than before.
- `EstimatedBytes` is about four times higher per voxel: it now matches the measured peak.
- Coverage leaves out surfaces buried in rock on both sides.
- `NormalizationReport.Warnings` says so when a model is taller than any known cave, with a likelier unit.
- `MeshSurveyReport.TimingsMs` has `void` and `skeleton` beside `prepare` (their sum).
- Migration: none in code. Set `MaxVoxels` and `MinLoopLength` for the earlier limits.

## 2026-12 — the model alone has a size

### Behaviour change
- `PreviewModel.ModelOnly` adds two unnamed splays from the middle station to the corners of the model's
  bounds. Viewers size a model by its stations: with a single one, CaveView went blank at the first drag.
- Migration: code that expects exactly one station takes the one with a name.

## 2026-12 — built for .NET 10 as well as .NET 8

### Build change
- The library now builds for `net10.0` and `net8.0` (it was `net8.0` only). A consumer on .NET 10
  gets the `net10.0` build; one on .NET 8 or 9 still gets the `net8.0` build. The public API, the
  type names and the behaviour are the same in both.
- Migration: none in code. A consumer that builds the library from source (a `ProjectReference`)
  compiles the `net10.0` build from now on, and its restore also covers the `net8.0` one. A
  consumer that audits packages sees the graph of the `net10.0` build: packages that .NET 10
  already contains are left out of it.

## Unreleased — first version (2026-11)

A survey derived from a 3-D model that carries none. References only Therion.Cave3D and
Therion.CaveGeometry and starts no process, so any application can take it as it is.

### Pipeline
- **`MeshSurveySession.Open(path | RawModel, InputOptions)`** reads (STL, PLY, OBJ, glb, XYZ, LAS, LAZ via
  `ModelReader`) and normalises a model: unit (guessed for files without one, always reported), up
  axis, north rotation, crop, welding, consistent winding, small parts dropped, recentring. Public
  coordinates are *model coordinates* (metres, Z up, north applied); `Model.SourceToModel` /
  `ModelToSource` convert from and to the file's own.
- **`CheckLeg(from, to, LegCheckOptions)`** → `LegCheck`: `Clear`, `Tight`, `OutOfRange`, `Blocked`
  (first hit, crossings, rock thickness), `EndpointInRock`, `EndpointOutside`; exact against the mesh
  (or the scan points). Available right after `Open`.
- **`Inspect()`** → size, holes, loops of a closed mesh, the void's estimated voxels and memory.
- **`Prepare(options, guide)`** → `PreparedCave`: the void (sparse voxels; winding-number flood for
  meshes, flood with hole closing for point clouds; thin pillars closed, narrow connections cut and
  reported), its exact distance transform, loop and cavity count, and the curve skeleton
  (distance-ordered homotopic thinning; spurs pruned; junctions merged; chambers as hub, axis line or
  perimeter loop). Cached while the void and skeleton settings stay the same.
- **`Plan(cave, options, guide)`** → `DerivedSurvey`: stations, legs, splays, branches and a
  `MeshSurveyReport`. Mainline from the start (guide, largest hole, or highest end); laterals, loop
  closures and side stations chosen best value first until `CoverageOptions.Target` or a lateral
  limit stops it (`PlanReport.StopReason`); stations per passage by dynamic programming over the
  axis with the `LegStrategy` (preferred, fewest, uniform, features), hard limits on length,
  deviation and clearance, step-by-step relaxation (reported), every leg checked exactly; LRUD;
  splays (`SplayMode`: LRUD, ring, sphere, adaptive, wall-uniform).
- **`SurveyGuide`**: optional start, points, legs (`Force`), `GuideMode.Complete | OnlyGiven`,
  `GuideBlockedPolicy`, `GuideSnap`, `GuideFrame`; failing legs raise `GuideRejectedException` under
  `Error`. `SurveyGuides.FromCaveModel` makes a guide of every leg of a .lox/.3d survey.
- **Output**: `TherionCentrelineWriter` (provenance header — derived, not measured — `instrument`,
  `fix`, `cs` with `grid-angle 0` or `declination 0`, normal or cartesian data, splays as `-`,
  `dimensions` LRUD, continuations, optional sub-surveys with equates, optional synthetic instrument
  error), `MeshSurveyJson` (settings, guide, report), `PreviewModel` (a `CaveModel` with the walls as
  a scrap, for `LoxWriter`; skeleton and points as PLY).
- **`MeshSurveyOptions`** with defaults, `Validate()`, and `MeshSurveyPresets` (scan-backbone,
  mainline-only, main-and-major-laterals, thorough, synthetic-survey).

### LAS and LAZ point clouds (2026-12)
- `MeshSurveySession.Open(path)` reads LAS and LAZ (via `ModelReader`): noise and withheld points
  dropped, the counts in the read warnings.
- **`InputOptions.PointSpacing`** (default `DefaultPointSpacing`, 2 cm; 0 keeps every point): a point
  cloud keeps one point per cube of that edge, the first in the file. LAS/LAZ are thinned while
  they are read, so a scan of 10^8 points no longer needs tens of GB; the kept and read counts are
  in the read warnings. Validated (`input.pointSpacing`).
- **`InputOptions.KeepNoise`, `KeepWithheld`** (default false): keep the LAS/LAZ points classified as
  noise (7, 18) or flagged withheld. CLI `--keep-noise`, `--keep-withheld`; MCP `mesh_survey_inspect`
  `keepNoise`, `keepWithheld`; dialog check boxes on the Model tab.
- **Units the file states** (a LAS/LAZ coordinate system in metres, feet or US survey feet) are taken
  instead of guessed, exactly (`RawModel.MetresPerUnit`; the US survey foot reports as `Feet` with its
  own scale).
- **The file's coordinate system** (an EPSG code from a LAS/LAZ) is written with the fix when no
  `InputOptions.CoordinateSystem` is given and the model coordinates are the file's (metres, Z up,
  no north rotation): `MeshSurveySession.CoordinateSystemFor(input)`, `SourceCoordinateSystem`.
- `MeshSurveySession.SourceFormat`, `SourceLas` (`LasFileInfo`); `InspectReport.Format`, `Las`,
  `CoordinateSystem`.

### Large models (first real-model trial, 2026-12)
- `ModelLengthUnit.Decimetres`, for models another program rescaled ten times.
- Fixed: planning could fail with "the given key was not present in the dictionary" when two skeleton
  nodes sat at one point (a zero-length edge) while the mainline was chosen.
- Wall samples far from every passage axis no longer make the coverage set-up take hours (nearest
  axis point by k-d tree); links inside chambers search only round their two ends, head for the
  target, and give up (joining straight) after 2 million voxels.

### Pointing at the model (2026-12)
- **`PreviewModel.ModelOnly(session, voidGrid?, name?)`**: the model alone as a `CaveModel` — its mesh as
  a scrap, or for a point cloud the surface of a void — with one station in its middle, for a viewer to
  show and to be clicked on before a survey is derived.
- **`VoidSurface.Build(grid, session, …)`**: the boundary faces of a void as a closed scrap, outward
  facing, in model coordinates; coarsened by blocks of 2, 4, … voxels to stay under `maxTriangles`
  (default 1.5 million).
- **`MeshSurveySession.VoidForPreview(options)`**: the void of the last run, or one built now.
- **`MeshSurveySession.SnapToSurface(point, offset)`**: what `GuideSnap.Surface` does, public — a point
  picked on the wall moved just into the passage. A point cloud's picked point now goes to the nearest
  void voxel (within 2 m) once the void is built; before, it stayed where it was.
- A point cloud's guide point picked on the wall is no longer a seed of the flood that finds the void
  while it may lie on the rock side: it is moved into the last void first, or left out. When none of the
  points given finds a void, the void is searched for from points enclosed by the scan, as with no
  points (with a warning). The preparation is reused for the same guide as given.
