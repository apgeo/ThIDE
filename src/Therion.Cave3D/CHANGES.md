# Therion.Cave3D — changes for consumers

## 2026-12 — built for .NET 10 as well as .NET 8

### Build change
- The library now builds for `net10.0` and `net8.0` (it was `net8.0` only). A consumer on .NET 10
  gets the `net10.0` build; one on .NET 8 or 9 still gets the `net8.0` build. The public API, the
  type names and the behaviour are the same in both.
- Migration: none in code. A consumer that builds the library from source (a `ProjectReference`)
  compiles the `net10.0` build from now on, and its restore also covers the `net8.0` one. A
  consumer that audits packages sees the graph of the `net10.0` build: packages that .NET 10
  already contains are left out of it.

## 2026-11-20 — unknown `.lox` chunks are skipped

### Behaviour change
- **`LoxReader` skips a chunk of a type it does not know** (anything but 1–6, e.g. from a newer
  Therion) instead of refusing the whole file. The chunk header's own sizes bound it; a header
  whose sizes do not fit the file still throws `CaveFileFormatException`.
  Migration: code that relied on the exception to reject such files checks
  `CaveModel.UnknownChunkTypes` instead.
- **`CaveModelReader.Detect` recognises a `.lox` that starts with an unknown chunk type**, when the
  type is a small non-zero number and the first chunk's sizes fit the file. A first chunk of type
  1–6 is recognised as before.

### Additive API
- `CaveModel.UnknownChunkTypes`: the chunk types a `.lox` file carried that the reader skipped,
  each once, in first-seen order. Empty for `.3d` and for files with only known chunks.

## 2026-11-17 — split out of Therion.Blender

This assembly was part of `Therion.Blender` until 2026-11-17. Its history before then, and the
migration note for the split (old → new namespaces, project references), are in
[../Therion.Blender/CHANGES.md](../Therion.Blender/CHANGES.md).
