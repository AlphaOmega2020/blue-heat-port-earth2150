# MSH: building footprints

Earth 2150: Escape from the Blue Planet (1999). The full MSH layout (geometry, animation tracks, lights, attachment
slots) is decoded by EarthTool's MSH reader and documented in
[`third_party/EarthTool/docs/MSH_FORMAT.md`](../../third_party/EarthTool/docs/MSH_FORMAT.md). EarthTool reverse-engineered
the converter and The Moon Project's runtime. This page covers the part the simulation uses: the cells a building
occupies on the map. It also records how that part was checked against Earth 2150's own data.

Tools: `Earth2150.Probe footprints [ENTITY|mesh]` prints every building's footprint and re-runs the checks below, and
`Earth2150.Formats.Msh.MeshFootprint` is the decoder. The tests are in `tests/Earth2150.Mission.Tests/FootprintTests.cs`.

Confidence tags: **[V]** verified on every shipped file (exhaustive check, see "Verification"); **[H]** high
(consistent everywhere it was observed, or read from EarthTool's analysis of the game's loader); **[M]** medium
(inferred, not proven); **[?]** unknown.

---------------------------------------------------------------------------------------------------------------------

## Header fields

Offsets are relative to the `MESH` tag of the base header (file offset 0x14 in a static mesh). EarthTool exposes them
on `CommonMeshBaseHeader`.

| Offset | Type | EarthTool property | Meaning | |
| ---: | --- | --- | --- | --- |
| `0x00C` | `u32` | `BoxPresenceMask` | Raw 4×4 box mask. Logical bit `i` is physical slot `15 − i` of the native (east-facing) grid. | [V] |
| `0x178` | `u16[16]` | `BoxTopElevations` | Top of each physical slot above the ground, in 8.8 fixed point (256 = one cell). The game reads them as the height bands a building takes from aircraft above each of its cells (`Earth2150.exe` 0x419E80, type record +0x17C; docs/roadmap/simulation.md, "Aircraft"; `MeshFootprint.Clearances`). | [H] |
| `0x198` | `u8[16]` | `BoxCornerPassageFlags` | Per slot: which diagonal moves past its corners stay open. | [M] |
| `0x1A8` | `u32[4]` | `RotatedOccupancyDescriptors` | **The footprint**: one descriptor per quarter-turn heading bucket. | [V] |
| `0x1B8` | `u64[4]` | `RotatedCornerPassageMaps` | One map per heading bucket: 16 nibbles, MSB first, one per slot (row-major like the descriptor); in a nibble the bits, MSB first, are the slot's north-west, north-east, south-east and south-west corner, and **a set bit keeps the diagonal step past that corner of the building open** (read from `Footprint_Stamp`, `Earth2150.exe` 0x547570: it closes the diagonal between the two cells beside each corner unless one of them is a building or the bit is set). Plain buildings have all zero for their cells; towers, posts and the LC buildings keep some open (25 of the 88 building meshes). | [V] |

According to EarthTool's analysis, the game's placement, occupancy and pathing code reads only the serialized
descriptors and maps, never the raw mask [H]. On every shipped building the raw mask matches the native descriptor
anyway [V].

## Footprint descriptor [V]

The game picks a descriptor by `q = heading >> 6`. The heading is the MIS heading: 256 per turn, clockwise from
north. So `q` is 0 for north, 1 for east (the mesh's native orientation), 2 for south and 3 for west. All 5850
buildings placed on the shipped levels use exactly 0, 64, 128 or 192 (0: 1872, 64: 1466, 128: 1674, 192: 838).

| Bits | Meaning |
| ---: | --- |
| 31..30 | X anchor |
| 29..28 | Y anchor |
| 27..24 | two 2-bit values that only the converter produces; the game ignores them [H] |
| 23..16 | zero |
| 15..0 | occupied cells |

Bit `j` is physical slot `p = 15 − j`. The slot's row is `r = p / 4` (+Y, south) and its column is `c = p % 4` (+X, east).
An object at map cell `(x, y)` occupies `(x − anchorX + c, y − anchorY + r)` for every set bit.

The anchors are always the same for each bucket: `q0 (0, 3)`, `q1 (0, 0)`, `q2 (3, 0)`, `q3 (3, 3)`. With them, the
descriptors are simply the native shape turned about the object's own cell. Here `(x, y)` is a native offset:

| Bucket | Heading | Offset turns into |
| --- | ---: | --- |
| 0 north | 0 | `(y, −x)` |
| 1 east (native) | 64 | `(x, y)` |
| 2 south | 128 | `(−y, x)` |
| 3 west | 192 | `(−x, −y)` |

The object's cell is always native cell `(0, 0)`, the north-west cell of the 4×4 grid. The mesh origin sits at that
cell's centre, because the converter shifts explicitly boxed models by half a cell. Footprints therefore grow east and
south from the object's cell at heading 64. A mesh whose source had no boxes gets the default single cell
(`0x8000`, slot 0) [H].

## Shapes

These are the native footprints (heading 64, door or dock towards +X/east). Rows run north to south, `#` marks an
occupied cell, and the object's cell is the top-left one.

| Shape | Buildings |
| --- | --- |
| `#` | defence towers EDBST, EDBBT, EDBPB, UCSBST, UCSBBT; UCSBPC (plasma cannon), UCSBSH (shadow tower), the LC laser-wall post LCBW, LCBSB (solar battery), EDBRA (radar), EDBSI (silo), UCSBET (energy transmitter), UCSBPR (generator), LCBWC (weather control), the landing zones `*LZ`, the lower tunnel entrance EDBEN2 and both UCS tunnel entrances |
| `##` | EDBPP (power plant), LCBPP (solar power), LCBBA (energy battery) |
| `#` / `#` | the upper ED tunnel entrance EDBEN1; LCBGA and LCBDE, two-gun LC defences |
| `##` / `##` | ED base EDBBA, factory EDBFA, HQ, research centre, EDBBC; UCS power plant, research centre, HQ, refinery, transport base, supply centre, UCSBFO, UCSBPB; LCBMR, LCBSR, LCBSD |
| `##` / `#.` | UCSBSD (SDI defence) |
| `###` / `##.` | ED mine EDBMI, refinery EDBRE, transport base EDBTC. The notch at (2, 1) is open ground. |
| `#.` / `##` | ED supply centre EDBAB. The notch at (1, 0) is open ground; levels park supply transporters there. |
| `##.` / `###` | the shipyards EDBWB, UCSBWB (door at (3, 1), beyond the extra cell) and the UCS factory UCSBFA (door at (2, 0), in the notch) |
| `##` / `##` / `##` | UCS base UCSBBA, teleport UCSBTE, LC supply centre LCBAB |
| `###` / `###` | LC research centre and HQ |
| 3×3 | LC base LCBBF, UCS space station UCSBSS; ED space station EDBSS `###/###/.#.`; LCBSS `##./###/##.` |

The construction copulas (`EDBB*`, `UCSBBU*`) carry the footprint of the building they become, except four of UCS's: UCSBSS
(3×3) goes up in a 2×3 one (`UCSBBU7`), UCSBSD (three cells) in a 2×2 one (`UCSBBU1`), and UCSBWB and UCSBFA (`##.` / `###`) in full
`###` / `###` ones. LCBPP2 and LCBCC use
dynamic meshes, which have no footprint. The building types (tower, mine, ...) come from the PAR `BuildingType`;
defence buildings are those with cannons.

## Verification

Run `Earth2150.Probe footprints` against the shipped data (GOG release with the IEO 2.9 patch). The checks are also
in `FootprintTests`.

1. **Every building has a footprint.** All 88 PAR entities in category Building that have a static mesh, the
   construction copulas included, have a non-empty footprint. On each one, the native descriptor holds exactly the
   raw mask's cells [V].
2. **Geometry.** For 67 of the 88 meshes, the model's horizontal bounds span exactly the footprint's rows and columns
   (a cell counts when the model reaches more than 0.3 of a cell into it). The other 21 overhang or fall short by at
   most one cell: roofs, pads and antennas [V].
3. **Doors.** On all 13 meshes with an MV slot (where a produced unit drives to: bases, factories, shipyards,
   teleport, tunnel entrances), that slot lies outside the footprint and next to it [V].
4. **Levels.** On the 109 levels, 5850 placed buildings at all four headings and 2429 placed units were checked. No
   placed unit stands on a placed building's cell, and no two different buildings share a cell [V]. (The 31 shared
   cells are the same object placed twice on the same cell, on 12 levels.) Deliberately wrong decodings fail the same
   check:

   | Decoding | Cells shared by two buildings | Units on a building cell |
   | --- | ---: | ---: |
   | serialized descriptors (above) | 0 | 0 |
   | rotation sense swapped (north and south descriptors exchanged) | 270 | 13 |
   | native shape mirrored north-south | 286 | 14 |
   | X and Y transposed | 196 | 4 |
   | filled bounding box of the footprint | 6 | 8 |

   The last row shows why boxes are wrong. The levels park units in the notches: ED vehicles (EDUOH1) at mines and a
   refinery on Summer Bay (`_Skirmish8`) and `_Skirmish14`, and supply transporters (EDUAS1) at supply centres on
   !121, !221 and !342. The remake's old footprints, the boxes around each model, were even larger because of
   overhangs. They also covered units placed right next to a building (two EDUST1 north of the ED base and factory on !111) and the
   doors of five factories.

## Use in the remake

`LevelLoader.FootprintCells` returns the cells of a building for the simulation: level-placed buildings and
neutral or scenery buildings, the build ghost (`HudWorld`), the AI's `FindSite`, starting kits and the QA drivers. It
reads the descriptor of the **original** mesh, `meshes\<PAR mesh>.msh` via `GameAssets.GetMeshInfo`, even when a mod
replaces the model through `ModelOverrides`. A replacement model therefore never changes the simulation, and players with
different mods stay in lockstep. Only a mesh without a footprint falls back to the model's horizontal bounds: a mesh
that a mod adds, or one with an empty footprint. Two simplifications are the remake's own:

- Tunnel entrances get no footprint. They are lift pads that units drive onto (`StructureRole.TunnelEntrance`).
- Top elevations are not used (units do not stand on roofs). The corner maps (`0x1B8`) are used: a diagonal step past the corner of a
  building stays open where the mesh says so (`NavGrid.OpenCornerDiagonal`, `MeshFootprint.Corners`); the per-slot flags at `0x198`
  are not [M]. Blocked terrain beside a diagonal closes it only in the tunnels' grid (the port's own rule there); on the surface the terrain's steps decide, as in the original (#108).

Level audit (`--smoke-levels`, `SMOKE ACCESS SUMMARY`) on the 109 levels, before and after the switch from model boxes
to the descriptors (2026-10-16):

| | boxes | descriptors |
| --- | ---: | ---: |
| levels with findings | 17 | 7 |
| factory doors covered by a neighbour | 5 | 0 |
| units placed on blocked cells | 46 | 33 |
| units in pockets | 3 | 3 |

All 33 remaining units then stood on water or shore cells, not on footprints: 32 ships in shallows that the remake's
0.25-cell ship depth rejected (since #108 ships use every wholly submerged cell, as the original does), and one ED tank
on a shore cell (!243). All 3 pockets were ships in small pools. The game frees all of them within the first minute.
