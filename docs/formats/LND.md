# LND: level terrain (`Levels\*.lnd`) + terrain tilesets (`TEREN?.dat`, `TEREN?.TEX`)

Earth 2150: Escape from the Blue Planet (1999). Reverse-engineered from the shipped data. The LND layout was checked
against **all 109 levels** (107 in `Levels.wd`, plus `_Skirmish26` and `_Skirmish27`, which exist only in
`Update001.wd`). Reference parser and renderer: [`tools/re/lnd_mis.py`](../../tools/re/lnd_mis.py)
(`python -I lnd_mis.py validate` re-runs every check listed here). The companion mission format is in [MIS.md](MIS.md).

Confidence levels:

* **confirmed**: holds in every file, and an independent cross-check also passes (render, MIS cross-reference, or
  a consistency rule).
* **likely**: strongly supported by statistics, but there is no direct proof from the game.
* **unknown**: values are documented, but their meaning is not.

---------------------------------------------------------------------------------------------------------------------

## 1. Where the files live, versions, and the magic

| Archive | Content |
| --- | --- |
| `Levels.wd` | 107 × `Levels\<id>.lnd` + `.mis` (`!111` … `!372`, `!BaseED/LC/UCS`, `!TutorialED/LC/UCS`, `_SkirmishN`) |
| `Update001.wd` | 16 `.lnd` / `.mis` overrides and additions (`!351` is stored twice, byte-identical). Later archives override earlier ones. |
| `Terrains.wd` | `Terrains\TEREN1..7.dat` (tile corner table), `Terrains\Tunnels.atd` (tunnel profiles, text) |
| `TerrainsEx.wd` | `Terrains\TEREN1..7.TEX` (512 tiles each), `WATER.TEX` (24 frames), `LAVA.TEX` (16 frames) |

Every LND, MIS and TEREN.dat file logically begins with a 4-byte magic, a u32 LE `0x0V00TTTT`: tag `TTTT` =
`'L','D'` (0x444C) / `'M','D'` (0x444D) / `'T','D'` (0x4454), followed by `00` and the version byte `V`. The WD
packer stores it in one of two ways (**confirmed**):

* **inline**: the item has no resource-type field (WD item flag 0x10 clear) and the data starts with the magic.
  This is the case for all **LND v3** (29 files) and **MIS v6** (29 files).
* **moved to the item header**: the WD item's resource type is the magic and the data starts **after** it. This is
  the case for all **LND v4** (`rtype 0x0400444C`, 80 files), **MIS v7** (`0x0700444D`), and TEREN.dat
  (`0x05004454`).

A loader should do the following: if the item's rtype has tag `LD`, then version = `rtype >> 24` and payload = data.
Otherwise, require `data[0..1] == "LD"` and `data[2] == 0`, then set version = `data[3]` and payload = `data[4..]`.
All offsets below are **payload** offsets, measured after the magic.

The LND version and the MIS version of a level always go together: LND v3 pairs with MIS v6, and LND v4 with MIS v7.

## 2. LND payload layout

`N = W * H`. All integers are little-endian. Strings are a `u32 length` followed by that many cp1252 bytes, with no
NUL terminator.

### 2.1 Header

| Offset | Size | Type | Field | Notes | Conf. |
| --- | --- | --- | --- | --- | --- |
| 0 | 4 | u32 | `W` | x extent (columns). Values seen: 64, 96, 128, 160, 192, 256. Always a multiple of 16. | confirmed |
| 4 | 4 | u32 | `H` | y extent (rows). Values seen: 80, 96, 128, 160, 256. Non-square maps: 192×256, 64×80. | confirmed |
| 8 | 4 | u32 | `margin` | 16 in 108 files, 1 in `!246` (an unfinished map with no objects). Non-playable border width. All 426 start positions lie inside `[margin, W-margin) × [margin, H-margin)`. | likely |
| 12 | 4 | u32 | `nameLen` = n | | confirmed |
| 16 | n | char[] | `name` | Campaign: a translation key such as `translateMission111` (some keys use `Translatemission…` capitalization). Skirmish: a display name such as `( 4) Summer Bay`, where the prefix is the player-slot count. | confirmed |
| **v4:** 16+n | 15 | u8[15] | `unknown15` | Always `EA EA EA EA 50 21 50 21 00 01 00 00 00 00 00` in all 80 v4 files: the first 15 bytes of the tile set's GUID (below). | confirmed |
| **v4:** 31+n | 1 | u8 | `tileset` | 0..6 selects `TEREN{tileset+1}`. Agrees with the v3 string for sibling missions. | confirmed |

**The v4 tile set reference [V]** (from a contributor's IDA notes, 2026-10-24, checked against the code and the data):
the 16 bytes at `16+n` are one GUID, the WD entry GUID of a `Terrains\TEREN?.dat` (`Terrains.wd` gives TEREN1..7 the
GUIDs `EAEAEAEA-5021-5021-0001-0000000000NN`, NN = 00..06). The loader (`0x55BF50`) looks the GUID up among the mounted
resources and falls back to `Terrains\Teren1.dat` when it is unknown; v3 resolves the `tilesetName` string by name
(`0x465E80`). Reading byte `31+n` as the index gives the same result for every shipped level. The port: `LndFile`
skips the 15 bytes and takes the last one as the index, without the lookup, so a level whose GUID names no tile set
does not fall back to Winter.
| **v3:** 16+n | 4 | u32 | `tsLen` = t | Always 6. | confirmed |
| **v3:** 20+n | t | char[] | `tilesetName` | `teren1`..`teren7` (case varies, e.g. `TEREN2`). tileset = last digit − 1. | confirmed |

`D` (the start of the data) is `32+n` for v4 and `20+n+t` (= `26+n`) for v3.

Tileset names, from the WD item text ids of `TEREN?.dat`: 1 Winter, 2 Early Spring, 3 Spring, 4 Summer, 5 Desert
("Dessert"), 6 Volcanic, 7 Lava Pits. The engine calls them seasons: the campaign scripts' `SetSeason(0..7)` uses the
same order (0 winter … 6 lava pits) plus 7 "CityRuins", which has no tile set (see [ECO.md](ECO.md)). The remake picks
each level's climate (sun path, grading, random weather) from the tileset.

### 2.2 Per-cell planes

The planes are stored one after another (planar), each in row-major order with index `i = y*W + x`.

| Offset | Size | Type | Plane | Conf. |
| --- | --- | --- | --- | --- |
| D | 2N | u16[N] | `height` | confirmed |
| D+2N | N | u8[N] | `tunnel` | layout confirmed, meaning likely |
| D+3N | N | u8[N] | `terrain` (vertex terrain type + flags) | confirmed (bits 0-2) |
| D+4N | N | u8[N] | `resources` | confirmed |
| D+5N | 4 | u32 | `waterDefault` | unknown meaning |
| D+5N+4 | 2N | u16[N] | `water` | layout confirmed, meaning partly likely |
| D+7N+4 | — | — | end of payload, with no trailer | confirmed |

The payload size is exactly `D + 7N + 4` in all 109 files. For example, `!111` is
`32 + 19 + 7·25600 + 4 = 179255`, and the v3 file `!113` with magic is `4 + 26 + 19 + 7·9216 + 4 = 64565`.
The placement of the planes is anchored three ways:

* The `tunnel` plane of `!112` reproduces an exact 16-cell border ring (25600/25600 cells match).
* `sum(resources)` equals the MIS header total in all 109 levels.
* The `waterDefault` u32 sits between `resources` and `water`. If it were treated as a 4-byte trailer instead,
  the `water` plane would shift by 2 cells. The "trailer" would then contain water values (e.g. `2F 28 2F 28`), and
  the fraction of flagged-wet vertices would drop from 92.1% to 89.5%.

### 2.3 Coordinate system and orientation

* `x` grows to the right (east) and `y` (row) grows downward (south) when the map is drawn as on the in-game
  minimap. **Confirmed** by rendering `_Skirmish8` "Summer Bay" with row 0 at the top: it matches the InsideEarth
  Levels-Gallery preview exactly (bay, island and inlets in the same places).
* Each sample is a **grid vertex**. The textured surface therefore consists of `(W-1)×(H-1)` quads, and quad
  `(x,y)` spans vertices `(x,y)`, `(x+1,y)`, `(x,y+1)`, `(x+1,y+1)`.
* MIS object, marker and start-position coordinates are integers in the same `[0,W)×[0,H)` space (all 48 543
  are inside). Whether an object at `(x,y)` sits on vertex `(x,y)` or at the quad centre `(x+0.5, y+0.5)` is
  **unknown**. The engine's per-cell support height is `terrain_height[x,y]` (see EarthTool's MSH notes), which
  points to vertex `(x,y)`.
* Suggested Godot mapping: `world.X = x`, `world.Z = y`, `world.Y = height/256`. One cell is 1 world unit.
* **Model (MSH) space is the same left-handed space**, seen at a mesh's native orientation (MIS heading 64): +x is
  the model's front (east), +y its right side (south), +z up. The engine rotates a stored local point by the owner's
  heading and adds it to the owner's map position (EarthTool `MSH_FORMAT.md`, spot terrain light formula), so the
  stored values are game space as they are. EarthTool's decoder negates y (vertices, normals, translation tracks,
  pivots, effect child translations; attachment, cannon and light records and matrix tracks stay raw), so decoded
  vectors map to Godot as `(x, y, z) → (x, z, −y)` and the triangle order must be reversed. **Confirmed**
  (2026-10-16) four ways: level-placed corner walls (`EDWALL3`, `NEBWALL3`, `NEBWALL13`) connect to their neighbours
  in 423 of 431 cases this way and in none with decoded y as south (straights and ends pin the heading rule); the
  wide outer railing of the 324 asymmetric bridge pieces (`*BRIDGE6/7`, `*BRIDGE3`) faces away from the other lane in
  all cases (none mirrored); weapon mount headings (attachments 0..3) point away from the model centre (mean
  cosine 0.76, vs −0.04 mirrored); and the world map texture of the start-screen and campaign globes (`NEXSTART`,
  `NEXEARTH*`) reads correctly from outside only this way.

### 2.4 `height` (u16)

* An unsigned 8.8 fixed-point value: **256 = one cell width**. This is **likely**, based on three pieces of
  evidence:
  1. EarthTool's exe-derived MSH documentation states that the engine's `terrain_height[x,y]` and object box
     heights use 8.8 fixed point, where `1.0` is the cell pitch of the footprint grid. Its underground support
     height `0x0800` (= 8.0) is in the same scale.
  2. Bridge deck heights in MIS records use the same units: every bridge sits 88 or more units above the local
     water level (median +208) and a median of +277 above the terrain.
  3. The slopes are plausible: the median neighbour difference is 40 (9°), p90 is 176 (35°), p99 is 413 (58°).
* The observed range is 768 (`0x300`) to 6719. `0x300` is a hard floor in many maps (the editor's minimum).
  Most terrain lies between 7 and 16 cells high.
* **Slopes in the engine** (from a contributor's IDA notes, 2026-10-24, read in the code by another reviewer): when the
  level is loaded, `0x6ABD00` classifies each cell by the height range of its corners: up to 93 is flat, 94–179 is
  class 7 (slope), above 179 (0.70 cell) impassable; water deeper than 256 is class 9 (deep water). The passage bits
  4–7 come from `0x6AEC60` (±160 extrapolation per side), and the movement delays per class are in the table at
  `0x745D08` (0, 2 soil; 1, 3, 7 sand; 4, 5 road; 6 bank; 8 water; 9, 10 deep water). The port: it blocks slopes only
  above 1.1 cells (`LevelLoader.BuildNavGrid`) and has neither class 7 nor the passage bits. Details in
  [simulation.md](../roadmap/simulation.md#movement-and-the-game-world-in-the-original).

### 2.5 `terrain` (u8, one per vertex)

| Bits | Meaning | Conf. |
| --- | --- | --- |
| 0-2 | **Terrain type 0..7** of this vertex. The 8 editor texture families are Rock 1/2, Soil 1/2, Grass 1/2 and Sand 1/2; the index-to-family mapping per tileset was not determined. Tiles are chosen from the four corner types of each quad (§4). | confirmed: all but 64 of the 3.64 M quads resolve to a tile under some orientation (§4.4), and the renders are seamless |
| 3 | **Decorated-tile flag** for quad `(x,y)` (the quad whose top-left vertex is this one). It selects one of the 8 "decorated" variants of a pure tile (TEREN code bit 12). 86% of set bits sit on pure quads, against a 59% base rate. | likely |
| 4 | **"Trash" marker**: uniformly scattered over the playable area only (it even appears under water), and does not coincide with MIS objects. This matches the editor's *Add/Remove trash*, which scatters decorative objects over the whole playable area. What the engine spawns for it is unknown. | likely |
| 5-6 | Always 0. | confirmed |
| 7 | Set on about 47% of vertices and rare on perfectly flat quads. It agrees with "quad `(x,y)` is split along the `(x+1,y)-(x,y+1)` diagonal when that diagonal's height difference is the smaller one" in 71% of non-tied quads. It is **the stored triangle-split diagonal** of quad `(x,y)`: the renderer takes the diagonal from it (§4.3). It is not a tile-mirror flag: it occurs on 75% of both chiralities of 3-type quads. | confirmed (code, see §4.3) |

### 2.6 `tunnel` (u8): the underground layer

Cell `(x, y)` of the underground takes vertex `(x, y)`, like the resources plane. The remake reads it with
`Formats.Lnd.TunnelMap`.

| Value | Meaning | Count (all maps) | Conf. |
| --- | --- | --- | --- |
| `0x40` | Solid rock. Builders can dig it. | 95% | likely |
| `0x41` | **Hard rock** that builders cannot dig. It forms broad shells around underground bases (e.g. `!235`) and fills whole maps where no tunnels are wanted (`!261`: 13,691 of 25,600 cells). The editor's tunnel tab has a "Felsen setzen" (*put rocks*) tool (`translateEditorTunnelsRock`) next to "Tunnel ziehen" (*drag tunnel*). | 2.5% | likely |
| `0x00..0x3F` | **Open tunnel**. The value is the profile id (§2.6.1). | 2.5% (16 k of these are the `!112` anomaly) | confirmed (layout); profile meaning likely |

* All 894 MIS objects with `layer = 1` and all 25 layer-1 markers sit on cells where `tunnel & 0x40 == 0`
  (**confirmed** relation).
* EarthTool: the underground support height is a constant `0x0800`, so tunnels do not use the `height` plane. The
  remake puts the tunnel floor at Y = 8.0.
* Anomaly: in `!112` the whole interior (16384 cells) is `0x00` and only the 16-cell ring is `0x40`. Every other
  map uses `0x40` for its solid areas. This is editor or legacy data: the level has no underground objects. A plane in
  which every open cell is id 0 and open cells cover more than half of the map is read as solid rock.
* Skirmish maps have tunnels (Summer Bay 2,207 cells) but no entrances. Players reach them by building entrances.

#### 2.6.1 Tunnel ids, profiles and textures

The 64 ids form 16 **families of 4** (`id >> 2`). The comments in `Terrains\Tunnels.atd` name them: 0-3 Mine small,
4-7 Egypt, 8-11 Caves, 12-15 Egypt high, 16-19 UCS 1, 20-23 UCS 2 (white walls, 21 green light), 24-27 UCS 3,
28-31 UCS 4, 32-35 ED 1, 36-39 ED 2, 40-43 ED 3, 44-47 ED 4, 48-63 Alien (pyramid, tower, spike, monitor, small round,
big square and big round rooms).

* **Textures (confirmed):** `Textures\TunnelFloor.tex`, `TunnelWall.tex` and `TunnelCeiling.tex` (`Textures.wd`) are
  TEX containers of exactly **64 frames of 64×64**: frame = tunnel id. Within a family the four frames are variants of
  one look. The family's first wall frame usually carries a lamp; others carry signs, hazard stripes or rails.
  `TunnelCeiling` has only 3 mips. `TunnelAllowed.tex` and `TunnelForbidden.tex` are single cursor textures.
* **Variants:** the editor spreads the 4 ids of a family evenly over a tunnel (similar counts in every map), so the
  low two bits pick a variant (likely).
* **Profiles:** `Tunnels.atd` is plain text:

  ```text
  Tunnels {
  //  Light1 x,z,r,g,b   Light2 x,z,r,g,b   Point nr,x,z,texture z,light,transparency
      Tunnel 16 {
          Light1 0, 0, 1.0, 1.0, 0.5
          Point 5, 0.0, 1.5, 1.0, 1, 0.5     // top
          ...
          Point 0, 0.0, 0.0, 0.0, 1, 0.5     // floor
      }
  }
  ```

  Each profile is the wall's cross-section, listed from the top (point 5, sometimes 4) to the floor (point 0):
  * `x` is how far the wall lies behind the tunnel cell's edge, into the rock (0..0.5 cells). The opposite sign does
    not work: profile 4 (Egypt) would put the wall's lower chamfer behind the wall itself, and profile 40 (ED 3) widens
    linearly to 0.5 at the rim, which suits an outward-leaning wall seen by a top-down camera (likely).
  * `z` is the height above the floor. The rim is at 1.0..1.5 cells.
  * `texture z` is the wall texture's v (0 at the floor, 1 at the rim).
  * `light` is a brightness of 0.2..1.
  * `transparency` is almost always 0.5, with 0.2 or 0.8 on some rims. Its meaning is unknown.
* **Defined ids:** only 0, 4, 8-12, 16, 17, 20-22, 24, 25, 28, 29, 32, 33, 36, 37, 40, 41, 44, 45, 48-58 and
  60-62 have a profile. The other ids still have textures. The remake gives them the closest lower defined id of their
  family (an assumption; the engine's rule is unknown).
* **Lights:** `Light1`/`Light2` (`x, z, r, g, b`) appear only on lit ids, mostly the family's first id: 24 has them,
  25 does not. Their colours tint the families: UCS and ED 3 warm yellow, ED 1 cyan, ED 2 green, ED 4 red, and the
  alien rooms magenta, purple, green, blue and teal. Where the two lights sit along a wall is unknown; the remake merges
  them into a few clustered omni lights. The exe also has a `Graph.Tunnels.Ambient` console variable.

The rules tie buildings and builders to profiles ([PAR.md](PAR.md)):

| Field | Values | Meaning |
| --- | --- | --- |
| `Building.BuildingTunnelNumber` | 32 on ED buildings, 24 on UCS buildings, 0 elsewhere | Profile of the room under a building. The placed entrances stand in 3×3 rooms of these families: only ED 1 (32-35) around 29 of 33 ED entrances, only UCS 3 (24-27) around 50 of 62 UCS entrances; the others mix in neighbouring corridors. (confirmed for entrances; likely for other buildings) |
| `Builder.TunnelNumber` | `EDUBU1` 36 (ED 2), `UCSUBU1` 28 (UCS 4) | Profile of the tunnels the builder digs. (likely) |
| `Builder.TunnelBuildTime` | 50 | Work per dug cell, probably ticks like the other build times. (likely) |

#### 2.6.2 Tunnel entrances

The PAR buildings with `BuildingType = TunnelEntrance` are `EDBEN1`/`EDBEN2` and `UCSBEN1`/`UCSBEN2`. LC has none.
In all 109 levels **every entrance is a pair** (**confirmed**, 95 pairs: 33 ED, 62 UCS):

* `EN1` stands on layer 0 and `EN2` on layer 1, on the same cell with the same heading and owner.
* The cell is the centre of an open 3×3 tunnel room (`BuildingTunnelNumber`'s family).
* The two halves follow each other in the rules (type id `EN1 + 1`).
* `EN1` needs no research; `EN2` requires a never-researchable topic. The engine places the lower end itself when an
  entrance is built.

The meshes:

* `UCSBEN1` and `UCSBEN2` are the same flat one-cell lift pad.
* `EDBEN1` is a lift house on the surface whose animated platform reaches 1.66 cells below the ground.
* `EDBEN2` is a 3-cell-high shaft in the tunnel.

In the remake an entrance is a pad that does not block movement:

1. A unit drives onto the cell and rides the lift for 2 s, changing layer halfway (`SimWorld.Underground`).
2. A built `EN1` digs its 3×3 room once finished.
3. It then places the `EN2` below (`SimWorld.Tunnels`).

Underground (layer-1) MIS objects, by entity type:

| Kind | Entities |
| --- | --- |
| Artifacts | `NEA*` (272 ammo, 137 energy, 88 max HP, 58 money, 33 shield, 11 show map) |
| Units | `UCSUML1` 66, `UCSUHL1` 53, `UCSUSL1` 15, `EDUMM41` 6, `LCUMO1` 6, `EDUST1` 2, `EDUOH1` 2, `EDUMT1`, `EDUMW3`, `LCULU1`, `LCUUFO` |
| Buildings | the 95 `EDBEN2`/`UCSBEN2`, plus neutral `NEBSF1` (16) and `NEBB1` (8) |
| Wrecks | `NEXEDU*` (22) |

Levels with underground objects include `!133`, `!222`, `!233`, `!235` and `!244`.

### 2.7 `resources` (u8)

* The resource amount of the cell (the "ore field"). Fields are small blobs next to each start position (see the
  features image). Every value is a multiple of 5 (5..255).
* **Confirmed**: `MIS.totalResources == Σ resources` in all 109 levels. The conversion to in-game money/ore units
  is unknown.

### 2.8 `waterDefault` (u32) and `water` (u16)

`water` per vertex:

| Bits | Meaning | Conf. |
| --- | --- | --- |
| 0-12 | Water surface level, in the same 8.8 units as `height`. 0 means none. Different lakes in the same map carry different levels (e.g. `!172`: 953, 1375, 1515, …). | likely |
| 13 (`0x2000`) | Flag. It is used in about half of the maps and covers 70% of all wet vertices. In maps that also have unflagged water, the flagged water is usually deeper (`!124`: median depth 655 vs 239; `!141`: 313 vs 129). It is also set on 43 k vertices whose level is 0. Meaning unknown: candidates are deep or navigable sea, or an artefact of the editor's flood tool. **Do not use it to decide whether water exists.** | unknown |
| 14-15 | Always 0. | confirmed |

* **A vertex is wet when `level > height`** (**likely**). Using this rule, `_Skirmish8` reproduces the gallery's
  bay even though that map has no `0x2000` flags at all.
* Vertices with a level but `level ≤ height` form the shore ring around lakes. They let the water surface
  interpolate up to the shoreline.
* On the Volcanic/Lava tilesets the same plane presumably describes **lava** (`TerrainsEx.wd` contains
  `LAVA.TEX`, 16 animation frames, next to `WATER.TEX`, 24 frames with alpha). This is unverified; see also the
  MIS `mode` byte.
* `waterDefault` (u32, high 16 bits always 0) holds values such as 2048, 2975, 3359 and 3743. It never equals the
  per-vertex levels. It is presumably the editor's current water-tool height and is **unknown** for runtime use.

## 3. `TEREN?.dat` (1029 bytes, rtype `0x05004454` 'TD' v5)

All 7 files are identical except for byte 0, the name, and the colours.

| Offset | Size | Type | Field | Conf. |
| --- | --- | --- | --- | --- |
| 0 | 1 | u8 | tileset index (0..6) | confirmed |
| 1 | 984 | u16[492] | `code[t]`: corner terrain types of tile `t` of `TEREN?.TEX` | confirmed |
| 985 | 2 | u16 | `0xFFFF` terminator | confirmed |
| 987 | 4 | u32 | name length (6) | confirmed |
| 991 | 6 | char[6] | `TEREN1`..`TEREN7` | confirmed |
| 997 | 32 | `u8[8][4]` | one RGBA per terrain type 0..7. These are dark browns, not the tile averages. TEREN1/3 share one set and TEREN2/4 another. Purpose unknown (dust or track tint?). | unknown |

`code` bit layout (**confirmed** by the seamless renders):

| Bits | Meaning |
| --- | --- |
| 0-2 | `c0`: type at the tile image's **bottom-left** corner |
| 3-5 | `c1`: type at the **bottom-right** corner |
| 6-8 | `c2`: type at the **top-right** corner |
| 9-11 | `c3`: type at the **top-left** corner (always equal to `c2`, so the top edge is uniform) |
| 12 | decorated variant (stones or debris painted into the texture) |
| 13-15 | 0 |

Here "image" means `TEX` mip 0 with row 0 at the top.

How the 492 tiles are organized (**confirmed**):

| Tiles | Content |
| --- | --- |
| 0-127 | 8 pure types × 16: `type*16 + 0..7` plain, `type*16 + 8..15` decorated (bit 12) |
| 128-491 | transitions. Every unordered pair {a,b} (a > b) has an edge `(a,a,b,b)` × 3 variants, a corner `(a,b,b,b)` × 2, and an inverse corner `(b,a,a,a)` × 2. Every 3-type combination has one tile `(a,b,c,c)` with `a < b` (168 tiles). |
| 492-507 | texture art with no code: never used by the auto-tiler |
| 508-511 | empty (black) |

There are 260 distinct corner combinations: 168 with 1 tile, 56 with 2, 28 with 3, and 8 (the pure ones) with 16.
3-type tiles exist in only one chirality, so **mirroring is required**: 2.3% of all quads (84 k) can only be
matched by a reflected tile.

### 3.1 `TEREN?.TEX` (TEX container, also used for WATER/LAVA)

* Container header (16 bytes): `"TEX\0"`, u32 1, u32 flags (`0x80000000` = container; WATER uses
  `0x80000020`), u32 count (512, or 24 for WATER, 16 for LAVA).
* Each sub-image has a 28-byte header: `"TEX\0"`, u32 1, u32 flags (`0x03000006`, or `0x03000026` for WATER),
  u32 `0x8888`, u32 width (64), u32 height (64), u32 mipCount. The mips follow immediately, each `w*h*4` bytes,
  halving down to 1×1.
* `mipCount` is 7 in every set except TEREN2, where all tiles have only 3 mips (64, 32, 16).
* Pixels are bytes **R, G, B, A** (**confirmed** visually: sand, grass and snow come out with natural colours),
  rows top-down. Terrain tiles have A = 255; WATER is semi-transparent.

## 4. Tile selection (how to texture the terrain)

The tile index is **not stored** in the LND. The engine derives it from the per-vertex terrain types. The algorithm
below reproduces seamless maps (see the images). Which of several equivalent variants or orientations the original
engine picks is **unknown** and purely cosmetic.

### 4.1 Conventions

The four corners are listed in cyclic order **0 = BL, 1 = BR, 2 = TR, 3 = TL** in both spaces:

* Quad `(x,y)` on the map (x right, y down): BL = vertex `(x, y+1)`, BR = `(x+1, y+1)`, TR = `(x+1, y)`,
  TL = `(x, y)`.
* Tile image (u right, v down, row 0 at the top): `c0` BL = `(u0,v1)`, `c1` BR = `(u1,v1)`, `c2` TR = `(u1,v0)`,
  `c3` TL = `(u0,v0)`.

The 8 symmetries of the square are corner permutations `P` (with `P[k]` = the tile corner placed on quad
corner `k`):

```text
rotations   : P_r[k] = (k + r) mod 4        r = 0..3
reflections : Q_r[k] = (r - k) mod 4        r = 0..3
```

Any of these maps is affine. A mesh can therefore apply it simply by giving quad corner `k` the UV of tile corner
`P[k]`, and both triangles interpolate correctly.

### 4.2 Algorithm (C#-ready)

```text
// once per tileset
for t in 0..491:
    c = (code[t] & 7, code[t]>>3 & 7, code[t]>>6 & 7, code[t]>>9 & 7);  deco = (code[t] & 0x1000) != 0
    for P in the 8 permutations:
        key = (c[P[0]], c[P[1]], c[P[2]], c[P[3]])   // corner types as they appear on the quad
        table[key].Add((t, P, deco))

// per quad (x, y), 0 <= x < W-1, 0 <= y < H-1
T(x,y) = terrain[y*W + x] & 7
q      = (T(x,y+1), T(x+1,y+1), T(x+1,y), T(x,y))          // BL, BR, TR, TL
cands  = table[q]
want   = (terrain[y*W + x] & 0x08) != 0                     // decorated wanted (pure quads only)
pool   = cands where deco == want,  else cands where !deco,  else cands
pick   = pool[hash(x,y) % pool.Count]                       // any deterministic choice
UV(quad corner k) = CornerUV[pick.P[k]]   with CornerUV = {BL:(0,1), BR:(1,1), TR:(1,0), TL:(0,0)}
```

Because the search covers all 8 orientations, the global choice of corner convention cannot be checked visually.
The convention above is self-consistent and renders seamlessly. It could differ from the original only by a global
mirror of the tile art.

### 4.3 Triangulation

Use `terrain bit 7` of vertex `(x,y)` (likely the diagonal flag). If it is set, split quad `(x,y)` along
TR-BL; otherwise split along TL-BR. The alternative rule, "the shorter height diagonal", agrees 71% of the time.

**The engine uses bit 7 as the diagonal [V for the chain]** (from a contributor's IDA notes, 2026-10-24, read by
another reviewer and checked against the code): at load, `0x6ACC90` builds one dword per cell at `0x91C8B8` from the
per-vertex byte grid at `0x8780A0` (the `terrain` plane, by the contributor's reading of the loader) (bits 0–8 tile,
bits 9–11 orientation) and sets bit 15 when bit 7 of the quad's
top-left vertex is set; the terrain renderer (`0x5BC310`, at `0x5BD0E0`) picks each quad's diagonal from that bit
15. Which split a set bit selects was not followed, so the TR-BL reading above stays as it is.

### 4.4 Unmatched quads

64 of 3,638,205 quads (in `!253`, `!371`, `!372`, `!351` and others) have corner combinations for which no
orientation exists: diagonal `a,b,a,b`, four distinct types, or `a,b,a,c`. `lnd_mis.py` falls back to the oriented
plain tile that matches the most corners. The engine's own behaviour is unknown.

## 5. Verification images (`docs/formats/img/`)

| Image | What it shows |
| --- | --- |
| `lnd_summerbay_composite.png` | `_Skirmish8` "( 4) Summer Bay", fully auto-tiled from TEREN4.TEX using §4 (4 px/quad, hill-shaded, wet vertices tinted blue). It matches the gallery preview. |
| `lnd_summerbay_composite_crop.png` | Quads 60..92 × 8..40 at 16 px/quad. Transitions are seamless; decorated tiles (bit 3) show as scattered stones. |
| `lnd_summerbay_height.png` | The raw `height` plane, normalized. |
| `lnd_summerbay_features.png` | Terrain type palette, water (`level > height`), tunnels (cyan), resources (magenta), MIS objects (dots coloured by player, trees dark green), and MIS start positions (yellow squares, each next to a resource field). |
| `lnd_icelands_composite.png` | `_Skirmish16` "(15) Ice-Lands", Winter tileset. 15 islands for 15 player slots. |
| `lnd_m235_tunnels_features.png` | `!235`, an underground mission: tunnel corridors and rooms (cyan). |
| `teren4_atlas_000-127.png`, `teren4_atlas_128-255.png` | Tiles labelled `index:c0c1c2c3` (`*` = decorated). They show c0 = bottom-left, c1 = bottom-right. |

They show the original terrain textures, so they are not part of the repository (`docs/formats/img/` is git-ignored). Make them from your own installation with `python -I tools/re/lnd_mis.py render <level> <outdir> [--px N] [--crop x0,y0,x1,y1]`.

## 6. Open questions

* `waterDefault` (`unknown15` is the tile set's GUID, §2.1).
* The meaning of the water flag `0x2000`. Tunnel value `0x41` is most likely undiggable rock (§2.6), but this is
  unconfirmed in game.
* How tunnel ids missing from `Tunnels.atd` resolve (the remake uses the closest lower id of the family), what the
  profiles' `transparency` column does, and where `Light1`/`Light2` sit along a wall.
* Whether objects are placed on the vertex or the quad centre. Which split bit 7 selects (the engine reads it as the diagonal, §4.3) and bit 4 ("trash") need in-game
  confirmation.
* How the original chooses variants and orientations among equivalent tiles, and what it does for the 64
  unmatchable quads.
* Which type index corresponds to which editor family (Rock/Soil/Grass/Sand 1/2), and what the 8 TEREN.dat
  colours are for.

## Appendix: per-level summary (generated by `lnd_mis.py`)

"TEREN" = tileset number (1-based). "active slots" = MIS player slots with flag bit 0, as races U/E/L (see MIS.md).
"wet" = vertices with `level > height`. "tunnel" = vertices with `tunnel & 0x40 == 0`.

| level | archive | W x H | TEREN | LND/MIS ver | mode | active slots (race) | records | markers | wet cells | tunnel cells |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `!111` | Lvl | 160x160 | 1 | v4/v7 | 0 | UE | 205 | 6 | 0 | 102 |
| `!112` | Lvl | 160x160 | 1 | v4/v7 | 0 | UEE | 190 | 6 | 8561 | 16384 |
| `!113` | Lvl | 96x96 | 1 | v3/v6 | 0 | UU | 25 | 3 | 1424 | 93 |
| `!114` | Lvl | 160x160 | 1 | v4/v7 | 0 | UE | 172 | 1 | 0 | 150 |
| `!121` | Lvl | 160x160 | 2 | v4/v7 | 0 | UEUE | 965 | 0 | 2667 | 112 |
| `!122` | Lvl | 96x96 | 2 | v3/v6 | 0 | UUU | 28 | 3 | 1424 | 93 |
| `!123` | Lvl | 160x160 | 2 | v3/v6 | 0 | UE | 300 | 12 | 572 | 188 |
| `!124` | Lvl | 192x256 | 2 | v4/v7 | 1 | UEEE | 607 | 4 | 27428 | 243 |
| `!131` | Lvl | 192x256 | 3 | v3/v6 | 0 | UL | 1331 | 1 | 20556 | 841 |
| `!132` | Lvl | 128x128 | 3 | v3/v6 | 1 | UEUU | 307 | 1 | 202 | 474 |
| `!133` | Lvl | 160x160 | 3 | v3/v6 | 1 | UEEE | 682 | 3 | 8144 | 2907 |
| `!134` | Lvl | 96x96 | 3 | v3/v6 | 0 | UU | 28 | 3 | 1424 | 93 |
| `!141` | Lvl | 192x256 | 4 | v3/v6 | 0 | UEL | 885 | 1 | 25313 | 604 |
| `!142` | Lvl | 192x256 | 4 | v3/v6 | 0 | UELLU | 568 | 4 | 18852 | 430 |
| `!143` | Lvl | 192x256 | 4 | v3/v6 | 0 | UEL | 890 | 1 | 25313 | 921 |
| `!144` | U001 | 160x160 | 4 | v4/v7 | 0 | UEL | 664 | 0 | 4347 | 1516 |
| `!151` | Lvl | 192x256 | 5 | v4/v7 | 0 | UEE | 1393 | 1 | 0 | 1098 |
| `!152` | Lvl | 160x160 | 5 | v3/v6 | 0 | UE | 495 | 0 | 0 | 413 |
| `!153` | U001 | 192x256 | 5 | v4/v7 | 1 | UEL | 831 | 0 | 13713 | 780 |
| `!165` | Lvl | 192x256 | 6 | v4/v7 | 2 | UEL | 115 | 0 | 108 | 398 |
| `!171` | Lvl | 192x256 | 7 | v3/v6 | 2 | UEL | 209 | 0 | 0 | 1770 |
| `!172` | Lvl | 160x160 | 7 | v3/v6 | 2 | UEL | 242 | 0 | 2794 | 178 |
| `!211` | Lvl | 160x160 | 1 | v4/v7 | 1 | EL | 318 | 7 | 428 | 0 |
| `!212` | Lvl | 160x160 | 1 | v4/v7 | 0 | UEEU | 158 | 4 | 8465 | 28 |
| `!213` | Lvl | 128x128 | 1 | v4/v7 | 1 | ELL | 289 | 4 | 203 | 0 |
| `!214` | Lvl | 160x160 | 1 | v4/v7 | 0 | UEEUU | 246 | 2 | 0 | 457 |
| `!215` | U001 | 160x160 | 1 | v4/v7 | 0 | ELEE | 306 | 6 | 7551 | 371 |
| `!221` | Lvl | 160x160 | 2 | v3/v6 | 0 | ELUE | 999 | 6 | 2667 | 56 |
| `!222` | Lvl | 192x256 | 2 | v4/v7 | 0 | UEUUU | 1162 | 5 | 18873 | 5202 |
| `!223` | Lvl | 160x160 | 2 | v4/v7 | 0 | UEUU | 249 | 0 | 572 | 112 |
| `!224` | U001 | 192x256 | 2 | v4/v7 | 1 | ELLL | 573 | 0 | 27671 | 12 |
| `!225` | Lvl | 160x160 | 2 | v3/v6 | 0 | UE | 208 | 0 | 2890 | 88 |
| `!231` | U001 | 192x256 | 3 | v4/v7 | 0 | UEUU | 1393 | 4 | 20553 | 849 |
| `!232` | Lvl | 192x256 | 3 | v4/v7 | 1 | UELUL | 436 | 0 | 31127 | 0 |
| `!233` | Lvl | 160x160 | 3 | v4/v7 | 1 | UEE | 705 | 4 | 8258 | 3962 |
| `!234` | Lvl | 192x256 | 3 | v4/v7 | 1 | UEL | 1830 | 4 | 12217 | 415 |
| `!235` | Lvl | 160x160 | 3 | v3/v6 | 0 | UELU | 71 | 5 | 0 | 5164 |
| `!241` | Lvl | 192x256 | 4 | v4/v7 | 0 | UEUU | 819 | 2 | 13808 | 1262 |
| `!242` | Lvl | 192x256 | 4 | v4/v7 | 0 | LUUUU | 542 | 0 | 18824 | 172 |
| `!243` | Lvl | 192x256 | 4 | v4/v7 | 0 | UEL | 744 | 3 | 25369 | 774 |
| `!244` | Lvl | 160x160 | 4 | v4/v7 | 0 | UELEE | 219 | 1 | 4347 | 1542 |
| `!246` | Lvl | 192x256 | 6 | v3/v6 | 0 | U | 0 | 0 | 1049 | 0 |
| `!251` | Lvl | 192x256 | 5 | v3/v6 | 0 | UEUE | 1386 | 11 | 0 | 971 |
| `!252` | Lvl | 160x160 | 5 | v3/v6 | 0 | UE | 423 | 0 | 0 | 151 |
| `!253` | U001 | 192x256 | 5 | v4/v7 | 1 | UEL | 891 | 1 | 13719 | 862 |
| `!254` | Lvl | 192x256 | 5 | v4/v7 | 1 | UE | 191 | 0 | 37580 | 1232 |
| `!261` | Lvl | 160x160 | 6 | v4/v7 | 2 | UEE | 157 | 0 | 1889 | 503 |
| `!262` | Lvl | 160x160 | 6 | v3/v6 | 2 | UEE | 111 | 0 | 2734 | 411 |
| `!263` | Lvl | 192x256 | 6 | v4/v7 | 1 | UEU | 212 | 0 | 32554 | 492 |
| `!264` | Lvl | 192x256 | 6 | v4/v7 | 2 | UEUUU | 180 | 11 | 0 | 1722 |
| `!265` | Lvl | 192x256 | 6 | v3/v6 | 2 | UE | 93 | 0 | 1071 | 249 |
| `!271` | Lvl | 192x256 | 7 | v3/v6 | 2 | UEL | 60 | 0 | 10403 | 125 |
| `!272` | Lvl | 160x160 | 7 | v3/v6 | 2 | UEL | 242 | 0 | 2817 | 929 |
| `!273` | Lvl | 192x256 | 7 | v3/v6 | 2 | UEL | 316 | 0 | 6148 | 326 |
| `!311` | Lvl | 160x160 | 1 | v4/v7 | 0 | EL | 301 | 6 | 429 | 102 |
| `!312` | Lvl | 160x160 | 1 | v4/v7 | 0 | ULLL | 180 | 7 | 5641 | 441 |
| `!313` | Lvl | 128x128 | 1 | v4/v7 | 1 | EL | 296 | 1 | 145 | 131 |
| `!314` | Lvl | 160x160 | 1 | v4/v7 | 0 | UEL | 296 | 2 | 0 | 328 |
| `!315` | Lvl | 160x160 | 1 | v3/v6 | 0 | ELE | 299 | 0 | 7559 | 453 |
| `!321` | Lvl | 160x160 | 2 | v3/v6 | 0 | EL | 950 | 1 | 2667 | 136 |
| `!322` | Lvl | 192x256 | 2 | v4/v7 | 0 | UELUUEE | 1175 | 6 | 18975 | 5354 |
| `!323` | Lvl | 160x160 | 2 | v4/v7 | 0 | ULLL | 178 | 7 | 5641 | 441 |
| `!331` | Lvl | 192x256 | 3 | v4/v7 | 0 | UEL | 1305 | 5 | 20889 | 84 |
| `!333` | U001 | 160x160 | 3 | v4/v7 | 0 | ELL | 156 | 7 | 5641 | 489 |
| `!334` | Lvl | 192x256 | 3 | v4/v7 | 1 | ELE | 2070 | 0 | 12152 | 584 |
| `!341` | Lvl | 192x256 | 4 | v4/v7 | 1 | ULE | 783 | 2 | 25631 | 119 |
| `!342` | Lvl | 192x256 | 4 | v4/v7 | 0 | LEEEEE | 588 | 0 | 18854 | 746 |
| `!343` | Lvl | 192x256 | 4 | v4/v7 | 0 | UEL | 770 | 0 | 25344 | 249 |
| `!344` | Lvl | 160x160 | 4 | v4/v7 | 0 | UEL | 549 | 0 | 4347 | 226 |
| `!351` | U001 | 192x256 | 5 | v4/v7 | 0 | EL | 1223 | 1 | 0 | 921 |
| `!352` | Lvl | 192x256 | 5 | v4/v7 | 1 | UEL | 722 | 6 | 25631 | 92 |
| `!353` | U001 | 192x256 | 5 | v4/v7 | 1 | ULUE | 787 | 2 | 13712 | 862 |
| `!354` | U001 | 160x160 | 5 | v4/v7 | 0 | ULU | 249 | 2 | 32 | 418 |
| `!361` | Lvl | 160x160 | 6 | v4/v7 | 2 | UEL | 112 | 0 | 2379 | 679 |
| `!362` | Lvl | 160x160 | 6 | v4/v7 | 2 | UEL | 113 | 0 | 2379 | 679 |
| `!363` | Lvl | 192x256 | 6 | v4/v7 | 2 | UEL | 171 | 0 | 5152 | 733 |
| `!371` | Lvl | 192x256 | 7 | v4/v7 | 2 | UEL | 178 | 0 | 6691 | 414 |
| `!372` | U001 | 192x256 | 7 | v4/v7 | 2 | UEL | 273 | 0 | 6148 | 438 |
| `!baseed` | Lvl | 64x80 | 1 | v3/v6 | 0 | UEL | 122 | 0 | 0 | 116 |
| `!baselc` | U001 | 64x80 | 1 | v4/v7 | 0 | UEL | 115 | 1 | 0 | 0 |
| `!baseucs` | Lvl | 64x80 | 1 | v4/v7 | 0 | UEL | 25 | 0 | 0 | 196 |
| `!tutorialed` | Lvl | 96x96 | 1 | v4/v7 | 0 | UE | 134 | 0 | 377 | 0 |
| `!tutoriallc` | Lvl | 160x160 | 4 | v3/v6 | 1 | EU | 127 | 0 | 22267 | 60 |
| `!tutorialucs` | Lvl | 96x96 | 4 | v3/v6 | 1 | UE | 311 | 0 | 809 | 41 |
| `_skirmish1` | Lvl | 160x160 | 4 | v4/v7 | 1 | EULEUL | 680 | 0 | 4906 | 3032 |
| `_skirmish10` | Lvl | 160x160 | 4 | v4/v7 | 1 | UELUEL | 0 | 0 | 2715 | 0 |
| `_skirmish11` | Lvl | 160x160 | 6 | v4/v7 | 2 | EUEL | 268 | 0 | 2817 | 1038 |
| `_skirmish12` | Lvl | 160x160 | 3 | v4/v7 | 0 | EUEL | 587 | 0 | 264 | 742 |
| `_skirmish13` | Lvl | 160x160 | 2 | v4/v7 | 1 | UELUELUEL | 273 | 0 | 3353 | 1444 |
| `_skirmish14` | Lvl | 96x96 | 3 | v4/v7 | 0 | EU | 106 | 0 | 0 | 691 |
| `_skirmish15` | Lvl | 96x96 | 4 | v4/v7 | 0 | EUEL | 68 | 0 | 0 | 0 |
| `_skirmish16` | Lvl | 160x160 | 1 | v4/v7 | 1 | UELUELUELUELUEL | 300 | 0 | 17744 | 0 |
| `_skirmish17` | Lvl | 192x256 | 6 | v4/v7 | 2 | UELUELUE | 106 | 3 | 230 | 1722 |
| `_skirmish18` | U001 | 192x256 | 3 | v4/v7 | 1 | UUELEUEL | 2122 | 0 | 12065 | 584 |
| `_skirmish19` | Lvl | 192x256 | 5 | v4/v7 | 0 | UELUELU | 1036 | 0 | 0 | 3 |
| `_skirmish2` | Lvl | 192x256 | 4 | v4/v7 | 1 | LUEUELUE | 12 | 0 | 20081 | 52 |
| `_skirmish21` | Lvl | 256x256 | 7 | v4/v7 | 2 | LUEUUU | 42 | 0 | 21411 | 352 |
| `_skirmish22` | Lvl | 192x256 | 1 | v4/v7 | 0 | ULUEULEUE | 75 | 0 | 6267 | 414 |
| `_skirmish24` | Lvl | 160x160 | 6 | v4/v7 | 2 | UELU | 0 | 0 | 1640 | 0 |
| `_skirmish25` | Lvl | 160x160 | 1 | v4/v7 | 0 | EULLEUE | 26 | 0 | 5175 | 0 |
| `_skirmish26` | U001 | 160x160 | 1 | v4/v7 | 1 | UUEL | 104 | 0 | 3137 | 1899 |
| `_skirmish27` | U001 | 96x96 | 1 | v4/v7 | 0 | UU | 0 | 0 | 54 | 0 |
| `_skirmish3` | Lvl | 192x256 | 3 | v4/v7 | 1 | UELUEL | 413 | 0 | 31127 | 0 |
| `_skirmish4` | Lvl | 160x160 | 6 | v4/v7 | 2 | UELUEUELUE | 82 | 0 | 22 | 0 |
| `_skirmish5` | Lvl | 192x256 | 5 | v4/v7 | 1 | EUELUELU | 612 | 0 | 13722 | 492 |
| `_skirmish6` | Lvl | 192x256 | 7 | v4/v7 | 2 | UELUEL | 60 | 0 | 6148 | 326 |
| `_skirmish7` | U001 | 160x160 | 3 | v4/v7 | 0 | UELUEUEL | 57 | 0 | 489 | 3151 |
| `_skirmish8` | Lvl | 160x160 | 4 | v4/v7 | 1 | EUEL | 165 | 0 | 10937 | 2207 |
| `_skirmish9` | Lvl | 96x96 | 3 | v4/v7 | 1 | ULE | 130 | 0 | 4222 | 87 |

