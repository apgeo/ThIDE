# Therion.Workspace — changes for consumers

What a consumer of this library can notice, newest first. Each entry says what changed, what you see,
and what to do. Entries also cover behaviour that reaches you through `Therion.Syntax` and
`Therion.Semantics`, which this library is built on.

## 2026-12 — paths that differ only by case

### Behaviour change
- `SurveyScopeResolver`/`FileScopes`, `SymbolReferences` and `WorkspaceSymbolNavigationService` compare
  paths with the comparer of the model (`PerFile.Comparer`), and `WorkspaceReachability` as the file system
  does (`FilePaths.Comparer`). On Linux `a.th` and `A.th` are now two files; before, one took the other's
  survey scope. Windows and macOS see no change.
- Migration: none for a model from `TherionWorkspace`. A model you build with the overload of
  `WorkspaceSemanticModel.Build` that takes no comparer still ignores case.

## 2026-12 — parsed files kept between sessions

### Removed API
- `IParseCache`, `InMemoryParseCache`, `TieredParseCache`, `IDiskParseCache`, `JsonDiskParseCache`,
  `MessagePackDiskParseCache`, `NullDiskParseCache`, `ParseCacheKey`, `DiskCacheFormat`,
  `WorkspaceOptions.DisableDiskCache`, `.DiskCacheFormat` and `.FromEnvironment`, and the variables
  `THIDE_DISK_CACHE`, `THIDE_NO_CACHE` and `THIDE_DISK_CACHE_FORMAT`. They kept a file's text and parsed
  it again, which gained nothing. Migration: remove the arguments; for a cache use `ParsedTreeCache`.
- `TherionWorkspace(cache, options, diskCache)` is `TherionWorkspace(options, trees)`. Migration: drop
  the first argument if you passed it by position.
- The library no longer references the `MessagePack` package. Migration: remove any advisory
  suppression you carry only because of it.

### Additive API
- `ParsedTreeCache`: a folder of parsed files, found by content. Pass one to `TherionWorkspace` to
  open a project again without parsing the unchanged files. **Without one nothing is written.**

### Behaviour changes
- Parsing allocates about half as much, so the first load is faster too. Migration: none.
- Messages that list the allowed values list them alphabetically; before, the order changed from run to
  run. Migration: none.

## 2026-12 — local history of sketches edited elsewhere

### Additions
- `LocalHistoryRecorder.ChangedOutside` records a file another program wrote; `FileChangeCause.Outside`.
  Migration: none, unless you switch over every `FileChangeCause`.

## 2026-12 — Therion 6.4.2

### Additive API
- `ShotAttributeCommand` (`Therion.Syntax`): the new centreline command `shotattr <name> <value>` /
  `shotattr not <name>`. Migration: none; a `switch` over command types can add it.

### Behaviour changes
- `shotattr` was read as a data row, with a warning (`TH_SEM_005`); it is a command now, checked for a
  missing or extra argument (`TH0063`, `TH0064`) and a wrong name (`TH0050`). Migration: none.
- The single `.th` export (`SurveyFlattener`) carries shot attributes over. Therion before 6.4.2 does not
  know the command, but neither does it know it in the source. Migration: none.
- In station-interleaved data, a shot takes its flags from its first station's row, as Therion does, not
  from its readings row (`SemanticModel`) or the next station's (`SurveyFlattener`, also for `extend`,
  `declination`, `infer`, `walls`, `vthreshold` and `sd`). Migration: none; only files that write such a
  command between a station row and the shot's end change.
- `TherionSyntaxVersion.Default` is 6.4.2, and the page index follows the 6.4.2 book. Migration: none,
  unless you compare with the literal version.

## 2026-12 — totals of a survey snapshot

### Additive API
- `SurveyTotals.Of(SurveySnapshot)` (`Therion.Workspace.History`): length, surveys, shots, splays,
  stations and entrances of one version of the data. Migration: none.

### Behaviour changes
- The survey diff (`SurveySnapshot`) leaves shots flagged `artificial` out of the lengths, as Therion
  6.4.1 and `ProjectStatistics` already do; before, the two disagreed. Migration: none; only projects
  using the flag change.

## 2026-12 — local history

### Additions
- `Therion.Workspace.LocalHistory`: a store of file versions outside the project (`LocalHistoryArchive`,
  `LocalHistoryStore`), the rules for what is kept, and `LocalHistoryRecorder`, which fills it.
  **Nothing is recorded unless you create a recorder.**
- `Therion.Workspace.Editing.FileChanges`: `Observe` tells a listener about every write made through
  `SourceFileIo` (and the server map files); `Track` announces a write or delete made by other means;
  `Because` gives the cause. Without an observer nothing happens, and an observer cannot fail a write.
- `SourceFileIo.CreateBytes`: as `Create`, for exact bytes.

### Behaviour changes
- None. `SourceFileIo.WriteOver` and `Create` write as before.

## 2026-12 — faster loading and re-checking

No public type or member was removed or retyped. What you can notice:

### Behaviour changes
- `LoadAsync` parses each level of the include graph in parallel, on up to `Environment.ProcessorCount`
  threads. A parse cache you pass in (`IParseCache` / `IDiskParseCache`) is now called from several
  threads at once. Migration: make your cache thread-safe (the bundled ones are).
- If one file of a level throws while loading, none of that level's files is published (before, the
  files parsed before it were). The level's folders are already watched.
- `WorkspaceChanged` is no longer raised for a write that leaves the decoded text unchanged (a touch,
  a permission change, the same content saved again), and re-reading such a file keeps the model as
  it is. Migration: if you relied on an event or a new model after re-reading an unchanged file,
  compare `Version` or the text yourself.
- `ReloadFileFromDisk` no longer reads through the parse cache; it keeps an unsaved buffer's parse
  when the disk text equals it, and returns quietly on `IOException` / `UnauthorizedAccessException`
  (it used to throw and always replace the buffer).
- `BuildSemanticModel` lists each folder's `.xvi` files once and reuses parsed `.xvi` files between
  builds (checked by length and write time); a folder that cannot be listed is skipped instead of
  throwing. Writing or deleting an `.xvi` beside a loaded `.th2` is now a workspace change (moves
  `Version`, raises `WorkspaceChanged`).
- Saving a file whose unsaved buffer was overlaid re-walks the include graph, so `input` / `source`
  lines added or removed in that buffer load or unload files.
- From `Therion.Semantics`: `SemanticModel.Equates` is now a frozen (read-only) copy of the graph
  passed to the constructor, so a model can be read from several threads. `Union` / `Add` on it
  throw; build a new `EquateGraph` (or edit the one you passed in) and a new model instead.
  `EquateGraph.Find` and `Groups()` on a frozen graph no longer change it.

## 2026-12 — built for .NET 10 as well as .NET 8

### Build change
- The library now builds for `net10.0` and `net8.0` (it was `net8.0` only). A consumer on .NET 10
  gets the `net10.0` build; one on .NET 8 or 9 still gets the `net8.0` build. The public API, the
  type names and the behaviour are the same in both.
- Migration: none in code. A consumer that builds the library from source (a `ProjectReference`)
  compiles the `net10.0` build from now on, and its restore also covers the `net8.0` one. A
  consumer that audits packages sees the graph of the `net10.0` build: packages that .NET 10
  already contains are left out of it.

## 2026-12 — Therion 6.4.1

### Additions
- `TherionSyntaxVersion.Default` is 6.4.1 (`thbook@6.4.1`). Parse caches keyed on the version are
  rebuilt once.
- The shot flag `artificial` (Therion 6.4.1: a man-made passage) is known: `flags [not] artificial`
  no longer raises `TH0052`, `ShotFlags.Artificial` (1 << 4) is set on the shots it covers,
  `CommandVocabulary.ShotFlags` lists it and `CommandVocabulary.ShotFlagSince` maps it to 6.4.1.
  `SurveyFlattener` / `SingleThWriter` carry it into the single `.th`.

### Behaviour changes
- Lengths follow Therion 6.4.1: a shot flagged `artificial` (and not splay, duplicate or surface) is
  left out of `ProjectStatistics` and `DataAnalytics` lengths, and counted in no other bucket.
  Migration: none; only projects using the new flag change.

## 2026-11 — surveys derived from 3-D models

### Additive API
- **`MeshSurveyImport`** (`Therion.Workspace.Import`): `Run(model, options, guide)` /
  `Plan(session, cave, …)` → `MeshSurveyImportResult` (Therion text, report JSON, the survey);
  `ReadGuide(path)` for `.json`, `.th` (a centreline placed from its `fix`), `.lox` and `.3d`;
  `ReportPath`; `WriteDebugLayers`. `TherionGuideReader` turns a centreline into a guide.
- The library now references **Therion.MeshSurvey** (and through it Therion.Cave3D and
  Therion.CaveGeometry). Migration: none.

## 2026-11 (single-file export)

### Additions
- **`Therion.Workspace.Flatten`**: `SurveyFlattener.Flatten(entryPath, FlattenOptions?, FlattenFileSource?)`
  merges a whole project (a `.thconfig` or a `.th`, with every `source` and `input`) into the text of
  one `.th` holding one survey with one centreline, and returns a `FlattenResult` (the text,
  diagnostics with `TH_FLAT_0xx` codes, statistics, the old → new name of every station, the
  declination applied per source centreline). Pure apart from the file reads, which
  `FlattenFileSource` lets a caller supply (the app passes its editor buffers). Never throws on bad
  data. Migration: none — nothing existing changed.
- **`Therion.Core.IgrfModel`**: the IGRF-14 field (1900–2030, coefficients embedded, about 42 KB),
  evaluated as Therion evaluates it for a dated centreline; `IgrfModel.Default.Declination(lat, lon,
  altKm, decimalYear)`. `GeoMagneticModel` (WMM from a user-supplied `.COF`) is unchanged.

## 2026-11 (round 6)

### Behaviour changes
- **GPX export writes latitude and longitude with 7 decimals** (about 1 cm; it was 6, about 0.1 m).
  `GisExport.Export(…, GisFormat.Gpx)` now keeps what the GPX import writes, so a GPX → Therion →
  GPX round trip is exact to 1e-7°. Trailing zeros are still trimmed and elevation keeps its
  format. KML, GeoJSON and CSV are unchanged (6 decimals). Migration: none, unless a golden file or
  a text comparison holds the old GPX output.
- **TH_SEM_001 from the workspace now carries the "did you mean" hint.**
  `WorkspaceSemanticModel.ValidateEquateReferences` passes the binder's `Hint` (the nearest station
  name in the file), as `SemanticModel.UnresolvedEquateDiagnostics` already did, and marks it with
  the new `Diagnostic.HintNeedsReview`. `CodeFixes.ForLine` therefore offers the rename for a
  project file, but as not safe for batch: `CodeFixes.ForDiagnostic` returns null for it,
  `CodeFixes.CanBatchFix` is false, and `FixAll.Plan` counts it as skipped, since renaming every
  unresolved reference to its nearest name could join the wrong stations. Migration: none; a
  consumer that applies hints itself should honour `HintNeedsReview`.

### Additions
- `Diagnostic.HintNeedsReview` (`Therion.Core`, init-only, default false): the hint's suggestion is a
  guess to show and offer one at a time, never to apply in bulk.

## 2026-11 (round 5)

### Behaviour changes
- **Strict mode now raises every documented "lenient" check to an Error.** Three checks stayed a
  Warning in `ParserMode.Strict`: a `fix` with fewer than three coordinates (`TH0030`), a `.th2`
  `point` without x, y and type (`TH2_001`) and an unknown `team` role (`TH0065`). Lenient-mode
  results are unchanged. `docs/diagnostics.md` now lists `TH0036` (a `data` order without shot
  endpoints). Migration: none.
- **`.th2` structure is read more faithfully.**
  - `ScrapBlock.IsTerminated` is false for a scrap without `endscrap` (it was true whenever the scrap
    had a body).
  - A `line` or `area` missing its end line now also stops at a `join` line, which then parses as
    the scrap's `JoinCommand` instead of being swallowed.
  - `JoinCommand.Targets` keeps each target whole (`l1:end`, `l2@s2:0`) in `.th` and `.th2`; they
    were split at `:` into separate targets.
  - A Bézier vertex (`c1x c1y c2x c2y x y`) has its end point as `LineVertex.X`/`Y` (it was the first
    control point); the new `LineVertex.Control1`/`Control2` hold the control points, null on a
    straight vertex.
  Migration: none, unless code read the first control point as the vertex.
- **`TherionWriter` no longer drops what it cannot write.** It now writes `units`, `calibrate`,
  `declination`, `sd`, `grid-angle`, `join`, `mark`, `extend`, `station`, `cs`, `break`, `walls`,
  `explo-date`, `group … endgroup`, line-vertex options and Bézier control points, and throws
  `NotSupportedException` (naming the node type) for any other node, such as a `map`, `surface` or
  `layout` block, which it used to leave out of the text silently. Migration: a caller that writes
  arbitrary trees catches `NotSupportedException`.
- **`MapMemberEdits.Plan` (and so `MapSync.Plan`) keeps a lone-CR file's line breaks.** In a file
  whose lines end in a bare `\r`, new map members were inserted at the end of the file with `\n`
  breaks; they now go after the map's last member (or under its header) with `\r`. LF and CRLF files
  are unchanged. Migration: none.
- **`StationRenumber.Plan` no longer refuses a survey that holds a shot or fix written `x@sub`.**
  Such a reference leaves a placeholder station `parent.x@sub` in the occurrence index; the plan
  took it for a station of the parent, and any rule that renamed it gave an `InvalidName` problem
  (`T2@sub`). Placeholders are now left out of `Renames` and `Unchanged`; the reference itself is
  still renamed with the station it names when that station is in scope. Migration: none.
- **`FixAll.Plan` closes every block left open at one place in one run.** A survey whose last child
  is an open centreline is reported on a line that leads back to the centreline, so its terminator
  was skipped as a duplicate and a second run was needed. Both terminators now go into one insertion
  edit, inner block first (`\n  endcentreline\nendsurvey`), and `Fixed` counts both. The same
  diagnostic listed twice is still fixed once. Migration: none; a host that counts edits per
  diagnostic sees one edit for the two fixes.
- **Declaration lookups compare paths the way the model indexes its files**
  (`Therion.Semantics.WorkspaceSemanticModel.FindStationByDeclaration`, `FindSurveyByDeclaration`,
  and the station lookup of a `.th2` sketch): on Linux `Cave.th` and `cave.th` are two files, and a
  survey declared at the same offset in both was found in whichever came first. They now use
  `PerFile.Comparer`. Migration: a model built with the public constructor gets the comparer of the
  `PerFile` dictionary passed in.
- **`units dimensions …` is no longer reported as an unknown quantity** (`TH0040`, from
  `Therion.Syntax`). Therion accepts it, and the Compass and shot-table importers write
  `units length dimensions feet`, so every imported file had a false warning. Migration: none.
- `RenumberRule.Apply` (and so `StationRenumber.Plan`) and `SnippetVariables.NextStation` no longer throw
  `FormatException` for a station name that ends in, or is, a number written in non-ASCII digits (Arabic-Indic
  or Persian digits, for instance). Only ASCII digits count as the number: such a station is left alone by a
  renumbering with an offset, and `NextStation` returns null for it. Migration: none.

### Additions
- **`ThconfigExportEditor.Locate(text, target)`** finds an `ExportTargetInfo` listed from an earlier
  version of a thconfig in its current text: at the same lines while it is the same export, else the
  only export with the same title, else the export of the same type at the same lines; null when none
  of these names one. `IsolateExport` / `IsolateExports` still match by line range only, so a target
  listed before unsaved edits were saved can name a different export there. Migration: none; a host
  that lists targets and builds them later can pass each through `Locate` first.

## 2026-11 (later)

### Behaviour changes
- **New thconfig diagnostic `TH0059` for `export … -output` paths written with `\`.** Off Windows,
  Therion writes `-output rez\cave.lox` as a file literally named `rez\cave.lox` in the working
  folder. `ThconfigParser` now reports such a relative path (Warning; Info on Windows, where it
  works), quoting the path as written first and giving the `/` spelling in the hint. Rooted paths
  (`C:\…`, `\\server\…`) are not reported. New: `DiagnosticCodes.BackslashOutputPath`,
  `CodeFixes.BackslashOutputPath`.
- **`CodeFixes` rewrites it**: `ForLine` and `ForDiagnostic` offer the `Fix_PathSeparators` fix for
  `TH0059` as for `TH_SEM_016`, and `BatchCodes` / `CanBatchFix` include it, so "fix all" covers it.
  Migration: none; a host that lists diagnostic codes or translates messages by code may add `TH0059`.

## 2026-11 — correctness and safety fixes

### Breaking (source only)
- **`Therion.Semantics.DataQualityReport` gains a trailing positional `TotalLegs`.** Code that
  *constructs* the record must pass it; code that only reads it is unaffected. The leg metrics
  (ZeroLength, MissingLength, MissingCompass, MissingClino, NoBacksight, NoLrud, SteepLegs) now
  leave splays out. Migration: read `TotalLegs`, not `TotalShots`, as the leg count.

### Behaviour changes
- **Undecodable bytes are detected instead of being written back as U+FFFD.** A lossy read of an
  ASCII or legacy code-page file holds U+FFFD where it used to hold `?`, and `Write`/`EncodeForSave`
  throw `UndecodableBytesException` while such characters remain. New: `UndecodableBytesException`,
  `SourceFile.Lossy`, `TextFileFormat.Lossy` (takes part in record equality),
  `EditProblemKind.Undecodable` (appended). Migration: treat `Undecodable` like `Unrepresentable`
  (refuse the edit, tell the user).
- **Saving follows the `encoding` directive the way reading does**: within the first 4096 bytes of
  the file in its own encoding. A file with a long non-ASCII header is no longer rewritten as UTF-8
  while still declaring a code page. `Create` may throw `UnrepresentableCharacterException`.
- **Writes through a symbolic link change the link's target; a read-only file throws
  `UnauthorizedAccessException`** instead of being overwritten. New: `SourceFileIo.LinkTargetOf`.
  Migration: make a file writable first if you relied on overwriting read-only files.
- **`TopodroidSurveyHeader.UnsafeInputs` also lists surface `bitmap` and scrap `-sketch` paths.**
  A safety gate built on it rejects more headers (intended). New init-only lists `Bitmaps`, `Sketches`.
- **`ShotTableReader.Read`**: "a row one value short is a splay" now applies only when no row in the
  table is full length; otherwise the short row is left out and reported as `TooFewValues`. Rows read
  as splays by that rule get `ShotIssueKind.ReadAsSplay` (appended). Migration: mark splays with `-`
  in the `to` column; add a case for `ReadAsSplay` to exhaustive switches. A comma-separated table
  in which a minority of rows has a different cell count is now read as comma-separated (those rows
  are reported) instead of as one whitespace column with every row dropped.
- **`CodeFixes.ForLine` offers `equate` first for a zero-length leg** (TH_SEM_012); comment-out is
  labelled with the station it disconnects, and is not offered alone when it would disconnect one.
  Hosts that localise `TitleKey` need `Fix_Equate` and `Fix_CommentOutDisconnects`. The check also
  runs when no TH_SEM_012 diagnostic is passed in (a line with a 0 reading is parsed and bound).
- **Re-indenter and Format all keep more text as it is**: a stray closer no longer dedents the rest
  of the file; lines continuing a quoted string, NBSP and other Unicode spaces are kept; `Keep` line
  endings leave mixed CRLF/LF files alone.
- **The "Survey trip" template** writes `# team "name"` instead of `team ""`.
- **Workspace path lookups are case-sensitive on Linux** (`PerFile`, include resolution); Windows and
  macOS unchanged.
- Through **Therion.Syntax**: string values carry `"` where the source had `""`; a string token no
  longer spans lines except by backslash continuation; thconfig `RawArguments` hold no continuations;
  new warning TH0003 (unterminated string); `team ""` and empty `explo-team` give TH0065; the file
  node's `Span.End` is the real end of multi-line text.
- Through **Therion.Semantics**: `calibrate` is applied (value = (reading − zero error) × scale,
  before unit conversion; bearings normalised into [0, 360)) — lengths, bearings, inclinations and
  everything built on them change in centrelines that use it; do not apply it yourself as well.
  `x@sub` resolves relative to the survey it is written in, so projects with same-named sub-surveys
  get different equates, connectivity and references (they pointed at the first match). Station
  declaration spans of row- or mark-declared stations are the token span.

### Additive API
`TopodroidProjectScaffold.ExistingTargets`, `SourceFileIo.Read(path, bytes)`, `ShotInsertion.Find`
and `ShotInsertTarget`, `CodeFixes.ShotOutlier`, `ReadingCalibration` and the `ShotSymbol`
calibration properties, `EquateRef.Scope` / `EquateRecord.Scope` / `EquateRecord.ResolvedMembers`,
scope overloads of `ResolveStationSymbol`, `WorkspaceEquates.ResolveMember`,
`SurveyRefDecomposer.Decompose` and `WorkspaceSemanticModel.Build`, `DataQualityChecks.IsLeg`,
`TherionStrings.Unquote`/`SplitArguments`, `TherionTokenizer.IsUnterminatedString`.
`ProjectTemplateEngine.ValueProblems` and `TemplateValueProblem`: the values `Validate` rejects, as
data, for a UI that words the messages in its own language (`Validate` is unchanged).

Previews that show the change: `FormatAll.PlanShowingChanges` and `ProjectNormalize.PlanShowingChanges`
(one row per file on its first changed line, with a `Description` built from `FormatAll.Describe`,
`FormatChange` and `FormatChangeKinds`), `FixAll.PreviewByLine` (one row per changed line with every
edit on it applied), `HitSnippet.Around`, and the init-only `EditPreviewRow.Edits` / `Description`
with `AllEdits`. `FixAll.Keep` keeps every edit of a kept row; rows built as before behave as before.
