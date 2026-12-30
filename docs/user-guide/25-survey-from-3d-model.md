# 25. A survey derived from a 3-D model

> [← Back to the User Guide home](README.md) · [ThIDE project home](../../README.md)

A laser scan or a photogrammetry model of a cave has walls but no survey: no stations, no legs, no
loops to close. **Derive Survey from 3-D Model** places a Therion centreline in such a model — a
mainline, as many side galleries as you ask for, legs near the length you prefer that never cut
through rock, LRUD and splays — and writes it as a `.th` file you can compile, draw over and extend.

> **A derived survey is not a measured one.** Every file it writes starts with a comment saying so,
> and its `instrument` line says the data came from a model. Do not send it to a cave registry as a
> survey.

---

## What it reads

| Format | Notes |
|---|---|
| **STL** (binary or ASCII), **OBJ**, **PLY** mesh | No unit and no "up" in the file: ThIDE guesses (millimetres when the model is huge, metres otherwise, Z up) and tells you — check it. |
| **glb** (binary glTF) | Metres and Y up by the format's own rules. Draco-compressed files are not read. |
| **PLY** point cloud, **XYZ**, **PTS** | Points only. Gaps between scan points narrower than about 0.4 m are closed (`void.holeClosing` in a settings file); give a start point inside the cave if no enclosed space is found. |
| **LAS**, **LAZ** (LAS 1.0–1.4, compressed or not) | A point cloud, as above. Waveform data from airborne lidar is left out, the points are read. A LAZ from LASzip 1 (2011–2012) is refused: compress it again with a current LASzip. Points classified as noise and points marked withheld are left out. When the file's coordinate system states the unit (metres or feet) it is used, not guessed, and its EPSG code is written with the fix. Z is up. |

The model should be the cave's inside surface — a closed or nearly closed mesh. Holes from the scan are
fine; the largest hole is taken as the entrance.

## Opening it

**Tools → Derive Survey from 3-D Model…**, the same item in the toolbar's *Import* drop-down, or the
command palette.

The window has three tabs: **Model**, **Settings** and **Guide**.

## 1. The model

**Browse…** to the file, then check the **Input** settings: **Units**, **Up axis** and **North
rotation** (the compass direction the model's +Y axis points to; 0 if +Y is north). If the model is in
real map coordinates, put its **Coordinate system** (e.g. `UTM34N`) — it is written with the fix.
Changing them later needs **Open** again.

**What the model looks like** then shows its size in metres, whether the unit was guessed, how many
holes it has, how many loops it has (when it is closed), and how many voxels and how much memory the
next step will need. If the size looks wrong, the unit is wrong.

## 2. The settings

Start from a **Preset** and change what you need:

| Preset | For |
|---|---|
| **Scan backbone** (default) | Stations in the middle of the passages, a ring of splays, side galleries until 90 % of the walls are seen. |
| **Mainline only** | One line from the start to the farthest end. |
| **Mainline and major galleries** | The mainline and the galleries that leave it, if at least 10 m long and 1 m wide. |
| **Thorough** | Every level of gallery, niches, 98 % of the walls, adaptive splays. |
| **Synthetic survey** | What a team would have brought back: stations on the floor, a DistoX-style ring of splays, instrument error added. Useful for testing and teaching. |

**Legs** — the **Preferred length**, **Shortest** and **Longest**, and the **Strategy**:

- *Close to the preferred length*: legs as close to it as the passage allows;
- *Fewest legs*: as few legs as possible (long shots);
- *Equal spacing*: evenly spaced stations;
- *At junctions and bends*: stations only at junctions, bends, squeezes and chamber entrances.

Whatever the strategy, a leg is never allowed to pass closer to a wall than the **Clearance**, to leave
its passage, or to cut a corner through rock. Where nothing fits, the limits are relaxed step by step
and the result says where. **Longest vertical** limits legs down shafts (empty: a pitch can be one leg).

**Mainline route** (with the legs) — where the mainline goes from its start:

- *Automatic*: through the guide's points when there are any, else to the farthest end;
- *To the farthest end*, by the shortest way;
- *To the end with the most volume on the way*;
- *Through the guide's points*, in their order;
- *To the farthest end, round squeezes*: the same end, but where the cave offers two ways it takes the roomier
  one if that is not much longer.

On the command line: `--mainline auto|longest|largest|through-guide|roomiest`. Any choice but the first and the
fourth does not lead the mainline through the guide's points.

**Stations** — **Station position**: on the passage axis, on the floor, on the roof, or on the wall.

**Side galleries** — how far the survey branches off the mainline:

- **Depth**: *Mainline only*, *1 level* (galleries off the mainline), *2 levels* (and their galleries), or *Unlimited*;
- **Shortest gallery** and **Narrowest gallery**: smaller ones are not surveyed;
- **Most galleries** and **Length budget**: hard limits;
- **Loops**: *Close loops*, *Close loops if cheap* (only when worth it like any gallery), or *Never close loops*.
  A loop shorter than 20 m all the way round (a boulder, a pillar) is never surveyed (`--min-loop` on the
  command line changes that; 0 surveys every loop);
- **Side stations into niches**: one short leg into an alcove, cheaper than a gallery.

**Coverage** — the **Target**: the share of the walls that must be visible from some station. Galleries
are added one at a time, the one that shows the most new wall per metre of survey first, until the target
is reached or a limit stops it. Not everything can be covered — that would need a gallery into every
crack — so pockets shallower than the **Smallest feature** do not count, nor do surfaces buried in rock,
where two parts of a model overlap. On a large real cave expect 80–85 %, not 100 %: the rest is mostly
niches and corners a few meters from a station. **Range** is how far a station
"sees" (an effective splay distance).

**Splays** — *None*, *LRUD (4 shots)*, a *Ring* across the passage, a *Sphere*, *Adaptive* (more shots
where the wall is irregular) or *Even on the wall* (ends spread evenly on the wall); **Shots per
station**. **Ring square to the passage** (on) stands the ring square to the axis of the passage; off,
it stands square to the legs, which cut the bends, so there the ring is a little oblique
(`--ring-by-legs` on the command line).

**Void and chambers** — **Voxel size** (0 = automatic: a quarter of the narrowest passage), **Narrowest
passage** (narrower connections are treated as rock — every such cut is reported), **Smallest pillar**
(thinner rock in the passage, such as a scanned person or a rope, is ignored), and what to do in **Large
chambers**: *Hub (one central station)*, *Along the long axis*, *Round the perimeter*, or *Keep the
skeleton as it is*.

**Readings and output** — **Station names** (*Sequential* 1, 2, 3 … or *By branch*: a letter prefix per gallery), sub-surveys of a set
size, cartesian readings instead of tape/compass/clino, and **synthetic instrument error** (off by
default; the file says when it is on).

## 3. The guide — your own start point and legs

Everything is automatic unless you say otherwise. On the **Guide** tab you can:

- give a **Start point** (it becomes the fixed station) — clear *Automatic* and type its coordinates;
- add **Points** the mainline must pass through;
- add **Legs** between points — some of them, or all of them.

As soon as a leg's two points are valid, the leg is **checked against the model**: green when it is
clear, amber when it passes too close to a wall or is out of the length range, red when it cuts through
rock (with how far along it hits and how much rock it crosses) or when a point is not in the passage.
**Chain points into legs** joins the start and the points in order. **Snap** moves a point onto the
passage axis, the floor, the nearest wall, or (for a point picked on the wall) into the passage.

The **Mode** says what happens to the rest: *Complete the rest automatically* (your legs are kept as they
are and the passages they survey are not surveyed again) or *Only the given legs* (just yours, with LRUD
and splays). **On a blocked leg**: *Stop with an error*, *Keep and warn*, or *Leave out*; **Force** on a leg keeps it whatever its check says (a scanned rope may look like rock).

Points can be given in *Model coordinates* (metres, Z up, north applied — what the result uses) or in
*File coordinates* (as another viewer shows the file) — **Coordinates**. **Load guide…**
reads a guide saved before, a Therion centreline with a `fix` in the model's coordinates, or a `.lox` /
`.3d` survey — the last gives you splays and LRUD from the scan for a survey you already have.

### Pointing at the model

Instead of typing coordinates you can click them on the model. **Show model in 3D Viewer** shows the
model alone in the 3D Viewer; **Pick points in 3D Viewer** turns picking on (and shows the model if the
viewer shows something else). Then:

- a **click on the walls** adds a point there, joined by a leg to the point before it (clear *Join each
  picked point to the one before* to place points only); turning the model does not add one, and neither
  does a click on nothing;
- the **crosshair button** beside a point — or beside the start point — moves that point to the next click;
- the guide's points are **marked** on the model, the start point in green.

A picked point lies on the wall, so its **Snap** is set to *Surface*: it is moved just inside the passage,
and its legs are checked from there. Change the snap of a point to *Floor* or *Axis* if you prefer. A
click on the outside of the roof (looking from outside the cave) gives a point under the roof, so look
from inside, or from below, for the floor.

A **point cloud** has no surface to click: it is shown by the surface of its void — blocks of voxels —
which is built first (with the run's progress bar; a later run reuses it). A large void is shown with
coarser blocks.

## 4. Run, look, save

**Run** builds the model's void and skeleton (the slow part — seconds to minutes; it is reused while you
change only the leg, gallery, coverage and splay settings) and places the survey. **Result** shows the
stations, legs and length, galleries and loops, leg lengths, the coverage reached and why it stopped, the
splays, and anything blocked, tight or relaxed. A way between two passages that has a wall in it, too thin
for the voxels, is left out. A leg stays blocked only where no other link was found to a part of the cave;
the result counts those: check them on the model.

**Preview in 3-D** shows the model with the derived survey in the 3-D viewer. **Save .th…** writes the
survey and, beside it, `<name>.mesh-survey.json` with every setting and finding; *Also write debug layers*
adds the skeleton and the regions no station sees as `.ply` files and a `.lox` preview.

## From the command line and from an assistant

`therion-cli mesh-survey inspect|check-leg|run <model>` does the same headless; run it without arguments
for the options. The MCP tools `mesh_survey_inspect`, `mesh_survey_check_leg` and `mesh_survey_run` give
an assistant the same, returning numbers only (see [MCP host setup](../mcp-host-setup.md)).

## Good to know

- Real data stays on your machine: nothing is uploaded anywhere.
- A model in the wrong unit gives absurd sizes on the Model tab; fix the unit before running. A model
  passed through another program may have been rescaled: compare its size with the cave's (a model ten
  times too large is in decimeters). If the Model tab says the model is much taller than it is wide,
  try Y as the up axis. A model taller than any known cave gets a warning that names a likelier unit.
- The wrong unit also makes the run slow and the result wrong: the settings in meters (leg lengths,
  chamber size, coverage range) then apply to a cave ten times larger, so there are ten times as many
  legs and ordinary passages are taken for chambers.
- Big scans need memory: the Model tab says how much. A run stays within 30 million voxels (about 4 GB):
  a cave that needs more gets larger voxels. To need less, raise the voxel size (or the
  narrowest passage).
- A point cloud keeps one point per 2 cm cube (**Point spacing** on the Model tab, empty keeps every
  point; `--point-spacing` on the command line), so a scan of hundreds of millions of points still fits. The Model tab
  says how many it kept when it leaves some out. A compressed LAZ is decompressed on all processor cores at once.
- A LAS/LAZ point the file classifies as noise, or flags as withheld, is left out: noise is usually
  stray returns from dust, water drops or people, and kept it puts rock in the air. Tick **Keep noise**
  or **Keep withheld** on the Model tab (`--keep-noise`, `--keep-withheld`) when the classification is
  wrong.
- The derived file is a starting point. Rename stations, add a `team` and dates, and keep its header.
