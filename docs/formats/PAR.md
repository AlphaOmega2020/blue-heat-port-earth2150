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
| `RangeOfFire` | range in cells (4–12; artillery 17 and 32): × 256 position units, sonic weapons three quarters of it, see [Combat model](#combat-model-damage-shields-heat-disabling) | V |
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
  shadow/screamer 1/2/3). For banners the code confirms it: the reach in blocks of 4 × 4 cells (V, see
  [Experience and banners](#experience-and-banners)); `LookRoundTypeMask` bit 1 marks a banner, 2 a radar, 4 a screamer,
  8 a shadow, 0x10 a regenerator, 0x20 a shield charger (the aura routine 0x497A30 tests them in that order; radar,
  screamer and shadow: [Stealth and detection](#stealth-and-detection)).
* `ContainerTransporter`: the grabber's frame ranges `AnimContainerDownStart/End`, `AnimContainerUpStart/End` (class C of
  its mesh; `EDSCA1` 0..24, 25..48, air `EDSACA1` 0..40, 41..60), see [Containers](#containers-read-2026-11-04).
* `ShieldGenerator` (typeless): `ShieldCost`, `ShieldValue` (shield points, taken one per damage point), `ReloadTime`
  (ticks per regained point), `ShieldMeshName` (`NEMPS1-3`); V. `language.lan` names the generators by a third of
  `ShieldValue` (ED/UCS 200/400/600 "PSU", LC 400/800/1200); the code does not use that number, see
  [Combat model](#combat-model-damage-shields-heat-disabling).

#### Repairer (EFTBP-specific)

EFTBP layout after the 19 Equipment fields:

| # | Field | Conf. |
| --- | --- | --- |
| 19 | `RepairerCapabilities` (31 = repair units+buildings, convert units+buildings, repaint; 63 adds upgrade; the exe's `CanUpgrade` tests params+0x4C bit 0x20, 0x531030) | V |
| 20–22 | `RepairHPPerTick`, `RepairElectronicsPerTick`, `TicksPerRepair`: HP and electronics per repair step, ticks per step (the repair state counts params+0x58 down and then calls 0x40FF20 with +0x50/+0x54, 0x52F330) | V |
| 23 | take-over (convert) time in ticks, for units and buildings alike: 50 → 25 for UPG1 (the convert state counts params+0x5C down, 0x52F221) | V |
| 24 | repaint time: 50 → 20 (params+0x60, 0x52F258) | V |
| 25 | upgrade time: 100 → 70 (params+0x64, 0x52F2CC) | V |
| 26–43 | animation frames: repair, convert, repaint (start/work/end × start/end) | H |

The exe reads fields 23-25 as convert, repaint and upgrade time (record offset = field × 4: params+0x4C is field 19).
EarthTool's TMP names (`ConvertTankTime`, `ConvertBuildingTime`, `RepaintTankTime`) do not fit EFTBP. TMP adds
`ConvertHealthyTankTime`, `ConvertHealthyBuildingTime`, `RepaintBuildingTime` and `UpgradeTankTime`. The adapter sets
these to 0 and puts field 25 into `RepaintTankTime`; the port reads raw `Fields[23..25]`, which always hold the
original values (`RulesAdapter.RepairOf`). See [Repair units: take-over, repaint, upgrade](#repair-units-take-over-repaint-upgrade).

### Sight (fog of war)

Sight is given in small **levels**, not cells: chassis `SightRange` (2 or 4, see above), weapon `RangeOfSight`
(2–4) and equipment `RangeOfSight` (radars 6). The remake reads the `range` of the scripts' `ShowArea` on the same
scale: every call seen when running the campaign scripts for ten minutes passes a range of 1–4 (e.g.
`ShowArea(4, 119, 193, 0, 2)` in `!222`). The original takes it in cells and rounds it up to blocks of 4 (native
`0x590E50`, `0x4D1560`), so the port reveals a smaller area at range 1 and a wider one from 2 on (see
[ECO.md](ECO.md#known-gaps-of-the-mission-runtime)).

The remake maps a level to **4 cells** (`VisionGrid.CellsPerSightLevel`). 4 is the smallest integer factor at which
every direct-fire weapon sees at least its own `RangeOfFire`: chain guns (range 6, level 2) see 8, rockets and heavy
cannons (range 8–10, level 3) 12, long-range rockets (range 10–11, level 4) 16, the LC heavy cannon (range 12,
level 3) exactly 12. Only artillery outranges its sight (ship rockets range 17, heavy artillery `EDWHR1` range 32,
both level 3–4), so it needs spotters, which fits the original's design. With a factor of 3, weapons of range 7–8 at
level 2 could not see their targets.

`RulesAdapter` computes a unit's or building's sight radius as the highest level of its chassis and every mounted
weapon and equipment, at least 2, times 4, plus 2 cells for aircraft. Typical results: ED tanks 8 cells (12 with
rockets or a heavy cannon), UCS and LC units 16, buildings 8 (more with tower weapons), ED radars 24.
`LookRoundRange` (radar 3/4/5) is the reach of the radar-type detection, not sight: see
[Stealth and detection](#stealth-and-detection). Confidence: M (consistent with all data, not verified against the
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
finished piece makes its water cell passable; a destroyed one sinks ground units on it), and laser fences (brought
post by post by the LC building transporter, `SimWorld.LcDelivery`; self-assembling posts under the legacy rules) whose
beams block ground units while both posts stand finished. Flatten and trench orders (`SimWorld.Terraform.cs`) take `FlatBuildTime` / `TrenchBuildTime` ticks per
cell; levelling sets the area's corners to their mean height, a trench lowers its cells by 1.25 cells (an assumption:
the depth is not in the rules).

### Parameters (group 10)

`TALKPACKDELAYS`, `PLAYERTALKPACKDELAYS` (voice cooldowns), `MUSIC_PACK_{UCS,ED,LC}` (19 track names),
`SPACEVIDEO_PACK_*`, `EXPERIENCE_PARAM0-8` (6 ints per experience level: [0] movement delay −ticks, [1] hit points %,
[2] damage %, [3] shoot-delay reduction %, [4] sight levels, [5] range cells; see
[Experience and banners](#experience-and-banners)), `MESHB_P_*`/`MSHB_C_*`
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
* **Range and line of fire** (2026-10-22, same disassembly): the cannon's range (0x4554C0: weapon `AmmoType` +0x68,
  `RangeOfFire` +0x70, the ammunition's `PlusRangeOfFire` +0x74), the range checks behind the script natives
  `IsPointInCannonRange` (0x452C80) and `IsTargetInCannonRange` (0x453580, cached in 0x453620; results `notInRange`,
  `inRangeBadAngleAlpha`, `inRangeBadAngleBeta`, `inRangeBadHit`, `inRangeGoodHit`), the line-of-fire check per
  missile type (0x453BF0, a jump table at 0x453CA8), the shot's trace (0x44DC40) through the point test (0x4A3020:
  below the ground or inside an entity), the firing routine (0x451CFA-0x451F99) and the entities' aim points (vtable
  +0x58 0x549EF0, +0x5C 0x549F20 and 0x41D1F0: the meshes' `HT1`-`HT4` markers). The unit script's reaction to
  `inRangeBadHit` ("Zaslanianie", moving aside) is in the tank scripts.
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
| Damage per projectile | missile `Damage` + weapon `PlusDamage` (0x49BEF9), plus the experience bonus `Damage` × percent / 100 (0x4512BB; see [Experience and banners](#experience-and-banners)) | V |
| Projectiles per shot | `FireType` Single 1, Full `BarrelCount`, Half `BarrelCount/2` (0x45576E), each a hit of its own dealing `Damage` and using one round or charge. Every upgrade is an upgrade only this way: `EDWHL1` 1×120 → `EDWHL2` Full 2×90 → `EDWHL3` Full 4×60, `EDWCA1` 25 per 20 ticks → `EDWCA2` Full 2×25 per 26 ticks | V |
| Order of a hit | shield, then by missile `Type`: laser heat, ion electronics, electro electronics and hull, everything else hull (0x40D9A1-0x40DBE1) | V |
| Armour | hull damage × (100 − `Armor`) / 100, rounded down, per projectile, unless `TypeOfDamage` has bit 1 (NoArmour: lasers, electro, sonic, plasma, ion, the LC heavy cannon); no minimum, so damage below 4 does nothing against 75 % (0x54A1C0). The hull is destroyed at 0 HP | V |
| Shields | a hit with bit 4 (KillShield: every energy missile) takes shield points **one for one** and the rest goes on; bit 2 (NoShield: bullets, rockets, bombs) passes; a hit with neither is stopped completely (no missile has neither) (0x40D9BF). A shield holds its `ShieldValue`: ED/UCS 600/1200/1800, LC 1200/2400/3600 (the designer shows the same value, 0x509801). It regains **one point per `ReloadTime` ticks** while below its capacity (0x40EA55): ED/UCS small/medium/big 1/1.3/2 points per second, LC 2/2.5/3.3. The "200/400/600 PSU" in the generators' names are a third of `ShieldValue`; the code does not use them | V |
| Shield fitting | production fits the best generator of the chassis line (`ShieldGeneratorId` SMALLGEN → MEDIUMGEN → BIGGEN of its faction, up to `MaxShieldUpgrade`) the player has researched and adds its `ShieldCost`. The original let the player choose (and upgrade shields at repair facilities); buildings get none yet | M |
| Lasers (`Type` 1) | add the damage left after the shield as heat; the unit explodes once its heat **exceeds** `CalorificCapacity` (0x40DA6D). Heat drops by one point every **10 ticks**, starting 10 ticks after a hit (0x40E8AE). Lasers are anti-unit weapons: buildings have 5000–30000. The beam delivers its damage in parts every 5 ticks over `TimeOfShoot` (0x49E570), as in the remake (see [Projectile flight](#projectile-flight-read-2026-11-27)) | V |
| Base temperature | the heat does not cool below (air + 45) × `CalorificCapacity` / 345, rounded down, and a unit starts there (0x40C27A, 0x410380, 0x40E8C2). The air's temperature is what the original's screen shows as "Temp: %d C" (0x47E970): a night and a day value per season (table 0x73A8D0: winter −45/−27, 1 −5/5, 2 5/12, 3 15/30, 4 30/55, 5 55/75, 6 60/100, 7 −45/0), the day value from clock step 96 to 180, the night value before 71 and after 210, a straight climb from 71 to 95 and fall from 181 to 210 (0x568340); it is taken again whenever the clock step's group of four changes (0x56E212), and every unit then rises to the new floor if it was below it (0x5681B0 → 0x410380). At 30 °C (a summer morning) a capacity-300 unit holds 65; lasers need that much less. The remake: `SimWorld.AmbientTemperature`, `SimWorld.BaseHeat` (issue #89). Differences: it cools on its common 10-tick grid down to the current floor, while the original leaves a unit above a floor that fell at nightfall until its next hit restarts its cooling timer | V |
| Ion (`Type` 12) | no hull damage; adds **10 × damage** to the unit's electronics damage, at most 1024 (0x40DAE5) | V |
| Electro (`Type` 3) | adds **1 × damage** to the electronics damage, then hull damage (ignores armour); the bolt homes (cannot be dodged) | V (homing M) |
| Disabled | while the electronics damage exceeds `DisableResist` (200-600): no movement, no fire. It drops by one point per tick; at the cap of 1024 only for entities with `StoreableFlags` bit 1 (every LC entity, 0x40C179); ED and UCS units stay disabled until a repair unit removes it (`RepairElectronicsPerTick` per step, 0x40FF6E). One small ion hit (100) disables a resist-200 unit for 40 s, a second one or a heavy ion hit (500) until repaired; an electro bolt (30-40) adds about as much as two ticks of recovery, so only fast streams jam | V (meaning of the flag M) |
| Energy weapons (`NeedExternal` 0) | battery of `MaxAmmo` charges, one recharged every `ReloadDelay` ticks; fire only with charges for the whole salvo (0x44F5B1, 0x44FD3D). E.g. `UCSWBHP1`: about 78 shots every 11 ticks (the weapon's look, see [Weapon pace](#weapon-pace-read-2026-11-30); the battery of 50 recharges during the series, one charge per 30 ticks, until a look finds it empty), then a charge every 30 ticks, fired at the next look (22 or 33 ticks apart, one per 30 on average); ED lasers (`ReloadDelay` 1, 16 charges) never run dry | V |
| Ammunition weapons (`NeedExternal` 1) | `MaxAmmo` rounds that only supply refills ([Repair and supply](#repair-and-supply)); the shot asks for supply at half (0x44FEF7); a weapon with fewer rounds than a salvo stops firing and counts as out of ammunition (0x450BD1: `UCSWSSR3` keeps 1 of its 100 rounds, 3 per salvo). The earlier stand-in (the magazine refills after 30 s) remains as the tuning option `CombatTuning.AmmoFallback`, off by default | V (rounds) / M (supply) |
| Ammunition upgrades | a weapon's missile is the first of its PAR group (`MIS_CH1`..`MIS_CH4`, `MIS_SR1`..`4`, `MIS_G1`..`4` ...); each later member needs its own research (type Ammo) and replaces the damage of every shot its owner fires (the display looks up the player's best one, 0x52BFF0); guided rockets (`RocketType` Guided50/75/100) look at their target every 8/4/1 ticks; the member's `PlusRangeOfFire` adds to the range (see [Projectile flight](#projectile-flight-read-2026-11-27)) | V |
| Cadence | the delay is `ShootDelay` ticks (0x44FE8E), but an aimed weapon looks for its shot only every 11 ticks, turns again after a quarter cell's move, and a beam weapon holds its beam for `TimeOfShoot` + 1 ticks before its delay starts: see [Weapon pace](#weapon-pace-read-2026-11-30). At a target that stands still a chain gun (20) fires every 22 ticks, plasma (5) every 11, a laser (0 + beam 20) every 32, the LC electro cannon (12 + bolt 8) every 31. The display divides by `ShootDelay` + `TimeOfShoot` and so overstates nearly every weapon | V |
| HP regeneration | `HpRegeneration` every **16 ticks** (the tick counter's low four bits 0, 0x40E983), × the LC regenerator's `RegenerationHPMultiple` within its reach | V |
| Area hits (`HitType` area) | everything within **`HitRange` cells** (× 256 position units, 0x49DACC) of the impact; damage × (R − d) / R, full at the impact and nothing at the edge; the wave spreads a quarter cell per tick (0x49E220). Artillery 4-7 cells, bombs 3-6, sonic 5-10. The original's sonic wave spares its side, allies and aircraft, the others hit everyone, the shooter too, as in the remake (see [Projectile flight](#projectile-flight-read-2026-11-27)) | V |
| Range | `RangeOfFire` cells (× 256 units) plus the experience bonus and the ammunition's `PlusRangeOfFire`; sonic weapons (`AmmoType` 8) get three quarters of it (0x4554C0). It is compared with the distance from the **barrel** (the unit's position and ground height plus the weapon's mount height, 0x452D09) to the target's **aim point**, measured **in space** with the integer approximation largest + middle / 2 + smallest / 4 of \|dx\|, \|dy\|, \|dz\| (0x453763); bombs (11) and sonic (8) measure on the ground, largest + smallest / 2 (0x45384B). The approximation is never shorter than the true distance and up to 12 % longer (diagonals: a 6-cell weapon reaches (4, 4) but not (5, 3)), and a target 3 cells up a slope 5 cells away is out of reach of a 6-cell weapon. The remake uses the same rule (`SimWorld.WeaponDistance`, the range with experience from `SimWorld.RangeOf`); aircraft are measured in space at their band's height (0x549F20), the ammunition's `PlusRangeOfFire` (MIS_CH3/4, rockets MR2-4, artillery HR2-4 +1 to +45) comes from the best researched member | V |
| Aim points | a shot aims at the target's hit-target marker: a unit's `HT1` (0x549F20; 0.07-0.32 cells above the ground), a building's `HT1`-`HT4` nearest to the shooter (0x41D1F0, the same octagonal distance on the ground; the factories' markers lie up to 2.3 cells from their position, so range counts to the building's side). Barrels sit 0.13-0.41 cells high on tanks, 0.55-1.46 on towers and buildings (the mesh's cannon mount plus the weapon's muzzle marker `MI1`). Read by `RulesAdapter` (`AimPoints`, `MountHeight`) | V (code) / H (mesh data) |
| Line of fire | before a shot the original traces it in a straight line from the barrel to the aim point in quarter-cell steps (0x44DC40) and stops at the first entity other than the shooter or where the line runs below the ground (0x4A3020). Lasers (`AmmoType` 1), electro (3), chain guns and cannons (4), ion (12) and plasma (13) need that line (0x453BF0): when the ground is in the way the weapon holds fire ("inRangeBadHit") and the tank script moves the unit aside. Rockets (6) and grenades (10) are traced along their own flight (not decoded), artillery (7, 14), SDI, sonic and bombs not at all. When the line meets an **enemy** first, the shot fires and hits that one; an own or allied unit in the way holds the fire (0x451E8C). The remake traces the terrain the same way (`SimWorld.HasLineOfFire`, bilinear over the vertex heights like the drawn terrain, the first quarter cell and the last half cell, inside the two bodies, skipped) and lets the ground block once it rises **1/8 cell** above the line: on Grey Valley, Summer Bay, Deadly Heat and `_Skirmish4` 22-30 % of random pairs of driveable cells 3-7 cells apart are blocked that way, 8-10 % by more than half a cell. Units with an attack (ordered or automatic) close in until the line is clear, and give up when no way leads closer (a target up on a cliff); towers pick the nearest enemy they can hit, units follow their unit script (which enemy, how far, see [ECO.md](ECO.md#combat-unit-scripts-tank-advancedtank-aitank-helicopter)). Units in the way block where the line passes under their roof (see [Projectile flight](#projectile-flight-read-2026-11-27)): an enemy first in the line takes the shot, anything else holds it | V (rule) / M (tolerance) |
| Hits, projectile speed | Shots of the original's flights fly and hit as [Projectile flight](#projectile-flight-read-2026-11-27) describes; only the legacy flight of hand-made weapons and old snapshots keeps the half-cell hit at the aim point (0x49D9F0, 128 of 256 units) | V |
| Experience | `EXPERIENCE_PARAM0`-`8` (one per level, six values): [0] movement delay −0-2 ticks, [1] hit points +0-80 %, [2] damage +0-80 %, [3] `ShootDelay` −0-80 %, [4] sight +0-1 level, [5] range +0-2 cells; levels from kills, banners +2. See [Experience and banners](#experience-and-banners) | V |

What the original shows (V, 0x455750, 0x455580, 0x509770): the designer's "Schaden: %d" and the unit info's "SCHAD:
%d" are the sum over all weapons of (`Damage` + `PlusDamage`) of the best researched ammunition × projectiles per shot ×
20 / (`ShootDelay` + `TimeOfShoot`), i.e. damage per second without armour and shields; single-round ammunition weapons
(`NeedExternal` 1, `MaxAmmo` 1) show one shot; the unit info adds the experience bonus. "Panzerung: %d%%" and "PZ: %d"
show `Armor`, "Schild: %d" the generator's `ShieldValue`, "HP: %d" the hit points, "Reichweite" the longest range. The
remake shows the same (`CombatMath.RatedDamage`, `WeaponRating`): e.g. the UCS plasma 100, the heavy laser 120, the
two-barrel chain gun 23, the LC electro cannon 30. The weapons fire slower than that (see
[Weapon pace](#weapon-pace-read-2026-11-30)): the plasma's 100 is 45 a second while its battery lasts, the heavy laser's 120
is 75, the chain gun's 23 is 18.

Alternatives measured with the balance tools and not adopted: energy `MaxAmmo` as a magazine refilled in `ReloadDelay`
ticks (the earlier conversion, `--battery=magazine`) lets plasma sustain 180–200 damage/s and makes halving `ReloadDelay`
in the plasma upgrades nearly meaningless; the code confirms the battery (0x44F5B1).

Presentation of the status (H for the data, M for the reading): every energy missile's explosion is the first of five
variants (`EXP_LA1`..`EXP_LA5`, `EXP_IO_SM1`..`5`, `EXP_EL1`..`5`, `EXP_PL_*`, `EXP_AR*`); 4 uses underwater meshes where there are any
(`PYEXP_IS_U`), and 5 is an `ExplosionEx` with the mesh `PYSHIELD`, an electric dome: the hit on a shield. The effect
mesh `disable` (a cloud of blue sparks, referenced by no entity) sits next to `Noise` and `Leader.tex` among the
executable's interface strings, so it is most likely the disabled-electronics effect. The remake plays both
(`CombatPresenter.Status`).

Not modelled yet: LC shield chargers (`LCSSHR*` auras), shields on buildings, SDI's delay and the anti-rocket's own
flight (issue #84), the weapons' give-up timer (issue #91, see [Weapon pace](#weapon-pace-read-2026-11-30)). Supply, repair and the LC regenerators: see [Repair and supply](#repair-and-supply). The super
weapons apply their missiles' `PlusRangeOfFire` and hit friend and foe; anti-missile weapons (SDI lasers, missile type
2, and anti-rocket launchers, type 9) shoot down rockets and shells in flight instead of firing at units: see
[Super weapons and weather](#super-weapons-and-weather-read-2026-10-22).

Before 2026-10-22 (evening) the remake compared the distance on the ground between the two positions (Pythagoras)
with `RangeOfFire`, fired through hills, aimed buildings at their anchor cell and drew every beam from 0.45 cells above
the shooter's position; worse, it handed the beam effect the target's world position as its local endpoint, so every
laser ran from the muzzle to muzzle + target position: far past its target, ending in mid-air, all of them parallel.
Shots are now drawn from the weapon model's muzzle markers on the turret to the target's aim point on its model, beams
follow both while they last, and projectiles fly the straight line between them (`CombatPresenter.Shots`,
`ShotGeometry`).

Before 2026-10-22 the remake assumed three shield points per damage point, 1 % shield regeneration per step, cooling
one point per tick, a disable of `Damage`/`DisableResist` × 10 s (at most 10 s, electro the same), `HitRange` in
quarter cells with full damage, armour on a whole salvo with at least 1 damage, and hull regeneration per second.
`Balance.tscn --combat-2026-10-16` restores the old shield and cooling constants for comparisons.

Balance measurements: `res://scenes/debug/Balance.tscn` (equal-cost duels per tech tier, weapon table, `--ttk` time to
kill against the original's rules) and `tools/balance/Run-AiSeries.ps1` (AI-vs-AI series); both take
`--legacy-rules`/`-Legacy` for the conversion before the first review. Results are summarised in
[roadmap/balance.md](../roadmap/balance.md).

### Weapon pace (read 2026-11-30)

When a weapon fires, read from its object in `Earth2150.exe` (issue #89). The weapon has a state byte (+0x70; the
per-tick update 0x44F560, vtable slot +0xA0, switches on it through the table 0x450B1C), a delay counter (+0x88), a
wake counter (+0x74), a give-up counter (+0x7C) and flags (+0x79). Every tick the delay counts down to 0 (0x44F57D) and an
energy weapon's battery recharges (0x44F5B1); then:

| State | What it does |
| --- | --- |
| 4, aiming | the turret turns every tick (0x44DF20); once it faces the target the weapon goes to state 3 with the wake counter at 0 (0x450160), so it looks on the next tick |
| 3, aimed | only when the wake counter is 0 (0x44F6E4/0x44F6F1); otherwise the counter counts down. Each look sets it to 10 again (0x44F6FF), so looks come every 11 ticks. A look: if the shooter or the target moved 64 position units (a quarter cell) or more since the aim (X and height at 64, Y above 64; 0x44F8BC, 0x44F9B6-0x44FA61), or changed layer, the new positions are kept and a weapon with flag 0x40 aims again (state 4, 0x44FB23). Then it fires if the target is in range (+0xD4), the turret faces it (+0xD8), the delay has run out (0x44FD2F) and it has charges or rounds for the whole salvo (0x44FD3D) |
| 5, beam held | laser (1), SDI (2) and electro (3) shots: the missile's maker 0x4511B0 (tables 0x4526C0/0x4526D4) returns 0 for them and the weapon holds the beam with its counter +0x7C at the missile's `TimeOfShoot` (params +0x70, 0x451302), one less each tick, tested before it is decremented (0x4501F2), so the hold lasts `TimeOfShoot` + 1 ticks; when it runs out it sets the delay to `ShootDelay` again (0x4502A6). A beam broken off (the target is gone, out of range or off the turret's aim) sets the delay less the ticks the beam still had (0x4509FB, at least 0). Both the hold's end and the break-off take the delay with the shooter's current experience: 0x450289 and 0x4509D9 call the experience lookup 0x410B80 again, as the shot does at 0x44FE6A, so a level gained during the hold counts |

A shot sets the delay to `ShootDelay` less the experience percent (0x44FE8E). After it (0x450B40 → 0x450D41) the wake
counter is 10 and the give-up counter 0, and the weapon is in state 3 if it still faces its target, else in state 4. A
weapon with fewer rounds than a salvo counts as out of ammunition (0x450BD1). A repeated attack order on the same target
(0x44E970, 0x44EA00: what the unit scripts send) only sets the give-up counter to 0 (0x44E9DD) and never wakes the weapon.
The give-up counter counts the ticks in states 3 and 4; at a look above `ReloadDelay` + 100 (or 200) the weapon drops its
target (state 7, 0x44F706). Flag 0x40 is set for missile types 1, 3, 4, 5, 6, 9, 12 and 13 (laser, electro, chain guns and
cannons, rockets, anti-rocket, ion, plasma; table 0x44CA94), not for SDI, artillery, sonic, grenades and bombs, and is
cleared for a weapon whose `BarrelBetaType` (+0x54) is 1 (animated) or 2 (fixed) (0x44C9C7-0x44CA1D).

So at a target that stands still a weapon fires every 11 × ⌈`ShootDelay` / 11⌉ ticks (5 → 11, 10 → 11, 13 → 22, 20 → 22,
26 → 33, 40 → 44, 50 → 55) and a beam weapon every `TimeOfShoot` + 1 + 11 × max(1, ⌈`ShootDelay` / 11⌉) (at least one look:
lasers 32, LC electro cannon 31, its upgrade 20, the hero's 20, SDI 32). A target that keeps moving makes a weapon with flag
0x40 aim again at most every look: it then fires two ticks after the look that found the move, every 13 × ⌈`ShootDelay` /
13⌉ ticks or so (the turret's turn not counted).

The remake (`Simulation.Combat.WeaponPace`; `RulesAdapter` sets `RecheckTicks` 11, `ReAimsOnMove` and `HoldsBeam` from
the rules): the same states, the counters saved with the weapon (snapshot version 11). Its own rules on top: a shot still
needs the turret to face the target within the remake's tolerance (`SimWorld.AimTolerance`), so a weapon without flag
0x40 whose target moved turns before it fires. A beam's hold breaks off with its beam, as the original's state 5 checks the
range (+0xD4, 0x4505B9-0x4505CB) and the turret's aim (+0xD8, 0x44DF20 at 0x450609) every tick and otherwise jumps to
0x45086A, which releases the beams and ends the hold through 0x4509CE with the delay rule of 0x4509FB: the delay less
the ticks the beam still had, at least 0. That is what the executable shows. Which tick of the break the original reads
its counter on, and the order of its objects within a tick, are not read from it. The port's own bookkeeping (not from the
executable) writes the same delay whichever way the break is noticed: its beam projectile finds a break of range, aim or
shooter (disabled, gone or refitted) in the projectile phase, after the weapons, and marks the weapon (`BeamTargetId` -1),
so the weapon notices it a tick late and subtracts the full remaining count to make up for it. A break the weapon notices
in its own tick (a dead target, which the weapon finds itself whichever unit or projectile killed it, or a cut by a command,
a refit or a transfer, marked -2) subtracts one less. The number written is the same, but a cut noticed in the projectile
phase writes it a tick later than a break noticed in the weapon's own tick, so on the shared tick line the weapon is free a
tick later after the former (the port's own lag, not the original's). A refit
that changes the type ends every beam of the unit at once and sets the mark itself on the weapons it keeps
(`SimWorld.Refit`; a weapon's beam is found by its old index, which a removal has shifted, and the type may come back to
the one a beam was fired under): a refit applied by a command breaks the hold on that very tick (commands run
before the weapons; the mark -2), one finished by the building's refit countdown on the next (it runs after them; the mark -1); a refit that keeps
the type (a shield-only upgrade, a weapon change under a copula already there) changes neither the beams nor the holds. The
beam's target is the unit the shot was fired at, which is the enemy first in the line of fire when the shot was
redirected. The move check compares the shooter's position and height and the target's, and does not test a change of
layer. The target position it compares is the target's aim point as the original's own call returns it (vtable +0x5C:
0x549F20 for units, 0x41D1F0 for buildings, the hit-target marker nearest to the shooter; see the vtable list above), so a
building's switch to another marker counts as a move in the original too. Not modelled: the give-up counter (issue #91),
and SDI's own loop (issue #84): the port's SDI keeps its anti-missile loop, which fires without the pace and the held beam
(`HoldsBeam` is set for SDI in `RulesAdapter`, but nothing reads it there yet). Hand-made weapons (tests, `RecheckTicks` 0) fire every `ShootDelay` ticks as before.

### Projectile flight (read 2026-11-27)

How the original's missiles fly and hit, per missile `Type` (Hex-Rays dump of `Earth2150.exe`). Positions are in units
of 1/256 cell; angles in 1/256 of a circle. Confidence as above; the dispatch, the bullets' instant hit and the speed
formula were read twice. The remake follows these rules (`SimWorld.Projectiles`, `Combat.BallisticPath`,
[#80](https://github.com/N2Devil/blue-heat-port-earth2150/issues/80)); its own choices are in the last table.

| Rule | Original | Conf. |
| --- | --- | --- |
| Dispatch | the missile's tick (vtable +160, 0x49E210) calls the handler 0x49BDA0 chose by `Type`: 1, 3, 15 beam 0x49E570; 2 SDI 0x49E540; 6 rocket 0x49E6C0 when `RocketType` is 1 (Unguided), else 0x49F280; 7, 14 ballistic 0x4A08A0; 8 sonic 0x4A1010; 9 anti-rocket 0x49F970; 10 grenade 0x4A0490; 12, 13 ion and plasma 0x4A1710; 16 meteor 0x4A1540; 17 0x4A0090; others (4, 5, 11) 0x4A13E0. Launch at an object: vtable +1316 (0x49CD60, switch 0x49CD83); at a point: +1320 (0x49CA20, switch 0x49CA98) | V |
| Which missile | the cannon keeps the player's best researched member of its `AmmoId` group (cannon +128, 0x52BFF0; set when the cannon is made, 0x44CAB0, and at each refill, 0x4153B0 → 0x44CCF0) and makes every missile from it (0x49BC90): its `Speed`, `RocketType`, `HitType`/`HitRange`, `Damage` and `PlusRangeOfFire`; the weapon's range (0x4554C0) adds that member's `PlusRangeOfFire`. Only the line-of-fire switch reads the weapon's own `AmmoType` | V (refill path M) |
| Speed | `Speed` is position units per tick: the flight time is the octagonal distance (largest + middle / 2 + smallest / 4) divided by `Speed`, at least 1, and the velocity the difference over that time (0x4A1A00, 0x4A22E0, 0x4A27C0). Rockets 40 → 3.1 cells per second, grenades 30 → 2.3, plasma 120 → 9.4, ion 64 → 5, electro 25 → 2 | V |
| Turn rate | floor(`Speed` / 8) angle units per tick, at least 1 (0x49BC90, +212); it limits the turn and the pitch change | V |
| Sine tables | sine 0xA69D00, cosine 0xA69900 and tangent 0xA69500, 256 floats each (i × 2π / 256), filled at start-up (0x6FE320). A turning rocket steps x by sin(yaw) × horizontal speed and y by −cos(yaw) × horizontal speed, z by sin(pitch) × speed in space; the products are truncated towards zero on a position kept × 256 (0x49E6C0) | V |
| Lifetime | the start (0x49BEA0) sets r = the weapon's range + its experience bonus + the missile's `PlusRangeOfFire` (cells), × 1.5 for rockets, anti-rockets and grenades, and the lifetime (r × 256 × 4 / 3) / `Speed` ticks (vtable +1308, 0x45C430). A missile whose lifetime ends explodes where it is (area 0x49DA90, else the ground hit 0x49D8B0). A shot that misses flies on past its aim point until then. Ballistic missiles and bombs do not use it | V |
| Units raise the surface | a ground unit writes its roof into the cell heights the point test reads (0x95C8B8): the ground under the cell's centre plus its model's height (entity +396, from the mesh's +380), when it takes a cell, and puts the plain terrain back when it leaves (vehicle vtable +1304, 0x4B21D0, called by the movement code 0x4A96C0, 0x4AAB10, 0x4AD420, 0x4B1B70); a building raises each footprint cell by its per-cell height (0x439860) | V |
| Point test | 0x4A3020: below the surface of its cell (one value per cell, the bridge or water level for cell types 8, 9, 10 and 14) a point meets the building of the footprint (0x5487B0) or the ground unit raising the cell, else the ground; above it, an aircraft (vtable +180 and not +184: flying, not parked) other than the shooter closer than half a cell on each axis, only where the cell's band mask is set. It returns 1 under 96 units above the surface and 4 off the map | V |
| Collision in flight | rockets, grenades, plasma, ion and anti-rockets test their new position when it crosses a half-cell line on any axis, or every tick while near the ground or objects (+308, set when the test returns 1 or meets occupied cells; cleared on 0). Nothing tests the target on arrival: a shot meets it because it raises its cell. On a hit, the shooter and its own player's objects (0xC00101) are passed through unless they are the target; allies are hit. Then: an area missile bursts (0x49DA90), a direct one hits the object with its full damage (0x49D6C0) or the ground (0x49D8B0); off the map it is removed | V |
| Ground hit | the first object with class flags 0x801 in the impact cell (0x498770) takes the full damage if within 128 units in space (octagonal), with no owner check: own units too (0x49D8B0) | V |
| Randomness | none in the missile code: no spread | V |
| Line of fire, units | the trace (0x44DC40) takes (length + 256) / 64 steps of the true length (`sqrt` in double precision), starts 80 units above the barrel for `AmmoType` 3-5 and skips only the shooter. The range check (0x453580 → 0x453DD0) calls a line whose first object is not the target `inRangeBadHit`, whatever it is; the firing routine (0x4511B0 around 0x451E8C) fires at the target when it is first, at another object only when its player is in the shooter's enemy mask (player +0x30 against +0x44), and holds the shot otherwise (own, allied, neutral, no owner, or the ground) | V |
| Bullets and shells (4, 5) | instant. The weapon traces its line of fire (0x44DC40) and the launch at an object hits at once (0x49CD8A → 0x49D6C0): the target, or an enemy standing first in the line. Fired at a point, the ground hit lands at the end of the trace, clamped to range | V |
| Unguided rocket (6) | aims at the target's point at launch (0x4A20D0). It leaves along the barrel's heading and pitch (0x44E700) and turns towards the aim at the turn rate, then flies a straight line on the ground with a vertical arc (pitch falls by 2 × (start − aim) / flight time per tick, within the turn rate; constant climb when they differ by 2 units or less); past the aim it flies straight on until it collides or its lifetime ends. Fired at a point, every rocket flies unguided | V |
| Guided rocket (6) | turns towards its stored aim point every tick at the turn rate, and takes the target's aim point again every 8 ticks (`Guided50`), 4 (`Guided75`) or 1 (`Guided100`) (0x49F280). The number is how often it looks, not a chance to hit. When the target is gone it flies on unguided to the last point | V |
| Grenade (10) | aims at the target's point at launch, no guidance (0x4A27C0, 0x4A0490). Heading straight at the aim; the pitch starts at the weapon's +0x58, the low byte of `BarrelBetaAngle` (signed, 1/256 circle: 32 for the UCS grenade launchers), and falls by 2 × (start − aim) / flight time per tick, unclamped, down to straight down (−64): a high arc that comes down almost vertically at the aim. Direct hit (`HitType` 0), the rockets' collision test | V |
| Ion (12), plasma (13) | a straight line in space to the target's point at launch, constant velocity, no guidance, the rockets' collision test; the lifetime is 4/3 of the range, so a miss flies on (0x4A1A00, 0x4A1710) | V |
| Beams: laser (1), electro (3), lightning (15) | the weapon traces its line of fire; the beam's target is the target or an enemy first in the line (0x49CFE0). The beam lasts `TimeOfShoot` ticks and follows its target; it deals `Damage` / (`TimeOfShoot` / 4) on its first tick and then every 5 ticks while less than `Damage` is dealt, the rest at the end if the target lives (0x49E570): a laser (20 ticks) five parts of a fifth, an electro bolt (8) two halves. It stops when the target dies. Every weapon tick the beam is cut, the rest of its damage lost, when the target is more than half a cell beyond range or the turret's aim check (0x44DF20, M) fails; the line of fire is not traced again (0x49E670). Fired at a point: full damage at once to the cell's occupant within half a cell | V |
| SDI (2) | one hit on its target after `TimeOfShoot` ticks (0x49E540) | V |
| Ballistic (7), super plasma (14) | aim fixed at launch. Silos and plasma cannons launch straight up (pitch 64, from mesh marker 4); unit artillery from the barrel's pitch, at least 44, steepened so that the top lies a cell short of the aim at least. The climb runs at `Speed` in space to the launch height + 4096 (16 cells, at most 7936); type 7 speeds up over its first 30 ticks (step n × `Speed` / 30), type 14 starts at full speed. At the top it is hidden and waits (d − v) / `Speed` ticks, d the ground distance left and v = (top − aim height) / tan 61.875° (≈ 1.871, the tangent table's entry 44); it reappears v before the aim at the same height (at once where v ≥ d) and dives at about −62° at `Speed` in space (0x4A2B90, 0x4A08A0). Explodes at its last point above the ground; no object collision. Type 7 registers with anti-missile weapons on the way down (0x4A1030) | V (registration M) |
| Bomb (11) | falls straight down at `Speed` per tick and explodes below the surface (0x4A13E0) | V |
| Sonic (8) | lifetime 1: an area hit at the barrel, around the shooter (0x4A1010) | V |
| Anti-rocket (9) | takes the target missile's position every tick (0x49F970); a lost target makes it fall (type 17, 0x4A0090) | V (fall M) |
| Area hits | every area hit is a wave (0x49E220) whose radius grows 64 units a tick for 4 × `HitRange` ticks, sonic included. It strikes friend and foe on the same layer; the shooter is not spared. The distance is octagonal in space with 2 × \|dz\| (sonic: on the ground, largest + smallest / 2); the damage `Damage` × (R × 256 − d) / (R × 256), integer (0x49DA90). Sonic spares the shooter, its own player and allies (the player's own-and-allies mask), airborne objects and objects with params +76 bit 2 (meaning not read); bombs spare airborne objects | V |
| Aircraft height | z = the smoothed ground (2 × (0x7C00A0 & 0xFFF), 384 above the mean of the cells around; [simulation.md](../roadmap/simulation.md) "Flight segments") + 64 × (band − 1), with the bands counted from 1 as the planner stores them (the port's band 4 is 5 here; 0x4AE810, 0x4B1B70). Between two bands the height moves evenly over the segment (0x4AD420). The port counts (its band − 1) × 64 over the ground under the aircraft for ranges and shots, 1.75 cells lower on level ground (issue #214). The range check measures to an aircraft's real height, in space (0x549F20) | V (interpolation M) |

The port:

| Rule | Remake | Conf. |
| --- | --- | --- |
| Kinds | the rules adapter maps the missile's `Type` to a flight kind (`WeaponStats.Flight`): instant 4/5, beam 1/3, rocket 6, ballistic 7/14, sonic 8, grenade 10, bomb 11, straight 12/13; hand-made weapons and shots of snapshots before version 9 fly the earlier way (straight to the aim point, a hit within half a cell). A shot keeps its launch parameters (kind, guidance, damage, blast radius, the shooter's type) | port |
| Heights | positions and heights in `Fix` (finer than the original's 1/256), flight times by the octagonal distance and integer division as in the original, except the ballistic dive: it is flown at `Speed` in space (0x4A08A0 sets the velocity from the dive's pitch), so its time is its true length (the exact integer square root) over `Speed`; the surface is the bilinear one the terrain is drawn with, not one value per cell | port |
| Roofs | a ground unit's roof is its mesh's tallest box top (MSH 0x178; 35-59 units on the tanks read), a building's the tallest box top of the whole building on every footprint cell (the original: per cell); without a mesh value a quarter cell | H / port |
| Line of fire | the terrain is traced as before (1/8 cell tolerance, the ends skipped) and the same quarter-cell steps look for a building or ground unit whose roof the line passes under before it reaches the target; whichever of the two comes first in the line counts (a hill behind an enemy standing first does not hold the shot). Such a line keeps units from engaging and picking that target (the range check's bad hit); the weapon fires at an enemy standing first in it and holds for anything else. Aircraft in the line are not looked for; underground and on a map without heights only the units and buildings are traced. The port's trace ends at the aim point; the original's runs (length + 256) / 64 steps of a quarter cell, a cell past the aim | port (aircraft, end) |
| Rockets | the steering keeps the port's binary angles (65536 a turn) and looks the sine up at the original's 256 steps; the start pitch is the weapon's `BarrelBetaAngle` (signed low byte, as for grenades and shells; 0 for the shipped rocket launchers): the barrel's animated pitch is not modelled | port |
| Ballistic dive | a shell bursts where its dive goes under the surface of a cell, roofs of buildings and ground units included (units raise the cell heights the original's point test reads, 0x4B21D0); super missiles test the plain ground; the last tick of a dive is tested too, and a shell that reaches its aim bursts at the path's end height | port |
| Beams | a beam that took over an enemy standing first in the line keeps going when the unit the turret aimed at dies or when the shooter is ordered to attack the beam's own target; it breaks when the shooter takes any other target (a shooter with no target keeps the beam while range + ½ cell and the turret's aim hold) | port |
| Shots at a point | a bullet or instant shell (Type 4/5) or a beam fired at a ground point is traced to it like a shot at a unit (0x4511B0): the first unit or building in the line takes the whole damage, else the ground at the point | port |
| Area waves | a unit is struck once, when the wave's edge has reached it (its distance below the radius so far and below the blast radius), with the damage of that distance; the struck units are listed on the shot, so a moving unit is neither missed nor hit twice | M |
| Anti-missile | interception stays instant at the missile's height and only in a ballistic missile's dive; SDI's delay and the anti-rocket's flight are not modelled | port |
| Super missiles, meteors | their area hit strikes everyone in reach at once by the distance on the ground (the earlier rule), not as a wave | port |
| Aircraft and the line of fire | the line of fire is not traced when the shooter or the target flies (the original traces it) | port |
| Buildings in delivery | an LC building hanging in its delivery (or falling) counts as an aircraft for shots in flight, for range (in space) and for area waves (at its height): it is met within half a cell on each axis of its position at the base of its hull (the delivery's building height), and shots aim at that point. The original counts it as airborne (virtual +180); its point test was not followed for it | port |
| Moving aside | the original's tank script moves a unit aside when its line of fire is blocked (inRangeBadHit); the port does not: an attacker with no way closer waits behind a unit of its own side, an ally or a neutral one (a building like that makes it give up) | port |
| Ammunition member | a shot uses the best member its owner has researched at the moment it fires; the original fixes the member on the cannon when it is made and at each refill (0x44CAB0, 0x4153B0) | port |

Open: meteors (16) and types 17 and 18 were not read in detail; the cell surface is one value per cell in the original;
aircraft move between bands over a cell, the port takes the band of the cell it enters.

## Experience and banners

Read from `Earth2150.exe` (2.8.7/IEO 2.9, `dumpbin /disasm`) on 2026-10-22; **V** = read from the code. The port:
`SimWorld.Experience`, `Units/Experience.cs`, `RulesAdapter.ExperienceTable`.

| Rule | Original | Conf. |
| --- | --- | --- |
| Kills | An entity gets a kill when its shot destroys an entity of a player its own player is at war with: the missile's hit handler calls 0x4109A0 with the shooter (the missile's owner, +0xC0) whenever `CActive::Hit` reports the target destroyed (direct hits 0x49D765, 0x49D814, 0x49D894; area hits 0x49E319, 0x49E469). The test is the shooter's player's enemy mask (+0x44 of its player data) against the victim's player bit (+0x30): own, allied and ownerless entities give nothing. Units, buildings and mines all count, towers too; the counter is a word at entity+0xC0 | V |
| Level | the byte at entity+0xC2: 0 until the first kill, then after every kill the number of entries of the table at 0x740FD0 (0, 4, 12, 28, 60, 124, 252, 508, 1020) the kills reach: level 1 after 1 kill, 2 after 4, 3 after 12, 4 after 28, 5 after 60, 6 after 124, 7 after 252, 8 after 508. 1020 kills would give 9, past the nine `EXPERIENCE_PARAM` entries; the port stops at 8. The IEO community patch 2.9 (module `EarthEftbpExtensions.ieo` 1.1.1, "experience level overflow" in its changelog) does the same: at run time it writes 0xEC to 0x410A1D, the low byte of the loop's end `cmp eax, 0x740FF0`, so the loop ends at 0x740FEC and stops at 8 (read 2026-12-08) | V |
| What a level gives | `EXPERIENCE_PARAMn`, read as `table[level × 6 + i]` (0x410B80; values in the rules: [0] 0/0/0/1/1/1/2/2/2, [1]-[3] 0, 10 … 80, [4] 0/0/0/0/1/1/1/1/1, [5] 0/0/1/1/1/2/2/2/2): [0] the movement delay per cell less that many ticks (0x4B51E8, the speed by terrain); [1] hit points + percent (0x410220, the maximum; regeneration and repair stop there, 0x40E9C4); [2] + missile `Damage` × percent / 100 per projectile, rounded down, before `PlusDamage` (0x4512BB, towers 0x426BE9); [3] `ShootDelay` less `ShootDelay` × percent / 100, rounded down (0x44FE6A); [4] the weapon's sight level `RangeOfSight` + n (0x455560); [5] `RangeOfFire` + n cells, before the sonic weapons' three quarters (0x4554D2). The unit info's "SCHAD" adds [2] (0x4555E6) | V |
| Promotion | when the level changes, the hit points are scaled with the maximum: hp × new / old, so a unit at full health stays full (0x410A4B) | V |
| Banners | an `OmnidirectionalEquipment` with `LookRoundTypeMask` bit 1 (`EDBANNER`, `UCSBANNER`, `LCBANNER` on a unit's small turret slot, `EDBANNERB`/`UCSBANNERB`/`LCBANNERB` on buildings) looks around every 21 ticks (its countdown, 0x497A13) for entities of the players its owner shares sight with (own and allied, player+0x24), on its layer, in the blocks of 4 × 4 cells whose offset (dx, dy) from its own block satisfies \|dx\| ≤ ⌊√(R² − dy²)⌋ with R = `LookRoundRange` (0x497A30; the circle table is built at 0x40CF2B). Each gets `BannerAddExperienceLevel` (2 in every banner) as its banner levels; a second banner overwrites them, so banners do not add up (0x4105A0). The level getter (0x4102A0) adds them, up to 8, while the mark was set in the current or the previous 21-tick window (the windows shift every 21 ticks, 0x469715 and 0x4103E0): an entity keeps it for 21 to 42 ticks after leaving. A banner raises damage, shoot delay, sight, range and movement; hit points follow the kills only (0x410220 reads the byte at +0xC2 itself). Reach: R = 2 (unit banners) is 13 blocks, about 4 to 12 cells from the carrier; R = 3 (building banners) 29 blocks | V |
| Statistics | every unit lost counts at its level (0x4CB988, player statistics +0x220); when the statistics are taken, every unit still standing too (0x4C93DE) | V |
| Display | the selection display option „Erfahrung“ (`Graph.Selection.Show.Experience`, bit 0x10 of the selection bars' mask, 0x404B22); its drawing was not decoded. The install has no rank texture (`Textures\leader.tex` is the leader mark next to the effect `disable`) | H |
| Tutorials | the LC tutorial asks players to keep experienced units alive; units keep their experience on the way between the worlds of a campaign (the port carries the kills with the unit) | H (text) |

The port follows these rules: `Unit.Kills`, `ExperienceLevel` (the stored level), `EffectiveLevel` (with a banner),
`MaxHp`, `Speed`, `SightRadius`; every range check goes through `SimWorld.RangeOf` / `MaxRangeOf` (the line-of-fire
range rule). Port choices: all banners look at the same tick (every 21 ticks) instead of each at its own phase; the
movement bonus applies to the speed from the lowest movement delay (the port has one speed per unit); kills are
carried with the entity (`EntitySnapshot.Kills`, also through transporters and `ScriptTransferUnit`), banner marks
with its activity; the state hash covers them once anybody has a kill. Display: one pip per level over the health bar
(gold for the unit's own levels, light blue for a banner's), „Stufe n · k Abschüsse“ in the unit info with the bonuses
in its tooltip, the statistics' experience rows (`PlayerStatistics.CountExperience`), the designer's banner line
(„Banner: +2 Erfahrungsstufen in der Nähe“). `Balance.tscn --ttk` prints VET and DUELVET lines (ROADMAP, Balance).

## Mines and minelayers

Read from `Earth2150.exe` on 2026-10-22 (**V**), the rules (**H**) and the unit scripts `Units\Sapper.eco` and
`Units\Ai\Sapper.eco` (the same cycle; the computer player's has no lights). The port: `SimWorld.Mines`,
`Units/Mines.cs`, `GameHud.Mines.cs`, `World/MinePresenter.cs`.

| Rule | Original | Conf. |
| --- | --- | --- |
| Minelayers | the `Sapper` chassis `EDUMI1/2` „ZT 200/210 Minenleger“ and `UCSUMI1/2` „Minenleger“: `MineId` EDMINE, `MaxMinesCount` 10 / 20 (full when built, 0x532084), `MinesLookRange` 1, put animation frames 0-49 down and 50-99 up, `PutMineSmokeId` SMOKE_MINER. They count as military for the unit limit (0x52B570) | V / H |
| The mine | `EDMINE` (class Mine 0x801): `MineDamage` 1000, `MineTypeOfDamage` 2 (NoShield: passes shields, armour counts), HP 1, `Cost` 50, `KillExplosionId` EXP_FIRE_MED1, mesh EDWMI. The levels place no mines | H (data) |
| Laying | `CallPutMine` (0x5327A0) needs a mine on board and no mine on the cell on its layer (bit 8 << layer of the cell grid 0x8080A0). The arm goes down (AnimDownEnd − frame ticks), the mine is created on the minelayer's cell for its player, seen by the player's allies (0x5324B3), the arm goes up: the mine lies 51 ticks after the start, the next point follows 101 ticks after it. When the last mine is laid the minelayer asks for supply (0x53255D) | V |
| Orders | `MineTerrainClose` / `Medium` / `Far` over a rectangle („Minenlegen 100%“, „50%“, „25%“), `MineTerrainLine` („Minenlinie“), `UserPoint0` (button „Mine legen“, key M: adds a point and drops an area in progress). Every other command resets the points. For each point the script drives there (`CallMoveToPointForce`) and puts the mine; without mines it waits on the point (`WaitForMines`) | V (script) |
| Areas | 0x532F50 starts in the corner nearest to the minelayer and walks along x when the area is at least as wide as it is high, else along y, turning at the edges like a plough (eight directions). 100 % takes every cell (0x533200); 50 % moves two cells a step and starts the next row one cell in, or on the edge, so the field is a chessboard (0x533480); „25 %“ walks every cell and takes one when the game's random number mod 3 is 0, but never skips more than three in a row (0x533880): about 41 % of the cells. A cell is skipped when the minelayer cannot stand on it or something else stands there (0x533BF0; mines do not count) | V |
| Lines | 0x411EA0 walks from cell centre to cell centre in half-cell steps of the octagonal length (largest + smallest / 2); where a step changes both coordinates, the cell along the steeper axis of travel comes first: a 4-connected line, a mine on every cell | V |
| Going off | every mine looks every 7 ticks (a countdown of 6, 0x498170) whether something stands on its cell, and takes the first entity there that belongs to a player its owner is at war with, is not an aircraft in the air (vtable +0xB4/+0xB8), stands on the cell (a moving unit with its cell, a standing one with its footprint) and is a building or a unit whose `StandType` is neither 0 nor 2 (every LC ground unit has 2: they hover over mines). It deals one hit of `MineDamage` with `MineTypeOfDamage` (vtable +0x4B0) and is gone; the kill counts for the owner's statistics, no unit gains experience | V |
| Seen | by the owner and its allies only. A minelayer uncovers the other players' mines within `MinesLookRange` blocks (the disc of the banners) for its side every 19 ticks, with the sight update (0x532CA0, 0x469737); the mark lasts the current and the previous 21-tick window (0x4986C0). Radars do not uncover mines (the mine's radar mark is a no-op, vtable +0x4D8 = 0x547AC0) | V |
| Destroyed | HP 1: area hits of enemies destroy them (0x49DA90 hits every entity in reach) and count as a kill for the shooter | M |
| Supply | a minelayer's ammunition is its weapons' rounds plus its mines (vtable +0xE8/+0xEC, 0x533DA0, 0x533DC0); supply transporters hand mines over like rounds (0x533DE0 from 0x54E584); the script native `RegenerateAmmo` refills them with the rounds (0x587CC0 calls 0x4153B0) | V |
| Computer players | `EnableAIFeatures2` bit 0x8 (`ai2BuildSappers`) exists, but no shipped AI or mission script sets it, and the computer player's factory list has no minelayer. The minelayers the levels place (`EDUMI1 # EDWCH1` / `UCSUMI1 # UCSWTCH1` in !142, !144, !165, !263, !344, !372 and _skirmish12) only fire their chain gun | V (scripts) / H |

The port follows these rules. Port choices: a mine resupplied costs its `Cost` (50 CR, as a round costs its missile's
price; M); a point the minelayer cannot reach is given up after three tries (the original script retries for ever, its
comment suggests a counter); several minelayers given one order each work through it (cells already mined are skipped
when they get there, as in the original); the 25 % field draws from the world's random generator; units do not drive
around mines they know of (no avoidance was found in the executable). HUD: „Mine legen“ (Ctrl+M; the original's M is a
tray key here), „Minenfeld“ (Ctrl+F; pressing it again switches 100 / 50 / 25 %), „Minenlinie“ (Ctrl+L), with a preview
of the cells (under the fog of war judged by what the player knows; only the mines the player sees are marked: see
[interface](../roadmap/interface.md), „Building placement“); mines on board in the unit info; minelayers ask for supply like other ammunition units („Munition“,
„Nachladen“). Mines are part of world snapshots (`WorldSnapshot.Mines`), the mines on board go with the unit, the
points with its activity, all in the state hash. Not modelled: the put smoke; whether the ammunition artefact refills mines was not checked (the port's does not).

## Stealth and detection

Read from `Earth2150.exe` on 2026-10-22 (**V**; the aura routine 0x497A30 and the entity vtable slots 0x4C0-0x4EC).
The port: `SimWorld.Stealth`, `Units/SensorStats.cs`, `SimWorld.IsVisibleTo`, `World/StealthPresenter.cs`.

| Rule | Original | Conf. |
| --- | --- | --- |
| Equipment | `OmnidirectionalEquipment` with `LookRoundTypeMask` bit 2 („radar“): `EDRADAR1-3` on the ED radar `EDBRA` (`LookRoundRange` 3/4/5), `UCSRADAR1` (1), the LC detector `LCSOB1/2` (1/2); bit 4 („screamer“) together with 2: the ED screamer `EDSCREAMER1-3` „Geräuschgenerator“ (mask 6, 1/2/3); bit 8 („shadow“): `UCSSHADOW1-3` on the shadow tower `UCSBSH` and `UCSWSH1-3` on units (1/2/3). objdef's designs: `EDUOH1: EDSCREAMER1`, `UCSUML1: UCSWSH1`, `LCUOB1: LCSOB2` | V / H (data) |
| Look-around | every 21 ticks (the equipment's countdown, 0x4979E0) the carrier visits the entities on its layer in the blocks of 4 × 4 cells within `LookRoundRange` (the banners' disc, see [Experience and banners](#experience-and-banners)); blocks its owner has not explored are skipped (the block mask 0x767F70 against the owner's player bit, 0x497C6D) | V |
| Radar (2) | every entity of another player in reach (player bit not the owner's, `~[player+8]+0x30`) gets the owner's sight-sharing mask (player+0x24: own and allied) in its seen-by mask entity+0x60 (vtable +0x4D8 = 0x410560). That needs no line of sight and ignores shadows. Mines are not marked (their slot is a no-op) | V |
| Screamer (4) | every vehicle of a player the owner is at war with (`[player+8]+0x44`) in reach is marked jammed (vtable +0x4E0 = 0x410590, entity+0xCB bit 0x01). A jammed vehicle's command entry (vtable +0x568 = 0x535910) drops every command 5..0x7C (0x5359E0 is not called): it takes no orders, from players, scripts or groups (0x4C2845 forwards a group's orders the same way), and goes on with what it does. Buildings are not jammed (their slot is an empty `ret`, 0x4A7DA0). A screamer is also a radar (mask 6). The renderer draws a mark on jammed units (0x5D4E3A) | V |
| Shadow (8) | every vehicle of the owner and its allies (player+0x24) in reach is hidden from every other player: entity+0xC6 \|= ~(player+0x24) (vtable +0x4DC = 0x410570), unless its lights are on (byte entity+0x40, which follows the time of day: on at night). Buildings are not hidden (their slot is a no-op, 0x547AC0), the shadow tower neither | V |
| Hidden | the sight pass of every viewer (0x40ED90) skips an entity whose shadow mask (entity+0xC6 \| +0xC8, 0x410490) holds the viewer's player (0x40F0D2, also 0x40F4ED, 0x40F915): a hidden vehicle is not seen by sight, so it cannot be targeted or shown, unless a radar mark of that side (entity+0x60) shows it. Firing does not reveal it | V |
| Windows | the marks of the current 21-tick window move to the previous one every 21 ticks (0x4103E0: +0xC4 ← +0x60, +0xC8 ← +0xC6, the jammed bit 0x01 → 0x10): a mark lasts 21 to 42 ticks after the equipment last reached the entity | V |
| Own display | an own vehicle that is hidden from somebody and that no player outside its alliance sees gets a mark drawn on it (0x4104C0 → 0x5D4BE9) | V |
| Scripts | the unit natives `HaveShadow` / `HaveScreamer` (333/334) test for a mounted shadow / screamer (0x4B6C50, 0x4B6BC0); the port runs no unit scripts | V |
| Computer players | aiBuildScreamers (0x40000): every 20 ticks (phase 15) the AI queues one unit of its design kind 3 when its platoon units without a screamer outnumber the kind-3 units it has queued and none is pending (0x582BB7-0x582D31). aiBuildShadows (0x20000): the same for kind 2, but the check divides the tick by 10 and compares the remainder with 10 (0x582A0F), so it never runs: computer players never build shadow units | V / H (the design kinds) |

The port follows these rules (`Unit.HiddenFrom`, `DetectedBy`, `IsJammed`; `SimWorld.IsHiddenFrom`, `IsCloaked`).
`SimWorld.IsVisibleTo` is the one test targeting (`AutoEngage`, attack orders, line of fire checks only what it lets
through), the computer players' knowledge (`AiPlayer.Intel`), scripts (`IsVisible`) and the display ask: an entity a
radar mark of the player's side reaches is seen even out of sight, a vehicle a shadow hides from the player is not
seen anywhere. A jammed vehicle is left out of every order (`SimWorld.OwnedUnits`, the order lists), so it cannot be
given away either while jammed. Port choices: all carriers look at the same tick (every 21 ticks); explored is checked
per block from the port's per-cell explored mask; the lights rule is not modelled (the simulation has no time of day:
the port's day and night are presentation); carriers work while finished, as banners do (no power check). Marks are
part of world snapshots and the state hash. Display: hidden own and allied vehicles are drawn half transparent
(„Getarnt“ in the unit info), jammed ones show „Gestört – nimmt keine Befehle an“; the designer names the roles
(„Tarnung“, „Störsender“, „Ortung“ with their reach in cells). Computer players: ED with aiBuildScreamers keeps one
screamer unit (`EDUOH1 # EDSCREAMERn`) per 8 armed units, at most 3, and lets it escort the army (port choice: the
original's rule would keep queueing them); no shadow units, as in the original.

## Teleporters

Read from `Earth2150.exe` on 2026-10-22 (**V**), the levels (`!113`, `!122`, `!134` …) and the briefings. The port:
`SimWorld.Teleport`, `GameHud.Teleport.cs`, `SelectionController.Teleport.cs`, `HudSelectionPanel.Stealth.cs`.

| Rule | Original | Conf. |
| --- | --- | --- |
| Building | `UCSBTE` „Teleport“, `BuildingType` 16, 2 × 3 cells, HP 1500, cost 1500, `NeedPower` 50, `ShootExplosionId` EXP_TELEPORT_B; no charge, delay or capacity fields | V (data) |
| Connection | building command 0xFA „Zielort“ (translateCommandSetTeleportDestination, „Zielteleporter festlegen“) with a target (0x42435D): the target must be a building of type 16, not the teleporter itself, of the same player or an ally (the target's player bit in the owner's player+0x24); 0x430BA0 then sets building+0x290 and replaces any earlier one. One way: the briefing of `!122` says „Dadurch wird eine Verbindung in eine Richtung aufgebaut … für beide Richtungen den zweiten Teleport auswählen und auf den ersten klicken“. The levels link each UCSBTE to its partner (MIS linkA) | V |
| Show | command 0x91 „Ziel zeigen“ is offered only while a destination is set (0x435DB7) | V |
| Status | „Verbunden“ while a destination is set, else „Nicht verbunden“ (translateBuildingTeleportConnected/NotConnected Long/Short, 0x4DD62F) | V |
| Working | the pad becomes a transfer cell (cell flag 0x40000 at the entrance point, 0x430BA0, 0x41D752) only while the teleporter and its destination both work (building+0x114, the switch-on routine 0x41D6A0 that power drives); either stopping clears it (0x41DDF9, 0x420D85). Briefings: V1.5 in `!122` „hat eine eigene Energiequelle“, V2.0 in `!134` „muß noch an die zentrale Energieversorgung angeschlossen werden“; every level puts an energy transmitter by the home teleporter and a power plant by the far one | V |
| Pad and door | the entrance point is the mesh's attachment 0x2E (PR, vtable +0x528 = 0x42FFD0), the exit 0x2F (MV, +0x52C); UCSBTE: PR (1, 1) on the building, MV (2, 1) in front of it. The same transfer flag marks tunnel entrances (type 25) | V |
| Pathfinding | the region graph links the regions at transfer cells (0x561180, 0x563A60), so the original's pathfinder can route through a working teleporter | V (structure) / H |
| Tests | `!113`: the second goal asks the mech of point 1 to reach point 2 beside the far teleporter after the home one was given to the player; `!122` the same for the tunnel-test mech; `!134`: there and back through the pair | V (scripts) |

The port: a ground or hover vehicle (any player's, as with tunnel entrances) standing on the pad of a teleporter whose
destination stands and both work (finished, not disabled, `Unit.HasPower`) comes out at once at the destination's
door, or the nearest open cell, facing out; a move onto the pad is then done. The pad leaves the footprint when the
teleporter is finished, so vehicles can be sent onto it (right click on an own or allied teleporter). HUD: „Zielort“
(click a teleporter; also a right click with the teleporter selected) and „Ziel zeigen“ on the command card, „Verbunden
· Ziel bei x, y“ / „Nicht verbunden“ (and „Keine Energie“) in the unit info, the teleport effect at both ends. Port
choices: no waiting time or charge (the rules have none); the port's pathfinder does not route through teleporters, a
vehicle uses one when sent onto its pad. Connections are part of world snapshots and the state hash and follow an
entity given to another player.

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
  buildings, 0x10 repaint, 0x20 upgrade. All are implemented (2026-10-22); take-over, repaint and upgrade are in
  [Repair units: take-over, repaint, upgrade](#repair-units-take-over-repaint-upgrade).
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
  `CallPutAmmo` (the AnimSupplyDown frames), back to `GetSupplyCenterLoadPosition`, `CallLoadAmmo` (V since 2026-11-18,
  see [Supply in the engine](#supply-in-the-engine-read-2026-11-18)).
* Units ask for supply: `SendSupplyRequest` ("Munition anfordern", `translateCommandSupplyDescription`), and on their
  own from the unit script's `OnCannonLowAmmo` event. "Nachladen" (`translateCommandGetSupply`, "Zur Basis fliegen und
  Munition laden", script `FlyForSupply`) sends aircraft back to the base to reload. "*RZ: Munition" is a retreat mode
  for units out of ammunition. The settings "Schnelle/Mittlere/Langsame Reaktion auf Munitionsanfrage" are the supply
  centre's: they set how long a request waits before a transporter is called (see below; modelled since issue #6, stage 5).
* **Cost.** Only some missiles have a `Cost`: artillery shells `MIS_HR1-4` 500/1000/2000/5000, bombs `MIS_BOMB1-3`
  20/30/100 and `MIS_PLBOMB*` 20; all others 0. Together with "Kosten für Munition" on the statistics page this reads
  as a price per round resupplied (M).
* **Unit of `AmmoCapacity`.** 500 is read as rounds (a chain gun carries 100-200, rockets 30-120, artillery 1);
  "Munition: %d" in the designer counts rounds too (M).
* Towers (`EDC*`, `UCSC*`, `LCC*`) are ammunition weapons as well (`NeedExternal` 1, 100-400 rounds) and are supplied
  the same way (M).

### Supply in the engine (read 2026-11-18)

Read from the shipped unit scripts (`units\Supplier.eco`, `units\Helicopter.eco` and their `Ai\` copies in
`Update001.wd`, disassembled with `tools/re/eco_disasm.py`) and from `Earth2150.exe`. The natives are registered by
calls of 0x6D13B0 with an empty name, so native id N is the N-th call (checked on ids 23-26, 58, 60, 253, 1239); the
supply transporter's class vtable is 0x7377F4.

| What | Original | Conf. |
| --- | --- | --- |
| Who calls a transporter in | the supply centre, not the transporter. Its per-tick function (0x425DB0, building type 8, set in 0x4180B0) runs only while the centre is switched on (+0x114, driven by power). Every 40 ticks it drops dead requests, takes its nearest transporter with no deliveries pending (0x432D30), checks that some queued request fits that transporter's capacity and the owner's money (0x432BD0), and calls it in with the script command `MoveToSupplyCenterForLoading` (slot 42) once the oldest request has waited out its delay (0x433130) or the queued demand fills one transporter (0x433270); then it pauses 100 ticks. No free transporter or nothing affordable: it tries again in 80 ticks. A centre without transporters hands its queue to another own centre that has some | V |
| Stock | a transporter carries no stock of its own between trips: it loads only what the queued requests need | V |
| Load point | the centre's LN pad (mesh attachment 48, turned with the building, on the cell centre; height = building + LN; facing = building + LN, to 1/8 turn; 0x54DB40 → 0x4310B0). One per centre, shared by its transporters and by aircraft that reload there; all three centres carry it (`EDBAB`, `UCSBAB`, `LCBAB`, slot 48, read with the probe's `mshinfo`). The 1.0 script landed there (`CallMoveAndLandToPointForce`), 2.8.7 flies there (`CallMoveToPointForce`) | V |
| Loading | only on the pad cell with no deliveries pending (0x54D350, call 23). The transporter moves to its own cell in the "land" move mode with the pad's height as an explicit height (0x4A8FC0, flag 0x200000): it sinks band by band to the lowest free band over the pad and holds the pad's height, taking no ground cell (not the ground landing of 0x4B1B70), and turns to the pad heading, then waits 40 ticks, more 40-tick steps while the centre is switched off (states 54-57 of 0x54CE00); no animation. 0x431D10 first refunds undelivered rounds and queues their requests again (0x54DDB0), resets the capacity (params +0xC4, read as `AmmoCapacity`, H), then takes the queued requests in order, each weapon's missing rounds weighed by a missile field (+0x5C, name not resolved), skipping what does not fit and stopping when money runs out; the centre's owner pays at once, each round at the `Cost` of the best researched ammunition of its line (0x4C9110, spending category 12) | V |
| Waiting | without requests the transporter waits at the centre's rally point (+468..472): by default 4 cells from LN along the building's heading, the nearest suitable free cell (0x433AD0, 0x433CB0); the player moves it with the building command 0xFB, as for factories (`translateCommandSetSuppliersLandingZone`) | V |
| Requests | sent to the best own centre (0x4CE6F0: working ones and ones with transporters first, distance, queue length; H). Two kinds: from the script native `SendSupplyRequest` (0x4B62E0, ground and hover units; the tank script sends it from `OnCannonLowAmmo`, a weapon at half its rounds or less) and from towers (0x42FBC0); and from the engine when a weapon runs dry after a shot (0x44F560 → 0x4B5870) or a minelayer has no mines left (0x5323B0). Aircraft never ask (both paths skip the air families) | V |
| Delay before the call | d = distance from the centre to the asking unit (cells, largest + smallest / 2). Script and tower requests: 40 ticks within 10 cells, else 100 + 80 × (d − 10) / 246. Engine requests, by the centre's setting (table 0x741130): Quick 80, else 140 + 80 × (d − 10) / 246; Average 250, else 350 + 200 × (d − 10) / 246; Slow 350, else 450 + 300 × (d − 10) / 246. The table has two more rows per setting, picked by a per-request value that starts at 0; nothing was found that changes it | V (rows 2-3 unused: H) |
| Reaction setting | a byte of each supply centre (+668): 0 Slow, 1 Average, 2 Quick; Quick by default (constructor 0x4172E0); building command 0xFC with 0xFF cycles it (0x424100); keys `translateCommandSetSuppliersResponse{Quick,Average,Slow}` | V |
| Aircraft reload | `units\Helicopter.eco`: when a weapon runs dry (`OnCannonNoAmmo`), or it is idle or attacking with none left, it asks for a place (`FindSupplyCenterPlace`, 0x4B76B0 → 0x413240: own centres, working ones first, any within 1.5 × the nearest one's distance, taken in turn by a per-player counter), remembers where it was and what it was attacking, and flies to that centre's LN pad. On the pad cell `CallGetFlyingSupply` (call 12, 0x4A8A40) takes it down over the pad the same way as a transporter (land mode, the pad's height, no ground cell); after 20 ticks (more 20-tick steps while the centre is switched off; 0x4A7EF0) every weapon and a minelayer's mines are filled at once, paid by the centre's owner, as many rounds as the money allows (0x433760). Then it flies back to where it broke off and goes on with its attack on the same unit or point; with none, it takes its next order. While reloading on a working centre (`IsOnWorkingSupplyCenter`, 0x4B79A0: a switched-on supply centre on its cell, any owner) it refuses new orders. In a platoon: `units\Platoon.eco` repeats its attack order to every member every 60 ticks while the target lives, and stops all members when it dies; an aircraft without ammunition answers the repeated order by flying to reload again, so the platoon's attack outlasts the reload trips | V |
| Ground units at a centre | no reload near a supply centre: units are refilled only by transporters (0x54E490), aircraft on the pad (0x433760) and a centre's own weapons (0x42FBC0) | V |
| Open | what happens when two aircraft, or an aircraft and a transporter, want one pad (no reservation found); the missile field +0x5C; that params +0xC4 is `AmmoCapacity` | — |

### Remake rules (`SimWorld.Support`)

| Rule | Remake | Conf. |
| --- | --- | --- |
| Repair | a repair unit next to (2 cells from) an own or allied unit or finished building restores `RepairHPPerTick` HP and removes `RepairElectronicsPerTick` electronics damage every `TicksPerRepair` ticks, free of charge; it drives there first | M |
| Auto repair | on by default; an idle repair unit takes the nearest damaged own or allied ship, ground unit or building within its sight radius (a landed aircraft counts as a ground unit [port]; a flying one, or one hovering over a pad, does not): the shipped repairer script calls `BuildTargetsArray(13, 10, 15)` without a distance limit, and that searches the unit's sight range (0x4B7370 → 0x40ED30, in 4-cell blocks, 0x4136B0); the port's check also accepts a neutral player's damaged unit or building that the repair unit's side sees, whether the original's does is open ([#72](https://github.com/N2Devil/blue-heat-port-earth2150/issues/72)); the SDK's version of the script only takes targets closer than 6 and returns to its post; neither shipped | V (search) / M (radius in cells) |
| Requests | since issue #6, stage 5 (`SimWorld.SupplyQueue`), as in the original ("Requests" above): the player's combat units ask when a weapon is down to half its rounds or less and when told to ("Munition anfordern", F4; a right click on an own supply centre or "Nachladen" does the same [port]), towers likewise; for every unit, the computer players' too, the engine asks when a weapon ran dry or a minelayer has no mines left. A unit asks once, at the best own centre (switched-on ones first, then ones with transporters, then distance cost 5/10/15/25 a cell beyond 16/36/100 cells plus the queue length); aircraft never ask | V (rule) / H (centre choice) |
| Transporters | carry nothing of their own. The centre, while switched on, looks at its queue every 40 ticks and calls its nearest free transporter in when the oldest request has waited out its delay (by its kind, the distance and the centre's "Reaktion") or the queue fills one; then it pauses 100 ticks, 80 when no transporter is free or nothing fits the money. The transporter goes down over the LN pad (as rearming aircraft do), waits 40 ticks (longer while the centre is switched off), refunds what its last load did not hand over and asks for it again, takes the queue in order, hands the rounds over unit by unit after the put animation (`PutTicks`) and waits at the centre's rally point: 4 cells from the pad along the heading, or where the player set it ("Zielort", a right click on the ground). A centre without transporters hands its queue to one that has | V (rule) / M (put animation; rally cell without the free-cell search) |
| Supply centre | nothing reloads near a centre (the port's old 3-cell reload went with stage 5). "Reaktion" on the command card cycles Quick → Average → Slow (Quick for a new centre); its panel shows its transporters, the requests in its queue and the setting | V |
| Aircraft | since issue #6, stage 2 (`SimWorld.Rearm`): combat aircraft rearm as in the original ("Aircraft reload" above): a weapon run dry or no rounds left sends one to the LN pad of an own supply centre in reach, taken in turn; over the pad 20 ticks, then every weapon at once, paid by the owner; back to where it broke off and on with the same attack. "Nachladen" (F6) and a right click on an own centre send one too. They never ask for supply, supply transporters do not serve them, and computer players' aircraft rearm instead of fleeing | V (rule) / [port] (attack-move resumed) |
| Price | each round costs its current ammunition's `Cost` (the best researched member of the missile line); the centre's owner pays a whole load when the transporter loads it; what is not handed over is refunded at its next loading [port]: the delivery's cost less the value of the rounds handed over (the original's refund rule was not read) | V (rule) / [port] (refund) |
| No supply | without supply an empty weapon stays empty (as in the original); idle units whose weapons are all empty ammunition weapons do not chase enemies. `CombatTuning.AmmoFallback` brings back the old 30 s refill for experiments | H (rule) / M (no chasing) |
| Unpaid rounds | a load stops at the first request the money no longer covers; a queue with nothing a free transporter could take and the owner pay for waits 80 ticks | V |
| Power | a supply centre works its queue and loads transporters only while switched on (it has power); aircraft rearm over its pad likewise | V |
| LC regenerator | own and allied entities with `HpRegeneration` within `LookRoundRange` sight levels (1 → 4 cells) of a regenerator regenerate `RegenerationHPMultiple` times as fast; the strongest regenerator in reach counts | M (radius L) |
| Scripts | `GetAmmo` / `GetMaxAmmo` return the rounds of the unit's ammunition weapons, `RegenerateAmmo` refills them | M |
| Mines | a minelayer's mines count as its ammunition (`AmmoOf`, `NeedsAmmo`): the engine asks when the last one is laid, the player when told to, and transporters bring them at the mine's `Cost` each (see [Mines and minelayers](#mines-and-minelayers)) | V (rule) / M (price) |

## Repair units: take-over, repaint, upgrade

Read from `Earth2150.exe` (IEO 2.9, `dumpbin /disasm`, 2026-10-22) and the shipped unit scripts (`Scripts\units\Repairer.eco`,
`Scripts\units\Ai\Repairer.eco`, decompiled). Levels: **V** read from the code, **H** consistent evidence, **M**
inferred, **L** assumed. The port's code is `src/Earth2150.Simulation/SimWorld.Refit.cs` (with the repair loop in
`SimWorld.Support.cs`), the HUD `game/src/UI/GameHud.Refit.cs`, the computer player `game/src/AI/AiRefit.cs`.

The repairer class (vtable 0x7355E0) keeps its operation in a byte (+0x1A4: 1 repair, 2 convert, 3 repaint, 4
upgrade) and counts the work down in +0x1A6; its equipment's params are the Repairer record (fields above). The
script natives `CallConvert`/`CallRepaint`/`CallUpgrade` issue unit commands 0x14-0x16; `CanBeConverted` and friends
are vtable 0x3A8-0x3B4 (0x531060-0x531330).

### Take-over (Convert, „Übernahme“)

| Rule | Original | Conf. |
| --- | --- | --- |
| Who | a repair unit with capability 0x4 (units) or 0x8 (buildings); as compiled, a building is also taken over by equipment that only takes units (`(building && 0x8) \|\| 0x4`, 0x531160). Both repairers have 31 or 63, so all take over both | V |
| Target | a living unit or building (type 0x101) of another player that is an enemy (relation mask +0x44) or neutral (+0x42), never an ally, never an entity without a player, not the repair unit itself, **and disabled** (entity flag 8, set while the electronics damage exceeds `DisableResist`, the same flag the repair code re-enables at 0x40FF94). Damage does not matter | V |
| Time | the convert state counts field 23 down (50 ticks, UPG1 25 = 2.5 s / 1.25 s) while the target stays disabled and in the same world; the repair unit stands next to it (it drives there first, `GetOperateOnTargetLocation`) | V |
| Effect | the target's player changes (vtable 0x5A0, ChangePlayer: a non-allied target stops what it did) and its electronics are cleared and re-enabled (0x410200). It keeps its hit points, weapons and ammunition. Free of charge | V |
| Statistics | ChangePlayer books the unit for the receiver like a unit handed over (+0x58); the port counts `UnitsReceived` | M |
| Automatic | the player's repairer script switches capture mode on in `Initialize` (`m_2C = 1`): when nothing needs repair, an idle repair unit takes the first enemy (`BuildTargetsArray(13, 1, 15)`: ships, ground units, buildings; enemies only, not neutrals) in its sight that `CanBeConverted` accepts. The computer player's script (`units\Ai\Repairer`) sets it off (`m_2C = 0`). Repair goes first | V |
| Commands | `Convert` (hidden button, given by the cursor: right click on a disabled enemy) and `UserOneParam1` „*CaptureModus“ / „*Capture aus“ (`translateCommandStateCaptureModeDescription` „Übernahmemodus ändern …“) | V |

### Repaint

| Rule | Original | Conf. |
| --- | --- | --- |
| Who, target | capability 0x10; an own or allied (mask +0x24) living unit or building, not the repair unit | V |
| Colour | `SetRepaintSideColor` accepts a player slot up to the highest slot in use (0x5316D0); the script's `Initialize` starts with the slot after the own, `(GetSideColor() + 1) % (GetMaxSideColor() + 1)`; the „Rasse best.“ button (`SpecialSetRepaintSideColorDialog`, described as „Ausgeschaltete feindliche Einheit übernehmen“ in the German lan) opens the colour dialog | V |
| Time, effect | field 24 (50, UPG1 20 ticks), then the target wears that side colour (0x40DEB0); nothing else changes. The script repaints again while the colour differs | V |
| Lan oddity | the German `language.lan` calls the Repaint button „Capture“ and describes it as „Farbe des Fahrzeugs ändern / Übernahme“; the port's own label is „Umfärben“ | H |

### Upgrade

| Rule | Original | Conf. |
| --- | --- | --- |
| Who | capability 0x20: only `EDREPAIR2` / `UCSREPAIR2` (63) | V |
| Target | the repair unit's **own** player's unit or building (player bits equal, 0x531330), not an ally's, that has something better for one of the parts the toggles cover: a weapon or equipment part whose PAR group has a later member the owner has researched (0x411280: each slot and sub-slot against the player's best researched part of the group, 0x52C0D0), a chassis likewise (0x411330, 0x52C1A0), a shield generator below the chassis' `MaxShieldUpgrade` (0x410C90) | V |
| Toggles | „*Waffen-Upg.“ / „*Chassis-Upg.“ / „*Schild-Upg.“ (`SetUpgradeWeapons/Chasis/Shield`, bits 1/2/4 of +0x19C), all on when the unit is made (0x52E8DF) | V |
| Time | field 25 (100, UPG1 70 ticks) | V |
| Chassis | the best researched chassis of the line, if its record is of the same kind; **free**; the hit points keep their share of the maximum (HP × new max / old max), mesh and disable resistance follow (0x411CE0) | V |
| Shield | the best researched generator up to `MaxShieldUpgrade`; costs **the price difference** (new `ShieldCost` − old); a unit without a shield gets one (0x411B30) | V |
| Weapons | each upgradable part (weapons, sub-weapons and equipment such as the repairer itself; not upgrade copulas) becomes the best of its group researched for **half the new part's price**; the new weapon takes over the old one's rounds (0x4113B0, 0x41177F) | V |
| Money | each part is paid when it is fitted; one the owner cannot pay for is left as it is and its owner gets the lack-of-money message (0x4CB420). The script upgrades again while `CanBeUpgraded` still holds | V |
| Statistics | spending category 0xB (units, +0x2C) or 0xA (buildings, +0x28) | V |
| Buildings | a building's weapons are changed under upgrade copulas (see below), also when a repair unit upgrades them | V |

### Buildings' weapons („Waffenwechsel“, „Waffenupgrade“)

Every building with hard points (`Slot1Type`..`Slot4Type`: towers 0x10/0x20/0x30, but also bases, factories, mines,
headquarters and the UCS fortress) takes weapons and equipment on them. The building's command card shows
`translateCommandChangeWeapon` „Waffenwechsel“ (command 0x8C, hidden while the building is being built or changed) and,
when a weapon has a better one researched, `translateCommandUpgradeAllWeapons` „Waffenupgrade“ (command 0x101; key
`translateShortcutChangeWeapon` „Gebäudebewaffnung ändern“; `translateShortcutUpgrade` is the add-on's key, B in the original's
table, the port's Shift+B, issue #182). The option
`translateOptionsPauseInUpgradeDialog` „Pause im Waffenwechselfenster“ pauses the game while the dialog is open.

| Rule | Original | Conf. |
| --- | --- | --- |
| Weapon change | the dialog sends command 0x11B (hard point, main and sub part) per changed hard point (0x504B5B); the building pays the new part's `Cost`, **half** when it is of the same group as the part it replaces (0x410D60); without the credits nothing happens and the owner gets the message | V |
| Copula | the hard point gets the building's upgrade copula (`UpgradeCopulaSmallId`/`BigId`, `EDCBU1/2`, `UCSCBU1/2`, `LCCBU1/2`; UpgradeCopula entities 0x1002), the old weapon is removed; the copula counts the new parts' `TimeOfBuild` down (0x550DB0: params+0x14 of main and sub part, one per update, 0x550A93), then fits them. Without a copula the parts are fitted at once | V |
| Upgrade all | the repairer's weapon upgrade on the building (0x4242ED → 0x4113B0): every part with a better researched one, half price each, under copulas | V |
| Shield | buildings have `ShieldGeneratorId`/`MaxShieldUpgrade` too; the dialog's shield choice sends command 0x11C (0x411B30, the price difference) | V (not in the port) |
| Copula size | which copula a hard point gets is decided by the building (vtable 0x584); the port takes the small one for a hard point with bit 0x10, else the big one | L |

### The computer player

| Rule | Original | Conf. |
| --- | --- | --- |
| aiUpgradeCannons (0x20000000) | every 200 ticks (at tick % 200 = 65) the computer player goes through its buildings and sends command 0x11B for each hard point whose best weapon (its own choice, 0x576F50) differs from the fitted one (0x582382, 0x58DD80). The human player's headquarters does the same with „Autoupgrade“ („Auto-Upgrade Gebäude/Waffen“, status „Status: Waffenupgrade“, at tick % 200 = 75, 0x57A50F). Easy's script turns the bit off | V |
| Repair units | the computer player's repair units run `units\Ai\Repairer`: automatic repair on, automatic take-over off. The engine's computer player never issues Repair, Convert, Repaint or Upgrade commands (only the script natives create command objects 0xE-0x11) | V |

### What the port does (2026-10-22)

| Rule | Port | Conf. |
| --- | --- | --- |
| Take-over, repaint, upgrade | as above, in `SimWorld.Refit`; the target keeps its id (the original changes the player of the same object); the work time counts while the repair unit stands within 2 cells and starts over when it has to move; the animations' start and end frames are not added | V / M (timing within ±1 s) |
| Building weapon change | `ChangeWeaponCommand` (one hard point, a mount "WEAPON" or "WEAPON@SUB", empty removes it) and `UpgradeAllWeaponsCommand`; the copula is shown on the hard point (its mesh); several hard points changed at once all finish with the longest. Shields on buildings are not offered | V / M |
| HUD | repair units: „Übernahme“ (Shift+F2, also right click on a disabled enemy), „Upgrade“ (Shift+F4, UPG1), „Umfärben“ (Shift+F6), „Auto-Übern.“ (Shift+F3), „Rasse best.“ (the upgrade toggles and the repaint colour); buildings: „Waffenwechsel“ (Shift+F7, a menu of the researched parts that fit each hard point with their price) and „Waffenupgrade“ (Ctrl+F4). Status lines „Übernimmt …“, „Verbessert …“, `translateBuildingStateUpgrading` „Upgrading“. The game does not pause in the weapon menu | M (keys are the port's) |
| Computer player | aiUpgradeCannons: every 200 ticks „Waffenupgrade“ for every finished own building with a better researched weapon of its line, while affordable (the original also re-arms with weapons of other lines and empty hard points by its own choice: not modelled); its repair units' automatic take-over is switched off; the port adds sending the nearest repair unit that is idle or on a less urgent repair to an own unit knocked out by ion or electro hits (48 cells). The ammunition research the port had tied to aiUpgradeCannons now follows aiControlResearches | V (refit rule) / M |
| Repair steps | the original alternates per step between hit points first and electronics first (0x40FF20 with +0x1B8 toggled each step) and finishes at full health with the electronics at or below half the `DisableResist`; the port still repairs both every step until both are whole | V (not in the port) |

## Economy and production rules (read 2026-10-22)

Read from `Earth2150.exe` (IEO 2.9, `dumpbin /disasm`; addresses below) and the install's `ReadMe.txt`. Levels: **V**
read from the code, **H** consistent evidence, **M** inferred, **L** low/assumed. The port's code is in
`src/Earth2150.Simulation/SimWorld.UnitLimit.cs` and `SimWorld.AddOns.cs`.

### Military unit limit

| Rule | Original | Conf. |
| --- | --- | --- |
| What it is | a credit budget per player, not a unit count: ReadMe "Unit Limits" ("a 10000 limit means you can build 10000 credits worth of units"), the mission text "Du kannst insgesamt einen Wert von 10,000 CR an Kampfeinheiten auf dem Schlachtfeld nutzen. Sobald eine Einheit im Gefecht zerstört wird, wird deren CR-Wert wieder in den CR-Pool überwiesen", the game-menu choices `translateGameMenuUnitsLimit10000CR` … `50000CR` / `NoLimit` | V |
| State | the player's settings object holds enabled (+0x60), limit (+0x64) and used (+0x68); `EnableMilitaryUnitsLimit`/`SetMilitaryUnitsLimit`/`GetMilitaryUnitsLimit` (0x586A60-0x586AE5 → 0x473510, 0x473520, 0x6320B0) set and read them; credits left = limit − used, never below 0 (0x4734C0) | V |
| Default | enabled, 150,000 CR (constructor 0x46BBF0: +0x60 = 1, +0x64 = 0x249F0); the skirmish AI scripts switch their own limit off, campaign scripts set 15,000-40,000 for the player (25 missions, `MissionUnitLimitTests`) | V |
| What counts | a design is military when a slot or sub-slot holds a part of the Cannon group (a weapon), or its chassis is a minelayer (class 0x08C00101, `Sapper`): 0x52B570 sets design flag 0x10, otherwise 0x20; a living unit counts by the same test (0x4CBA20: unit+0xCA bit 0, set when a weapon is mounted, 0x40D11C). Builders, harvesters, transporters, repair and supply units without weapons do not count | V |
| Value | the design price: chassis plus every mounted part plus the shield generator (0x52B1D0 sums `Cost` at params+0x10 into design+0x14; 0x4CBA20 sums the same for a living unit) | V |
| When | a factory reserves the full price when it starts a military item (0x425786 → 0x4C9170); with less left it does not start and waits ("Einheitenlimit erreicht!", `translateUnitLimitReached`; 0x42EE80 for the panel). The finished unit keeps the credits (the reservation is cleared without being returned, 0x42596C); cancelling the item or losing the factory returns them (0x42F70C, 0x42F77B, 0x42ED20); a destroyed or removed military unit returns its value (0x4CB9BA, 0x46DCD7). Orders are never refused | V |
| Other units | units added while an engine flag (0x767B28) is set count too; level objects are created without it, so pre-placed units do not count (the flag's other uses are not read) | M |
| Display | factories, shipyards and the LC base show "CR für Einheiten: %d" (`translateBuildingUnitsLimitLeftLong`, short "Limit: %d") while the limit is enabled (0x4DB177, building types Factory, WaterBase, MinningResourceTransportBase; not the ED/UCS base) | V |
| Port | only with the option "Einheitenlimit wie im Original" (default off, carried in the launch setup: `SimWorld.OriginalUnitLimit`); off, nothing limits armies. Counted are factory-produced military units (their reservation) | port |

### Add-on buildings

| Rule | Original | Conf. |
| --- | --- | --- |
| Masters | `SlaveBuildingId` + `MaxSubBuildingCount`: `LCBPP` → `LCBSB` ×10, `UCSBPP` → `UCSBPR` ×4, `EDBBC` → `EDBSI` ×4, `UCSBPB` → `UCSBPC` ×4. The add-ons require a `*_NOT_FOR_BUILD` topic, so they never appear in the build menus | V (data) |
| Command | "Solarzelle" (`AddSolarBattery`), "Atomreaktor" (`AddGenerator`), "Silo hinzu", "Kanone hinzu": building command 0xF9 with a cell (0x424274 → 0x41DF00), offered for power plants, solar plants, BBC and plasma control while attached + pending < `MaxSubBuildingCount` (0x41EA40) | V |
| Placement | ED/UCS: the add-on is created at the chosen cell, linked to its master (add-on+0x154) and built through a copula, one at a time per master; the cell must be orthogonally next to the master's footprint or an attached add-on (0x41E210). LC: the order goes to LC's building transporter, which brings the cell (0x41DF29: a pending count +0x138 and a cell list +0x13C). ReadMe: "placing the solar cell near the plant … each plant can have a maximum of 10 solar cells" | V (ED/UCS), H (LC adjacency) |
| Power | the master's power = its own `PowerLevel` + the add-ons' (0x41ED8F adds a Generator's or SolarBattery's power when it is attached, 0x41EF02 takes it off when it is removed). `UCSBPP` 400 + 4 × 200, `LCBPP` 0 + 10 × 100; an add-on without a master gives nothing to any network | V |
| Levels | MIS records link `LCBSB`, `UCSBPR`, `EDBSI`, `UCSBPC` to their master (MIS.md §3.1): 540 of 611 solar cells and 200 of 203 reactors; the rest have no link | V (data) |
| Port | `AddOnCommand`: one rule for every faction (touching the master or an attached add-on, room counted with sites still building), paid when placed, self-assembling (LC solar cells: into the delivery queue under their master, `SimWorld.LcDelivery`); several sites may build at once (the computer players add one at a time per plant). Silos and plasma cannons take the same command once their buildings work | port |

### Solar output and batteries

| Rule | Original | Conf. |
| --- | --- | --- |
| Daylight | solar plants and cells scale their `PowerLevel` by a daylight percentage of the game clock `t = (tick >> 6) & 255` (one day = 16,384 ticks = 13 min 39 s at 20 ticks/s, starting at tick 0x1800, 09:00): 0 until t = 70, rising 4 % per step to 100 at 95, 100 until 180, falling to 0 at 210 (0x4C95D0, the same inline at 0x4C8AB6). LC players recompute it whenever t changes (0x4C898E) | V |
| Clouds | each cell's output is further scaled by 40 % + 60 % × (255 − c) / 255, c the 64 × 64 weather density map at 0x78B09C (the one that rains above 0xCC, 0x5683FB): power = `PowerLevel` × factor × daylight / 10,000 (0x423020) | V |
| Battery | `LCBBA` (`EnergyBattery`): capacity `FullEnergyPowerInDay` << 14 (500 × 16,384, 0x417D82); with surplus the network shares it among batteries that are not full (state 0x27 "lade auf"), with a shortfall among batteries holding more than 1 % (state 0x28 "entladen"), each moving its share every tick (0x41F69F, 0x41F817, 0x4255D0); the panel shows "%d%% aufgeladen" | V |
| Port | add-ons attach and give power only on their finished master; batteries per power network. Daylight always, on the game's clock at the options' length of day (single player: `SetDayClockCommand`; a network game: the host's, fixed by the setup's `daylength=`); a battery holds `FullEnergyPowerInDay` × that length (`SimWorld.BatteryCapacityOf`); clouds from the simulation's own weather (see ROADMAP "Economy and production") | port |

### Self-destruction, cancelled sites, production loop, building info

| Rule | Original | Conf. |
| --- | --- | --- |
| Self-destruction | command 0x103 toggles: on, the countdown (+0x122) is set to 10 × 20 ticks; again, it is cancelled (0x4246E2). At 0 the building takes 32,767 damage (0x4251FD) and is destroyed. "Zerstörung" / "Selbstzerstörung", "%ds", "Linksklick um Selbstzerstörung abzubrechen"; no shortcut | V |
| Cancelled sites | ReadMe "Canceling Building Construction": ED/UCS select the partly built building and click "Autodestruction"; "Any unused resources will be returned". ED/UCS sites pay as they are built (the copula shows "Benötigte Credits: %d" = price − paid, 0x4DABFB); LC can only cancel a building not yet on its way down | H |
| Port | sites are paid when placed, so a site destroyed by its countdown refunds its price × the share of its build time not built yet | port |
| Production loop | "Wiederholen" / "Produktionsschleife" (`ProductionContinuous`) toggles factory+0x1C8 for Base, Factory, WaterBase and the LC base (0x424745); a finished item stays and the queue index moves on, wrapping to the first (0x425A11, 0x425C5B) | V |
| Mines | "%d Rohstoffe" / "Verf.: %d", "Mine erschöpft" for mines, recyclers and mining refineries: the ore of the 7 × 7 cells around the building, in whole containers (the last rounded up) of `building.resourcesPerContainer` (8) at `building.moneyPerContainer` (250) (0x423620, 0x423530, 0x4DB7D9) | V |
| Refineries | with a container input or output (`ResourceInputOutput` 0x1 or 0x10: ED) "Container übrig: %d", otherwise (UCS sluice) "Verbleibende Rohstoffe: %d" (0x4DC4DF) | V |

## Containers (read 2026-11-04)

ED's container cycle, from the carrier script `units\Carrier.eco` and `Earth2150.exe`. The port's rules:
[economy.md](../roadmap/economy.md#economy-and-production).

| Rule | Original | Conf. |
| --- | --- | --- |
| Who has containers | a building with `ResourceInputOutput` & 0x11 (container in or out): 0x423850, and the transporter's source and destination checks 0x45B280, 0x45B450 | V |
| Mine | state 1 counts `TickPerContainer` down, takes `building.resourcesPerContainer` of ore from one cell, makes the `ContainerId` object in slot 0, state 3 plays class B one frame a tick (0x4260A0); ready in state 0 with a full slot (0x4236E0). Taking the container starts state 1 again, or state 2 when the ore is gone (0x423670, 0x423730). So one container at a time | V |
| Turns | a transporter takes a building for itself (flag +0x1F4, tick +0x1F8, 0x423820) from before the grabber runs until the container changes hands (states 0x1D and 0x25 of 0x459C50 free it, 0x423840); other transporters wait; the claim lapses after 400 ticks (0x4236E0, 0x4237E0) | V |
| Loading points | TR1 and TR2 in turn per order (toggle +0x1F0), the other when the cell is blocked; TR3 for aircraft (0x42E850). The slot's heading is added to the building's and snaps to 32 units of 256 (a remainder of 15 or more rounds up, less rounds down) | V |
| Loading | states 0x19-0x1E (0x459C50): arrive, turn, wait for the mine, grabber from the down range's start to its end (0x45BFC0, 0x45C030), the container moves to the grabber's slot 0 (0x423670, 0x45C1C0), grabber through the up range (0x45C000) | V |
| Unloading | states 0x21-0x26: the same with the up range backwards (0x45C070, 0x45C0E0), the hand-over (0x45C140, 0x4237B0), then the down range backwards (0x45C0B0) | V |
| Refinery | the container comes in with class B one frame a tick (state 3, 0x423850), then leaves the slot and counts as waiting (+0x208, 0x426580). The refinery smelts one after the other, `ContainerSmeltingTicks` each, and pays `moneyPerContainer / ticks` a tick with the rest at the end (0x4262C0, 0x426580) | V |
| What it holds | the script only asks `HaveContainer`, and the grabber has one slot: one container | V |
| Trips | the script keeps its source and destination (`GetSourceBuilding`, `GetDestinationBuilding`) and looks for the nearest only without one; what it finds it stores (`SetSourceBuilding`, `SetDestinationBuilding`), so it sticks for the later trips (2.8.7 `units\Carrier.eco`, states S6 and S7). The search (0x412F80) takes the player's own buildings of the type, switched-on ones first, then the nearest by largest + smallest / 2 from the unit; it does not look at containers, ore left, claims or reachability. `SetContainerSource`, `SetContainerDestination` and `GetSingleContainer` are its orders. It starts idle, and after `Move` or `Stop` it stays idle until ordered | V |
| Losing a building | a destroyed source or destination is cleared when it is read (0x45B900, 0x45BAC0) and in state 0x1B; both are cleared when the transporter itself changes to a non-allied owner (0x459B80). A mined-out mine never offers a container again (state 2, 0x423730), so its transporters wait at it for good, and a captured building stays the old owner's transporters' source (no owner check found) | V (destroyed, own owner) / H (mined out, captured) |
| Accepted buildings | `SetSourceBuilding` (0x45B280) takes a live allied building of type 9, 30 or 31 with the container flag and keeps the old one otherwise; `SetDestinationBuilding` (0x45B450) types 10, 11, 30 and 31 (refinery, transport base) | V |
| Aircraft at TR3 | an air transporter (Thor) starts loading or unloading only on the TR3 cell (0x45A720, 0x45AF80); it moves there in the "land" mode with the building's + TR3's height (0x4A8FC0): it sinks band by band to the lowest free band over TR3 and holds that height, taking no ground cell. TR3 has no fallback cell; a second transporter cannot take the band and tries again every 20 ticks | V (fallback: H) |
| Loose containers | the script can fetch one from the ground (`FindSingleContainer`, `IsContainerInPoint`) and, holding a container from the ground, looks for the next one before its mine; no level and no script places any. What leaves one there is not known | M |
| Where it stands | MI1 marks the part (flag 0x1000): `EDBMI` and `EDBTC` a small helper on class B, `EDBRE` too, `EDSCA` the grabber's end. The mark is in the part's space: pivot + MI1 = SS1 on all of them. The hand-over heading is SS1's (mesh +550, attachment 8). Container mesh `NERCONT`, 0.21 high. The IN offset of 0.32 does not fit: measured in the port, crane end and grabber meet within 0.01 cells on the ground and 0.12 in height, on the ramp's level, so the base stands on the mark | H |

## Super weapons and weather (read 2026-10-22)

The mass-destruction line and the weather, read from `Earth2150.exe` (IEO 2.9, `dumpbin /disasm`; addresses below), the
rules and the shipped scripts. Levels: **V** read from the code, **H** consistent evidence, **M** inferred, **port** the
port's own decision. Code: `src/Earth2150.Simulation/SimWorld.SuperWeapons.cs`, `SimWorld.Weather.cs`,
`game/src/World/RulesAdapter.SuperWeapons.cs`, the HUD in `game/src/UI/GameHud.SuperWeapons.cs`, the computer player in
`game/src/AI/AiPlayer.SuperWeapons.cs`.

All buildings share one class; the building type is kept at `unit+0xFC` (14 BBC, 15 PlasmaControl, 17 SDIDefence, 20
Silos, 21 PlasmaCannon, 24 WeatherControl), the cycle state at `+0x150` and a counter at `+0x1A0`. The building fields
used: `RangeOfBuildingFire` params `+0x11C`, `BuildingAmmoId` `+0x118`, `AmmoReloadingTime` `+0x128`,
`ShootExplosionId` `+0x124`; the missile's `IsAntiRocketTarget` `+0x68`, `PlusRangeOfFire` `+0x74`, `Damage` `+0x84`.

### Missile silos, plasma cannons

| Rule | Original | Conf. |
| --- | --- | --- |
| Buildings | ED missile control centre `EDBBC` (needs `RES_ED_WHR1`, the heavy artillery) with up to 4 silos `EDBSI` (`BuildingAmmoId` `MIS_HR4`); UCS plasma control `UCSBPB` (`RES_UCS_PC`) with up to 4 plasma cannons `UCSBPC` (`MIS_PCP`, `AmmoReloadingTime` 4000). Silos and cannons need the never-researched `*_NOT_FOR_BUILD` topic: they come only by the centre's command, „Silo hinzu“ / „Kanone hinzu“ (`translateCommandAddSilos`, `translateCommandAddPlasmaCannon`; building command 0xF9, see [Add-on buildings](#add-on-buildings)) | V |
| A new silo | empty (state 0x0D, `+0x220` = `BuildingAmmoId`; 0x417F63). Its missile comes **by supply**: the supply unit's delivery hands a silo its round (0x54E51E → 0x42F5B0), which then arms for **90 ticks** (state 0x29) and is ready (0x0A). The missile `MIS_HR4` costs **5000 CR** and needs `RES_ED_MHR4` („ballistische Atomrakete“) | V (delivery, arming), H (price, research: the rules) |
| A new plasma cannon | recharges for `AmmoReloadingTime` = **4000 ticks** (200 s) from its completion (state 0x0C, 0x417F84), then ready | V |
| Firing | command 0xF8 („Angreifen“, `translateCommandAttack`, offered on the centre while it has add-ons and on an add-on with a centre; 0x435817). The centre hands the shot to the **first add-on of its list** and moves that one to the end (0x42F115, 0x42F250); an add-on fires itself. The shot is a request (+0x228) with the target cell: the add-on takes it in its ready state only, so a shot ordered for an empty silo waits until it is armed (0x426AEC) | V |
| Reach | the larger plus half the smaller cell distance from the add-on (0x42F3B0) up to `RangeOfBuildingFire` (255) + the missile's `PlusRangeOfFire` (45) + an experience bonus (0x42F060): **300 cells**, every map. No line of sight or fog check: any point | V |
| Cycle | silo: open (half its door animation), launch, **40 ticks**, close, empty (0x426CA8-0x426E7B); cannon: launch with `ShootExplosionId` (`SHT_PL_BIG`), close, recharge 4000 ticks (0x426FAC-0x427248) | V (port: 20 ticks for each animation) |
| Damage | the missile's `Damage` × the experience bonus (buildings: none): `MIS_HR4` **5000**, area **7 cells**; `MIS_PCP` **2000**, area **5**; damage × (R − d) / R as for every area hit ([Combat model](#combat-model-damage-shields-heat-disabling)). `MIS_HR4` is physical (`TypeOfDamage` 2: passes shields, armour counts), `MIS_PCP` energy (5: shields first, no armour) | V |
| Flight | straight up from the building (pitch 64, mesh marker 4), then the ballistic flight of [Projectile flight](#projectile-flight-read-2026-11-27): a climb to 16 cells above the launch, a hidden wait at `Speed`/256 cells per tick over the ground (`MIS_HR4` 32, `MIS_PCP` 45), a dive at about 62°. The silo's missile (type 7) speeds up over its first 30 ticks. Anti-missile weapons take it only in its dive. (Before 2026-11-27 the port flew an arc at `Speed`/64.) | V |
| Who is hit | everyone in the area, the owner's own units and buildings too (the area hit spares no one, 0x49DA90) | V |
| Status | silo „Status: Bereit“ / „Status: Leer“ (0x4DCBD8), cannon „Status: Bereit“ / „Status: lade auf“ (0x4DD127), plasma control „Plasmakanonen: %d/%d“ (0x4DC9D6); the port adds the arming, „Rakete noch nicht erforscht“ and the cannon's charge percentage | V (texts) |
| Port | the silo's missile is an ammunition weapon of one round that never fires at units on its own (`WeaponStats.Manual`); the supply transporters of [Repair and supply](#repair-and-supply) bring it like any round and its owner pays the 5000 CR. A round that needs research is not delivered before (`WeaponStats.RoundResearch`). Timers run with the owner's power ratio, like production and research. A centre or add-on given to another player by a script (`GiveAllBuildingsTo`, `ChangePlayer`; re-created with a new id in the port) keeps its add-on links, its charge or missile and its place in the firing order, as the original keeps the object (!354 depends on it) | port |

### Anti-missile defence (SDI)

| Rule | Original | Conf. |
| --- | --- | --- |
| Weapons | SDI defence `LCBSD` (`RES_LC_SDIDEF`) with `LCCSD` (1 barrel, battery 1 charge per 10 ticks, `ShootDelay` 10, range 10) and `UCSBSD` (`RES_UCS_WSD`) with `UCSCSD` (3 barrels fired together, 3 charges, one per 3 ticks, `ShootDelay` 10, range 10), both firing `MIS_SDI` (the SDI laser, missile type 2, `TimeOfShoot` 20); the ED anti-rocket launcher `EDWANTI` / tower `EDCANTI` (2 barrels, 16 rounds, `ShootDelay` 5, range 6) firing `MIS_RANTI` (type 9) | V (data) |
| What they engage | a cannon whose missile type is 2 or 9 is flagged as anti-rocket (0x44C95B, cannon +0x79 bit 0x80); missiles with `IsAntiRocketTarget` register with the world as targets at launch (0x49CF82). Those are the rockets `MIS_MR1`-`4` and the shells and missiles `MIS_HR1`-`4`; not the plasma blast, bombs or the weather. The engagement itself was not followed; the port lets these weapons fire at such missiles only, never at units | V (flags), H (missiles only) |
| A hit | missiles have no hit points of their own (HP 0 in the rules): one hit destroys it | H |
| Ballistic missiles | type 7 is left out of the registration at launch (0x49CF89) and registered later in flight (0x4A13B0); read as: shot at on its way down | M |
| Port | each tick after the weapons, an anti-missile weapon that is ready shoots the nearest hostile interceptable missile within its range, measured in space with the original's distance (largest + middle / 2 + smallest / 4) from the barrel to the missile's current position and height: rockets and other shots where they fly, ballistic shells and super missiles only in their dive (after the hidden wait at the top), meteors and the arc missiles of older snapshots on their arc, shots of the earlier flight (snapshots before version 9) on the ground. An SDI (range 10) standing at the aim of a missile diving from 16 cells reaches it in about the last 9 cells of its dive. One hit destroys a missile | port |

### Weather control and the weather

| Rule | Original | Conf. |
| --- | --- | --- |
| Building | LC weather control centre `LCBWC` (`RES_LC_BWC`): charges from completion (state 0x24, 0x418011) by one per tick to **18,000** (15 min, state 0x25, 0x427489); the panel „Status: %d%% aufgeladen“ / „Status: Bereit“ (0x4DDE21, 0x434A30) | V |
| Orders | „Regen“ (0x106), „Schnee“ (0x107), „Wind“ (0x10A) from **9,000**; „Gewitter“ (0x108), „Meteoriten“ (0x109), „Klarer Himmel“ (0x10B) at **18,000**; each uses the whole charge (0x4247DA-0x424B8B) and starts after the centre's animation (state 0x26) | V |
| Season | the level's climate byte (0x78B098, read from the level; temperature table 0x73A8D0): snow only in winter (0), rain and thunderstorms in 1-3, meteors in 5-7, wind except in 7, clear sky in 0-3 and only over a rain or snow cloud (0x568100-0x5681A0, 0x56ED80). The port takes the TEREN tile set (0-6) | V |
| What they make | rain / snow at the cell: range 30, up 300, hold 2000, down 300 ticks, intensity 10; thunderstorm: that rain plus a storm of intensity 2, power 5, hold 1200; meteor shower: range 30, 300 / 1200 / 300, intensity 2, power 5, a random direction and steepness; wind: 300 / 1200 / 300, intensity 10, towards the clicked point from the centre; clear sky: removes the clouds at the cell (0x434770 → the weather manager 0x56E270-0x56EA30, the scripts' `weather.add*`) | V |
| Clouds | rain and snow lay a cloud on the 64 × 64 map of 4-cell blocks: intensity × 255 / 10 over range / 4 blocks, 75 % on the ring before the edge, 50 % on the edge, ramped up and down with the front (0x56F1B0); they drift with the wind, a block per 1024 × 4 / wind ticks (0x56EE40). Density from 204 (0xCC) counts as rain or snow at a block (0x5683E0, 0x568420) | V |
| Effects on play | **solar power** of each cell × (40 % + 60 % × (255 − density) / 255) (0x423020); **snow** takes one sight level from units standing in it while they have more than one (0x40EE4D); the night takes one first, on the same condition (clock step at or below 0x50 or at or above 0xC3, 0x40ED90; in the port with the rule `PlayRules.NightSight`, see [simulation.md](../roadmap/simulation.md) "Night sight"). Rain otherwise only switches lights and effects; wind only moves clouds; neither slows units or affects weapons (no other reader of the cloud map) | V |
| Lightning | a storm strikes every rand % d + d / 2 ticks, d = 400 / (range × current intensity) (0x56DFAF): at full strength every 3-8 ticks. At a random point within the range (distance rand % (range + 1), direction rand & 255), moved to the highest ground within 4-6 or 6-8 cells (0x570120). Its power: 20 values per front power (table 0x74947C) pick `WEATHER_LIGHTNING_FIRST`..`5` by index (count − 1) × power / 10; at power 5: 800 damage 80 %, 1200 15 %, 1500 5 %. A direct hit (`HitType` 0) on what stands there, energy damage (`TypeOfDamage` 5) | V |
| Meteors | a meteor shower drops one every rand % d + d / 2 ticks, d = 500 / (range × intensity): at full strength every 4-11 ticks, at a random point within the range, from 16 cells above (at most 31, 0x56FD82) out of the shower's direction ± 4 at its steepness; the same power table picks `WEATHER_METEOR_FIRST`..`5` (800-3000 damage, area 2-6 cells; at power 5 mostly 800 over 2 cells) | V |
| A storm or shower in numbers | about 220 lightning strikes or 160 meteors in 90 s over a disc of 30 cells: roughly one strike per 13 cells² | V (rates), port (count) |
| Scripts | the mission natives `Rain`, `Snow`, `Storm`, `Wind`, `MeteorRain`, `Meteor(x, y, power)`, `Lighting(x, y, power)` go to the same weather manager ([ECO.md](ECO.md#weather-time-and-season-natives)) | V |
| Port | the weather is simulation state (`SimWorld.Weather`, in the state hash, snapshots and replays): fronts, the cloud map rebuilt every tick from them, strikes from each front's own `rand()` sequence seeded from the game seed and the front id. The mission natives create these fronts; the presentation follows them (`EnvironmentController.SimWeather`); the random climate weather stays presentation only and has no effect on play | port |

### The computer player's „super attack“

| Rule | Original | Conf. |
| --- | --- | --- |
| Feature | `EnableAIFeatures` bit 0x80000 (`aiBuildSuperAttack`); every computer player starts with it on; the skirmish scripts `Easy` and `medium` switch it off, `hard` only for odd IFF numbers, so in a skirmish only Expert players and Hard players with an even IFF number may use super weapons; the campaign's `single*` scripts keep it, and missions switch it on or off per player ([ECO.md](ECO.md#feature-bits)) | V |
| Building | every 200 ticks (phase 175, 0x582598): LC keeps up to 4 weather control centres; ED and UCS one centre, then its add-ons up to 4 (0x580830) | V |
| Firing | with each attack check (needs aiControlOffense, 0x57F066): the first centre of each kind fires at, in order, a building of the script's preferred types, else the enemy's power plants (type 1), then its solar plants (2), then the first of its entities known (0x580B30); LC makes a thunderstorm where it may rain, else a meteor shower (0x580EA8) | V |
| Missions | `!262` (ED, „Alle Silos und Gebäude zerstören“, „Zeit bis Abschuß“): player 4 has 2 centres and 8 silos but no supply, so nothing loads them; its AI is switched on after 40 minutes. `!354` (LC): a UCS plasma control with 2 cannons (charging under player 6 from the start) that `GiveAllBuildingsTo` hands to the player when the hero comes within 10 cells; 60 ticks later the script gives the control back to the UCS and destroys it (`ChangePlayer`, `KillArea`), so the player has three seconds to fire both cannons. `!144` (UCS): an allied LC computer player with a weather control centre and super attack on; `!165`, `!171`, `!213`: LC centres of computer players; `!312`, `!323`: centres of a disabled player | V (scripts, MIS) |
| Port | the same rules, plus: it builds from minute 10 (Hard), 14 (Normal) or 20 (Easy) and researches from 5 minutes earlier: the centre's topics (ED also the ballistic missile), keeps a supply centre for its silos, fires only when an add-on is ready and every charged weather centre fires (the original only the first) | port |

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
