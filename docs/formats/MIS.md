# MIS: level mission data (`Levels\*.mis`)

Earth 2150: Escape from the Blue Planet (1999). This file holds a level's header data: map size, total resources,
the 16 player slots with race and start position, and script markers. It also holds the list of pre-placed
objects: trees, stones, artifacts, neutral buildings, units with weapons, player buildings, and bridges. The terrain
itself is in the sibling `.lnd` file ([LND.md](LND.md)).

The layout was checked against **all 109 levels** with [`tools/re/lnd_mis.py`](../../tools/re/lnd_mis.py)
(`python -I lnd_mis.py validate`, `info <level>`, `objects <level>`). Confidence levels are the same as in LND.md:
**confirmed** / **likely** / **unknown**.

## 1. Versions and magic

| Version | Count | Storage in WD |
| --- | --- | --- |
| **v6** | 29 | inline magic `4D 44 00 06` ('M','D',0,6); the WD item has no resource type |
| **v7** | 80 | WD item resource type `0x0700444D`; the data starts after the (stripped) magic |

The magic is handled exactly as for LND (see LND.md §1). Below, offsets are **payload** offsets, measured after the
magic. A v6 MIS always pairs with a v3 LND, and a v7 MIS with a v4 LND. All integers are little-endian.

## 2. Payload layout

### 2.1 Header

v7 offsets are shown. In v6 the 16-byte GUID is replaced by a `u32 len + char[len]` level id (e.g. `!113`,
`!BaseED`, `!TutorialLC`), so every later offset moves by `len − 12`.

From a contributor's IDA notes (2026-10-24), checked against the code and the data: the header reader (`0x568B70`)
reads a string (the mission name, empty in every file), then by version a second string (v6, the level's `.lnd` name)
or 16 bytes (v7), then the fields below. In all 93 v7 files of `Levels.wd` and `Update001.wd` the 16 bytes equal the
WD entry GUID of the `.lnd` with the same name in the same archive (Update001's replaced levels have new GUIDs in both
files). The port pairs `.mis` and `.lnd` by name, which gives the same pairs.

| Offset (v7) | Size | Type | Field | Notes | Conf. |
| --- | --- | --- | --- | --- | --- |
| 0 | 4 | u32 | `reserved0` | always 0: the length of a mission name string that every file leaves empty | confirmed |
| 4 | 16 | u8[16] | `guid` (v7) | A Windows GUID (version-1 UUIDs from 1999, e.g. `…D311A81700A0249D18D4`): the WD entry GUID of the level's `.lnd`, which the engine loads through it | confirmed |
| 20 | 1 | u8 | `mode` | 0, 1 or 2. **2 appears only on Volcanic/Lava-tileset maps**: 21 of 23 such maps have 2, and the exceptions are the empty `!246` and `!263`. 1 and 0 are spread over all tilesets. Possibly a weather/atmosphere/liquid preset (2 = lava?). It is not the mission weather: scripts that call `Snow`/`Rain` run on levels with mode 0 and 1 alike (e.g. `!111` 0, `!211` 1). | unknown |
| 21 | 4 | u32 | `totalResources` | **Equals Σ LND `resources`** in all 109 levels (the editor's "All Resources"). | confirmed |
| 25 | 2 | u16 | `width` | equals LND `W` | confirmed |
| 27 | 2 | u16 | `height` | equals LND `H` | confirmed |
| 29 | 4 | u32 | `const1` | always 1 | unknown |
| 33 | 96 | 16 × `PlayerSlot` | `players[16]` | see §2.2 | confirmed (layout) |
| 129 | 2 | u16 | `const0` | always 0 | unknown |
| 131 | 2 | u16 | `markerCount` = M | 0..12 | confirmed |
| 133 | 8·M | `Marker[M]` | `markers` | see §2.3 | confirmed (layout) |
| 133+8M | … | records | `records` | `u32 len` + `char[len]` (cp1252 text, no NUL), repeated. **A record with len = 0 ends the list, and also the file.** | confirmed |

### 2.2 `PlayerSlot` (6 bytes, 16 slots, index = player number used by records)

| Offset | Type | Field | Conf. |
| --- | --- | --- | --- |
| +0 | u32 | `flags`: bit 0 = **slot active**; bit 1 = slot has pre-placed objects (race locked?); **bits 2-3 = race: 1 UCS, 2 ED, 3 LC**; other bits 0. Values seen: 0, 5, 7, 9, 0xB, 0xD, 0xF. | bit 0 and race: confirmed. bit 1: likely |
| +4 | u16 | `startPos` = `x \| (y << 8)` (cells). **Only meaningful if active.** Inactive slots contain leftover garbage (e.g. `0xFDF9`, `0x4200`). | confirmed |

Evidence:

* In skirmish maps the number of active slots equals the player count in the map name: "(15) Ice-Lands" has 15,
  "(10) Canyon" 10, "( 9) Slow River" 9, "( 2) No way out" 2, and so on.
* All 426 active start positions lie inside the playable area, and in the feature renders each one sits next to
  a resource field.
* The race in bits 2-3 matches the prefix (UCS/ED/LC) of the objects that slot owns in 265 of 282 slots. The
  exceptions are mixed or captured units.
* Bit 1 is set for 279 of 282 slots that own objects, and for only 1 slot that owns none.

Campaign maps usually leave slot 0 inactive, and their scripts also use slots that are inactive here: 54
inactive slots own objects. Skirmish maps start at slot 0.

**Base worlds** (`!BaseUCS`, `!BaseED`, `!BaseLC`, 64×80, the campaigns' main bases) **[confirmed]**: all three slots
1–3 are active, but only the owner's slot has objects (UCS slot 1, ED slot 2, LC slot 3: its base, plus scenery). The
other two slots are bare start positions, where units of another campaign arrived by transporter (ED mission 233 opens
`!BaseUCS` as a mission, see [ECO.md](ECO.md#campaign-flow)). `!BaseLC` has one marker: marker 0 is where the LC
hero stands (the LC base script makes the unit there script unit 0).

### 2.3 `Marker` (8 bytes)

| Offset | Type | Field | Conf. |
| --- | --- | --- | --- |
| +0 | u32 | `id`: 0..M−1. Contiguous in 107 of 109 files; only the order varies. | confirmed |
| +4 | u32 | `x \| (y << 8) \| (layer << 16)`; layer 0 = surface, 1 = underground. All 25 layer-1 markers lie on tunnel cells. | confirmed |

Markers are numbered map points, presumably referenced by the mission scripts (`Scripts.wd`, `.eco`) **(likely)**.
Skirmish maps have none.

## 3. Record grammar

Every record is one ASCII line. Three shapes occur in the 48 543 records:

```text
object   := I { ", " I }x8  " " typespec          (9 ints)   40 447 records
building := I { ", " I }x12 " " typespec          (13 ints)   5 850 records
bridge   := "bridge " ID " " I ", " I ", " I ", " I ", " I     2 246 records
typespec := ID [ " # " ID { " " ID } ]
I        := -?[0-9]+
ID       := [A-Za-z0-9_]+
```

Example records:

```text
93, 19, 0, 192, 0, 100, 0, 0, -1 PA_TREE14
100, 25, 0, 128, 2, 100, 0, 0, -1 EDUST1 # EDWCA1
103, 67, 0, 64, 8, 100, 0, 0, -1 UCSU4L3 # UCSWDMR2 UCSWSSR3
98, 23, 0, 128, 2, 100, 0, 0, -1, -1, -1, -1, -1 EDBRC
100, 19, 0, 192, 3, 100, 0, 100, -1, 103, 19, 99, 21 LCLASERWALL
70, 70, 0, 0, 4, 25, 0, 0, -1, -1, -1, -1, -1 EDBAB # EDBANNERB
bridge N2BRIDGE4 131, 64, 64, 3541, -1
```

### 3.1 Object / building integer fields

| # | Field | Values observed | Conf. |
| --- | --- | --- | --- |
| 0 | `x` (cell) | `0 ≤ x < W` (all inside) | confirmed |
| 1 | `y` (cell) | `0 ≤ y < H` | confirmed |
| 2 | `layer` | 0 surface, 1 underground (all 894 layer-1 objects lie on LND tunnel cells; their types and the tunnel entrance pairs are in [LND.md §2.6.2](LND.md#262-tunnel-entrances)) | confirmed |
| 3 | `heading` | an angle with 256 units per turn (as in the MSH format). Only 0/64/128/192 occur, because the editor rotates in 90° steps. See §3.4 for the direction. | likely |
| 4 | `player` | slot index 0..10 (16 possible). Neutral objects (`PA_*`, `NE*`, `EDWALL*`) use 0. | confirmed |
| 5 | `hp` | percent: 100 normally, 25 on 4 damaged buildings, **0 on all `NEA*` artifacts** (meaning there unknown) | likely |
| 6 | `kills` | always 0. The engine clamps it to 0..1020 and stores it as the entity's kill counter (`+0xC0`), from which experience levels come ([PAR.md](PAR.md#experience-and-banners)) | confirmed (code) |
| 7 | `u7` | 0, except 100 on 26 `LCLASERWALL`. A percentage: clamped to 0..100 and stored as `u7 × 1024 / 100` in a word at entity `+0xA2`, limited by a value of the entity's type; what that word drives was not traced | confirmed (storage), unknown (meaning) |
| 8 | `u8` | always −1; clamped to −1..2 | unknown |
| 9, 10 | `linkA` (x, y) | buildings only. −1,−1 = none. | confirmed |
| 11, 12 | `linkB` (x, y) | buildings only. −1,−1 = none. | confirmed |

The record parser (`0x479420`; from a contributor's IDA notes, 2026-10-24, checked against the code) also clamps
`layer` to at most 1 and `hp` to 0..100 (hit points = maximum × `hp` / 100), and skips a record whose `player` is
outside 0..15 or whose type is unknown. The port: its loader takes fields 6–8 as read and ignores them; only field 6
would matter, for a mod level that gives units kills.

**Links** (all 1616 resolve to the position of another record in the same file, **confirmed**):

| Building | Linked to |
| --- | --- |
| `LCLASERWALL` | `LCLASERWALL`: the neighbouring wall posts (up to 2) |
| `UCSBTE` | `UCSBTE`: the teleporter partner |
| `LCBSB` | `LCBPP`: the parent power plant |
| `UCSBPR` | `UCSBPP`: the parent power plant |
| `EDBSI` | `EDBBC` |
| `UCSBPC` | `UCSBPB` |

### 3.2 `typespec`

* The first ID is the object type, i.e. an entry id in `Parameters\EARTH2150.par`. **All 329 distinct IDs used
  in MIS records exist in the PAR file**, and 227 are also mesh file names (`meshes\<ID>.msh`). Use the PAR
  entity's `Mesh` field to resolve the mesh ([PAR.md](PAR.md), "Mesh references").
* `# A B C` lists the add-ons mounted on the object:
  * units: weapons or turrets per slot, e.g. `EDUST1 # EDWCA1`, `UCSU4L3 # UCSWDMR2 UCSWSSR3`, or
    `UCSUBS3 # UCSWDHP1 UCSWSSP1 UCSWSSR1` (up to 3 add-ons);
  * buildings: a banner (`EDBANNERB`).
* Common prefixes:
  * `PA_TREE*` / `PA_STONE*`: passive scenery (33 k records);
  * `NEA*`: pick-up artifacts (ammo, energy, max HP, money, shield, show map; 674 records in 14 campaign levels and
    `_Skirmish1`; their `player` field is 0 like other neutral objects). The remake places them in the simulation without a player; their
    rules and pickup are in [ECO.md](ECO.md#artefacts);
  * `NEB*`: neutral buildings and ruins (walls, city, pyramids);
  * `NEX*`: wrecks and trash;
  * `ED*` / `UCS*` / `LC*`, with `…B…` for buildings, `…U…` for units and `…W…` for weapons.

### 3.3 Bridge records

`bridge <TYPE> x, y, heading, height, part`. Types include `N1BRIDGE*`, `N2BRIDGE*`, `EDBRIDGE*` and `UCSBRIDGE*`
(suffix 4 = span segment, 6/7 = left/right end, 1/2 = narrow bridge end/span, and others).

| Field | Meaning | Conf. |
| --- | --- | --- |
| `x`, `y` | cell | confirmed |
| `heading` | the same 256-per-turn angle as objects | confirmed (scale) |
| `height` | absolute deck height in LND 8.8 height units. It is always at least 88 above the LND water level of the cell (median +208) and a median of +277 above the terrain. | confirmed |
| `part` | −1 = span; 0 / 1 = north / south end of a bridge running along y; 2 / 3 = west / east end of a bridge running along x | likely |

A two-lane bridge consists of two parallel rows of records. Example from `!131` along y: the x=59 lane has
headings `0, 192…, 128` and the x=60 lane has `0, 64…, 128`; each row has its own end parts 0 and 1.

### 3.4 Heading direction (likely)

Bridges follow one consistent pattern in both orientations:

* The north end piece has heading 0 and the south end piece 128.
* For y-running bridges, the west lane has 192 and the east lane 64.
* For x-running bridges (`!153`), the north lane has 0 and the south lane 128.

So **heading increases clockwise when viewed from above with north (−y) up**, and 0 most likely faces north
(−y), 64 east (+x), 128 south (+y), 192 west (−x). This assumes the bridge pieces face outward. The alternative
(inward-facing, which shifts everything by 180°) cannot be excluded without an in-game check.

EarthTool's footprint analysis (`heading >> 6 == 1` is the identity rotation of a mesh footprint) indicates that a
mesh's native, unrotated orientation corresponds to heading 64.

## 4. Loader checklist (C#)

1. Read the `.mis` that has the same name as the `.lnd`. Apply the archive override order:
   `Levels.wd` < `Update001.wd` < … (Update001 adds `_Skirmish26` and `_Skirmish27`).
2. Strip or derive the magic (§1). Parse the header and assert `width/height == LND W/H`.
3. Players: use only slots with `flags & 1`. Race = `(flags >> 2) & 3`; start = `(pos & 0xFF, pos >> 8)`.
4. Records: split on the record shapes in §3. Do not split on spaces blindly, because the `#` add-on list uses
   spaces. Stop at the first `len == 0`, which must be at the end of the file.
5. Place objects at cell `(x, y)` on `layer`, with yaw = `heading · 360/256` degrees clockwise (§3.4). Object
   height = terrain height at `(x, y)`: LND `height / 256` on layer 0, or the underground floor
   (`0x0800 / 256 = 8.0`, per EarthTool) on layer 1. Tunnel entrances come as pairs on both layers at the same cell
   (`EDBEN1` + `EDBEN2`, `UCSBEN1` + `UCSBEN2`); together they connect the layers. Markers carry a layer too (§2.3);
   scripts read it with `GetPointZ` and pass it back as the `z` argument of `GetUnit`, `CommandMove` and
   `IsPointLocated` (see [ECO.md](ECO.md#layers-underground)).

## 5. Open questions

* What `mode` means. `const1`, `const0`, `reserved0`, and record fields 6-8 are constant (except field 7 on laser
  walls).
* What bit 1 of the player flags does in the engine. Player colours, alliances and money are not in the MIS;
  they presumably come from the mission scripts or game setup.
* What `hp = 0` means on artifacts. The exact rule for bridge type suffixes.
* Whether heading 0 means north or south (§3.4), and whether objects sit on the vertex or the cell centre (LND §2.3).
