# PAR: game rules (`Parameters\EARTH2150.par`)

`EARTH2150.par` holds the game rules of Earth 2150: Escape from the Blue Planet (EFTBP). Every unit, building,
weapon, projectile, effect, map object, sound pack and engine parameter is defined here, together with the research
tree. The engine refers to entities by name (e.g. `EDUST1`) or by a numeric type id (see [Type ids](#type-ids-and-updnumtxt)).

| Location | Size | WD flags | Notes |
| --- | --- | --- | --- |
| `Parameters.wd` → `Parameters\EARTH2150.par` | 292,472 B | Compressed, Resource (0x99), Guid `fae2b320-a899-11d3-…` | original 1.0 data |
| `Update001.wd` → `Parameters\EARTH2150.par` | 294,350 B | same, Guid `d0496900-2653-11d4-…` | **patched version; the one the game uses** |

`GameFileSystem` mounts `UpdateNNN.wd` after the base archives, so `fs.Read("Parameters\\EARTH2150.par")` returns
the patched file. Update001 also replaces `objdef.txt`, `objdef-full.txt` and `updNum.txt`.

Code: `src/Earth2150.Formats/Par/` (`ParDatabase`, `ParEntity`, `ParResearch`, `ParValue`, `UpdNumFile`, `ObjDefFile`).

## Parser status

| Check | Base (1.0) | Patched (Update001) |
| --- | --- | --- |
| Groups / entities / research | 427 / 1318 / 225 | 435 / 1324 / 225 |
| Raw layer: re-encoding all entities and research gives the exact file bytes | yes | yes |
| Typed EarthTool model available | 1318 (100 %) | 1324 (100 %) |
| …of which layout identical to EarthTool (TMP) | 1314 | 1320 |
| …of which adapted (EFTBP Repairer) | 4 | 4 |
| EarthTool `ToByteArray()` of every exact model equals the file bytes | 1314/1314 | 1320/1320 |
| `updNum.txt` names and ids match the computed type ids | n/a | 1324/1324 |
| `objdef.txt` loadouts: weapon fits slot by plug/slot bit test | n/a | 100/100 mounts, 19/19 sub-mounts |
| Research ids referenced by entities/research that do not exist | 0 | 0 |

### Does EarthTool.PAR read EFTBP?

Not on its own. `EarthTool.PAR.Services.ParameterReader` stops with `EndOfStreamException` on both EFTBP files.
EarthTool was written against The Moon Project (TMP) and Lost Souls. Its `GameExpansion` enum (which contains
`EscapeForTheBluePlanet`) is not used anywhere. Hex inspection and a schema-free walk of the file (below) show that
EFTBP uses the same container, the same research layout and the **same per-class field layout as TMP for every class
except `Repairer`**:

* EFTBP Repairer: 44 fields (19 Equipment + 25), TMP: 48 (19 + 29). EarthTool reads 4 extra ints. That shifts the
  stream, so every later entity is misread and the read eventually runs past the end of the file.

How the code handles this (`EarthToolBridge`):

1. Every entity is parsed **generically**, because each entity carries its own list of field types (string or
   int). This needs no schema, so it always succeeds and is lossless.
2. For each entity, the matching EarthTool class is picked (same switch as `EntityFactory`). Its exact field layout
   (string/int pattern and the positions of the `-1` reference markers) is found by serializing a probe instance.
   The raw fields are checked against that layout.
3. If the layout matches, the entity is re-encoded and handed to EarthTool's `EntityFactory`, so the typed models are
   EarthTool's own classes. An EFTBP Repairer is first padded to the TMP layout (see [Repairer](#repairer-eftbp-specific)).
4. If nothing matches, the typed model is `null` (`ModelStatus.Unavailable`) and the raw fields are still available.

The pre-check in step 2 is required. `BinaryExtensions.ReadParameterStringRef` uses `Debug.Assert` on the reference
marker, and in .NET a failed `Debug.Assert` with no debugger attached ends the process (`Environment.FailFast`).
Debug builds of EarthTool.PAR compile that assert in.

## Container layout

All values are little endian. A "string" is an int32 byte length followed by that many bytes. EFTBP strings are pure
ASCII and are decoded as Latin-1.

```text
[optional WD info header: FF A1 D0, flags byte, int32 resource type 0x99, GUID(16)]   // only in the framed/on-disk form
char[4]  "PAR\0"
int32    0x99                       // version / resource type
int64    groupCount
group[groupCount]:
    int32  faction                  // 0 Neutral, 1 UCS, 2 ED, 3 LC
    int32  groupType                // see below
    int32  entityCount
    entity[entityCount]:
        string name
        int32  n,  int32 requiredResearch[n]       // research ids, all must be completed
        int32  m,  bool  fieldIsString[m]           // 1 byte each
        field[m]: string if fieldIsString[i] else int32
int64    researchCount
research[researchCount]:
    int32 id, int32 faction, int32 campaignCost, int32 skirmishCost, int32 campaignTime, int32 skirmishTime,
    string name, string video, int32 type, string mesh, int32 meshParamsIndex,
    int32 n, int32 requiredResearch[n]
```

* For typed groups (`groupType` 1–6), field 0 is the 32-bit class id. Typeless groups (7–10) have no class id.
* A reference to another entity is stored as `string name` + `int32 -1` (two fields). A plain string such as `Mesh`
  has no marker.
* `Parameter` entities (group 10) are free-form lists. Some of their ints are IEEE floats, e.g. `0x3DCCCCCD` = 0.1
  (`ParValue.AsFloat`).

### Group types and entity kinds (patched file)

| groupType | Name | Entity kinds (class id) | Count |
| --- | --- | --- | --- |
| 1 | Vehicle | Vehicle `0x00C00101` (90), Builder `0x02C00101` (2), Harvester `0x04C00101` (6), Sapper `0x08C00101` (4), SupplyTransporter `0x01C00101` (3) | 105 |
| 2 | Cannon | Weapon/turret `0x00000102` | 169 |
| 3 | Missile | Missile `0x00010401` (projectiles, incl. weather lightning/meteors) | 68 |
| 4 | Building | Building `0x00010101` | 90 |
| 5 | Special | Passive `0x201` (223), BuildPassive (21), TransientPassive (40), Artifact (15), Explosion (172), ExplosionEx (9), MultiExplosion (31), Smoke (45), FlyingWaste (23), WallLaser (1), BuilderLine (1), Mine `0x801` (1), UpgradeCopula `0x1002` (6), Platoon (15), StartingPositionMark (2), Building/Resource/UnitTransporter (1/6/3) | 645 |
| 6 | Equipment | Equipment `0x2` (1), Repairer `0x202` (4), ContainerTransporter `0x402` (2), OmnidirectionalEquipment `0x802` (27: radar, banner, screamer, shield emitter…) | 34 |
| 7 | ShieldGenerator | SMALL/MEDIUM/BIGGEN{ED,UCS,LC} | 9 |
| 8 | SoundPack | SoundPack (105), TalkPack `TALK_*` (18), PlayerTalkPack `PLAYERTALK_*` (3) | 126 |
| 9 | SpecialUpdatesLink | named pointers to the first entity of a range | 19 |
| 10 | Parameter | engine parameters | 89 |

`ParEntityKind` names these kinds and `ParCategory` groups them (Unit, Building, Weapon, Equipment, Projectile,
Effect, MapObject, Marker, Audio, Config). EFTBP has no `TransporterHook` entities.

## Type ids and `updNum.txt`

`updNum.txt` lists every entity as `NAME = HEX`. The value is `(groupIndex << 16) | indexInGroup`: `EDUBU1 = 0`,
`UCSUBU1 = 10000`, `EDUST2 = 50001`, ... up to `__WEATHER_METEOR_FIRST__ = 1B20012`. The file is generated from the PAR.
All 1324 entries match `ParEntity.TypeId`. The id depends on entity **order**, so the base and patched files give
different ids for the same name (8 groups were added in Update001). Level and mission files that store numeric ids
must be resolved against the patched PAR. `ParDatabase.FindByTypeId(uint)` does this lookup.

The engine also relies on order in other places. `SpecialUpdatesLink` entities point at the first member of a run of
consecutive entities, for example `__FIRST_EXPERIENCE__ → EXPERIENCE_PARAM0`, `__PLATOON_FIRST_ED__ → PLATOON_ED1`,
`__FIRST_MESHBUTTON_PANEL__ → MESHB_P_DEFAULT`, `__WEATHER_LIGHTNING_FIRST__ → WEATHER_LIGHTNING_FIRST`.
`InteractableEntity.ViewParamsIndex` is an index into the `MESHB_P_*` / `MSHB_C_*` runs. These hold the camera
parameters for the rotating 3D icon in the build panels. Examples: `UCSUSL1` = 21 → `MSHB_P_UCSU_Small`,
`EDBHQ` = 7 → `MSHB_P_EDB2x2`.

## Field meanings

Property names are EarthTool's (`EarthTool.PAR.Models.*`). Confidence is for EFTBP:
**H** = layout proven by round trip and values are consistent; **M** = plausible from the data; **L** = guess.
The layout itself (which field is where) is proven for every class. Only the *meaning* below carries a confidence.

### Common (`InteractableEntity`, all typed entities)

| Field | Meaning | Conf. |
| --- | --- | --- |
| `Mesh` | mesh name; file is `meshes\{Mesh}.msh` | H |
| `ShadowType` | 6 tank, 7 aircraft ("AntyG"), 9 building, 10 cannon/equipment, 11 amphibious, 12 ship, 0 none | H |
| `ViewParamsIndex` | index into the `MESHB_P_*`/`MSHB_C_*` parameter runs (build-panel icon camera) | H |
| `Cost` | price in credits | H |
| `TimeOfBuild` | production time (light tank 600, heavy 1200, buildings 500; unit unknown) | H (unit L) |
| `SoundPackId`, `SmokeId` (hit smoke), `KillExplosionId`, `DestructedId` (wreck entity `NEX*`) | references | H |

### Destructible (`DestructibleEntity`: units, buildings, projectiles, effects, map objects)

| Field | Meaning | Conf. |
| --- | --- | --- |
| `HP` | hit points | H |
| `HpRegeneration` | HP regenerated every **16 ticks** (LC units and buildings 1, others 0; the code adds it when the tick counter's low four bits are 0) | V |
| `Armor` | only 0/25/50/75 occur; percent reduction of non-energy hull damage, per projectile, rounded down, see [Combat model](#combat-model-damage-shields-heat-disabling) | V |
| `CalorificCapacity` | laser heat a unit takes before it explodes (units 80–500, small towers 5000–10000, buildings 30000); it explodes once the heat exceeds it | V |
| `DisableResist` | the unit is disabled while its electronics damage (ion, electro) exceeds it (units 200–600, buildings 500) | V |
| `StoreableFlags`, `StandType` | engine flags. `StoreableFlags` bit 1 is set on every LC entity (and some ED/UCS construction stages): their electronics recover from the cap of 1024 by themselves, see [Combat model](#combat-model-damage-shields-heat-disabling). `StandType` units 1 "Accurate", buildings 0 | V (bit 1) / M |

### Units and buildings (`EquipableEntity`)

| Field | Meaning | Conf. |
| --- | --- | --- |
| `SightRange` | sight level: 2 (ED ground units, all buildings, builders, harvesters, transporters) or 4 (UCS/LC combat units, ED aircraft and ships); not cells, see [Sight](#sight-fog-of-war) | M (unit M) |
| `TalkPackId` | unit voice set (`TALK_ED_TANK` …) | H |
| `ShieldGeneratorId` + `MaxShieldUpgrade` | default shield generator and maximum upgrade (0 small, 1 medium, 2 big, -1 none) | H |
| `Slot1Type`…`Slot4Type` | hard-point connector masks (see [Connectors](#connectors-slots-and-plugs)) | H |

### Vehicles (`Vehicle`)

`SoilSpeed, RoadSpeed, SandSpeed, BankSpeed, WaterSpeed, DeepWaterSpeed, AirSpeed` are **movement delays: lower is
faster, 0 = cannot enter** (H). Evidence: road < soil for every tracked unit; each chassis upgrade lowers the values
(`EDUST1` 12/10 → `EDUST2` 10/9); hover units (LC, ED amphibious) use one value everywhere and ships only have water
values. Aircraft have 19 on every ground terrain and their real speed in `AirSpeed` (7 or 10). `ObjectType` flags:
1 Mech (UCS walkers), 2 Rotor, 4 Engine/jet, 8 Amphibia/hover, 0x10 Naval, 0x20 Aircraft (M). Exposed as `ParMovement`.

`Builder`, `Harvester`, `Sapper`, `SupplyTransporter` add work parameters and animation frame ranges (H for layout).
Examples: `Harvester.ContainerCount/TicksPerContainer`, `Sapper.MineId/MaxMinesCount`, `SupplyTransporter.AmmoCapacity`,
`Builder.RoadBuildTime/TrenchBuildTime/TunnelBuildTime`. Vertical transporters (orbital resource ships `*UTO1`,
unit transporters `*UTA1`, the LC building transporter `LCUBU`) have one `VehicleSpeed`.

### Buildings (`Building`, 82 fields)

Same meaning as in TMP and consistent with the data (H): `BuildingType` (1 PowerPlant, 2 SolarPower, 6 Factory, 9 Mine,
10 Refinery, 13 HQ, 16 Teleport, 17 SDI …), `BuildingTabType` (0 production, 1 economy, 2 defence, 3 other; -1 for LC),
`InitCannonId1-4` (built-in tower weapons), `CopulaId` (foundation/dome entity), `UpgradeCopulaSmallId/BigId`,
`BuildLCTransporterId` (LC buildings are delivered by `LCUBU`), `NeedPower`, `PowerLevel`, `PowerTransmitterRange`,
`ConnectTransmitterRange`, `SlaveBuildingId` + `MaxSubBuildingCount` (LC power plant → solar batteries `LCBSB`),
`ResourceInputOutput` (mine: 1 output container, refinery: 0x10 input container), `TickPerContainer`, `ContainerId`,
`ContainerSmeltingTicks`, `ResourcesPerTransport`, `TransporterId`, building-weapon fields, `LaserId`
(laser-wall segment), `SpaceStationType`.

The underground ([LND.md §2.6](LND.md#26-tunnel-u8-the-underground-layer)):

* `BuildingTunnelNumber` is 32 on most ED buildings and 24 on most UCS buildings. It is 0 on LC buildings, mines,
  shipyards, towers, landing zones, the teleporter and the construction stages. It is the tunnel profile of the room
  under the building, `Tunnels.atd` family "ED 1" or "UCS 3" (H for entrances, M otherwise).
* `BuildingType` 25 `TunnelEntrance` (`BuildingTabType` other) marks `EDBEN1`/`EDBEN2` and `UCSBEN1`/`UCSBEN2`. They
  are the surface and underground halves of a lift, consecutive in the rules (H).
  * The `*BEN1` halves need no research.
  * The `*BEN2` halves require a never-researchable topic: the engine places them itself.
  * LC has no entrance.

### Weapons (`Weapon`, group Cannon, 37 fields)

| Field | Meaning | Conf. |
| --- | --- | --- |
| `PlugType` | connector mask the weapon needs | H |
| `SlotType` | sub-slot on top of the weapon (e.g. heavy cannon `EDWHC2` with 0x800 carries `EDBANNER` or `EDWSR2`) | H |
| `MaxAlphaPerTick`, `MaxBetaPerTick`, `AlphaMargin`, `BetaMargin`, `BarrelBetaType/Angle` | turret turn rates and limits | M |
| `BarrelCount` | barrels; how many fire per shot depends on `FireType` | H |
| `AmmoId` → Missile entity, `AmmoType` (= missile type) | projectile | H |
| `TargetType` | 1 = can also engage air (chain guns, rockets, SDI); 0 = ground only (lasers, cannons, plasma, sonic). EarthTool calls 1 "Ground", which is misleading here | M |
| `RangeOfFire` | range (4–10, probably cells; artillery 17 and 32) | H (unit M) |
| `RangeOfSight` | sight level of the weapon (2–4), see [Sight](#sight-fog-of-war) | H (unit M) |
| `FireType` | barrels fired per shot: 0 Single (one, alternating), 1 Full (all), 2 Half (half of them) | V (see [Combat model](#combat-model-damage-shields-heat-disabling)) |
| `ShootDelay` | ticks between shots (lasers 0: the beam duration, missile `TimeOfShoot`, sets the cadence) | H |
| `MaxAmmo`, `ReloadDelay` | ammunition weapons: rounds carried (refilled by supply transporters and supply centres, see [Repair and supply](#repair-and-supply)); `ReloadDelay` 0 (ED/LC) or 4 (UCS) has no visible role. Energy weapons: battery charges, one recharged every `ReloadDelay` ticks | M |
| `NeedExternal` | 1 = needs ammunition supply (bullets/rockets/bombs), 0 = energy weapon with a recharging battery | M |
| `BarrelExplosionId` | muzzle flash effect | H |

### Projectiles (`Missile`, 36 fields)

`Type` (1 laser, 2 SDI laser, 3 electric, 4 machine gun/cannon, 6 rocket, 8 sonic, 10 grenade (EarthTool:
DropBomb), 11 bomb, 13 plasma, 14 super plasma, 15 lightning, 16 meteor), `RocketType` (guidance), `Speed`, `PlusRangeOfFire`, `HitType` (0 direct,
1 area) + `HitRange` (in cells), `TypeOfDamage` (2 for bullets/rockets/bombs, 5 for lasers/electro/sonic/plasma/ion, 3 for the LC
plasma artillery; EarthTool flags NoArmour 1 / NoShield 2 / KillShield 4, meaning physical damage bypasses shields and
energy damage ignores armour and hits shields; V, see [Combat model](#combat-model-damage-shields-heat-disabling)),
`Damage` (H), `ExplosionId`. What a hit does depends on `Type`: lasers heat, ion balls disable, electro bolts damage and
jam, everything else damages the hull.

### Equipment

* `OmnidirectionalEquipment`: radar range `LookRoundRange`, `BannerAddExperienceLevel`, `RegenerationHPMultiple`,
  `ShieldReloadAdd` (H layout, M meaning). Like every equipment it also has a sight level `RangeOfSight` (radars
  `EDRADAR1-3` 6, banners 3, others 2–3). `LookRoundRange` grows with the upgrade level (radar 3/4/5, banner 2/3,
  shadow/screamer 1/2/3), so it is most likely the effect radius in the same levels.
* `ContainerTransporter`: harvester/transport container animations.
* `ShieldGenerator` (typeless): `ShieldCost`, `ShieldValue` (shield points, taken one per damage point), `ReloadTime`
  (ticks per regained point), `ShieldMeshName` (`NEMPS1-3`); V. `language.lan` names the generators by a third of
  `ShieldValue` (ED/UCS 200/400/600 "PSU", LC 400/800/1200); the code does not use that number, see
  [Combat model](#combat-model-damage-shields-heat-disabling).

#### Repairer (EFTBP-specific)

EFTBP layout after the 19 Equipment fields:

| # | Field | Conf. |
| --- | --- | --- |
| 19 | `RepairerCapabilities` (31 = repair units+buildings, convert units+buildings, repaint; 63 adds upgrade) | H |
| 20–22 | `RepairHPPerTick`, `RepairElectronicsPerTick`, `TicksPerRepair` (meaning: HP and electronics per repair step, ticks per step, M; see [Repair and supply](#repair-and-supply)) | H |
| 23–24 | `ConvertTankTime`, `ConvertBuildingTime` (50/50 → 25/20 for the level-2 repairer) | M |
| 25 | `RepaintTankTime`? (100 → 70). It could also be `UpgradeTankTime`; the exe has both `CommandRepaint` and `CommandUpgrade` | L/M |
| 26–43 | animation frames: repair, convert, repaint (start/work/end × start/end) | H |

TMP adds `ConvertHealthyTankTime`, `ConvertHealthyBuildingTime`, `RepaintBuildingTime` and `UpgradeTankTime`. The
adapter sets these to 0 and puts field 25 into `RepaintTankTime`. Raw `Fields[25]` always holds the original value.

### Sight (fog of war)

Sight is given in small **levels**, not cells: chassis `SightRange` (2 or 4, see above), weapon `RangeOfSight`
(2–4) and equipment `RangeOfSight` (radars 6). Mission scripts use the same scale: every `ShowArea` call seen when
running the campaign scripts for ten minutes passes a range of 1–4 (e.g. `ShowArea(4, 119, 193, 0, 2)` in `!222`),
which would be uselessly small in cells.

The remake maps a level to **4 cells** (`VisionGrid.CellsPerSightLevel`). 4 is the smallest integer factor at which
every direct-fire weapon sees at least its own `RangeOfFire`: chain guns (range 6, level 2) see 8, rockets and heavy
cannons (range 8–10, level 3) 12, long-range rockets (range 10–11, level 4) 16, the LC heavy cannon (range 12,
level 3) exactly 12. Only artillery outranges its sight (ship rockets range 17, heavy artillery `EDWHR1` range 32,
both level 3–4), so it needs spotters, which fits the original's design. With a factor of 3, weapons of range 7–8 at
level 2 could not see their targets.

`RulesAdapter` computes a unit's or building's sight radius as the highest level of its chassis and every mounted
weapon and equipment, at least 2, times 4, plus 2 cells for aircraft. Typical results: ED tanks 8 cells (12 with
rockets or a heavy cannon), UCS and LC units 16, buildings 8 (more with tower weapons), ED radars 24.
`LookRoundRange` (radar 3/4/5) is not used yet. Confidence: M (consistent with all data, not verified against the
original engine).

### Map objects, effects, markers

`Passive` (trees `PA_TREE*`, stones, wrecks `NEX*`, debris `NEXTRASH*`, neutral buildings `NEB*`), `Artifact` (`NEA*`
pick-ups: `ArtifactMask` + `ArtifactParam` + `RespawnTime`), `Explosion`/`MultiExplosion` (sub-explosion timelines),
`Smoke` (up to 3 meshes plus timing), `FlyingWaste` (debris), `Mine`, `Platoon` (`PLATOON_{ED,UCS,LC}1-5`),
`StartingPositionMark` (`EDSSTART_POS`, `MARKPOINT`). All have H layouts. Their meanings follow EarthTool and are
mostly irrelevant to game rules.

`Passive.PassiveMask` classifies the map objects (H, consistent over all passive entities):

| Mask | Objects |
| --- | --- |
| 0x2 / 0x4 | ED / UCS wall segments (`EDWALL0-5`, `UCSWALL`, and their `*ANIMWALL*` construction stages) |
| 0x402 | neutral walls (`NEBWALL0-5`, `NEBWALL10-15`) |
| 0x8 / 0x10 | trees / stones |
| 0x20 | containers (`CONTAINER`, `SPACE_CONTAINER`) |
| 0x40 | `PA_MIS_HR1-4` (mission objects) |
| 0x80 | wrecks (`NEX*`) |
| 0x100 | bridge pieces (`EDBRIDGE*`, `UCSBRIDGE*`, `N1BRIDGE*`, `N2BRIDGE*`, and their construction stages) |
| 0x400 / 0x8400 | neutral buildings (`NEB*`) / debris (`NEXTRASH6-8`) |

### Builder works: walls, bridges, laser fences

Only two `Builder` entities exist in EFTBP, `EDUBU1` and `UCSUBU1` (LC has no builder vehicle):

| Field | EDUBU1 | UCSUBU1 | Meaning |
| --- | --- | --- | --- |
| `WallId` | `EDWALL0` | `UCSWALL` | wall segment (H) |
| `BridgeId` | `EDBRIDGE1` | `UCSBRIDGE1` | first of the 7 bridge pieces, which follow it by type id (H) |
| `TunnelNumber` | 36 | 28 | profile of the tunnels the builder digs: `Tunnels.atd` families "ED 2" (36-39) and "UCS 4" (28-31), see [LND.md](LND.md#261-tunnel-ids-profiles-and-textures) (M) |
| `RoadBuildTime`, `FlatBuildTime`, `TrenchBuildTime`, `TunnelBuildTime` | 100, 50, 50, 50 | same | work per cell (probably ticks, like `TimeOfBuild`; M) |
| `AnimBuildObject*`, `AnimDigNormal*`, `AnimDigLow*`, `DigSmokeId` | frame ranges, `SMOKE_BUILDER` | | builder animations while building / digging (H layout) |

The original builder commands in `language.lan` are `translateCommandWall` "Mauer", `translateCommandBridge1` "Schmale
Brücke", `translateCommandBridge2` "Breite Brücke", `translateCommandFlatten` "Land einebnen", `translateCommandTrench`
"Graben" and `translateCommandTunnel1/2` "Enger/Breiter Tunnel". There is no road command: `RoadBuildTime` is most
likely a leftover of the shared engine.

**Walls.** All are passive objects without research requirements:

| Entities | Mesh | HP | Armor | Cost | Time | Construction stage (`WallCopulaId`) |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| `EDWALL0-5` | `EDBW0-5` | 300 | 50 | 10 | 50 | `EDANIMWALL0-5` → `EDBBW0-5` (41-frame class C animation = build progress) |
| `UCSWALL` | `UCSBW` | 300 | 50 | 10 | 50 | `UCSANIMWALL` → `UCSBBW` |
| `NEBWALL0-5`, `NEBWALL10-15` | `NEBW*` | 100 | 0 | 10 | 50 | none (level scenery) |

The six ED walls are the variants of one wall that connects to its four orthogonal neighbours. The levels place them
consistently (1,260 segments, MIS headings 0 north, 64 east, 128 south, 192 west):

| Variant | Neighbours | Heading by neighbour set |
| --- | --- | --- |
| `EDWALL0` post | none | 64 |
| `EDWALL1` end | one | W 64, N 128, E 192, S 0 |
| `EDWALL2` straight | opposite pair | N+S 0, E+W 64 |
| `EDWALL3` corner | adjacent pair | N+W 64, N+E 128, E+S 192, S+W 0 |
| `EDWALL4` T | three | N+S+W 64, N+E+W 128, N+E+S 192, E+S+W 0 |
| `EDWALL5` cross | four | (unused by the levels) |

Each further 64 turns the native piece a quarter clockwise. UCS walls are a single block per cell; the levels also chain
them diagonally.

**Bridges.** `EDBRIDGE1-7` / `UCSBRIDGE1-7` (HP 3000, cost 50, time 100, construction stages `EDANIMBRIDGEn` →
`EDBBBRn` with a 61-frame class C animation) and the neutral `N1BRIDGE1-7` / `N2BRIDGE1-7` (no construction stage).
The 2,246 MIS bridge records show the roles of the seven pieces:

| Piece | Role | Heading |
| --- | --- | --- |
| 1 | narrow (one-lane) bridge end | outwards (north end 0, south end 128, ...) |
| 2 | narrow span | 0 on bridges along y, 64 along x |
| 4 | wide (two-lane) span, one per lane | towards the lane's outer side (its railing) |
| 6 / 7 | wide bridge end, left / right lane seen facing outwards | outwards |
| 3 / 5 | rare (a few records) | |

Every piece is one cell. The mesh origin is the deck surface (geometry from −1.875 to +0.245: pillars below). The MIS
deck height equals the highest terrain corner of the end cells (median difference 0.00 over 458 end pieces) and lies
0.34 to 1.63 (median 0.79) above the water under the spans.

**LC laser fences.** `LCLASERWALL` is a building (type `LaserWall` = 27, mesh `LCBW`, HP 600, HP regeneration 1, cost
100, time 500, `NeedPower` 10, delivered by `LCUBU` like all LC buildings). Its `LaserId` is `WLASER`, a `WallLaser`
entity with mesh `PYLASERLC` (a dynamic LaserWall effect) and HP 0: the beam has no health of its own. Levels link each
post to up to two neighbouring posts (MIS link fields); the 426 links between the 537 posts are at most 5 cells long
((5,0), (4,2), (3,3) are the longest offsets). The beams leave the posts at attachments 4 and 5 of `LCBW` (heights 0.38
and 0.69).
`LCUBULINE` (`BuilderLine`, mesh `PYLASERBU`, HP 600) is the construction beam of the LC building transporter, not a
fence.

The remake (`SimWorld.Works.cs`) builds wall lines segment by segment, bridges piece by piece from the start shore (a
finished piece makes its water cell passable; a destroyed one sinks ground units on it), and laser fences as
self-assembling posts at most 5 straight or 3 diagonal cells apart whose beams block ground units while both posts
stand finished. Flatten and trench orders (`SimWorld.Terraform.cs`) take `FlatBuildTime` / `TrenchBuildTime` ticks per
cell; levelling sets the area's corners to their mean height, a trench lowers its cells by 1.25 cells (an assumption:
the depth is not in the rules).

### Parameters (group 10)

`TALKPACKDELAYS`, `PLAYERTALKPACKDELAYS` (voice cooldowns), `MUSIC_PACK_{UCS,ED,LC}` (19 track names),
`SPACEVIDEO_PACK_*`, `EXPERIENCE_PARAM0-8` (6 ints per veterancy level: [2] damage %, [3] shoot-delay reduction %,
[4] sight, [5] range; see [Combat model](#combat-model-damage-shields-heat-disabling)), `MESHB_P_*`/`MSHB_C_*`
(5 values, mostly floats: build-icon camera), `PLAYER_INTERFACE_SPECIAL_MESHES` (wall/bridge/tunnel/trench cursor
meshes), `SPECIAL_MESH_NEW_OBJECT`, `NAME_*ONLY_RES` (names of the game-mode research gates).

## Connectors (slots and plugs)

A unit or building has 4 slot masks (`Slots`). A weapon or equipment has a plug mask (`PlugType`) and its own sub-slot
mask (`SubSlotType`). **A part fits a slot when `(plug & slot) != 0`** (`ParConnector.Fits`). Every loadout in
`objdef.txt` follows this rule (100/100 mounts, 19/19 `A@B` sub-mounts). Connector bits are shared between factions, so `ParDatabase.GetCompatibleEquipment(host)` also filters by faction by
default. The unit designer uses a stricter test that ignores the air bit 0x1; see
[Unit designer rules](#unit-designer-rules-konstruktionszentrum).

EarthTool's `ConnectorType` takes its low-bit names from TMP, and they do not describe EFTBP. Game logic should use
only the bit test. What the bits do in EFTBP:

| Bit(s) | Slot on | Plugs |
| --- | --- | --- |
| 0x800 | common small turret (ED/UCS medium units, LC units, ships) | chain guns, small rockets/lasers/plasma/sonic; banners (0x802) |
| 0x80 | ED light tank, UCS light walker (0x280) | light turrets `EDWCA*`, `UCSWT*` |
| 0x2 | heavy turret (ED/LC heavy tanks, UCS ships/4-leg walker) | heavy cannons, rockets, lasers |
| 0x100 | UCS heavy walker | `UCSWB*` |
| 0x40 | ED battleship | ship guns |
| 0x5, 0x9, 0x409 | aircraft: 0x1 air domain + 0x4 light / 0x8 heavy / 0x400 container | 0x5 light air weapons, 0x9 bombs/air rockets, 0x401 air container `EDSACA1` |
| 0x200 | utility (`EDUOH1` and `UCSUML*` 0xA00, `UCSUSL*` 0x280, LC probe `LCUOB1`) | repairers, ground container `EDSCA1`, LC detector/shield battery/regenerator |
| 0x10 / 0x20 / 0x30 | building hard points (small/big) | tower cannons 0x30 (fit both), big tower cannons 0x20, upgrade copulas 0x10 |
| 0x01000000 / 0x02000000 / 0x10000000 / 0x20000000 | radar `EDBRA`, shadow `UCSBSH`, solar battery `LCBSB`, SDI `*BSD` | radar, shadow generator, solar cell, SDI laser (TMP names fit) |
| 0x40000000 / 0x80000000 | combined with the above on special buildings | "locked"/"unique" in TMP naming |

## Combat model (damage, shields, heat, disabling)

How the remake turns weapon and missile fields into combat (`RulesAdapter.Weapon`, `SimWorld.Combat`, experiment knobs
in `CombatTuning`). Confidence **V** = read from the code of `Earth2150.exe` (2.8.7/IEO 2.9, disassembled with
`dumpbin /disasm`; addresses below), otherwise H/M/L as above. Evidence:

* **The executable's code** (2026-10-22). `CActive::Hit` (0x40D880, the target's handler for every projectile hit),
  the hull damage (0x54A1C0), the per-tick status update (0x40E800), the missile's start (0x49BEA0) and hit (0x49D6C0),
  the area hit (0x49DA90, 0x49E220), the weapon's shot and recharge (0x44F560, 0x44FE3E) and the damage the designer
  and the unit info show (0x455750, 0x455580). The parameter structures line up with the PAR fields: unit `HP` at
  +0x38, `HpRegeneration` +0x3C, `Armor` +0x40, `CalorificCapacity` +0x44, `DisableResist` +0x48, `StoreableFlags`
  +0x4C; missile `HitRange` +0x7C, `TypeOfDamage` +0x80, `Damage` +0x84; weapon `BarrelCount` +0x5C, `PlusDamage`
  +0x74, `FireType` +0x78, `ShootDelay` +0x7C, `NeedExternal` +0x80, `ReloadDelay` +0x84, `MaxAmmo` +0x88;
  shield generator `ShieldValue` +4, `ReloadTime` +8.
* **Executable debug strings**: `CActive::Hit: shield decreased to %d`, `... laserMissile increased calorific capacity
  to %d/%d`, `... electricMissile/ionMissile set disabled counter to %d`; the script natives
  `GetShield/GetTemperature/GetElectronics` and the selection display options Temperatur, Elektronik, Energieschild.
* **`language.lan`**, ED mission briefing (laser cannon test): the laser does not damage the hull; it heats the target
  until fuel or ammunition explode.
* **Community** (InsideEARTH wiki, Let's Play Archive of the trilogy): shields protect from energy weapons only; heavy
  armour is a 75 % reduction against non-energy weapons; energy weapons recharge; the ion cannon disables without
  destroying; LC units regenerate. Where the code says otherwise, the code wins (electro jamming, regeneration rate).

| Rule | Remake | Conf. |
| --- | --- | --- |
| Tick | 20 per second (`TimeOfBuild` 600 = Pamir 30 s on InsideEARTH; the designer rates damage per second as × 20 / delay ticks) | V |
| Damage per projectile | missile `Damage` + weapon `PlusDamage` (0x49BEF9), plus the experience bonus (see below, not modelled) | V |
| Projectiles per shot | `FireType` Single 1, Full `BarrelCount`, Half `BarrelCount/2` (0x45576E), each a hit of its own dealing `Damage` and using one round or charge. Every upgrade is an upgrade only this way: `EDWHL1` 1×120 → `EDWHL2` Full 2×90 → `EDWHL3` Full 4×60, `EDWCA1` 25 per 20 ticks → `EDWCA2` Full 2×25 per 26 ticks | V |
| Order of a hit | shield, then by missile `Type`: laser heat, ion electronics, electro electronics and hull, everything else hull (0x40D9A1-0x40DBE1) | V |
| Armour | hull damage × (100 − `Armor`) / 100, rounded down, per projectile, unless `TypeOfDamage` has bit 1 (NoArmour: lasers, electro, sonic, plasma, ion, the LC heavy cannon); no minimum, so damage below 4 does nothing against 75 % (0x54A1C0). The hull is destroyed at 0 HP | V |
| Shields | a hit with bit 4 (KillShield: every energy missile) takes shield points **one for one** and the rest goes on; bit 2 (NoShield: bullets, rockets, bombs) passes; a hit with neither is stopped completely (no missile has neither) (0x40D9BF). A shield holds its `ShieldValue`: ED/UCS 600/1200/1800, LC 1200/2400/3600 (the designer shows the same value, 0x509801). It regains **one point per `ReloadTime` ticks** while below its capacity (0x40EA55): ED/UCS small/medium/big 1/1.3/2 points per second, LC 2/2.5/3.3. The "200/400/600 PSU" in the generators' names are a third of `ShieldValue`; the code does not use them | V |
| Shield fitting | production fits the best generator of the chassis line (`ShieldGeneratorId` SMALLGEN → MEDIUMGEN → BIGGEN of its faction, up to `MaxShieldUpgrade`) the player has researched and adds its `ShieldCost`. The original let the player choose (and upgrade shields at repair facilities); buildings get none yet | M |
| Lasers (`Type` 1) | add the damage left after the shield as heat; the unit explodes once its heat **exceeds** `CalorificCapacity` (0x40DA6D). Heat drops by one point every **10 ticks**, starting 10 ticks after a hit (0x40E8AE). Lasers are anti-unit weapons: buildings have 5000–30000. The beam delivers its damage in parts every 5 ticks over `TimeOfShoot` (0x49E570); the remake applies it at once | V |
| Base temperature | the original's heat does not cool below (ambient + 45) × `CalorificCapacity` / 345, and a unit starts there (0x40C27A); the ambient is the level's temperature shown on the HUD ("Temp: %d C"). Not modelled: the remake starts at 0 | V (rule) / not modelled |
| Ion (`Type` 12) | no hull damage; adds **10 × damage** to the unit's electronics damage, at most 1024 (0x40DAE5) | V |
| Electro (`Type` 3) | adds **1 × damage** to the electronics damage, then hull damage (ignores armour); the bolt homes (cannot be dodged) | V (homing M) |
| Disabled | while the electronics damage exceeds `DisableResist` (200-600): no movement, no fire. It drops by one point per tick; at the cap of 1024 only for entities with `StoreableFlags` bit 1 (every LC entity, 0x40C179); ED and UCS units stay disabled until a repair unit removes it (`RepairElectronicsPerTick` per step, 0x40FF6E). One small ion hit (100) disables a resist-200 unit for 40 s, a second one or a heavy ion hit (500) until repaired; an electro bolt (30-40) adds about as much as two ticks of recovery, so only fast streams jam | V (meaning of the flag M) |
| Energy weapons (`NeedExternal` 0) | battery of `MaxAmmo` charges, one recharged every `ReloadDelay` ticks; fire while charged (0x44F5B1). E.g. `UCSWBHP1`: 50 shots every 5 ticks (12.5 s), then one per 1.5 s; ED lasers (`ReloadDelay` 1, 16 charges) never run dry | V |
| Ammunition weapons (`NeedExternal` 1) | `MaxAmmo` rounds that only supply refills ([Repair and supply](#repair-and-supply)); the shot asks for supply at half (0x44FEF7); an empty weapon stops firing. The earlier stand-in (the magazine refills after 30 s) remains as the tuning option `CombatTuning.AmmoFallback`, off by default | V (rounds) / M (supply) |
| Ammunition upgrades | a weapon's missile is the first of its PAR group (`MIS_CH1`..`MIS_CH4`, `MIS_SR1`..`4`, `MIS_G1`..`4` ...); each later member needs its own research (type Ammo) and replaces the damage of every shot its owner fires (the display looks up the player's best one, 0x52BFF0); guided rockets (`RocketType` Guided50/75/100) home. `PlusRangeOfFire` is not applied yet | H (data) / M (guidance as homing) |
| Cadence | one shot per `ShootDelay` ticks (0x44FE8E); lasers (`ShootDelay` 0) per beam (`TimeOfShoot` 20). The remake waits max(`ShootDelay`, `TimeOfShoot`, 5) ticks. The original's display divides by `ShootDelay` + `TimeOfShoot`, which differs only for the LC electro cannons (12 + 8: 20 ticks shown, 12 in the remake); whether the shot waits for the bolt was not decoded | V (display) / M (electro) |
| HP regeneration | `HpRegeneration` every **16 ticks** (the tick counter's low four bits 0, 0x40E983), × the LC regenerator's `RegenerationHPMultiple` within its reach | V |
| Area hits (`HitType` area) | everything within **`HitRange` cells** (× 256 position units, 0x49DACC) of the impact; damage × (R − d) / R, full at the impact and nothing at the edge; the wave spreads a quarter cell per tick (0x49E220). Artillery 4-7 cells, bombs 3-6, sonic 5-10. The original's sonic wave spares allies, the others hit everyone; the remake hits enemies only | V (friendly fire not modelled) |
| Ranges, projectile speed | cells; `Speed`/64 cells per tick. A direct hit needs the target within half a cell of the impact (0x49D9F0, 128 of 256 units); non-homing projectiles fly to where the target was and miss if it moved | V (half cell) / M (speed) |
| Experience | `EXPERIENCE_PARAM0`-`8` (one per level, six values): [2] damage +0-80 %, [3] `ShootDelay` −0-80 %, [4] sight +0-1, [5] range +0-2 (0x426BE9, 0x44FE6A, 0x455564, 0x4554D2); [0] and [1] not identified. Not modelled: remake units stay at level 0 | V (2, 3) / M (4, 5) |

What the original shows (V, 0x455750, 0x455580, 0x509770): the designer's "Schaden: %d" and the unit info's "SCHAD:
%d" are the sum over all weapons of (`Damage` + `PlusDamage`) of the best researched ammunition × projectiles per shot ×
20 / (`ShootDelay` + `TimeOfShoot`), i.e. damage per second without armour and shields; single-round ammunition weapons
(`NeedExternal` 1, `MaxAmmo` 1) show one shot; the unit info adds the experience bonus. "Panzerung: %d%%" and "PZ: %d"
show `Armor`, "Schild: %d" the generator's `ShieldValue`, "HP: %d" the hit points, "Reichweite" the longest range. The
remake shows the same (`CombatMath.RatedDamage`, `WeaponRating`): e.g. the UCS plasma 100, the heavy laser 120, the
two-barrel chain gun 23, the LC electro cannon 30.

Alternatives measured with the balance tools and not adopted: energy `MaxAmmo` as a magazine refilled in `ReloadDelay`
ticks (the earlier conversion, `--battery=magazine`) lets plasma sustain 180–200 damage/s and makes halving `ReloadDelay`
in the plasma upgrades nearly meaningless; the code confirms the battery (0x44F5B1).

Presentation of the status (H for the data, M for the reading): every energy missile's explosion is the first of five
variants (`EXP_LA1`..`EXP_LA5`, `EXP_IO_SM1`..`5`, `EXP_EL1`..`5`, `EXP_PL_*`, `EXP_AR*`); 4 uses underwater meshes where there are any
(`PYEXP_IS_U`), and 5 is an `ExplosionEx` with the mesh `PYSHIELD`, an electric dome: the hit on a shield. The effect
mesh `disable` (a cloud of blue sparks, referenced by no entity) sits next to `Noise` and `Leader.tex` among the
executable's interface strings, so it is most likely the disabled-electronics effect. The remake plays both
(`CombatPresenter.Status`).

Not modelled yet: experience and banners, the base temperature, friendly fire of area weapons, the ammunition
upgrades' extra range, LC shield chargers (`LCSSHR*` auras), shields on buildings, the laser beam's damage spread over
its duration. Supply, repair and the LC regenerators: see [Repair and supply](#repair-and-supply).

Before 2026-10-22 the remake assumed three shield points per damage point, 1 % shield regeneration per step, cooling
one point per tick, a disable of `Damage`/`DisableResist` × 10 s (at most 10 s, electro the same), `HitRange` in
quarter cells with full damage, armour on a whole salvo with at least 1 damage, and hull regeneration per second.
`Balance.tscn --combat-2026-10-16` restores the old shield and cooling constants for comparisons.

Balance measurements: `res://scenes/debug/Balance.tscn` (equal-cost duels per tech tier, weapon table, `--ttk` time to
kill against the original's rules) and `tools/balance/Run-AiSeries.ps1` (AI-vs-AI series); both take
`--legacy-rules`/`-Legacy` for the conversion before the first review. Results are summarised in
[ROADMAP.md](../ROADMAP.md#balance).

## Repair and supply

How units are repaired and resupplied with ammunition in EFTBP, and how the remake does it (`SimWorld.Support`,
`RulesAdapter.RepairOf/SupplyOf`). Evidence: the rules (below), `language.lan` (command and status strings), the
statistics page and the unit-script natives of the executable ([ECO.md](ECO.md): the `repairer` and `supplier` classes,
`SendSupplyRequest`, `OnCannonLowAmmo`, `OnFreezeForSupplyOrRepair`, `OnKilledSupplyCenterBuilding`).

### Who repairs

| Entity | Kind | Fields | Requires | Conf. |
| --- | --- | --- | --- | --- |
| `EDREPAIR1`, `UCSREPAIR1` "RepTure-Einheit" | Repairer (equipment, plug 0x200) | capabilities 31, `RepairHPPerTick` 5, `RepairElectronicsPerTick` 5, `TicksPerRepair` 4; cost 200, time 200 | `RES_ED_RepHand` / `RES_UCS_RepHand` | H (data) |
| `EDREPAIR2`, `UCSREPAIR2` "RepTure-Einheit UPG1" | Repairer | capabilities 63 (adds upgrade), 10 / 10 / 4 | `RES_*_RepHand2` | H (data) |
| `LCSREG1-3` "Regenerator I-III" | OmnidirectionalEquipment on the LC probe `LCUOB1` | `RegenerationHPMultiple` 2/3/4, `LookRoundRange` 1 | `RES_LC_REG1-3` | M (an aura that multiplies LC regeneration) |

* Repairers fit the utility slot 0x200: ED Taiga `EDUOH1` (0xA00), UCS Tiger `UCSUSL*` (0x280) and Spider `UCSUML*`
  (0xA00). objdef has `EDUOH1 # EDREPAIR2` and `UCSUSL1 # UCSREPAIR1`. `language.lan` also names an `EDREPAIR3`
  "UPG2" that the rules do not contain.
* `RepairerCapabilities` (EarthTool flags): 0x1 repair units, 0x2 repair buildings, 0x4/0x8 convert (capture) units /
  buildings, 0x10 repaint, 0x20 upgrade. The remake implements repairing (0x1, 0x2) only.
* **Rate.** 5 HP every 4 ticks = 25 HP per second (UPG1: 50). The field name says "per tick", but the separate
  `TicksPerRepair` makes "per repair step" the consistent reading (M). `RepairElectronicsPerTick` repairs the
  "Elektronik" status (the selection display option next to Temperatur and Energieschild): the code subtracts it from
  the electronics damage that ion and electro hits add (V, 0x40FF6E), the only cure for ED and UCS units at the cap.
* **Cost.** No repair cost in the rules, and the statistics page lists costs for research, buildings, units and
  ammunition ("Kosten für Munition") but none for repairs: repairs are free (M).
* **Repair building.** There is none: no `BuildingType` repairs, and no building carries a Repairer. LC units and
  buildings regenerate on their own (`HpRegeneration` 1 per second); the LC regenerator boosts that.
* **Modes.** The command states `translateCommandStateAutoRepair` "*AutoReparatur" and `translateCommandStateDontRepair`
  "*Reparatur aus" (`translateCommandStateRepairMode` "? Reparatur") show that repairers repair on their own unless
  switched off; `translateCommandRepair` "Reparatur" is the explicit order (script `CommandRepair(unit)`).

### Who supplies ammunition

| Entity | Kind | Fields | Conf. |
| --- | --- | --- | --- |
| `EDUAS1` "MI 27 Bojar", `UCSUAS1` "Condor", `LCUAS1` "Versorgungsflugzeug" | SupplyTransporter (aircraft, `AirSpeed` 7, ObjectType 0x22/0x24) | `AmmoCapacity` 500, `AnimSupplyDown` frames 0-31, `AnimSupplyUp` 31-0; HP 900, cost 400, time 300, no research | H (data) |
| `EDBAB`, `UCSBAB` "Versorgungsdepot", `LCBAB` "Aero-Versorgungszentrum" | Building, `BuildingType` 8 SupplyCenter | HP 2400/2400/3000, cost 1500, `NeedPower` 50, no research | H (data) |

* Every faction has both, so the original had real supply and no timed refill (H).
* The supply centre keeps a list of requests and its transporters: "Munitionsanfragen: %d", "Transporter: %d"
  (`translateBuildingSupplyCenters*`). Transporters belong to one centre (`SetTransporterSupplyCenter`,
  `translateCommandSetSupplyCntr` "Versorgungszentrum") and look for another when it is destroyed
  (`OnKilledSupplyCenterBuilding`). Their script cycle: `NextObjectForSupply`, fly to `GetCurrentPutSupplyPosition`,
  `CallPutAmmo` (the AnimSupplyDown frames), back to `GetSupplyCenterLoadPosition`, `CallLoadAmmo` (H for the cycle).
* Units ask for supply: `SendSupplyRequest` ("Munition anfordern", `translateCommandSupplyDescription`), and on their
  own from the unit script's `OnCannonLowAmmo` event. "Nachladen" (`translateCommandGetSupply`, "Zur Basis fliegen und
  Munition laden", script `FlyForSupply`) sends aircraft back to the base to reload. "*RZ: Munition" is a retreat mode
  for units out of ammunition. The settings "Schnelle/Mittlere/Langsame Reaktion auf Munitionsanfrage" tune how eagerly
  transporters respond (not modelled).
* **Cost.** Only some missiles have a `Cost`: artillery shells `MIS_HR1-4` 500/1000/2000/5000, bombs `MIS_BOMB1-3`
  20/30/100 and `MIS_PLBOMB*` 20; all others 0. Together with "Kosten für Munition" on the statistics page this reads
  as a price per round resupplied (M).
* **Unit of `AmmoCapacity`.** 500 is read as rounds (a chain gun carries 100-200, rockets 30-120, artillery 1);
  "Munition: %d" in the designer counts rounds too (M).
* Towers (`EDC*`, `UCSC*`, `LCC*`) are ammunition weapons as well (`NeedExternal` 1, 100-400 rounds) and are supplied
  the same way (M).

### Remake rules (`SimWorld.Support`)

| Rule | Remake | Conf. |
| --- | --- | --- |
| Repair | a repair unit next to (2 cells from) an own or allied unit or finished building restores `RepairHPPerTick` HP and removes `RepairElectronicsPerTick` electronics damage every `TicksPerRepair` ticks, free of charge; it drives there first | M |
| Auto repair | on by default; an idle repair unit takes the nearest damaged own or allied entity within 8 cells | M (radius L) |
| Requests | a unit asks for supply when a weapon is down to half its rounds or less, or when ordered ("Munition anfordern"); ordered requests are served first | M (threshold L) |
| Transporters | leave the factory loaded; serve the asking unit nearest to them that no other transporter serves, hand over after the put animation (32 ticks), fly back to their centre when empty or idle and not full, and load for 32 ticks to `AmmoCapacity` | M |
| Supply centre | finished centres (own or allied) reload units within 3 cells by a fifth of each magazine per second (an assumption standing in for transporters waiting on the pad); idle aircraft out of ammunition fly to the nearest one ("Nachladen") | L |
| Price | each round costs its current ammunition's `Cost` (the best researched member of the missile line), paid by the unit's owner; rounds that cannot be paid for are not handed over | M |
| No supply | without supply an empty weapon stays empty (as in the original); idle units whose weapons are all empty ammunition weapons do not chase enemies. `CombatTuning.AmmoFallback` brings back the old 30 s refill for experiments | H (rule) / M (no chasing) |
| Unpaid rounds | transporters skip units whose owner cannot pay for a single missing round (artillery shells) | M |
| Power | supply centres work without power (their `NeedPower` 50 only counts towards the grid) | L |
| LC regenerator | own and allied entities with `HpRegeneration` within `LookRoundRange` sight levels (1 → 4 cells) of a regenerator regenerate `RegenerationHPMultiple` times as fast; the strongest regenerator in reach counts | M (radius L) |
| Scripts | `GetAmmo` / `GetMaxAmmo` return the rounds of the unit's ammunition weapons, `RegenerateAmmo` refills them | M |

## Unit designer rules (Konstruktionszentrum)

EFTBP lets players design units: a chassis plus one part per slot, from what research has unlocked. The original
dialog strings are in `language.lan`:

* `translateConstructorDialogTitle` "Konstruktionszentrum", `translateConstructorRadioChassis` "Chassis",
  `translateConstructorRadioShield` "Schildgenerator";
* `translateConstructorEmptySlot` "Ausrüstung %d", `translateConstructorEmptySubSlot` "Weitere Ausrüstung %d";
* `translateConstructorAddToList` "Zur Liste hinzufügen";
* stat labels `translateConstructorCost/HP/Armour/Speed/Damage/Range/ToAir`;
* name suffixes `translateConstructorSuffixes{ED,UCS,LC}` "A2-5,Delta3-6,...".

The rules below come from the data only. Code: `game/src/UI/Designer/DesignRules.cs` (Godot-free); tests in
`tests/Earth2150.Designer.Tests`.

* **Chassis:** a chassis is designable when it meets all of these:
  * it is in group Vehicle with kind Vehicle or Sapper;
  * it has at least one non-zero slot mask;
  * it has a price;
  * its research chain has no self-referencing gate (`RES_*_NOT_FOR_BUILD`, game-mode gates, disabled topics).

  Builders, harvesters, supply transporters and the vertical transporters have no slots. The slots are the leading
  non-zero `Slot1Type..Slot4Type` masks, and blueprint mount *i* sits on slot *i*. Slot 1 must be filled; trailing
  slots may stay empty (`objdef` has `EDUBS2` with 2 of 3 slots filled).
* **Fit:** a part fits a slot when `(plug & slot & ~0x1) != 0`. Bit 0x1 is the air domain marker that every air slot
  and air part carries. On its own it would let light air guns (0x5) onto bombers (0x9), bombs onto light helicopters,
  and the air container (0x401) onto every aircraft. All objdef loadouts also pass this stricter test. It differs from
  the plain bit test only on the 21 aircraft chassis.
* **Faction:** chassis and parts must belong to the same faction. Neutral parts (`*CBU*` upgrade copulas) are
  building add-ons.
* **Building parts:** no unit slot takes tower weapons (`EDC*`, `UCSC*`, `LCC*`; plugs 0x10/0x20/0x30/SDI) or building
  equipment (radar 0x01000000, shadow generator 0x02000000, solar cell 0x10000000, building banners 0x30). The one
  exception, `EDCANTI` (plug 0x800), needs `RES_ED_WNR`, which lies behind `RES_ED_NOT_FOR_BUILD` (so does `EDWANTI`).
* **Sub-slot (`A@B`):** some parts have a `SubSlotType`; in EFTBP it is always 0x800 (`EDWHC1/2`, `EDWHL1-3`,
  `EDWHCShip1/2`, `LCWHL1/2`, `UCSWBSR2/3`, `UCSWBHP3`). Such a part carries one more part of its faction that fits that
  mask and has no sub-slot itself: small turrets, banner, screamer, UCS shadow generator or radar. There is one
  sub-part per slot and no nesting.
* **Upgrade lines:** every PAR group holds one chassis or part line in upgrade order, e.g. `EDUST1/2/3`, `EDWSR1/2/3`,
  or the `EDWCA1` single and `EDWCA2` double cannon. Members of a line share slots and plug, so the designer shows one
  entry per line: its newest researched member. Each member needs its own research. Chassis with a different slot
  layout are separate groups (`EDUBS1`/`EDUBS2`, `UCSUBS1/2/3`).
* **Shields:** `ShieldGeneratorId` names the faction's generator line (`SMALLGEN*`, `MEDIUMGEN*`, `BIGGEN*`). The three
  sizes give ED and UCS 600/1200/1800 shield points and LC 1200/2400/3600; they cost 100/200/400 and need research
  `RES_*_SGen/MGen/HGen`. `MaxShieldUpgrade` caps the choice: 0 small, 1 medium, 2 big, -1 none (e.g. up to medium on
  `EDUHT*`, none on `EDUST*`). The original dialog offered the generator as a separate choice. The blueprint notation
  has no shield; the simulation fits the best researched generator the chassis allows when a factory produces the
  unit, and charges its cost (see [Combat model](#combat-model-damage-shields-heat-disabling)).

Slots and part lines per chassis line (first member of each line; research decides which are unlocked):

| Faction | Chassis lines | Slots | Parts (lines) |
| --- | --- | --- | --- |
| ED | Pamir `EDUST1-3` | 0x80 | `EDWCA` cannon, `EDWSR*AB` rockets |
| ED | Don `EDUMW1-3` (hover), Sibiria `EDUMT1-3`, Oka `EDUSS1-3` (ship), Minenleger `EDUMI1-2` | 0x800 | `EDWCH`, `EDWSR`, `EDWSL`, `EDWSI`, `EDBANNER`, `EDSCREAMER` |
| ED | Taiga `EDUOH1` | 0xA00 | the 0x800 parts plus `EDREPAIR`, `EDSCA1` (container) |
| ED | Kaukasus `EDUHT1-3`, Wolga `EDUHW1-2`, Ural `EDUBT1-2` (2 slots) | 0x2 | `EDWHC`, `EDWMR`, `EDWHR`, `EDWHL`, `EDWHI`, `EDBANNER` |
| ED | Baikal `EDUBS1` / `EDUBS2` | 0x40 + 0x800 (+0x800) | `EDWHCShip`, `EDWMRShip`; 0x800 parts |
| ED | Kozak `EDUA11-12`, Ataman `EDUA21-22` | 0x5 | `EDWAC`, `EDWAR` |
| ED | Han `EDUA31-32` / Thor `EDUA41-42` | 0x9 / 0x409 | `EDWAMR`, `EDWAB` bombs; Thor also `EDSACA1` |
| UCS | Tiger `UCSUSL1-3` (0x280), Minenleger `UCSUMI1-2` (0x80) | 0x80 | `UCSWTCH`, `UCSWTSP`, `UCSWTSR`, `UCSWTSG`; Tiger also `UCSREPAIR` |
| UCS | Spider `UCSUML1-3` (0xA00), Shark `UCSUSS1-2` (ship) | 0x800 | `UCSWSCH`, `UCSWSSP`, `UCSWSSR`, `UCSWSMR`, `UCSBANNER`, `UCSWSH` shadow, `UCSRADAR1`; Spider also `UCSREPAIR` |
| UCS | Panther `UCSUHL1-3`, Jaguar `UCSUBL1-2` (+0x800) | 0x100 | `UCSWBMR`, `UCSWBSR`, `UCSWBHP`, `UCSWBHG` |
| UCS | Hydra `UCSUBS1` / `UCSUBS2` / `UCSUBS3` | 0x2 (+0x800, +0x800) | `UCSWDMR`, `UCSWDSR`, `UCSWDHP`, `UCSBANNER`; 0x800 parts |
| UCS | Gargoil `UCSUA11-13` / Bat `UCSUA21-22`, Dragon `UCSUA31-32` | 0x5 / 0x9 | `UCSWACH`, `UCSWASR` / `UCSWAMR`, `UCSWAPB` bombs |
| LC | Lunar `LCULU1-3`, Moon `LCUMO1-3` (hover) | 0x800 | `LCWCH`, `LCWSR`, `LCWSL`, `LCWSS`, `LCBANNER` |
| LC | Crater `LCUCR1-3`, Crusher `LCUCU1-3` (2 slots) | 0x2 | `LCWMR`, `LCWHL`, `LCWHS`, `LCBANNER` |
| LC | Crion `LCUHT1` | 0x80 | `LCWHC1` plasma artillery |
| LC | Sonde `LCUOB1` (air) | 0x200 | `LCSOB` detector, `LCSSHR` shield battery, `LCSREG` regenerator |
| LC | Meteor `LCUME1-3` / Thunderer `LCUBO1-2` | 0x5 / 0x9 | `LCWAC`, `LCWAR` / `LCWAMR`, `LCWAS` |

Research gates rule out these chassis: Grizzly `UCSU4L*`, Orca `UCSUSM*`, and the mission units `EDUMM*`, `LCUHERO`,
`PROTOTYPE`, `LCUUFO`, `UCSUCS`, `LCUFG`. They also rule out these parts: `EDWANTI`/`EDCANTI`, `EDWMM*`, `LCWHERO`,
`LCWUFO` and `LCSSHR3`.

**Check against `objdef.txt`:** all 84 distinct sample loadouts (100 mounts, 19 sub-mounts) are legal under these rules.
77 of them can be built. The other 7 are mission-only: `EDUMM21-41` with their `EDWMM*` guns, `UCSU4L3` ×2 and
`LCUOB1 # LCSSHR3`. The designer also has a self-test (`--hud-demo=designer-check`). It walks every chassis, part and
sub-part line of all three factions through the designer, giving 1874 distinct designs. All of them are legal and
assemble with one turret per mount and every sub-part on its weapon.

## Research

225 entries (ED 81, UCS 77, LC 54, neutral 13). `Id` equals the table index. Types: 0 chassis (78), 1 weapon (76),
2 ammo (27), 3 special (44). Costs and times come as a campaign/skirmish pair (e.g. 10000/3000 credits, 5/4 time).
`ParEntity.RequiredResearch` lists research ids. A chassis upgrade is a separate entity unlocked by its own research
(`EDUST2` requires `RES_ED_UST2`).

Self-referencing entries (`ParResearch.IsSelfReferencing`) can never be researched by the player:

* game-mode gates `RES_CAMPAIGN_ONLY` (221), `RES_SINGLE_ONLY`, `RES_NETWORK_ONLY`, `RES_SKIRMISH_ONLY` (224), for
  example `EDBLZ` (landing zone) and `EDBTC` require `RES_CAMPAIGN_ONLY`;
* `RES_{ED,LC,UCS}_NOT_FOR_BUILD`, which marks entities that are never built (foundations, domes, mission/hero units
  such as `LCUHERO`, `EDUMM*`, `UCSU4L*`);
* disabled technologies: `RES_LC_WSR1`, `RES_LC_SHR3`, `RES_UCS_WSG1`, `RES_UCS_U4L1`, `RES_UCS_USS1`.

## Representative entities (patched file, read through `ParDatabase`)

The Move column shows soil/road/water/air movement delays (lower = faster, 0 = cannot enter).

| Faction | Name | TypeId | Kind | Mesh | HP | Armor | Move soil/road/water/air | Cost | Build time | Slots (hex) | Requires |
| --- | --- | --- | --- | --- | ---: | ---: | --- | ---: | ---: | --- | --- |
| ED | EDUBU1 | 0x0 | Builder | EDUBU1 | 1800 | 0 | 13/12/0/0 | 800 | 1000 | - | - |
| ED | EDUST1 | 0x50000 | Vehicle | EDUST1 | 180 | 75 | 12/10/0/0 | 300 | 600 | 80 | - |
| ED | EDUMT1 | 0x90000 | Vehicle | EDUMT1 | 600 | 0 | 14/12/0/0 | 500 | 800 | 800 | RES_ED_UMT1 |
| ED | EDUHT1 | 0xA0000 | Vehicle | EDUHT1 | 900 | 75 | 16/15/0/0 | 1200 | 1200 | 2 | RES_ED_UHT1 |
| ED | EDUBT1 | 0xB0000 | Vehicle | EDUBT1 | 600 | 25 | 16/15/0/0 | 1200 | 1200 | 2 2 | RES_ED_UBT1 |
| ED | EDUMW1 | 0x60000 | Vehicle | EDUMW1 | 450 | 0 | 12/10/14/0 | 500 | 800 | 800 | RES_ED_UMW1 |
| ED | EDUA11 | 0x100000 | Vehicle | EDUA11 | 240 | 0 | 19/19/19/7 | 350 | 600 | 5 | RES_ED_UA11 |
| ED | EDBHQ | 0x480000 | Building | EDBHQ | 3000 | 0 | - | 1500 | 500 | 10 | - |
| ED | EDBFA | 0x450000 | Building | EDBFA | 3000 | 0 | - | 2000 | 500 | 20 | - |
| ED | EDBPP | 0x430000 | Building | EDBPP | 2400 | 0 | - | 500 | 500 | - | - |
| UCS | UCSUBU1 | 0x10000 | Builder | UCSUBU1 | 1800 | 0 | 13/12/0/0 | 800 | 1000 | - | - |
| UCS | UCSUSL1 | 0x140000 | Vehicle | UCSUSL1 | 240 | 75 | 15/13/0/0 | 200 | 600 | 280 | - |
| UCS | UCSUML1 | 0x150000 | Vehicle | UCSUML1 | 450 | 0 | 14/12/0/0 | 300 | 800 | A00 | RES_UCS_UML1 |
| UCS | UCSUHL1 | 0x170000 | Vehicle | UCSUHL1 | 900 | 75 | 15/13/0/0 | 600 | 1200 | 100 | RES_UCS_UHL1 |
| UCS | UCSUBL1 | 0x190000 | Vehicle | UCSUBL1 | 1200 | 50 | 16/15/0/0 | 900 | 1800 | 100 800 | RES_UCS_UBL1 |
| UCS | UCSUSS1 | 0x160000 | Vehicle | UCSUSS1 | 300 | 25 | 0/0/12/0 | 300 | 600 | 800 | - |
| UCS | UCSUA11 | 0x1E0000 | Vehicle | UCSUA11 | 240 | 25 | 19/19/19/7 | 600 | 600 | 5 | RES_UCS_GARG1 |
| UCS | UCSBHQ | 0x6D0000 | Building | UCSBHQ | 2400 | 0 | - | 1500 | 500 | 10 10 | - |
| UCS | UCSBFA | 0x6A0000 | Building | UCSBFA | 3000 | 0 | - | 2000 | 500 | 10 | - |
| UCS | UCSBPP | 0x660000 | Building | UCSBPP | 3000 | 0 | - | 1500 | 500 | - | - |
| LC | LCULU1 | 0x210000 | Vehicle | LCULU1 | 240 | 0 | 9/9/9/0 | 100 | 300 | 800 | - |
| LC | LCUMO1 | 0x220000 | Vehicle | LCUMO1 | 300 | 50 | 12/12/12/0 | 300 | 600 | 800 | - |
| LC | LCUCR1 | 0x230000 | Vehicle | LCUCR1 | 750 | 75 | 13/13/13/0 | 1200 | 1200 | 2 | RES_LC_UCR1 |
| LC | LCUCU1 | 0x240000 | Vehicle | LCUCU1 | 600 | 50 | 14/14/14/0 | 1200 | 1200 | 2 2 | RES_LC_UCU1 |
| LC | LCUME1 | 0x290000 | Vehicle | LCUME1 | 180 | 25 | 19/19/19/7 | 400 | 600 | 5 | RES_LC_UME1 |
| LC | LCUBO1 | 0x2A0000 | Vehicle | LCUBO1 | 600 | 50 | 19/19/19/10 | 1500 | 1200 | 9 | RES_LC_UBO1 |
| LC | LCUBU | 0x390000 | BuildingTransporter | LCUBU1 | 600 | 25 | 0/0/0/5 | 500 | 100 | - | - |
| LC | LCBHQ | 0x5C0000 | Building | LCBHQ | 3600 | 0 | - | 1500 | 500 | 10 | - |
| LC | LCBBF | 0x570000 | Building | LCBBF | 6000 | 0 | - | 3000 | 500 | 10 10 20 20 | - |
| LC | LCBPP | 0x580000 | Building | LCBPP | 3000 | 0 | - | 700 | 500 | - | - |

Sample weapons: `EDWCH1` chain gun (plug 0x800, range 6, ammo `MIS_CH1` 15 dmg, 100 rounds), `EDWHL1` heavy laser
(plug 0x2, range 6, 120 dmg, energy), `UCSWSSP1` plasma (range 7, 25 dmg), `LCWMR1` rocket (range 10, 40 dmg, 30
rounds), `EDWAB1` bomb (1000 dmg, area 3).

## Mesh references

`ParDatabase.GetMeshReferences()` collects `Mesh` of every typed entity, the `Smoke` meshes, `ShieldMeshName`,
research meshes and the interface special meshes. Patched file: 1358 references, 948 distinct names. **944 exist as
`meshes\{name}.msh`** (all `.msh` files live in `meshes\`). 4 are missing, and none of them exists under another path
or extension:

| Mesh | Entity | Notes |
| --- | --- | --- |
| `UCSUCS` | `UCSUCS` (UCS vehicle, 0x300000) | requires `RES_UCS_NOT_FOR_BUILD`, cut content |
| `LCUFG` | `LCUFG` (LC vehicle "Fang", 0x310000) | requires `RES_LC_NOT_FOR_BUILD` |
| `LCBPP2` | `LCBPP2` (LC building, 0x7F0000) | requires `RES_LC_NOT_FOR_BUILD`; `meshes\lcbpp.msh` exists |
| `LCBCC` | `LCBCC` (LC building, 0x800000) | requires `RES_LC_NOT_FOR_BUILD` |

No other entity references these four, and none appears in `objdef*.txt`. A level that places one of them would have
no mesh; this is still unchecked (open question for the LND/MIS work). 122 meshes in the archives are not referenced
by the PAR, e.g. `edua43`, `eduhw3`, `edsre3`, `lcuob2`, `edwplatoon1-5`, `disable`, `leader`. These are probably
interface/cursor meshes or unused content (`disable`: see [Combat model](#combat-model-damage-shields-heat-disabling)).

## Companion text files

* **`updNum.txt`** (26,540 B, patched): `NAME = HEX` for every entity, in PAR order. HEX is the type id
  `(group << 16) | index`. It is a generated mirror of the PAR, so it is only a cross-check (`UpdNumFile`).
* **`objdef.txt`** (264 entries) and **`objdef-full.txt`** (315 entries, a superset with extra neutral buildings
  `NEB*`, debris `NEXTRASH20-33`, `EDUSPY1`, `LCUHERO`, `PROTOTYPE`, `LCUUFO`): a palette of placeable objects,
  probably for the debug/editor "create object" command, arranged in blank-line separated sections (artifacts, neutral
  buildings, debris, ED/LC/UCS buildings, units with loadouts, walls, trees/stones, wrecks, bridges, markers). Syntax
  `UNIT # W1 W2 ...`: one weapon per slot, in slot order. `W@S` mounts `S` in weapon `W`'s sub-slot (e.g.
  `EDUHT3 # EDWHC2@EDBANNER`). Parsed by `ObjDefFile` and useful as reference loadouts.
* **`gamescripts.txt`** (`Update008.wd`): six GUIDs. These are probably script resources the patch enables; not
  analysed here.

## Differences from The Moon Project / Lost Souls (as far as EarthTool models them)

* Same container, group structure, class ids, research layout and string/reference encoding.
* Same field layout for all 34 entity classes that EFTBP uses, **except Repairer** (EFTBP 7 work fields instead of 11).
* EFTBP uses no `TransporterHook`. `ConnectorType` bit names and `TargetType` names in EarthTool do not fit EFTBP
  semantics (see above).
* EarthTool's `GameExpansion` enum exists but is unused, so EarthTool has no per-game switches.

## API summary

```csharp
using Earth2150.Formats.Par;

var db = ParDatabase.Load(fs);                       // or ParDatabase.Parse(bytes) (raw or framed)
ParEntity tank = db.Get("EDUST1");
tank.Faction; tank.Kind; tank.Category; tank.TypeId;  // ED, Vehicle, Unit, 0x50000
tank.Mesh; tank.HitPoints; tank.Armor; tank.Cost; tank.BuildTime; tank.SightRange;
tank.Movement;                                        // ParMovement(Soil, Road, Sand, Bank, Water, DeepWater, Air, ObjectTypeFlags)
tank.Slots;                                           // [0x80, 0, 0, 0]
db.GetRequiredResearch(tank);                         // ParResearch records
db.GetCompatibleEquipment(tank);                      // same-faction weapons/equipment whose plug fits a slot
tank.As<EarthTool.PAR.Models.Vehicle>()!.TrackId;     // full typed EarthTool model
tank.Fields[5];                                       // raw ParValue (int or string)
db.FindByTypeId(0x50001);                             // EDUST2
```
