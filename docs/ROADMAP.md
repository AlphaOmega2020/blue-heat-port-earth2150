# Blue Heat Port: architecture and roadmap

Goal: a modern reimplementation of *Earth 2150: Escape from the Blue Planet* in Godot 4.7 (C#), with a modern camera and controls, much further zoom, and support for upgraded Blender models. The remake contains no original assets. It reads them at runtime from the player's own installation (GOG/Steam), like OpenRA/OpenE2140.

## Architecture

```
src/Earth2150.Formats     engine-agnostic readers for the original data (net8.0, no Godot)
  Wd/                     WD archives + GameFileSystem (UpdateNNN.wd overrides base archives)
  Tex/                    TEX textures (RGBA8 + mip chains, containers, terrain tile sets)
  Msh/                    MSH meshes via EarthTool.MSH (third_party/EarthTool, MIT)
  (Lnd/ Mis/ Par/ Audio/ Text/ ...)   in progress
src/Earth2150.Simulation  (planned) deterministic game simulation, no Godot dependency
game/                     Godot project: rendering, input, UI, audio
  src/Core                asset access + caching, coordinate conversion
  src/Rendering           TEX→Image/Texture, MSH→node tree, materials, part animation
  src/Camera              RtsCamera
  src/Controls            rebindable hotkeys (KeyActions, KeyBindingMap, InputBindings), selection
tools/Earth2150.Probe     CLI that validates readers against a real install and exports PNGs
tools/re                  Python reverse-engineering scripts
docs/formats              file format specs
```

Key decisions:
- **Runtime loading from the original install** (auto-detected via the GOG registry, `EARTH2150_DIR` or `--game-dir=`). Nothing copyrighted lives in the repo (`.gitignore` blocks original file types).
- **Coordinate system:** the game is left-handed (X/Y ground, Y south, Z up, 1 unit = 1 terrain cell). It maps to Godot as `(x, y, z) → (x, z, y)`. MSH model space is game space at heading 64 (+X front, +Y right/south, +Z up); EarthTool's decoder negates Y, so its decoded vectors map as `(x, y, z) → (x, z, −y)` (`GameSpace.FromMsh`, the same basis as EarthTool's glTF export) with the triangle order reversed to stay clockwise (99.6% of 76,867 triangles agree with their normals). Until 2026-10-16 the remake used decoded Y as south and drew every model mirrored north–south; level walls, bridge railings, mount headings and the globe's world map prove the convention (see `GameSpace` and [LND.md §2.3](formats/LND.md)).
- **Simulation separated from presentation.** The sim runs at a fixed tick with deterministic math, which enables lockstep multiplayer and replays later. Godot only interpolates and renders.
- **Upgraded models without the MSH round trip.** Replacement `.glb` files exported from Blender will be loaded directly, overriding the original mesh of the same name. Node names follow EarthTool's conventions (`ET_Turret_1`, `ET_SpotLight_1`, ...) so turrets, lights and effects keep working. EarthTool's `msh export` gives artists the original as a starting point.

## Status

Format coverage against the GOG install (verified with `Earth2150.Probe`):

| Data | Files | Status |
|---|---|---|
| WD archives | 21 | all parse |
| MSH meshes | 1066 (875 static, 191 effects) | all decode; static meshes render in Godot; building footprints (4×4 occupancy masks), see [MSH.md](formats/MSH.md) |
| TEX textures | 553 | all decode (RGBA order verified visually) |
| LND terrain / MIS missions | 109 / 109 | all parse in C# and load in Godot (auto-tiling, water, objects, units), see [LND.md](formats/LND.md), [MIS.md](formats/MIS.md) |
| PAR rules | 1324 entities, 225 research | all parse (round-trip byte-exact), see [PAR.md](formats/PAR.md) |
| objdef loadouts | 100 mounts, 19 sub-mounts | parsed; units are assembled from chassis + weapons |
| ECO scripts | 279 | native x86 code (64 instruction forms); all disassemble; 365 engine functions named. Plan: C# x86-subset interpreter, see [ECO.md](formats/ECO.md) |
| Sounds (WPK/WAV) | 566 packs, 1797 waves | all parse, see [AUDIO_TEXT.md](formats/AUDIO_TEXT.md) |
| Language / subtitles / credits | 3309 strings | all parse (German install) |
| Music / video | 30 tracks, 58 clips | catalogued; need a one-time ffmpeg conversion (MP2 → Ogg, MPEG-1/AVI → Theora) |

Already working in the Godot project:
- Original models, textures and 16 player colours (SIDECOLOR frames), with faction banners.
- Designer units assembled from PAR plus objdef loadouts: weapons on cannon slots, sub-weapons on the weapon's own slot 0. Attachment semantics are in `game/src/Rendering/MeshInfo.cs`.
- Tile-array terrain shader with water, using the original tile sets.
- RTS camera, box/click/double-click selection, control groups, move orders, and a minimap with view footprint.
- Deterministic simulation: 16.16 fixed point, A* pathfinding, formation spreading, 20 Hz ticks with render interpolation. Combat covers targeting, auto-engagement, turret traverse within mount limits, projectiles, area and energy damage, armour and destruction. 21 tests pass.
- Original levels: `--level=ID`, default `_Skirmish8` "Summer Bay". Covers terrain, water, scenery, buildings with faction banners, bridges, armed units, passability, and translated level names. `--smoke-levels` loads all 109 levels and simulates one minute of each; all pass (`--smoke-outskirts` also generates and times each level's outskirts).
- Economy in the sim: ore field from LND, mines, container transporters (ED), digging harvesters (UCS), refineries, LC mining refineries, power balance (shortages slow production), starting credits.
- Production and construction in the sim: factory queues paid at start with cancel/refund and rally points. Building placement is validated against footprints; builders construct (LC sites self-assemble); unfinished buildings stay inert.
- Building footprints are the original ones: the rotated 4×4 occupancy masks in the MSH header ([MSH.md](formats/MSH.md)), turned with the building (`LevelLoader.FootprintCells`, used by level loading, the ghost, the AI and the starting kits). They are read from the original mesh even when a mod replaces the model, and fall back to the model's bounds only for meshes without a mask. They were checked on all 88 building meshes and on the 109 levels: no placed unit stands on a footprint, no two buildings overlap, and all 13 door slots open next to the footprint (`Earth2150.Probe footprints`, 3 `FootprintTests`). The headless mission tests use the masks too.
- Units can always move after they appear (`SimWorld.Access`; a walkable area under 32 cells counts as a pocket, from the pathfinder's connected regions):
  - production buildings have a door: the mesh's MV slot (where the original drives a new unit from the PR point inside, e.g. EDBFA (2, 1) in model space), turned with the building. New units appear there if they can get away; otherwise on the open cell next to the building nearest to the door; when the building is sealed in, on the nearest open ground further out. Without a rally point they drive 3 cells on to a free cell, so the exit stays clear. Ships prefer open water at the dock. Units appear on the factory's layer;
  - a unit standing where it cannot move (inside a footprint, on a cliff or trench, a tank on water) first drives to the nearest open cell when it plans a path, and by itself when idle. Units a level placed on blocked cells or in pockets drive out at the start (`ReleaseStrandedUnits`). Script spawns on blocked cells move to the nearest open cell. Builders, harvesters and supply units approach buildings from cells they can reach, and separation no longer pushes units diagonally between two blocked cells;
  - placement (`SiteProblem`, shared by the simulation, the ghost and the AI): no building on a factory's exit lane, a factory's door must open onto open ground (the ghost turns it by itself where only another heading fits), and no building may cut off a pocket holding a ground unit or a factory exit;
  - `--smoke-levels` prints `SMOKE ACCESS` findings per level. On the 109 levels, with the original footprints (before, with model bounding boxes): 0 factory doors covered (5), 33 units placed on blocked cells (46) and 3 ships in pools too small (3). The 33 are 32 ships on shallows and one tank on a shore cell, and all of them are free after the start. 17 tests in `AccessTests`.
- Movement classes: ground, hover/amphibious (cross water), naval and air (over terrain and buildings). Soft unit separation. Ships sail only on open water: shallow shore cells (only partly under water) carry hover units but not ships, and bridge decks block ships (they cannot pass under a bridge). Move and attack-move orders give ships and hover units goal cells they can stand on (water), instead of the nearest land cell.
- Pathfinding and movement audit (2026-10-21; `MovementScenarioTests`, `LayeredPathfinderEquivalenceTests`, `PathfindingLevelTests` on the real levels with the game's terrain rules, `HeadlessLevel.TerrainNav`). These fixes change simulation results, so saves and replays of older builds no longer match (the checkpoints report it):
  - stuck rule: "close enough" never fired, because progress was measured inside the move step, before separation pushed the unit back. Progress is now the closest a unit has come to its waypoint from tick to tick (`Unit.ProgressBest`), so a unit pushed back or turning on the spot for 10 ticks within reach (0.4 cells, 0.6 at the goal) moves on. This was the God Hill harvester pair stuck 17 minutes, and 2 of 16 units stuck for ever at a one-cell gap. AI games with the current AI, only this rule reverted vs fixed, in stuck unit-seconds per player (`--ai-stats`): God Hill 193/2724/2724/2740 → 3/3/27/351, Islands 1440/1452/4529/5493 → 5/1/9/385; what is left are sieges in range, which the tracker counts as stuck. Stalls of 10 s or more with a path: 0 on God Hill, Islands and Summer Bay (25/25/20 minutes), 1 on Deadly Heat 3v3;
  - head-on: two units driving into each other on a line pushed each other straight back, and below about 2.3 cells per second (every ground unit but one) they stood nose to nose for ever, in the open and on bridges. Both now also give way to their right (`SimWorld.Separation`);
  - buildings placed or spawned on a unit's path (player sites, scripts, fence posts) were driven through: `SpawnStructure` re-plans the paths through the footprint, units standing on a new site keep their order after stepping aside, and a unit whose next cell has been closed re-plans before entering it. `ReplanThrough` keeps each waypoint's layer (paths through tunnels);
  - group goals: the square spiral gave cells behind rivers, cliffs and walls (on Summer Bay 47 of 300 random orders of 20 units sent units round to the far side, up to 64 cells further; on `_Skirmish24` up to 281). Goal cells are now taken by way from the target (rings of cells a unit can drive to, row by row), which is the same square spiral on open ground; 0 of 300 on six maps. Targets off the map count from the nearest edge cell;
  - aircraft fly straight to their goal instead of along an octile grid path (2,000-10,700 cells expanded per order on the big maps);
  - a renewed attack-move (the computer players renew theirs every second) no longer breaks off a fight with an enemy met on the way; units no longer chase what they cannot get within weapon range of from where they can drive (a building across a river: they parked on the bank with their guns locked on it and ignored enemies next to them);
  - `LayeredPathfinder` (every ground path on a level with tunnel entrances: 24 campaign levels, and any level once an entrance is built) has the plain pathfinder's optimisations and its shortcut for unreachable goals, extended across the layers through entrances; same paths (equivalence test against the old implementation). Searches towards buildings (attack orders, re-planned every second) took 2-15 ms on those levels (`!132` 14.9 ms) and now take about as long as on the surface alone (0.2-1.3 ms);
  - measured on the skirmish maps (up to 255×255, 200 random reachable pairs each): every reachable goal is reached; 330-4,700 cells expanded on average, at most 22,800 (search limit 40,000), 30-620 µs on average and at most 5.4 ms. An order of 80 units from base to base on Deadly Heat plans 80 paths of 4,600 cells in 41 ms. In the 6-player Deadly Heat bench, 0.5-2.8 searches per tick cost 0.03-0.18 ms per tick;
  - open: grid paths turn often (21-30 heading changes on 85-150-cell paths); smoothing them by line of sight would leave 5-12 legs and 4 % shorter ways. Units of one order re-plan together every second while attacking (33 paths in one tick in the bench). Large orders plan every path in one tick (see "Remaining hotspots").
- Naval play (`SimWorld.Naval`, ED and UCS; LC has no ships, only hover units):
  - the shipyard (EDBWB, UCSBWB "Schiffswerft") is in the build menu and stands on the shore line as on the original maps: part of its footprint over water, the rest on dry land, the dock (the model's heading) facing the water, no bridge, building or works under it, and open water of at least 48 cells next to the dock (`SimWorld.SiteProblem`, shared by the simulation, the placement ghost and the AI). The ghost turns the dock towards the water by itself where only that heading fits;
  - shipyards build only ships and ships come only from shipyards (the simulation refuses the rest; the HUD offers only ships there, and G opens the designer on the water tab). New ships leave the dock onto open water within three cells of it;
  - ships float on the water (`UnitMotion`), fight ships, hover units and anything on the shore within range (a player's right click on a tank on the beach shells it from the nearest water), and turn their hull when their guns have limited traverse (e.g. ±135° on the ED patrol boat) and the target is behind them;
  - units no longer chase what they cannot reach: an idle ship does not set off after a tank inland, an idle tank not after a ship offshore (they used to stop at the shore out of range and hold fire on everything else); they still shoot when it comes into range. Ships close in on buildings only when these stand at the water's edge;
  - QA scenario `naval` and 4 simulation tests (`NavalTests`: placement rule, shipyard-only production and the dock exit, shallow water and bridges, shore bombardment without chasing inland, guns brought to bear).
- Research in the sim: the original tree (225 topics; skirmish or campaign costs and times), a queue, powered research centres, and requirements enforced on production and construction. Game-mode gates are never researchable. Missions can grant or disable topics.
- Victory and defeat in the sim (last player standing, `PlayerDefeated`/`PlayerWon`), with an end-of-game overlay.
- Unit animation from the original MSH tracks:
  - walker legs matched to ground speed, weapon recoil and drums, and class-A loops (radars, flags, banners);
  - aircraft altitude and banking, hover and ship floating on water, terrain tilt.
- Construction visuals: ED sites use the original construction meshes, with build progress driving their animation and a crane loop; other factions' buildings rise from the ground. Finished sites swap to the building.
- Builders and harvesters no longer deadlock next to each other. A unit accepts "close enough" only when it has stopped making progress. `AssistBuildCommand` resumes abandoned sites.
- Command HUD (`game/src/UI/Hud*`):
  - selection panel with model portraits, German names, status and queue progress;
  - 3×3 command card with hotkeys (Stop, Angreifen = attack-move, Ernten, Bauen, Zielort);
  - production, construction and research trays with original names, costs, research locks and tooltips;
  - placement ghost with footprint validity and rotation;
  - rally flag, floating credit gains and German feedback messages;
  - faction-coloured styling that scales with resolution; F1 toggles help.
- Sim: attack-move, cancelling a specific queue item, and units stepping aside from new building sites. 45 tests pass.
- Platoons (issue #10, stage 1 of [groups.md](../groups.md), 2026-10-24): the simulation core. A `Platoon` (`Units/Platoon.cs`, `SimWorld.Platoons.cs`) is an ordered list of combat units (leader first, each with its offset from the leader in cells, as the original keeps them), made by `CreatePlatoonCommand` from the units' current shape; kind fixed by the first member (ground, aircraft, ships), unarmed units, buildings and unit transporters stay out. Commands add, remove, dispose, lay out (line and square exactly as the original's platoon script computes them, plus the computer player's four-wide rows), turn (the original's `Turn`, quirks included), set the type (normal/defensive), the movement mode and the lights. A leader that is lost is replaced by the next member with the layout kept; the last member leaving ends the platoon; events `PlatoonCreated`, `PlatoonDisbanded` and `PlatoonLost` are for the voices. Orders that name every member are noted on the platoon (FreeUnits as in the script); the units still move on their own, movement in formation is the next stage. Platoons are in the state hash only once one was made (old saves and replays keep their hashes, guarded by a pinned hash) and in snapshots, which check what they restore. Rules and addresses: [ECO.md](formats/ECO.md#platoons-in-the-engine-h-read-from-earth2150exe-2026-10-24). 33 tests in `PlatoonTests`.
- Platoons on the move (issue #10, stage 2, 2026-10-24; `SimWorld.PlatoonMovement.cs`): an order to a whole platoon is one search for the group instead of one per unit. The first member under the platoon's control sets the pace: one path is searched from the leader's place in chunks of up to 32 steps, the members follow the same steps from their own cells (a member more than two cells from where the chunk expects it finds its own way to the chunk's end, which pulls a scattered platoon into shape on the first chunk), and when the pace setter reaches the end of a chunk the next one is searched from there, without waiting for the slower ones (the original does not match speeds either). At the end of the march, and after Stop, Rotate and Form, every member that is not at its place (goal cell plus offset, cut to the map) steps to it; a platoon at rest sends members that were shoved more than a cell away back a few times. Aircraft and platoons acting on their own (after an attack order) fly or drive each unit straight to its place; ways through tunnels or from where a class cannot stand are planned by each member. A member that is waiting for the next chunk does not chase enemies (unless the order is an attack-move), a member that is still walking off the cell the next one steps on waits a tick, and a member given an order of its own (a partial order) is left alone by the platoon until the whole platoon is ordered again. Targets that cannot be reached end the march at the closest place. **The platoons' searches use Weighted A\*** (`Pathfinder.FindPath(..., weightPercent)`, `SimWorld.PlatoonPathWeight` 150 %: the heuristic counts one and a half times, fewer cells are expanded and the path may be up to half as long again); units outside platoons keep plain A*, so games without platoons run the same code and keep their hashes (pinned in `PlatoonTests`). On the order tick eight platoons of ten need at least five times fewer searches than the same 80 loose units, which need 80 (a test). The march state is in the state hash and snapshots (checked on restore; stage 1 snapshots load with the platoon at rest). 17 tests in `PlatoonMovementTests`.
- Platoons in a fight (issue #10, stage 3, 2026-10-24; `SimWorld.PlatoonCombat.cs`): the native version of the original platoon script's search and attack states (the script is not run). Members no longer look for targets or chase one by one (unless set apart by an order of their own, or attack-moving); the platoon does, as a group. **Idle**, every 20 ticks (staggered by platoon id): whoever hit a member first (`GetAttacker`), then what the leader sees, and in FollowEnemy ("Verfolgen") what any other member sees (the finder becomes the leader); searches take water, ground units and buildings, no aircraft (mask 13), and walls too with `SetPlatoonWallsCommand` (mask 29). **Hold position** ("Halten", the default) only takes targets that some member can already hit from where it stands, and nobody moves for them; FollowEnemy also marches to a target (one search every ten ticks at most). **Chase**, every 10 ticks: the first member with the target in range leads and the platoon stops; every member that can reach the target fires at it (the script's `CannonFireToTarget(-1, -1, target)`: a hook in the target choice, not an attack order); the target is given up when it is dead, out of sight (port rule: the fog is not looked through), on another layer, or more than 22 cells from the leader. **Ordered** attacks (an attack order to every member) end, when the target is dead, with FreeUnits cleared and the platoon back in its places. Defensive platoons (HQDefense): every 20 ticks the first building of the owner with an enemy within 8 cells (no aircraft) sends every idle Defensive platoon of the owner against that enemy (the engine's player tick, medium confidence; the 8 cells are the port's). Not in this stage: attack on a point (the simulation has no fire at the ground yet). Target searches got a filter (`EnemyFilter`: results without it are unchanged) and `UnitStats.MaxRange` is cached. The state is in the state hash and snapshots (stage 2 snapshots load as idle). 15 tests in `PlatoonCombatTests`.
- Platoons in the interface (issue #10, stage 4, 2026-10-24; `game/src/UI/*Platoons*.cs`, `Controls/PlatoonSelection.cs`, `UI/PlatoonInfo.cs`): the original's keys (read from the shortcut table, [ECO.md](formats/ECO.md#platoons-in-the-engine-h-read-from-earth2150exe-2026-10-24)): **P** forms a platoon from the selected combat units, **K** cycles line / square, **=** and **-** add or remove a unit (a targeting mode with a hint, Shift for several), **Shift+\\** disbands, **[** and **]** turn the formation by a step (64 of 256), **Alt+1…0** select the nth platoon (twice: camera there; Shift adds), **Alt+C** the platoons tab. Tray tiles 5 and 7 moved to F10 and F11 (they clashed with the platoon keys; the defaults are `T Y I O F10 J F11 L N M`). The keys are a "Züge" category of the key bindings page and are rebindable; Alt is strict, so Alt+digit never reaches the control groups (`InputBindings.GroupOf` ignores Alt). **Command card**: a 4 × 3 block of tiles when a platoon is selected (form, add, remove, dispose, turn left / right, line, square, normal / defensive, pursue / hold, lights auto / on / off, walls) with the original's lan texts (`translateCommandPlatoon*`, `translateCommandState*`) and German fallbacks. **Tray**: a platoons tab (name "Banner Number" from `PLATOON_*` and the platoon number, badge with the member count, type · mode, health bar), opened by Alt+C or by itself while only whole platoons are selected. **Selection**: clicking, box-selecting or Shift-adding any member selects the whole platoon (`PlatoonSelection.Expand`; `Close` re-closes the set when platoons change, with no allocation); the selection panel lists platoons first, then loose units by type; the leader wears a second ring (`SelectionRing` instance uniform). Platoon lights off hide a member's headlights. Voices and HUD lines for the local player's `PlatoonCreated` / `Disbanded` / `Lost` (events carry banner, number and, for a loss, the last unit and place). **Fire at the ground** (the original's `AttackOnPoint`, moved here from stage 3): `AttackPointCommand`, `UnitOrder.AttackPoint`, `SimWorld.GroundFire.cs`. Units with area weapons (`UnitStats.AreaWeaponRange`) walk into range of the cell and shell it with non-homing shots (fog does not matter); the damage is the weapon's area damage to hostile units around the impact; other units ignore the order; Stop or any other order ends it. A platoon ordered to shell acts as one (FreeUnits, no target search while the order lasts). Ctrl+click in attack mode issues it. The hash and the snapshot carry the point only while an unit has the order, so old saves, replays and the pinned platoon hash stay as they were. Mission scripts' `CommandAttackOnPoint` is still mapped to a move (unchanged). Not done: the computer players use no real platoons yet (stage 5).
- Platoons for the computer players (issue #10, stage 5, 2026-10-24; `game/src/AI/AiPlatoonRoster.cs`, `AiPlayer.Platoons.cs`): the script's platoons (`SetMaxTankPlatoonSize`, `SetNumberOfOffensiveTankPlatoons`, … , `AiPlatoons`) are real simulation platoons now. **Roster** (Godot-free, deterministic: units in id order, slots in a fixed order ground offensive, ground defensive, air offensive, air defensive): every think, eligible army units (reserve role, at least half health, `CanJoinPlatoon`) that are in no platoon join the open platoon of their kind with fewer members, the defensive one on a tie (`AiPlatoons.Guard`'s rule, so the home guard is the same size as before); an empty slot gets `CreatePlatoonCommand` for all units assigned to it that think, a made one `AddToPlatoonCommand`. A platoon is open while it has room and is at home (reserve role, near home, the rally point or the guard spot); one out on a wave is not topped up. Made platoons are set up with `SetPlatoonFormation(Columns4)` (the computer player's layout, four to a row), `SetPlatoonMovementMode(FollowEnemy)` and, for defensive slots, `SetPlatoonType(defensive)` (`HqDefense`: the simulation sends idle defensive platoons at enemies within 8 cells of any building); a platoon lost, or a slot the script drops, is made again or disposed. These bookkeeping commands do not draw on `MaxCommandsPerThink`. **Orders**, one per platoon as in the original: waves gather, attack-move, retreat and search by an order to each whole platoon (spots 6 cells apart around the staging point, `PlatoonSpot`); `Engage` gives a platoon `Attack` when some member has the target in reach and `AttackMove` to it otherwise, only when that changes; the units that are in no platoon are ordered one by one as before. A platoon order costs one command of the decision's budget while there is any and then draws on a small extra allowance (4 per think). A wave takes whole platoons (`Groups`, `TakeGroups`, `FilterReach`; the second prong a third of the platoons); recalls, the sent part of a proportional defence and scripted attack orders add the other members of a platoon; wounded units, raiders and the scout leave their platoon first (`RemoveFromPlatoon`), so an order never names only some members and sets them apart. Idle reserve platoons go back to a spot of their slot at the rally point (offensive) or the guard spot (defensive) and stay there when the rally point moves (platoons crossing the base to new spots met head on in its lanes). With the rush bit the defensive platoons go along (their type is switched off while out and back on at home). **Attack condition**: the first offensive platoon must be full (half full with rush) in members of offensive platoons and loose units; with rush that is later than before, where any three units sufficed. The old unit-count path stays when the script sizes no platoons or with `--no-ai-platoons` (AI runner, to be removed in stage 6); ships are still ordered one by one (their own platoons come later). **Tools**: `tools/balance/Run-AiMatchups.ps1` (1v1 games of two levels on chosen maps, all six faction pairs, per-level wins, waves, first wave and stall statistics), `RESULT` lines carry `waves` and `first`, `--ai-log` prints the platoons. **Runs** (72 games per set, 25 minutes, 20 000 credits, Summer Bay and No way out, seeds 1 and 2; before → after): Hard vs Normal 12-0 and 11-1 → 12-0 and 11-1; Normal vs Easy 12-0 and 12-0 → 12-0 and 12-0; Expert vs Hard 9-3 and 9-3 → 8-4 and 9-3; first wave (median seconds) Hard 199 and 189 → 228 and 225 (rush rule), Normal 360 and 366 → 361 and 384, Easy 612 and none → 540 and 540, Expert 214 and 207 → 212 and 215; waves per game about the same; army units idle for over 3 minutes 1.8 → 3.1 % (Hard), 3.5 → 3.6 % (Normal); builder and harvester stalls unchanged (at most 5 unit-seconds), army units stuck on a move order 7.5 → 8.8 (Hard) and 5.6 → 11.1 (Normal) unit-seconds per game (single games up to 120; platoons moving in opposite directions through a one-unit lane block each other for a while); the Hard series (`Run-AiSeries.ps1`, 24 1v1 and 8 free-for-all games, 20 minutes) wins ED 8 / UCS 16 / LC 0 in the 1v1 games against 7 / 16 / 1 before; AI time in the same 20-minute Hard-vs-Normal game 58-60 → 63-64 µs/tick (Hard 42-43 → 46-47; the platoon phase is 3 % of the AI's time). Old path with `--no-ai-platoons` reproduces the earlier results game for game. Determinism: PerfBench (Summer Bay, 4 Hard, 20 minutes) in two processes printed the same 21 hashes; `--replay-selftest=600` (Summer Bay, Hard) passes with all 63 checkpoints; `--net-selftest` host and join end on the same hash with 300 hash checks matched; the campaign missions: `--replay-selftest` passes on `!211` (900 s) and `!222` (600 s); on `!112` the checkpoints match until the scripted player loses the mission (at 9:45; in the old build at 11:10) and the replay stage ends in the same `ObjectDisposedException` in both builds. Tests: 10 in `AiPlatoonRosterTests` (fill order equals `Guard(n)` for four sets of settings, helicopters, units that cannot join, set-up, no double making, away platoons, refill, dissolving, determinism). Not done: ships as platoons; the computer players' platoons do not use `OutOnAttack`.
- Campaign missions run their original scripts (`src/Earth2150.Mission`):
  - all 103 mission scripts' engine functions are covered: 68 implemented, 10 presentation and 27 recorded, with none missing;
  - 92 scripts on 82 levels run fault-free;
  - the scripts drive goals, briefings, money, spawns, diplomacy, research grants, AI configuration and mission end;
  - `MissionPanel` shows goals and messages.
- Campaign progression (`src/Earth2150.Mission/Campaigns`, `game/src/Campaign`, see [ECO.md](formats/ECO.md#campaign-flow)):
  - the original campaign scripts run on a persistent per-faction state (`user://campaign_<faction>.json`; `--campaign-dir=DIR` for tests; nothing is written into user:// under `--no-save`);
  - the script's own logic decides unlocking, chapters (7 per campaign), chapter videos, mission results and the outros; the mission scripts' `EnableNextMission` calls are replayed in order;
  - carried between missions: the local player's research, research and building permissions (seeded from the home base script), script data (evacuation target, shared flags), mission time and the evacuation money (`GetMoneySentToOrbit`);
  - the campaign as in the original: it starts in its home base and lives there; the HUD's Earth (globe) chooses each mission, which loads next to the running base, and after the debriefing the player is back in the base (see [Two-world campaign](#two-world-campaign), "The campaign between missions"). The base simply goes on across these switches: it is carried exactly with every order in progress (builders, factories, research, harvesters, units on the move, the transporter), its own clock, the time of day and the campaign's game time; the seconds behind the debriefing and a window closed in the base are kept too;
  - campaign page, the campaign's entry point: progress per faction, mission states (erfüllt, gescheitert, verfügbar, später, gesperrt) as information, campaign status with the evacuation bar, "Kampagne starten" / "Fortsetzen" (into the home base), free play, new campaign with difficulty;
  - debriefing after every campaign mission: goals, statistics (units built/lost/destroyed, buildings, research, credits, time), newly available missions, back to the home base, retry or accept a defeat, outro;
  - campaign intro, chapter, mission and outro videos play when converted (skipped otherwise);
  - all three campaigns play through to their victory outro in tests (15 campaign tests); `--mission-end=won|lost[@S]` and `--debrief-auto=ACTION[@FRAMES]` drive hidden test runs;
  - the home base runs for the whole campaign: on its own between missions and as a second world next to every campaign mission (see [Two-world campaign](#two-world-campaign)): its base script, mining, research, transporters between the worlds and the space port's launches to orbit. Only without it (direct `--level` starts) does the stand-in remain that mission money counts as launched to orbit. The base script's verdict (evacuation paid, deadline, the LC hero) ends the campaign at once between missions and at the end of a mission during one; when no mission is left, the campaign is won if a mission of the final chapter was accomplished.
- Every campaign mission can be won (audit and table in [ECO.md](formats/ECO.md#mission-playability)). Of the 76 missions, 21 could not be won before; now:
  - home-base delivery (direct `--level` starts only; campaign missions fly units in from the running base): a mission that starts with an empty landing zone gets the home base level's starting units at the zone, one without a builder gets a builder (UCS, ED), and an LC landing zone orders buildings (also in campaign play);
  - the LC hero (script unit 0) lands with them in the 11 missions that ask for him and is flown home from a landing zone while "Fang muß zurück zur Hauptbasis" is open (direct starts; in campaign play he flies by transporter);
  - artefacts are shown with their original meshes (`NEALOC`, `NEAALIEN1`) on their layer, glow, and vanish when a unit of the player takes them; computer units no longer take them;
  - `GetAttacker` answers from the sim's attacker tracking (ED 253, 261), `SetAlly` is mutual (ED 264, LC 312, 323, 341), and `!244` starts with the UCS units in the tunnels neutral (`MissionRuntime.Fixups.cs`);
  - in-mission videos play over the paused game when converted and are skipped otherwise;
  - `MissionPlayabilityTests` (14 tests) play the first two missions of each campaign and the fixed ones through their goals headless, check that every underground artefact is reachable, and print the per-mission audit; debug `--mission-camera=off` keeps `--camera` for captures.
- Sim support for scripts:
  - diplomacy-aware combat and attacker tracking;
  - building permissions and military unit limits;
  - economy calibrated to the mission data (12.5 CR per ore unit).
  - 42 mission tests pass.
- Script runtime (`src/Earth2150.Scripting`): a C# interpreter for the ECO x86 subset. All 279 original scripts run fault-free against a stub host; 72 tests.
- Original effects for muzzle flashes, beams, projectiles, impacts and explosions (all 191 effect meshes), positional sounds from the rules' sound packs, music player and cutscene player (after the ffmpeg conversion), and a resource bar for credits and power.
- Music and video conversion (`game/src/Audio/MediaConverter.cs`, `MediaCache`): ffmpeg turns the original MP2 music and MPEG/AVI videos into Ogg once, into `user://media_cache` (a file counts as done when it exists, is non-empty and was made from the current source: a sidecar `.src` holds the source's size and a hash of its first and last 64 KB, so switching the install's language reconverts the other dub's videos, while a file check or reinstall that only rewrites dates converts nothing; older caches without sidecars count as current; `--media-cache=DIR` for tests). The menus share one converter on the scene tree's root (`MediaConverter.Shared`), so a conversion started in the menu goes on in a game, and the options pages in the menu and the pause menu show its progress.
  - First start (`game/src/Menu/MediaPrompt.cs`): with the original mounted, while the cache has fewer files than the install has sources and the player has not answered yet (`[audio] media_prompt_done`, never written under `--no-save`), the main menu asks once whether to convert now: what it does (30 tracks and 58 videos, about 500 MB in the data folder, a few minutes, the game stays playable), "Jetzt umwandeln" or "Später" (Esc; the options button stays). "Jetzt umwandeln" starts the shared converter and shows its progress; "Im Hintergrund weiter" or Esc hides it while the conversion goes on, "Abbrechen" stops it.
  - Without ffmpeg it says so and offers "ffmpeg installieren": the setup's `winget install --id Gyan.FFmpeg --exact --silent --accept-source-agreements --accept-package-agreements`, run hidden (`FfmpegSetup`, no console window) with winget's last output line as progress; afterwards it looks for ffmpeg again (winget's package folder) and continues with "Jetzt umwandeln", or shows winget's exit code. Without winget it names the manual way in one sentence (`C:\ffmpeg\bin\ffmpeg.exe`).
  - It waits for the main page to fade in and never shows over a video, another page (the campaign page after a mission) or a running conversion. The intro autoplay waits for it: it plays when the prompt closes, or after the conversion it started finished if the main page is still open.
  - Test args: `--media-prompt=on|off|auto` (force, suppress, or force and press the main button; "ffmpeg installieren" only together with `--winget=PATH`, so a test never installs ffmpeg), `--ffmpeg=PATH` (pinned: a path that does not exist means "no ffmpeg"), `--winget=PATH` (pinned the same way). Never shown in `--capture` or `--qa` runs unless forced.
- Voices from the rules' voice tables (`game/src/Audio/VoicePresenter.cs`, see [AUDIO_TEXT.md](formats/AUDIO_TEXT.md#voice-tables-in-the-rules-high)):
  - unit responses to selection and orders, plus enemy sightings and calls for help, with each unit type's own voice set;
  - the faction advisor (EDM/UCM/LCM) for attacks on the base, shortages, production, research, losses and a located enemy base, with the original repeat intervals and German HUD lines;
  - the advisor gives way to mission messages, and Space jumps the camera to the last alert;
  - the advisor's lines, enemy sightings and calls for help also go into the message history ("Nachrichten und Meldungen", see the HUD instruments below); with unit voices off, sightings and calls for help still count as alerts (the history, Space), as if they had been spoken.
- The original's films and HUD instruments:
  - The intro (`intro1` + `intro3`) plays once per start of the game (skippable as a whole; "Intro beim Start" in Optionen › Musik & Videos). The main menu has "▶ Intro" and "▶ Credits" (`credits`). Each campaign card has "▶ Video" for the faction's campaign video (`VideoED/UCS/LC`). All need the one-time video conversion; without it a hint says so (`game/src/Menu/MenuVideos.cs`).
  - Compass (`game/src/UI/HudCompass.cs`, geometry in `CompassGeometry.cs`) from the faction's `Interface\compass*.tex` (frame 0 dial, frame 1 needle). It shows the camera's real orientation 1:1, read from the Camera3D itself (after zoom, tilt, turn and the ground clearance): the needle points north as the view turns, and the disc lies on the ground as the camera sees it at the centre of the screen (orthographically: the needle turned by the heading, the disc squashed to sin(tilt), its rim showing below the face), over the camera's whole range from straight down (89°) to its flattest angle (8°; a little steeper where the clearance lifts the camera). Face and rim stay inside the compass's square at every tilt. Before (2026-10-22), it followed the zoom's nominal pitch and stopped squashing at sin(tilt) = 0.42, about 25°, the original camera's range. A click faces north; the tooltip names the heading and tilt in degrees ("Blickrichtung 35° (0° = Norden) · Neigung 57° (90° = von oben)"). Tests: 5 in `CompassGeometryTests` (heading and tilt over 80 views, needle and squash against the orthographic view of the ground, the square at every 0.1° of tilt) and the QA scenario `compass`.
  - Mouse cursor (`game/src/UI/GameCursor.cs`) from `Interface\Cursors{ED,UCS,LC}.tex`: 36 frames of 64×64, each one cursor as four 32×32 animation steps, played at about 5.5 frames per second. The menus use LC, which is the file the executable names; a game uses the player's faction. Context comes from `GameHud.Cursor.cs` and `SelectionController.Cursor.cs`: attack on an enemy, select on an own unit, move on the ground, and repair, supply, load or unload, or build on an own target the selection would serve. The HUD modes have their own cursors: build or forbidden while placing, wall, bridge, trench, dig, crosshair, move, repair. The tunnel mode shows dig, a camera turn shows spinning arrows, and the screen edges show scroll arrows in 8 directions (frame 2, turned). It scales with the UI in half steps. Option "Mauszeiger" (Original / Normal (System), `[interface] original_cursor`, applies live) and test arg `--cursor=original|system`. Without game data it falls back to the system cursor.
  - Small Earth (`HudGlobe`, `GlobeView`) from the original `meshes\NEXEARTH1..7.msh` (one per campaign chapter, with the three home bases marked on the model). A click opens the world map (`WorldMapOverlay`), with the campaign's opened missions at the longitude and latitude the campaign script registers, coloured by state; in the home base between missions it is the campaign's mission choice ("Einsatzgebiet wählen" under the Earth, "Mission starten"), as the original's rotating globe was. The longitude/latitude mapping was measured from the model's own base markers (see `GlobeView`). Debug: `--world-map`.
  - Messages from command: while one is open, the mouse wheel scrolls its text instead of zooming (`MissionPanel`).
  - Message history „Nachrichten und Meldungen“ (`game/src/UI/HudMessageLog.cs`, model `MessageHistory.cs`) [port, decided 2026-10-22]. The original had no message log: its mission-goals button (`EnableMissionGoalsButton`) opened a window with „Ziele“ and „Einsatzbesprechung“ (`ShowBriefing`, `translateDialogGoals`, `translateDialogBriefings`), where, as far as the executable's strings and the SDK's `AddBriefing` ("adds a new mission briefing and shows briefing window") tell, the mission's briefings could be read again; none of its 171 `translateShortcut*` keys opened it, and of the alerts only the last could be reached again (Space, `translateShortcutShowLastTalkEvent`). The port's history:
    - a button at the bottom left, under the mission's message lines („✉“, with the number of entries since it was last open), and the key F7 (Ansicht › „Nachrichten und Meldungen“; every letter is taken by the camera, the commands and the tray) open a panel with the last 50 entries, newest first;
    - entries: messages from command (briefings and message boxes; a click shows the whole text with its sender), the script's console lines, and alerts and advisor notes (attacks, losses, enemy sighted, calls for help, units and buildings ready, research done, shortages, transporters), each with the game time of the HUD clock and, in a two-world campaign game, its world („Hauptbasis“ / „Einsatzgebiet“);
    - a click on an entry with a place moves the camera there, switching worlds first like the alert under the world bar; Esc or the key close it (Esc then does not open the pause menu);
    - it sits on a canvas layer of its own (4) above both worlds' HUDs, opaque, and the mission's message lines under it give way while it is open; it takes the mouse only over itself (also the wheel), scales with the HUD and follows the UI language and the key bindings (the button's tooltip names the key);
    - save games carry it (`"messages"` in the save file); loading one shows it again, and older saves get the mission messages replayed during the load. A scene change (the next mission, the base after the debriefing) starts a new one;
    - presentation only: nothing reaches the simulation, so replays are unchanged. Tests: 6 in `MessageHistoryTests` (order, the 50, unread count, the save format) and the key's default in `KeyBindingTests`; QA scenario `messages`, and the `campaign` scenario checks the base's alert in it.
  - In-game clock (`game/src/UI/HudClock.cs`, research in [AUDIO_TEXT.md](formats/AUDIO_TEXT.md#in-game-clock-and-screen-info-bildschirminfos)). The original showed the time of day by default ("Bildschirminfos: Uhr"): a 12-hour text, "09:20 AM", in 10-minute steps, on a 16,384-tick day (about 13:39 min), starting at 09:00. Its campaign home base showed "Verbleibende Tage: 183" (UCS: "Countdown: 183 Tage"); there was no mission timer. The top bar now shows, after credits and power:
    - the clock, read from the day/night cycle: by default in the 24-hour format ("14:30"); the option "12-Stunden-Uhr (AM/PM)" (Optionen › Steuerung & Oberfläche, `[interface] clock_12h`, default off, applies live) shows the original's format and texts (`translateClockTimeAM/PM`) [port, decided 2026-10-22], with a small dial (hands at the time, amber by day, blue by night). With the cycle off it shows the fixed hour, dimmed. In a campaign the day goes on across its games: each game (the home base between missions, a mission next to it) starts at the hour its last game left the base (`CampaignBaseWorldState.Hour`, `EnvironmentController.ContinueDay`; `--time` and a frozen clock win). The original's clock read each world's own tick counter, and its base world ran from the campaign's start. The weather follows each world's own clock, so the base's random weather goes on where it was (its world's tick goes on counting), while a mission area's starts with the mission;
    - the game time, the remake's addition: since the start of the level, and in campaign play the campaign's time (the time before this game, `CampaignState.CampaignTicks`, plus this game's ticks), so it goes on across the base and the missions like the time of day instead of starting at 0:00 in every game [port, decided 2026-10-21: the campaign's time rather than the time of the current game, since the countdown below counts it too]; the tooltip adds the mission's own time ("Dieser Einsatz");
    - in a campaign (its home base between missions and its missions), the home base's countdown: (3,000,000 − campaign time) / 16,383 ticks, where campaign time is the base on its own and the missions so far plus this launch.

    Tooltips explain each number. Option "Uhrzeit anzeigen" (Optionen › Steuerung & Oberfläche, `[interface] clock`, default on, applies live); test argument `--clock=on|off`.
- Menus (`game/src/Menu`, `scenes/Menu.tscn`). A plain start opens the main menu, which shows a battle on a random showcase map behind it (or the plain level fly-over). The pages are:
  - campaign: three factions with their progress and campaign videos, missions by chapter with their state, map preview, goals, briefing and campaign status; "Kampagne starten" / "Fortsetzen" enters the home base, where the campaign runs;
  - skirmish setup, per start position: human, computer (Leicht/Mittel/Schwer) or open, plus faction, colour and team; starting credits are chosen once for the game;
  - options: audio, camera (edge scrolling, scroll speed, "Maximaler Zoom": how far the camera may zoom out, 19-100 % of the 320-cell maximum, `[controls] camera_max_distance`, `RtsCamera.ZoomOutLimit`; the tilt over the zoom range stays the same), UI scale, health bars, display, shadows, SSAO, render scale, anti-aliasing, texture quality, the menu's background battle and texture upscaling with waifu2x, Real-ESRGAN or RealSR (download, conversion, a choice that switches live; see the visual remaster), key bindings ("Tastenbelegung", see below), plus the music/video conversion;
  - an in-game pause menu on Esc.

  The background battle (attract mode; `Menu/MenuBattle`, `MenuDirector`, `MenuBackground`; option "Gefecht im Hintergrund" in Einstellungen › Grafik, `[graphics] menu_battle`, default on, applies at once; `--menu-battle=off|on|sync`):
  - 2-4 computer players (Normal, a third of them Hard) on neighbouring start positions of the showcase map, each with the base the map places there, 50 000 credits, free for all, with the normal skirmish AI. Nothing is recorded: no game session, replay recorder, save, campaign state, network session or setting; the simulation code is unchanged (the battle uses the game-layer hooks only);
  - pre-warm: the level loads as before (about a second, behind the menu's fade-in from black), and every effect the factions' weapons can show is spawned once out of sight then, so its shaders are ready. While the orbit shows the starting bases, the battle reads the meshes and builds the players' catalogs a slice per frame (about 1.2 s, 158-203 meshes), then steps the world with the AI on a background thread (below-normal priority) until at least 4 game minutes have passed and a fight is going on (at most 8; a 6 s real-time cap outside capture runs): 4:00 game minutes took 0.5-1.5 s here. The AI's rules lookups that may decode meshes are memoised and, on a miss, run on the main thread (0-3 per warm-up). Then the models it needs are built a few per frame, the backdrop (not the menu) dips to black for half a second and the battle runs on at 1.5× speed;
  - camera (`MenuDirector`): shots of 20-28 s with a slow sweep (1.2-1.8°/s) around a fight (where shots and kills were recent), an army on the move, a harvester or transporter on its way, or the next player's base, never the same spot twice in a row and at most two fights in a row; a big fight cuts a calmer shot short. It glides between subjects (at most 14 cells/s), looks inward over the map from within 4 cells of it, keeps the subject right of centre and stays clear of hills. The plain orbit is the fallback (campaign levels, maps with fewer than two start positions, a failed warm-up);
  - audio: the menu music only; battle sounds are off (`CombatPresenter.Sounds`), no voices or advisor;
  - the battle stops when the menu leaves the tree (a game starts, the scene changes, quit) and waits for its warm-up thread ("Menu battle stopped" in the log);
  - measured (RTX 3080, 1080p, Canyon with 4 players, hidden runs at below-normal priority alongside other runs): 160-275 frames per second uncapped (the fly-over: about 300), GPU 2.8-3 ms per frame; simulation 4-5 ms and AI 2-4 ms per second of menu time (under 1 % of one core); with VSync the whole process uses 27-41 % of one core (fly-over 9-22 %). Frame spikes: the first frame after loading (130-150 ms, as before, behind the fade-in), the frame that builds the battle's views (40-80 ms, behind the dip) and new unit models (50-70 ms); the menu itself stays under 100 ms. Switching the option reloads the backdrop behind a dip (about 0.5 s);
  - `--menu-perf[=vsync]` prints MENU PERF lines (frame rate, worst frame, GPU, simulation, AI, CPU, current shot) every 10 s, MENU SPIKE lines for frames over 50 ms and MENU SHOT lines; `--menu-seed=N` repeats a battle; movie captures (`--write-movie`) pre-warm on the main thread so the battle is there from the first frame.

  Skirmish setups are honoured by the loader:
  - open slots stay empty;
  - a slot playing another faction than the map placed gets that faction's starting base (`StartingKit`);
  - colours, team alliances and credits follow the setup;
  - allies win together.
- Texts and languages: the port's own texts are German ("Sie", the original's terms first; glossary and rules in
  [STYLE.md](STYLE.md)); texts of the original come from the install's language.lan through `MenuText.T(id, fallback)`.
  Other editions (English, French, Polish, ...): ids instead of words, fallbacks, code page detection (1250/1251), font
  coverage and install detection are in [AUDIO_TEXT.md](formats/AUDIO_TEXT.md#other-language-installs);
  `tests/Earth2150.Mission.Tests/LanguageTests.cs` checks every id the code names. Debug `--lang-test=upper` shows the
  install's texts in capitals.
- UI languages (Optionen › Steuerung & Oberfläche › „Sprache der Oberfläche“: Automatisch, Deutsch, English, Français,
  Polski, Русский; `[interface] language = auto|de|en|fr|pl|ru`; rules and how to add a language:
  [STYLE.md](STYLE.md#languages)):
  - gettext style, German stays the source text: code wraps its literals in `UiText.L("…")` (a text),
    `UiText.F("{0} von {1} Dateien umgewandelt", done, total)` (a whole sentence with placeholders, never stitched),
    `UiText.P("{0} Mission", "{0} Missionen", n)` (a count: `msgid_plural` and `msgstr[i]`, per-language plural rules:
    de/en `n != 1`, fr `n > 1`, pl and ru gettext's three forms) or `UiText.N("…")` (marked where a table is built,
    translated later with `UiText.L`: key action names, column titles, key names, texts sent to other peers). The literal
    fallback of `MenuText.T(id, fallback)` (and the helpers built on it) is shown through `UiText.L` too.
    `game/src/Core/UiText.cs` is Godot-free (the tables, plural rules, number formats, the language choice and a .po
    reader, also linked into the tests); `UiText.Godot.cs` loads `res://i18n/<code>.po` (exported through the preset's
    include filter);
  - the tables are `game/i18n/<code>.po` (en, fr, pl, ru; 951 msgids on 2026-10-21, 39 of them with plural forms),
    keyed by the German text; `game/i18n/template.pot` lists every msgid and is rewritten by `dotnet test`. A text a table
    lacks shows in English, else German; a missing table falls back to English, then German. `UiText.F`, `UiText.P` and
    `UiText.Number` format numbers in the UI language (German „20.000“ and „1,5“, English "20,000" and "1.5", French,
    Polish and Russian „20 000“ and „1,5“ with U+00A0; also `HudStyle.Number`, `MenuText.Number`);
  - default „Automatisch (wie das Originalspiel: Deutsch)“: the install's language from GOG's `goggame-*.info`
    ("language": "German"), else language.lan's common words (`LanguageFile.GuessLanguage`, for Steam), else the
    system's; a language without a table becomes English (`GameSettings.AutoUiLanguage`, `UiText.Detect`). A language the
    player picks stays picked. Choosing a language rebuilds the main menu and the options page at once (in a game the
    pause menu and the HUD; the F1 help follows). `--ui-lang=de|en|fr|pl|ru|auto` forces it for a run (QA and
    captures). Texts of the original (language.lan: unit and building names, commands, briefings, and the port's labels
    that use the original's term through `MenuText.T`: 199 language.lan ids in all, `LanguageTests`) follow the install, so with a UI language other
    than the install's both languages show side by side;
  - network texts that travel between peers (refusals, chat system lines) carry the German source and its arguments
    (`NetText.Pack`), so every peer shows them in its own UI language; saved replay results are stored as German source
    text and shown with `UiText.L`;
  - `tests/Earth2150.Mission.Tests/UiTextTests.cs` scans `game/src` and `src` and checks every table in `game/i18n`:
    valid PO with the language's `Language` and `Plural-Forms` header, an entry for every wrapped literal, no unused
    entry, placeholders that match and stay valid formats, the language's number of plural forms; a wrapped argument
    that is not a constant (an interpolated string, a literal joined with a variable) fails. It also covers the plural
    rules, the number formats and the automatic choice (`LanguageTests` the language guess of Polish cp1250, Russian
    cp1251, Czech, French, English and German samples). English terms and style: [STYLE.md](STYLE.md#english).
  - not translated on purpose: log lines and debug tools (`GD.Print`, `--qa`, self-tests, galleries), the brand and title
    texts, and the mission runtime's fallback player name („Spieler N“, `src/Earth2150.Mission`), which the scripts read.
- Rebindable hotkeys (`game/src/Controls`):
  - one action map for every gameplay key (`KeyActions`: id, German name, category, scope, up to two default chords). Keys are physical positions (US layout), so they stay in place on QWERTZ/AZERTY. Labels show the key printed on the player's own layout (`DisplayServer.KeyboardGetLabelFromPhysical`): physical Z shows "Y" on a German keyboard, physical `;` shows "Ö". Chords may need Strg, Shift or Alt; Shift is otherwise left to the action (Shift+tray key builds five, Shift+rotate turns back) unless another action is bound to Shift+key;
  - every handler asks `InputBindings.Is(action, event)`: camera keys (mirrored into the InputMap and polled), control groups (Strg stores, Shift adds), halt, the command card, works, designer, tray tiles and tab, building rotation (it suspends the camera key on the same key while placing), tunnel view, jump to the last alert, F1 help, quick save/load and the replay controls. The mouse and Esc are fixed;
  - conflicts are checked per scope: the global keys clash with everything; the live HUD's commands and the replay controls never run together (P is tray tile 5 and replay pause); building rotation shares R with the camera tilt by design;
  - options → "Tastenbelegung" (`Menu/KeyBindingsPage`): grouped Kamera, Auswahl & Befehle, Bauen, Ansicht, System, with two fields per action. Click a field, press a key (Esc cancels, right click clears). A key already in use asks "Tauschen" (the other action gets the old key), "Dort entfernen" or "Abbrechen"; leftover clashes are shown in red. ↺ resets one action, "Alle zurücksetzen" all of them. The fixed mouse controls are listed for reference;
  - the HUD rebuilds on a change, so the command card's corner letters, tray tiles, tooltips, the mode hints, the tunnel button, the replay bar and the F1 help always show the current keys;
  - saved in the settings file's `[keys]` section, only actions that differ from their defaults (`cmd_stop=PackedStringArray("X", "")`; a plain `"K, Ctrl+J"` string also works); unknown or invalid entries are skipped with a warning; nothing is written under `--no-save`;
  - defaults (US key position, German label in brackets): camera W A S D / arrows, Q E rotate, R F tilt, Bild↑ Bild↓ and Num +/- zoom, Pos1 / Rücktaste reset, Shift fast; groups 1-9, halt H, stop Z [Y], attack X, harvest C, rally V; build menu B, wall `,`, bridge `.`, terraform `;` [Ö], rotate R, designer G, next tab Tab, tray T Y [Z] I O P J K L N M; tunnel view U, last alert Space, messages and alerts F7 (the original had no such key), help F1, home base / mission area `` ` `` [^] or F8 (the original used Q, which turns the camera here; its description says so); quick save F5, quick load F9, replay pause P, faster `]` or `=` [+ or ´], slower `/` or `-` [- or ß]. Changed from the hard-coded keys: keyboard zoom lost `=`/`-` (´/ß on German keyboards) to the replay speed, and the replay speed keys moved off Num +/- (which also zoomed the camera), so German keyboards now use + and -;
  - tests: 13 tests in `tests/Earth2150.Controls.Tests` (default table without clashes, scopes, swap/clear, modifiers, the settings format), and `res://scenes/Menu.tscn -- --keys-selftest --no-save` (14 headless checks through Godot: ConfigFile round trip, key events, InputMap mirror, suspension, `--no-save`). Debug: `--menu-demo=keys --menu-keys=capture:ACTION|conflict:ACTION=KEY|press:ACTION=KEY[=swap|clear]`.
- Skirmish computer players (`game/src/AI`): `--ai=easy|normal|hard|expert|off` (default normal) on non-mission levels, or per slot in the skirmish setup and the network lobby. They build an economy, research, produce and attack, through the same commands as a player:
  - fair play: Easy and Normal decide only from what they have seen: units in sight, remembered buildings (one destroyed out of sight stays as a ghost until its place is seen again: no target, but its towers still count in defence estimates and scouts and searching waves look there) and explored ore fields with the ore seen there last. Hard keeps a documented, limited omniscience: it knows where enemy buildings and ore are and judges attacks by the real enemy army strength, but reacts to, targets and counters only units in sight (`AiPlayer.Intel`), including attackers of its buildings. The four leaks of the 2026-10-21 audit are closed (no evidence that the original cheated there): the scout's bonus for unexplored ore (now: unexplored sectors near home count while the economy needs a field and knows none), buildings forgotten when destroyed out of sight, ore read live, Hard answering unseen attackers;
  - the original's configuration scripts (2026-10-21; details and the code read in [ECO.md](formats/ECO.md#computer-player-scripts-aiplayerseco)): the remake runs them with the interpreter (`AiPlayerScript`), as the original does, and the native AI follows what they set (`AiDirectives`, `AiPlayer.Directives`, `AiPlatoons`):
    - which script: campaign missions load `Single\singleEasy|singleMedium|singleHard` with `LoadScript`; skirmish computer players run `Easy`, `medium`, `hard` or `Expert` for Easy, Normal, Hard and Expert (`AiProfile.SkirmishScript`, started by `SkirmishAI.StartSkirmishScript` where no mission script runs; `--no-ai-scripts` on the AI runner leaves them out for comparisons). The original's skirmish setup lists `AIPlayers\*.eco` in both modes, so its skirmish uses the multiplayer scripts, not the campaign's (the audit assumed the opposite);
    - money and limits: the skirmish scripts top their player up to 20 000 credits once, 10 ticks after the start (only start money below that, or money spent in the first half second, makes a difference), and lift the military unit limit; the campaign scripts give nothing. `Expert` also grants 14-26 research topics at the start (ammunition and chassis upgrades: UCS 21, ED 26, LC 14);
    - Expert (2026-10-22): the original's fourth skirmish level, added as `AiDifficulty.Expert` (skirmish setup, network lobby, `--ai=expert`, `expert` in the setup text that saves, replays and the network start message carry, the AI runner's and PerfBench's specs, the menu battle's random levels; the label is the install's `translateAIPlayerExpert`, the port's fallback "Expert" is translated in the four tables). It runs the original `Expert` script exactly: its research topics, platoons of 6 (4 offensive and 1 defensive, both for tanks and helicopters, so half of its 60 places are aircraft; the side-number variants of the script apply), Hard's attack frequency loop and rush. Its profile is Hard's with faster decisions and a bigger economy and research budget (own design: the original's Expert differs only by its script, and with Hard's profile it came out even with Hard, 6 of 12, because the faction decided every pairing). The army's air share follows the script's helicopter platoons when they ask for more than 30 % (Expert 50 %, Easy 33 %). The menu battle now runs the computer players' original scripts too;
    - platoons (as the original's AI uses them, read from the executable): an attack needs the first offensive tank platoon full (skirmish Easy 3, Normal 4 units; Hard, with the rush bit, half of 6) and takes every offensive platoon with its helicopters (at most Easy 6, Normal 28, Hard 42 units); a full set goes whatever the defence. The defensive platoons stay home, beside the rally point, off the way out. As in the original, a new unit joins the emptier of the open offensive and defensive platoon (the defensive one on a tie), one platoon at a time, so the defensive platoons fill first more often than not (skirmish Easy 9 of the first 11 ground units, Normal 8 of 11, plus aircraft; Hard's rush bit sends its guard along on every attack). A slot with no offensive platoons (Mission222's guard) does not attack on its own. The platoons also bound the army: no more ground units once every tank platoon is full, no more aircraft once every helicopter platoon is (skirmish Easy 12 + 6, Normal 28 + 12, Hard 42 + 18), as the original's production fills its platoons and stops there. Without platoon settings (scripts that set none, the menu battle) the AI's own wave sizes apply;
    - attacks, as the original's attack routine does them (read from the executable): a check every "attack frequency" ticks (skirmish 20 s; campaign Easy 40 s, Normal and Hard 20 s); an attack needs the first offensive platoon full and takes every offensive platoon. The original checks only when the tick modulo the frequency is 50, so the 20 and 5 ticks Hard's scripts set for 10 or 30 seconds every 5-5.5 minutes pause its attacks (it reads like an attempt at bursts that the engine turns into pauses); between them Hard checks every 40 s. The original attacks whenever the platoon is full; the remake still waits for an edge over the defence it knows (its own design) but, with the script's platoons, not longer than three attack periods once a force is ready;
    - feature bits: rush (Hard: attacks from the start, a half-full first platoon is enough, and the defensive platoons go along on every attack, so Hard keeps no home guard; Easy and Normal keep the remake's first-attack times, minute 9 and 6, which the original does not have), research (aiControlResearches), research centres, power plants, factories, supply centres and units, repair units, builders, shipyard, towers along the approach (aiDefenseTowers), coastal towers (also ai2BuildingTowers), ground units, helicopters, ships, defence and offence. "Upgrade cannons", off for Easy, is the original's refitting of units by repair units; the remake has no refitting and maps it to the ammunition research (assumption). Easy therefore researches designs and shields but no ammunition (the audit's "Easy: no research" was a misreading);
    - ships: the navy is every ship platoon (skirmish Easy 3, Normal 8, Hard 12 ships, campaign Hard 24) and strikes with one platoon; no offensive ship platoons, no strikes. The shipyard comes only once an enemy shipyard is known or enemy ships show up, as the SDK describes the original's (in AI-vs-AI games nobody starts a navy now);
    - missions also: the mission's own AI calls after `LoadScript` override the script (its first state runs inside `LoadScript`, as in the original); main targets come first, then the preference list's building types, as in the original's attack routine (no shipped script uses either); avoid and quarter points are recorded but ignored (not implemented in the original either);
  - what matches the original, with evidence (V verified, H high, M medium, ? unknown):
    - V: the scripts' values (platoons, attack frequencies and Hard's frequency loop, feature bits, top-up, unit limit, Expert's research), lifted from the bytecode and checked by running them (`AiScriptTests`);
    - H: skirmish uses `Easy|medium|hard|Expert`, campaign missions `Single\*` (the setup dialog's resource strings and code in `Earth2150.exe`); production only fills the platoons (the AI's production routine in the executable sums the free places of the offensive and defensive platoons of each kind), how a new unit is assigned to them (its platoon routine), and the attack routine (when it checks, what it needs, whom it sends, what rush changes); `LoadScript` runs the first state at once (the native calls the scheduler); every feature starts on (the AI object's constructor); the meaning of the feature bits no script uses (SDK list order, matching all known values);
    - M: "upgrade cannons" as ammunition research; the reactive shipyard (SDK description only); the enemy choice and neutral computer players (see "not yet");
    - own design kept on top: waiting for an edge (at most three attack periods), the home guard standing beside the rally point, the strength-based target choice, raids and prongs;
    - ?: everything the C++ AI decides itself: base layout, build order, research order, factory count, targets, scouting, retreat, walls, raids, multi-pronged attacks and Hard's knowledge of the map stay the remake's own design (the scripts do not touch them);
  - scouting: a fast unit explores the map sector by sector from minute 2 (Easy: 5) and again every few minutes; while no enemy is known, attack waves search the map;
  - teams: allies are never targeted; computer players join the attack their allies are making, help defend an ally's base (Normal, Hard) and leave ore fields that allies work;
  - variety (2026-10-21): a computer player's random choices (design variety) come from the game seed, its slot and its level (`AiProfile.SeedFor`, integer mixing only) unless its host passes a seed; every skirmish start picks a new game seed (`SkirmishSettings.Seed`, `seed=N` in the setup text), which saves, replays and the network start message carry, so each game differs and every replay and lockstep peer plays it the same. Before, the level's fixed seed 2150 made the same setup play the same game every time;
  - military: waves gather at a staging point and attack only with an edge over the defence they know of; units in reach focus fire while the rest attack-move (so they fight their way in instead of running past enemies); damaged units and beaten waves fall back; defenders return after chasing. Hard raids the enemy economy every 3 minutes and splits overwhelming waves into two prongs;
  - army mix: designs are rated against the enemy's seen weapons (armour against physical, shields and hit points against energy weapons), anti-air while the enemy flies, priced with the shield production fits;
  - builder works: Normal and Hard wall the narrowest point of the main approach (with a gap as gate); enemy walls in the way are attacked; targets underground are reached through tunnel entrances;
  - selling a research centre, idle factory or tower when broke and short of power or income, and mined-out mines;
  - expansion before the ore runs out: when the worked fields have less than 5 minutes of mining left (Hard 6, Easy 2) at the recent rate, the next field is opened ahead of the army (credits saved, unpaid army units dropped from the queues), ED gets the refinery next to it, and without a known free field the scout goes out to find one. Sim fix alongside: container transporters leave a mined-out mine for one that still produces (they used to wait there forever). In the balance series (Summer Bay, Normal, 24 1v1 + 8 FFA) ED's 1v1 income rose from 44k to 71k credits (UCS 72k, LC 84k);
  - missions: platoon sizes also act as a build list (only aircraft or only ground units; the skirmish scripts size both);
  - the headless runner `res://scenes/debug/AiSkirmish.tscn` takes `--skirmish=SPEC` setups (teams, open slots, factions, per-slot difficulty), ends when one team is left and prints `WINNER`, `RESULT`, `ai cpu` (µs per tick, worst single update) and, with `--ai-profile`, time per decision phase;
  - measured in 20-minute mirror matches (No way out, One way, Summer Bay × ED/UCS/LC × both sides): Hard beats Normal in 15 of 18 (14 by elimination, 3 draws, before: 8 to 7 with 3 draws); Normal beats Easy in 16 of 18 (before: 17 of 18); after the expansion work below, a re-check on One way and Summer Bay gave Hard 12 of 12 and Normal 12 of 12, all by elimination. Hard also comes out on top in three FFA games (Summer Bay, Tenebre) and in both Hard-vs-Normal 2v2s. The AI costs about 50 µs per player per tick (before: 120–180) and stays deterministic (same seed, same game; the save/load/replay self-test passes with computer players). Economies keep running past 30 minutes;
  - naval play (`AiPlayer.Naval`, ED and UCS; kept apart from the land logic: ships and shipyards stay out of the land army and the generic production): every 20 s the AI surveys the seas along its coast (water bodies of at least 300 navigable cells within 26 cells of home, `AiMap` naval regions) and picks one where enemy buildings stand within a ship's reach or enemy ships sail (Easy and Normal know only the buildings they have seen, Hard all). Only then does it build a shipyard, on the shore site nearest to home with the dock towards that sea (Easy from minute 10, Normal 7, Hard 5, at once when enemy ships show up), and a modest navy of the best ships per credit (Easy 2, Normal 4, Hard 6, two more while enemy ships are around), paid only from money the land economy does not reserve. The navy defends the coast near home and the shipyard first, then strikes in groups of 3 (Easy 2) at enemy ships and at coastal buildings (economy first), skipping targets whose towers and troops outgun it, and falls back to its anchorage when beaten. Enemy ships near home also bring coastal towers between home and where they were seen (Easy 1, Normal 2, Hard 3). Land-locked maps, ponds and LC cost nothing (`--no-navy` on the AI runner turns it off for comparisons). Since the configuration scripts (2026-10-21) the shipyard waits for an enemy shipyard or enemy ships and the navy follows the ship platoons (see above), so computer players against each other no longer start navies;
  - measured with the AI runner (20 minutes): on Summer Bay ED and UCS build their shipyard in every slot (minute 5-7) and navies of 1-6 ships that fight each other and shell coastal buildings; on No way out (no water) no shipyard is ever built ("no sea near home"). Hard vs Normal mirror matches: Summer Bay 11 of 12 Hard wins by elimination plus one undecided with Hard far ahead (93 200 vs 400 value), No way out 3 Hard wins, 1 Normal win (LC) and 2 undecided. The Normal series (Summer Bay, 12 1v1 + 4 FFA) gives the same wins with and without the navy (1v1: ED 5, UCS 4, LC 3) and the same or better income (ED 64.6k vs 64.2k, UCS 75.4k vs 71.2k, LC 83.1k vs 84.0k). Incomes on Summer Bay level off after 20-25 minutes once the reachable ore is mined out, with or without the navy (ED vs UCS, 40 minutes: 80.5k/81.5k with, 80.5k/82.5k without); the computer players keep producing and fighting to the end. The AI still costs 35-50 µs per tick for two players, and the save/load/replay self-test passes with the naval AI on Summer Bay;
  - deliberate difference from the original (the user's decision, 2026-10-22): computer players fight each other. Read from the executable, the original's enemy choice (`0x57E850`, on by default through ai2ChooseEnemy) picks the enemy at random among the players that are not computer players and sends other computer players what looks like a neutrality offer while ai2NeutralAI is on (also the default; only the Arena game type turns it off), so in its skirmish the computer players most likely ganged up on the humans and left each other alone [M: the player kind read as "computer" is inferred from its other uses]. The remake's computer players treat every opponent alike, which also keeps AI-vs-AI games and test series possible;
  - not yet: LC laser fences, transports carrying units over water. Not done for lack of evidence or a counterpart (2026-10-21): digging tunnels and building entrances (no feature bit, script call or mission asks for it; the AI's builder script knows the tunnel orders like the player's, so the engine could have used them: unknown, units do use existing entrances), sappers mining the area (ai2BuildSappers), refitting units with repair units, shadows, screamers and the super attack, and the original's unit scripts for computer-player units (`units\Ai\*`: the remake runs no unit scripts).
  - audit 2026-10-21 (AI-vs-AI games on Summer Bay, Canyon, God Hill, Islands, Malou Island, No way out and Deadly Heat with the stall statistics `--ai-stats`, mission runs, replay and lockstep checks). Fixed:
    - campaign difficulty: missions pick the computer player's level with `LoadScript("single\singleEasy|singleMedium|singleHard")` by `GetDifficultyLevel`; the remake recorded the name but did not run those small configuration scripts, so campaign enemies played Normal at every difficulty. The native AI now takes the level the script stands for (`AiProfile.ForScript`, applied in `AiPlayer.ApplyScriptLevel` whenever the script changes; deterministic, since script state is world state). 65 of 76 campaign missions load such a script, 64 of them with an enemy going from Easy to Hard with the difficulty (some slots keep a fixed or the opposite level, e.g. allies in `!112`, `!143`, `!343`); 13 tests in `AiLevelTests` (mapping, and every mission at difficulty 0 and 2). The scripts themselves now run too (platoons, attack frequency, feature bits, see above);
    - defence (`ProportionalDefence`, `--old-defence` on the AI runner for comparisons): an enemy standing nearer to one of its own buildings than to ours (its rally point or tower line, close to our outposts on small maps) is no longer an attacker until it hits something; the defence sends the nearest units until it has 1.5× the attackers' strength (their towers next to them count) instead of the whole reserve; away from home it does not feed units into a fight it cannot win (under 0.7× the attackers). Before, on Summer Bay a Hard LC whose forward factory stood 15 cells from a Normal ED's rally point defended 77 % of the game, launched no wave and lost 98 units for 21 kills (value left 6 800 against 65 700); the whole LC army also crossed the map after a single scout near a remote mining refinery. A/B over 19 setups (38 games, same build): Hard beat Normal 4 of 4 (before 3 of 4), that LC game turned into a Hard win by elimination at 13:02 (and 10:47 with seed 7), Normal beat Easy 2 of 2 as before; in the mirror and free-for-all games the leader changed in 6 of 13 (single games part ways from the first different decision, in both directions);
    - reach: when only buildings the ground army cannot get to are left (Summer Bay: LC's mining refinery on the hover-only plateau at cluster (33, 103)), the hover and air units now attack on their own, ground production stops at a home guard of half the largest wave (the credits go to research), and a research goal for ground units is dropped for one that gets there. Before, a Hard ED with 107 idle ground units never finished a Hard LC (value 1 500 left at 25:00); now it researches its hover chassis and eliminates LC at 23:02. Targets a wave could not damage for 90 s are retried after 4 minutes instead of never;
    - determinism: the AI's value-per-credit ratings use cost × √cost instead of `Math.Pow(cost, 1.5)`, which comes from the C runtime and may differ in the last bit between CPUs and operating systems (the AI runs on every lockstep peer);
  - audit results after the fixes (25 minutes, seeds 2150 and 7, money 20 000; a game not decided by elimination goes to the player with more value left):

    | Summer Bay 1v1 | Result |
    | --- | --- |
    | Hard vs Normal, all six faction pairings × 2 seeds | Hard 11 of 12, all by elimination (8:12-24:10); one Normal UCS ahead of a Hard LC on value (53 900 vs 1 500) |
    | Normal vs Easy (ED-UCS, UCS-LC, LC-ED) × 2 | Normal 6 of 6 (4 by elimination at 10:24-21:22) |
    | Hard ED vs Hard LC × 2 | 1-1 |
    | FFA ED (slot 0), UCS, LC per difficulty × 2 | ED, between the other two, is out first in all six (Easy 17-20 min, Normal about 10, Hard 9-14); Easy and Normal end with UCS or LC ahead, Hard once LC by elimination |

    Stall statistics per player and game (32 games): factories idle while 3 000+ credits are banked 0-6 % of the time; builders and harvesters stuck (no movement for a minute on a move, build or harvest order) 0-5 unit-seconds per game; armed units idle for 3+ minutes mostly under 10 % of the army time, 16-22 % for some players late in long games and 40 % for a Hard ED that has won the field and waits for the last target. Easy and Normal bank a lot: Easy 9 000-41 000 credits on average, Normal UCS 6 000-62 000 (10 000+ for up to 100 % of the game), Normal ED and LC 3 000-17 000, Hard 1 500-7 000 (UCS up to 25 000): the factory caps (Easy 2, Normal 3), not money, limit their armies. Naval play: shipyard and 2-4 ships on Summer Bay and Malou Island, none on the land maps and none on Islands (seas of 300-600 cells, money short). Mission runs (`--mission-difficulty`): `!211` plays Easy at 0 and Hard at 2, `!112`'s scripted all-out attacks are carried out every 50 s, a slot whose offence and defence bits are off stays put;
  - Expert vs Hard (2026-10-22, Summer Bay, 25 minutes, seeds 2150 and 7): all six faction orders Expert 8 of 12, all by elimination (9:38-15:38); its four losses are Expert ED and LC against Hard UCS. Mirror matches (ED, UCS, LC × 2 seeds) Expert 5 of 6 by elimination. With Hard's profile it had been 6 of 12, the faction deciding every pairing. The replay self-test passes with an Expert player, set both by the skirmish setup text and by `--ai=expert`;
  - script-driven AI, measured (2026-10-22; 25 minutes, seeds 2150 and 7, money 20 000, all six faction orders, the same games before and after; a game not decided by elimination goes to the player with more value left):

    | Map, matchup | Before (own settings) | With the original's scripts and rules |
    | --- | --- | --- |
    | Summer Bay, Hard vs Normal | Hard 12 of 12, 11 by elimination (7:57-20:52) | Hard 12 of 12, 11 by elimination (7:52-15:25) |
    | Summer Bay, Normal vs Easy | Normal 12 of 12, 10 by elimination (9:36-20:26) | Normal 12 of 12, 11 by elimination (10:09-24:01) |
    | No way out, Hard vs Normal | Hard 9 of 12 (9 by elimination); Normal UCS ahead on value 3 times | Hard 12 of 12, 10 by elimination (6:15-16:20) |
    | No way out, Normal vs Easy | Normal 12 of 12, 10 by elimination (8:38-18:47) | Normal 12 of 12, 11 by elimination (9:02-24:25) |

    Stall statistics per player and game (48 games each), before → after: factories idle with 3 000+ credits banked Easy 0-3 % → 9-43 %, Normal 0 % → 0-60 %, Hard 0-21 % → 0-64 % of the time, and credits banked on average Easy 22 000 → 25 000, Normal 18 400 → 19 400, Hard 9 100 → 11 800: intended, the army stops growing once every platoon is full (Easy 12 ground units and 6 aircraft), as in the original. Builders and harvesters stuck at most 3 → 5 unit-seconds per game; armed units idle for 3+ minutes 0-37 % → 0-36 % (the home guard waiting by design up to 18 %); units stuck in traffic on average Easy 3.2 → 2.4, Normal 11.8 → 3.7, Hard 8.6 → 13.2 unit-seconds (most 231 → 128). Waves per game: Easy 0.7 → 0.2 (it waits for minute 9 and rarely has a free platoon before Normal arrives), Normal 2.5 → 2.7, Hard 2.7 → 7.5 (no guard, half platoons). Income: Easy 35 400 → 37 100, Normal 49 600 → 45 400, Hard 62 800 → 59 700 credits. No shipyard in any game: the original's shipyard waits for the enemy's.

    Cost and determinism: AI time per tick, the old and the new build side by side on the same games: six Summer Bay Hard-vs-Normal games 33-59 → 47-73 µs (Hard) and 15-38 → 16-44 µs (Normal), the games running different lengths; PerfBench (Summer Bay, 4 Hard, 20 minutes) 0.15 / 0.59 / 1.68 ms → 0.14 / 0.45 / 1.58 ms (average / p95 / p99). Two separate processes running that PerfBench game printed the same 21 state hashes; the replay self-test with computer players passes (60 + 63 checkpoints, replay watched to the end) and a fresh process loading its save matches all 63 checkpoints; smoke 109 of 109, QA `aigame` and all tests pass. Mission runs: `!211` loads `singleEasy` at difficulty 0 and `singleHard` at 2 (its 40 s check period from minute 5), `!112`'s scripted all-out attacks go every 50 s next to a Hard slot whose offence and defence bits the mission turns off.
    - what the numbers say about the original: its skirmish computer players had 20 000 credits or more to spend and no unit limit, built only as many units as their platoons hold (Easy 18, Normal 40, Hard 60), kept Easy and Normal's defensive platoons home, attacked whenever the first offensive platoon was full (Hard with half a platoon and everything it had), and Hard paused its attacks every few minutes; the remake keeps its own build order, factory caps, edge check (at most three attack periods), targets, raids and prongs around that.
  - movement deadlock seen during the audit (simulation, reported to the movement work): two units heading for the same waypoint, one on each side of the cell centre, are pushed apart by the separation each tick exactly as far as they move, and `SimWorld.UpdateMovement` measures progress before the separation, so its "close enough" rule never fires. Harvesters stood for up to 17 minutes (God Hill, UCS harvesters #76 and #81 at (118, 130)); with the movement changes made the same day the stuck builder and harvester time dropped to 0-5 unit-seconds per game. Army units still stand in traffic for minutes on narrow routes (Islands' bridges: 290 unit-seconds for one player);
  - determinism and cost: two separate processes running the same 4-player Hard game (PerfBench, Summer Bay, 20 minutes) printed the same 21 state hashes; `--replay-selftest=600` with computer players passes (60 + 63 checkpoints, replay watched to the end) and a fresh process loading its save matches all 63 checkpoints. AI time per tick (PerfBench `--ai-profile`): Summer Bay 4 Hard 0.13-0.14 ms average, p99 1.1-1.5 ms; Deadly Heat 3v3 Hard 100k 0.28 / 0.63 / 3.08 ms (avg / p95 / p99); Egypt 8 Hard 0.33 / 0.74 / 4.19 ms. Per player on Summer Bay: Easy 8-12 µs, Normal 12-27 µs, Hard 23-39 µs per tick. Spikes (`AI SPIKE` lines): the first update 68-158 ms (JIT, initialisation), a region relabel of a 256×256 map 20-30 ms (`AiMap`), and single phases of 75-200 ms that differ between two runs of the same game (preemption or GC on the shared machine, not the AI's work).
- Sim support for the AI:
  - selling (half the cost, scaled by health);
  - weapons that can engage aircraft, from the rules' target type;
  - the killer is recorded on `UnitDestroyed`;
  - shipyards launch ships from the dock onto open water;
  - digging harvesters skip ore they cannot reach.
  - 48 sim tests pass.
- Combat model from the original engine's rules (`SimWorld.Combat`, `RulesAdapter.Weapon`, see [PAR.md](formats/PAR.md#combat-model-damage-shields-heat-disabling)):
  - multi-barrel weapons fire all (FireType Full) or half of their barrels per shot;
  - the hit rules are the original's, read from Earth2150.exe (2026-10-22, see PAR.md): every projectile is a hit of its own, armour takes its percentage per projectile (rounded down);
  - shields absorb energy damage point for point (bullets, rockets and bombs pass), regain a point per generator step, and are fitted by production from the best researched generator the chassis allows (its cost is added; `SimWorld.ProductionCost`);
  - lasers heat units until the heat exceeds their calorific capacity (cooling a point every 10 ticks; a heavy laser needs about four minutes for a power plant), ion hits add ten times and electro hits once their damage to the electronics damage, which disables above `DisableResist` and stays at its cap of 1024 on ED and UCS units until a repair unit fixes it; electro also damages the hull (and homes); area weapons reach `HitRange` cells with damage falling off to the edge;
  - energy weapons fire from a recharging battery, ammunition weapons carry `MaxAmmo` rounds that only supply refills (see below; the old 30 s refill is the tuning option `AmmoFallback`), researched ammunition upgrades raise damage and guide rockets, LC units and buildings repair `HpRegeneration` every 16 ticks;
  - the AI researches shields and ammunition, values designs with the new rules and keeps laser-only units below 60% of its army; 14 combat-model tests (108 sim tests pass).
  - shown to the player (`UnitOverlays`, `CombatPresenter.Status`, `HudSelectionPanel.Combat`):
    - world bars: a blue shield row above the hull, a heat gauge below it while lasers heat the unit (orange to red, pulsing near the explosion), and a crackling frame with a lightning icon while ion or electro hits disable it. A lowered shield, heat or disabling shows the bar like a damaged hull;
    - effects from the original data: shield hits play the shield bubble `PYSHIELD` (the rules' fifth explosion variant `EXP_LA5`, `EXP_IO_SM5` ...), disabled units loop the `disable` spark cloud (a mesh the executable loads by name), heated models glow red-hot, and heat kills explode brighter; all follow the unit and fog of war;
    - selection panel: "Energieschild" bar, "Temp: %d C", "Gelähmt" with the time left (or "Reparatur nötig" at the cap), per weapon its damage as the original's unit info rates it (per second, all barrels, the owner's ammunition; `WeaponRating`) and the battery charge or the ammunition ("Munition: 3/5", empty, or the timed refill's countdown); the price includes the fitted generator;
    - the designer's "Schaden" adds up the weapons' damage per second like the original's (e.g. UCS plasma 100, heavy laser 120, LC heavy electro cannon 80); production tooltips and the parts use the same rating;
    - production tooltips and the unit designer show the shield production will fit (best researched generator the chassis allows) and the price with it (`SimWorld.ProductionCost`); the sandbox fits every unit its biggest shield, and `--hud-demo=combat` stages a laser/ion/electro fight for hidden captures.
- Repair and ammunition supply (`SimWorld.Support`, rules in [PAR.md](formats/PAR.md#repair-and-supply)):
  - repair units (RepTure equipment `EDREPAIR1/2`, `UCSREPAIR1/2` on the Taiga, Tiger and Spider) repair own and allied units and buildings next to them at the data rate (5 HP every 4 ticks = 25 HP/s, UPG1 50) and shorten electronic disabling; free of charge (the original statistics list no repair costs). Automatic repair of damaged entities within 8 cells is on by default ("AutoReparatur" / "Reparatur aus"). There is no repair building in EFTBP; LC regenerates instead;
  - ammunition weapons (`NeedExternal` 1, towers included) use up their rounds; an empty weapon stops firing until supplied. Units ask for supply at half their rounds or on order ("Munition anfordern"). Supply transporters (`EDUAS1`, `UCSUAS1`, `LCUAS1`, aircraft with `AmmoCapacity` 500 rounds) leave the factory loaded, serve requests (ordered ones first, then the nearest), hand over after the put animation and fly back to their supply centre ("Versorgungsdepot" `EDBAB`/`UCSBAB`, LC "Aero-Versorgungszentrum" `LCBAB`) to load up. Units within 3 cells of a supply centre reload there; aircraft out of ammunition fly back to one on their own ("Nachladen"). Rounds cost their missile's price (artillery shells 500-5000, bombs 20-100), paid by the unit's owner;
  - commands (`RepairCommand`, `SetAutoRepairCommand`, `SupplyCommand`, `RequestSupplyCommand`, `FetchSupplyCommand`): right click with repair units on a damaged own unit or building repairs it; with transporters on a unit short of ammunition supplies it, on an own supply centre makes it their depot; with armed units on a supply centre reloads there. Command card (slots shared with other unit kinds): "Reparatur" F2 (pick a target), "Auto-Rep." F3, "Munition anfordern" F4, "Nachladen" F6 (rebindable, "Auswahl & Befehle"); units answer with their COMMAND voice line;
  - selection panel: "Repariert Pamir – 88 %", "Fährt zur Reparatur", "Wird repariert", "Fliegt Munition zu …", "Übergibt Munition an …", "Lädt Munition" (with the transporter's stock), "Munition knapp – fordert Nachschub an", "Keine Munition", and on a supply centre the original "Transporter: n · Munitionsanfragen: m";
  - computer players (`AI/AiPlayer.Support.cs`, small marked hooks): a supply centre near home once three armed units carry ammunition weapons, one transporter per 8 such units (at most 3), the repair unit researched after 8 minutes with an army of 6, and one repair unit per 12 armed units (at most 3) while cheap;
  - LC regenerators (`LCSREG1-3` on the probe): own and allied entities within 4 cells regenerate 2/3/4 times their `HpRegeneration` (the strongest in reach counts);
  - idle units whose weapons are all empty ammunition weapons no longer chase enemies; mission scripts' `GetAmmo`, `GetMaxAmmo` and `RegenerateAmmo` work on the rounds;
  - AI check (Summer Bay, Normal, 1v1 ED-UCS, ED-LC, UCS-LC × seeds 2150 and 7, 20 minutes): with supply only and with the old timed refill (`--ammo-fallback=1`) the same side wins all six games, at similar times (most games end by elimination after 9-18 minutes); every computer player builds its supply centre at minute 3 and one to three transporters;
  - feedback: a welding beam and sparks per repair step, sparks and "+60 Munition" (with the price) when ammunition is handed over;
  - fixed alongside: plain unit types whose mesh has another name (the transporters `EDUAS1` → `EDUAS`) were invisible;
  - 8 support tests (repair rate, auto repair, no refill without supply, transporter cycle, request priority and round prices, supply centre and aircraft reload, regenerators, determinism), the QA scenario `support`, debug captures `--hud-demo=repair|supply` (`--support-distance=D`), and `--ammo-fallback=1` for AI series with the old timed refill.
- Fog of war:
  - in the sim (`SimWorld.Visibility`): per-player visible and explored cells, rebuilt 5 times a second from each unit's and building's sight radius, which is the rules' sight level × 4 cells (see [PAR.md](formats/PAR.md#sight-fog-of-war));
  - allies share vision; automatic targeting needs sight; attack orders on hidden targets head for the last seen position;
  - mission scripts' `ShowArea`/`HideArea` and `IsVisible` work;
  - for the local player (`game/src/World/FogOfWar.cs`): a full-screen pass drawn before the weather pass (render priority 98 vs 99, so drifting clouds, their shadows and haze lie over the fog; the weather pass reads no vision and hidden units are not drawn, so nothing is revealed), enemies shown only in sight, enemy buildings kept as last seen, and hidden units can't be targeted. Two styles, option "Nebel des Krieges" in Optionen › Welt & Wetter (`GameSettings.FogStyle`, applies live; `--fog-style=original|modern` for test runs):
    - "Original (Nebel)", the default, as in the original's screenshots (the executable calls it "black fog", `IsBlackFog`): unexplored land lies under a thick, light grey-white mist (`shaders/fog_of_war_mist.gdshader`). It starts at the explored edge and hides the ground completely about 5 cells in, with a cloudy, slowly drifting edge (two four-octave noise layers, moved a little by the weather's wind). Hills near the edge poke into it and valleys fill up (a blurred ground height per cell). Its colour follows the light: a grey-white albedo lit by the scene's sun or moon and ambient light (70 %), mixed with fixed day and night colours keyed on `env_daylight` and tinted by `env_sky_color` (30 %, so tinted climates keep a grey-white mist by day). It is light grey-white by day, warm at dusk and dark blue-grey at night; snow on the ground whitens it and thick cloud greys it (`weather_local`). Underground it is a dark smoke. Explored land stays clear; `FogOfWar.OutOfSightShade` (`--fog-dim=0..1`) adds a shade where it is out of sight (default none, as in the original). Zoomed out it shows more of its own structure (deeper billows lit from the sun side, a slow swell) and the relief of the land beneath, shaded from the blurred ground heights only, so it is never a flat white sheet. Beyond the map (outskirts) the edge's state continues, blurred along the edge more the further out (a clamped texture drew stripes and a constant corner quadrant), and the mist thins away raggedly over about 22 cells, so the unexplored map ends in a soft bank and the outskirts beyond read as scenery;
    - "Modern (abgedunkelt)", the earlier look: a multiply that dims explored land out of sight and darkens unexplored land (`shaders/fog_of_war.gdshader`, tints lifted at night). Beyond the map edge the edge's state fades raggedly over about 24 cells into a mild dim (`outside_fade`, `outside_lift`) instead of a hard-edged slab;
    - the vision texture has one texel per cell: R visible, G explored, B distance into the unexplored area (a chamfer distance transform, up to 16 cells, redone when the explored set changes), A the blurred ground height. Sight edges blend over 0.3 s; the mist recedes over up to 1.2 s;
    - minimap: unexplored cells black in both styles (as in the original), explored terrain as it is (Modern: dimmed out of sight); hidden enemies are left out as before;
    - cost (Deadly Heat 3v3 at 20 minutes, PerfBench `--visual` with fog on, 1080p, shared machine): the mist pass adds 0.05-0.08 ms of GPU time (whole map 2.72-2.75 ms against 2.66-2.68 ms, close-up 2.12-2.16 against 2.13-2.15). Frame rates overlap between the styles because of other GPU load on the machine: Original 94-164 FPS whole map and 150-217 close, Modern 123-171 and 174-208. Checked in hidden captures: Summer Bay at the start at 08:00, 13:30, 19:00, 20:00 and 22:00, Ice-Lands (winter), Deadly Heat (volcanic), the whole map, underground, Modern, and `--fog=off` (no pass drawn);
  - on by default; `--fog=off`, the skirmish setup or `FogOfWar.Enabled` turn the presentation off (no pass is drawn). The option's third choice "Aus (alles sichtbar)" (`GameSettings.FogOfWarOff`, `[world] fog_off`, applies live) does the same for looking at maps, and is ignored in network games. It is presentation only: the simulation's sight rules stay, so replays and the AI are unaffected. A fourth choice, "Nur Minikarte" (`GameSettings.FogOfWarKeepMinimap`, `[world] fog_off_minimap`), clears the game world the same way but keeps the fog on the minimap: unexplored cells black, enemies only while in sight, enemy buildings once seen (`FogOfWar.MinimapEnabled`, `SimulationView.IsShownOnMinimap`; the QA scenario `camera` checks it);
  - 7 vision tests; 64 sim tests pass.
- Day/night cycle, weather and night lights (`game/src/Environment`, namespace `Earth2150.Atmosphere`):
  - `EnvironmentController` owns the WorldEnvironment, sky, sun/moon light, ambient light, fog and grading. The clock runs on sim ticks, so pause and game speed apply. One day takes 24 real minutes and games start at 10:00 (the original: 16,384 ticks, about 13:39 min, from 09:00). A mission script's `SetTime(n)` sets n/256 of a day;
  - dawn, golden hour, dusk, blue hour and moonlit nights are graded by sun elevation. Nights stay readable: moonlight, raised exposure, and fog-of-war tints lifted in the dark;
  - each level's climate comes from its tile set (the engine's "season", see [LND.md](formats/LND.md)): sun path and height, tint, haze and random weather. Winter brings snow, spring and summer rain and thunderstorms, volcanic maps ash, and the desert stays dry;
  - weather: GPU rain, snow and ash in a camera-scaled box, wind, overcast grading, and thunderstorms with lightning bolts, flashes and the original `SND_THUNDER`. Rain and wind loops use the unused `special\rain.wav`/`wind.wav`;
  - mission scripts' `Rain`/`Snow`/`Storm`/`Wind`/`Lighting` are presented as local fronts with the original ramp-up, hold and fade (see [ECO.md](formats/ECO.md#weather-time-and-season-natives));
  - night lights come from the meshes' own light records (164 meshes with spots, 2 with omnis, read by `Rendering/MeshLights.cs`). Vehicles get headlight flares, beams and a shadowless spot, and buildings get lamp flares and light pools at the lamps' targets. At most 40 real lights are on, nearest the camera first, with distance fade; remembered buildings in the fog stay dark;
  - weather systems ("Neues Wetter", default on; `WeatherField`, after Gegenschein's climate → systems → local weather): per climate, rain fronts (long bowed bands, snow on winter maps), thunderstorm cells (lightning inside the cell, the original thunder), snow squalls, dust storms (desert), ash plumes trailing downwind from a vent (volcanic), and fog banks in low ground around dawn. They form, drift with a slowly veering prevailing wind and decay. The weather is a pure function of the level seed, the climate and the simulation time (time slots per kind, hashed), so every peer, replay and reload sees the same systems; it never touches the simulation. Mission `Rain`/`Snow`/`Storm` requests become stationary systems where the script put them. Off: one map-wide weather as before;
  - what the camera sees (the focus and four points round it, wider when zoomed out) drives particles, grading, sounds and lightning; drops and flakes fade out where the weather map has no precipitation, so zoomed out only the area under a front shows rain;
  - local ground: `WeatherMap` (96×96 over the map plus 64 cells on every side, rebuilt about 7 times a second on the CPU) accumulates wetness and snow per texel, so the ground under a passing storm gets wet and snow settles under squalls while elsewhere stays dry; terrain and water read it (`shaders/weather.gdshaderinc`);
  - clouds ("Wolken", default on): a drifting cloud layer (tileable noise, denser and greyer inside systems) whose shadows move over terrain, water, units and buildings, and, zoomed far out, visible wisps between camera and ground that fade out as the camera comes down. Drawn with fog banks, dust, ash, rain veils and the ground fog by one full-screen pass (`WeatherPass`, `shaders/weather_pass.gdshader`) right after the fog of war, so it covers everything with depth including the fog (clouds keep drifting over unexplored land when zoomed out) and reveals nothing (it reads no vision; hidden units are not drawn). The low-ground share of the ground fog is frayed by noise, so it never draws the outskirts' coarse triangles;
  - ground fog ("Nebel", default on): the original's terrain fog (`Graph.Fog.Color0..5`, `A0..5`, `B0..5`, `C0..5`, defaults recovered from `Earth2150.exe`, no lighting files ship): six keys at 0, 4, 8, 12, 16 and 20 o'clock, linearly interpolated, hidden share `clamp(A·d^B + C, 0, 255) / 255` (grey mist at 08:00, clear to 25 cells at noon, a warm haze at 20:00, black at night). Drawn as a light haze (35 % of the curve) by distance from the focus, scaled with zoom, thicker in low ground; snow, rain, fog banks and dust pull it towards denser sets (up to 60 %). The dense white mist in the original's screenshots is its fog of war, not this;
  - static `EnvironmentSettings` for the options menu (cycle on/off, day length, start hour, random weather, particles, weather systems, clouds, ground fog, unit lights, light cap; "Wetter" off stops the random weather, mission weather still plays). Test arguments: `--time=HH[:MM]`, `--daynight=off`, `--day-length=MIN`, `--weather=clear|rain|snow|storm|ash|random` (map-wide) or `--weather=front|thunder|squall|dust|plume|fog` (one system that reaches the camera's focus after `--weather-delay=S`, default 40 s), `--weather-speed=K` (weather clock K times faster), `--clouds|--weather-systems|--ground-fog=on|off`;
  - global shader parameters (declared in `project.godot`, documented in `Environment/WeatherGlobals.cs`): `weather_rain`, `weather_wetness`, `weather_snow_cover`, `weather_wind` (values at the focus), `weather_map` + `weather_map_rect` (local RGBA: wetness, snow cover, precipitation now, cloud density), `cloud_noise`, `cloud_offset`, `cloud_layer` (base altitude, noise scale, shadow strength, visible opacity), `cloud_sun`, `env_daylight` and `env_sky_color`;
  - cost: the pass measured no GPU difference in PerfBench on Summer Bay (4 hard AIs, 1080p, RTX 3080): whole map 2.44 ms off → 2.38 ms on (clear) / 2.38 ms (front passing); close-up 2.56 → 2.51 / 2.53 (noise of the shared machine; the pass is one depth read and about ten texture taps per pixel). The weather map rebuild is 9216 samples a few times a second.
- Unit designer, the EFTBP "Konstruktionszentrum" (`game/src/UI/Designer`):
  - opened from a factory's production tray ("Konstruktion" tile) or with G;
  - pick a chassis, then a part for each slot and sub-slot. Each upgrade line offers its newest researched level; locked lines are greyed and name the missing research;
  - a turning 3D preview of the assembled unit, with cost, build time, HP, armour, speed and each weapon's damage, range and air capability;
  - automatic names ("Kaukasus Schw. Lasergeschütz") that can be changed;
  - saved designs show up in the faction's production list at once and can be deleted. They are kept per faction in `user://designs.json` (not written with `--no-save`) and produced like any other blueprint;
  - the slot and part rules are in [PAR.md](formats/PAR.md#unit-designer-rules-konstruktionszentrum). All 84 objdef loadouts pass them, and the self-test builds 1874 designs; 8 designer tests;
  - debug: `--hud-demo=designer|designer-unit|designer-check`.
- Underground layer (see [LND.md §2.6](formats/LND.md#26-tunnel-u8-the-underground-layer)):
  - in the sim (`SimWorld.Underground`, `SimWorld.Tunnels`):
    - every unit is on a layer, surface or underground. Layers have separate navigation grids (underground: the LND tunnel cells), separate vision grids, collisions, targeting and projectiles;
    - tunnel entrances (`EDBEN1/2`, `UCSBEN1/2`, always placed as pairs on both layers) are lift pads: units ride them for 2 s and change layer halfway;
    - A* plans across layers through entrances (`Navigation/LayeredPathfinder`); move, attack-move and attack orders reach targets on the other layer;
  - level and script support:
    - layer-1 MIS units, buildings and scenery are placed underground;
    - mission scripts' layer arguments map to the real layer (`GetUnit(x, y, z)`, `CommandMove`, `IsPointLocated`, `ShowArea`, `KillArea`, `CreateUnit`, `CreateArtefact`, `GetLocationZ`, and `LookAt`'s tunnel flag; see [ECO.md](formats/ECO.md#layers-underground));
  - builders:
    - they dig tunnels cell by cell (`DigTunnelCommand`, the builder's `TunnelNumber` profile, `TunnelBuildTime` per cell; hard rock 0x41 stops them);
    - a tunnel entrance built on the surface digs its room below and places its lower end;
  - presentation:
    - `TunnelRenderer` extrudes the walls from the original `Tunnels.atd` profiles with the per-id floor, wall and ceiling textures, without a ceiling, and adds clustered coloured lamps;
    - `LayerView` switches views with U, the minimap's "Tunnel" button, mission cameras or `--underground`, with a short dip to black. Underground it hides the terrain, water, scenery and surface units, gives the camera its own dark environment, and makes the fog, minimap, selection and orders follow the active layer;
    - units sink into an entrance and come out of the shaft below;
  - the minimap offers "Enger/Breiter Tunnel" while diggers are selected underground (`TunnelOrders`), and the build menu offers tunnel entrances;
  - 11 underground tests; 78 sim tests pass.
- Builder works (`SimWorld.Works`, `SimWorld.Terraform`; rules in [PAR.md](formats/PAR.md#builder-works-walls-bridges-laser-fences)):
  - walls: `BuildWallCommand` lays a straight line (8 directions, up to 32 cells) of the builder's wall (ED `EDWALL0-5`, UCS `UCSWALL`). Builders put the segments up in order; they are paid when placed and blocked cells are skipped. A finished segment blocks ground units. Walls are passive (attacked only on order) and don't keep a player alive. ED segments show their connected variant (post, end, straight, corner, T, cross) and the original construction animation;
  - LC laser fences: the same order with `LCLASERWALL` raises self-assembling posts at most 5 straight or 3 diagonal cells apart. The beams (`PYLASERLC`, two per span) block ground units while both posts stand finished and go down with either post. Level fences are linked from the MIS link fields;
  - bridges: `BuildBridgeCommand` from shore to shore along x or y, wide (two lanes) or narrow, with the original pieces (ends, spans, railings) and construction animation. Builders work across over the finished part. A finished piece makes its water cell passable; a destroyed one sinks the ground units on it (`BridgeCollapsed`). Built and level bridges carry units at deck height (`TerrainRenderer.SetDeck`);
  - terraforming: `FlattenCommand` levels up to 8×8 cells to their mean height (steep ground becomes passable and buildable); `DigTrenchCommand` lowers a line by 1.25 cells so that its banks stop ground units. A deterministic height store (`Navigation/TerrainHeights`) re-derives passability with the level loader's rules, and `TerrainChanged` rebuilds the terrain chunks. EFTBP has no road command;
  - Shift queues works orders; walls placed by levels now block ground units;
  - HUD: "Mauer" (`,`), "Breite/Schmale Brücke" (`.`) and "Land einebnen/Graben" (`;`) on the command card, with line placement (click start and end, or drag), a ghost of the original pieces, validity colouring and the total price (surface view only). Debug: `--hud-demo=works-wall|works-bridge|works-fence|works-flatten|works-trench`;
  - 11 works tests.
- Save games and replays, built on the deterministic simulation (`src/Earth2150.Simulation/Replay`, `game/src/Persistence`):
  - a save is the launch plus the log of the human player's commands with their ticks, and a `StateHash` checkpoint every 10 s of game time. Mission scripts and computer players are not recorded: they run on the same tick hooks when the game is replayed and issue the same commands again. Commands issued while a tick runs (`SimulationView.InTick`) come from them; commands issued between ticks are the player's. The mission's end-mission button is recorded as a marker;
  - the launch holds the level, the skirmish setup, the local player, the computer players' level and, for campaign missions, the campaign state from before the mission. The mission's carry-over is rebuilt from that state on load;
  - loading starts the level again and fast-forwards it behind a loading screen. Each tick feeds the recorded inputs, checks the checkpoint and steps the world, and runs only the simulation side of the tick hooks: scripts, computer players, and the terrain and tunnel presenters. Effects, voices and HUD feedback are skipped, and so are mission videos. A mismatch is reported with its tick, for example when a save from another build is loaded. Recording then continues from the loaded log;
  - load speed on Summer Bay with three computer players is about 2.5 game minutes per second (10 minutes in 4 s, about 75 % of it in `SimWorld.Step`, mostly path planning); `--load-profile` prints the phases;
  - replays play the same file from the start at 1×, 2×, 4× or 8×, with pause. Live input is dropped and the command HUD is hidden, but the camera and selection stay free. The view can switch between each player's fog of war and the whole map;
  - UI: "Spiel speichern" and "Spiel laden" in the pause menu, F5 to quick-save and F9 to quick-load, and "Spiel laden" and "Wiederholungen" pages in the main menu (name, map, faction, game time, date; load, watch, delete). Every game's replay is written when it ends (victory, defeat, mission end) or is left after at least a minute; the newest 30 are kept;
  - files: `user://saves/*.e2save` and `user://replays/*.e2replay`, one JSON object each (`format`, `version`, `kind`, `build`, `launch`, `startHash`, `log`: entries `{"t":tick,"c":{"type":"MoveCommand",...}}` and checkpoints). Commands are serialised generically from their record constructors, so new commands need no codec changes. `--save-dir=DIR` redirects the files and stays writable under `--no-save`;
  - tests: 6 replay tests in the simulation tests (codec round trip for every command type, a tick-for-tick replay with an unrecorded computer player, load-and-continue, a changed input caught at the next checkpoint, live input blocked while watching). `--replay-selftest[=SECONDS]` plays a level fast with scripted input, saves, loads through the real path, plays on, saves again and watches that as a replay. It passes on Summer Bay with computer players (10 minutes, 60 checkpoints), on mission `!111` with its script, and inside a campaign mission started from the campaign page. A fresh process loading the same save matches too;
  - saves only replay on the build that wrote them: a simulation change makes old saves diverge, and the checkpoints report it. A full state snapshot would remove that limit and make loading instant.
- Multiplayer prototype: deterministic lockstep over the network (`src/Earth2150.Simulation/Net`, `game/src/Net`):
  - every peer runs the same simulation; only the human players' commands travel. Time is cut into turns of 2 ticks (100 ms). A command the local player gives (HUD, selection, hotkeys) is caught at the world's command gate and goes into the batch of a turn `delay` turns ahead; every peer sends one batch per turn, empty ones included, so a turn is complete once every playing peer's batch is known (`LockstepScheduler`). The simulation view only steps ticks of complete turns (`SimulationView.StopAtTick`), and at a turn's first tick its commands are issued in a canonical order: player id, then each batch's own order. Computer players and mission scripts are not sent: they run on every peer from the same tick hooks;
  - input delay adapts to the measured round trip: `ceil((RTT + 30 ms) / turn)`, 1-8 turns, changing by one turn per second at most (each peer keeps its stream of batches contiguous, so no agreement is needed). On loopback or LAN that is 1 turn: orders take effect 100-200 ms after the click;
  - a peer that is missing a batch stalls and shows "Warte auf <Name> … (n s)"; a faster peer runs at most `delay + 1` turns ahead, and a peer that fell more than 3 turns behind the others (a hitch, a slower level load) runs at 1.5× until it has caught up. The log gets a `NET sync` line every game minute;
  - every second each peer sends its `StateHash`; `HashLedger` compares them per tick and reports a mismatch with the tick, every player's hash and the deviating player (log line `NET DESYNC`, red banner in game);
  - protocol (`NetProtocol`): one UTF-8 JSON object per packet over Godot's `ENetMultiplayerPeer` used as a raw packet peer (one reliable, ordered channel): `hello` (name, build, protocol version), `refuse`, `lobby` (skirmish setup text, start position → peer, names), `pick` (take a start position, faction, colour, team), `start` (setup, seed, turn length, delay, owners), `batch` (player, turn, commands through `CommandCodec`, the save-game format), `hash`, `chat`, `left`. Star topology: clients talk to the host, which checks that a client only sends its own player's batches and relays them to the others. Peers must run the same build (the assembly ids of `SaveGame.CurrentBuild`); others are refused at join;
  - menu "Multiplayer" (`Net/LobbyPage`): name, host on a port (default 2150; bound to 127.0.0.1 unless "Im LAN spielen" is ticked, because binding all interfaces may make Windows ask for a firewall exception) or join "IP:Port". The lobby is the skirmish slot table: every human takes a start position ("Platz") and sets their own faction, colour and team; the host also sets the map, credits, fog of war and the computer and open slots and starts the game. The start message carries the setup and seed, and each peer launches it as its own start position. Lobby chat;
  - in game: Enter opens the chat (the camera holds while typing); the pause menu does not pause a network game (the others play on; there is no collective pause) and offers neither loading nor restarting; F9 is off. Leaving the game (pause menu, quitting) disconnects;
  - a player who leaves: the host announces the turn after the last batch it received from them, everyone stops waiting for them from that turn, and their units stay passive (no computer player takes over, so the recording stays exact). If the host leaves, the game ends for everyone (no host migration);
  - saves and replays keep working: every human's commands are recorded at the tick they run (`NetGame.Feeding` counts as live input for the recorder), so both peers write identical logs, and a network game's save or replay loads and plays alone (the other humans' units stand still after the save point);
  - tests: 8 lockstep tests in the simulation tests (canonical order, delay and empty batches, delay changes, missing-batch stall, a leaving player, hash ledger, every message's round trip, and two simulated peers with random latency and uneven frame rates staying in sync with a computer player). `--net-selftest=host|join` is a headless two-process test on loopback (see Running): the host opens a lobby (Summer Bay: host ED, guest UCS, computer players LC Mittel and ED Leicht), the guest joins, the host starts, and both play `--net-minutes` at `--net-speed` with a scripted player on each side (random orders from a per-process seed, so only the network keeps the peers equal) and hash checks every second, then compare the hash of the end tick, print `NET SELFTEST PASS|FAIL` and save the game; `--net-leave-at=TICK` makes a peer leave mid-game, `--net-desync-at=TICK` changes a peer's world behind the lockstep's back, `--net-players=N` waits for N humans. Results on 2026-10-16 (Summer Bay, 8×, about 42 s real time per 5 game minutes):
    - three 5-minute runs passed with identical final hashes on both peers (`728c2e6a6971f764`, `53ed4595f6968188`, `e2e4a55b3bbd74d2`; the hashes differ between runs because the scripted orders are random), each with 300 of 300 hash checks matched and 192-196 human commands executed; both peers' saves are identical and load alone in a third process with all 29 checkpoints matched;
    - three humans (host plus two guests, everything relayed by the host) for 3 minutes: final hash `46786254aaf19b18` on all three, 180 hash checks;
    - the guest leaving at tick 1200: the host is told their batches end at turn 605, plays on alone to the end and its save loads with all 17 checkpoints matched;
    - an injected desync at tick 405 is reported by both peers at the next exchange (tick 420) with both hashes and the deviating player;
    - the menu flow (`--menu-demo=lobby` with `--net-autostart=2`, and `--menu-demo=lobby-join` in a second hidden window) goes from the lobby into the game on both sides;
  - not yet: tests between two machines on a real LAN, rejoining, joining a running game, host migration, NAT traversal, a collective pause, a computer player taking over for a player who left, loading a saved network game as a network game, and resynchronising after a desync (it is only detected).
- Replacement models: `--export-glb`, edit in Blender, load as a mod override. Tested end to end with Blender 5.1.
- Visual remaster of the original assets, done in the engine with no hand-made art (`Rendering.RenderQuality`, option "Texturqualität" Niedrig/Mittel/Hoch; Low shows the originals as they are):
  - terrain (`shaders/terrain.gdshader`, textures derived once per tile set by `World/TerrainTextures.cs`):
    - normal maps from each tile's luminance give the painted ground relief;
    - close up, every tile cross-fades into its neighbours over the outer 12 % of the cell, weighted by the tiles' heights, which hides seams where neighbouring tile art does not match;
    - High adds Catmull-Rom filtering of magnified tiles and a detail layer: each terrain type's grain, taken from its own plain tiles and weighted by the cell's corner types (read back from `TERENn.dat`), sampled twice at unrelated scales and rotations. On steep slopes it is projected from the side, so it never stretches, and on cliffs (from about 37°) the types' plain tiles projected from the side replace the stretched top-down tile;
    - snow cover and wetness from the weather globals act on the final normal (`surface_modifiers`);
  - water (`shaders/water.gdshader`): absorption along the view ray instead of patchy per-vertex alpha, a generated tileable wave normal map whose mips remove distant glitter, Fresnel sky reflection, the original `WATER.TEX` frames as a faint near sheen, broken shore foam, edge fade where lakes end on dry corners, and rain that roughens the surface and adds rain rings;
  - modern water (option "Neues Wasser", default off, applies live; `--new-water=on|off`; `World/WaterStyle.cs`, `shaders/water_modern.gdshader` with `water_modern_absorb.gdshader` as a first pass): per-channel absorption of the bed (turquoise shallows, deep blue further out) with caustics in sunlight, Gerstner swell plus drifting ripples that grow with `weather_wind` (whitecaps in storms), Fresnel reflection of the sky and the drifting clouds, sun and moon glitter as bright over clear shallows as over deep water, lacy shore foam with surf lines, rain rings, wakes behind moving ships and hover units (`World/WaterWakes.cs`, only in sight), and the outskirts' sea switching with it. Lava is unaffected; with the option off the default water renders pixel-identically. Measured at 1080p on Summer Bay: about +0.03 ms GPU per frame;
  - lava (`shaders/lava.gdshader`): Volcanic and Lava Pits levels with MIS mode 2 show their liquid as the original `LAVA.TEX` animation (made seamless) with glowing, blooming cracks instead of blue water;
  - units and buildings (`Rendering/TextureMaps.cs`, `MaterialFactory.ApplyMaps`): every original texture gets a normal map from its luminance and an occlusion/roughness/metal map from colour heuristics (grey mid-tones are worn metal, saturated colour is paint, dark is rough; side colours and banners are paint), plus tangents, a faint rim light, alpha to coverage, and alpha-tested mips that keep their coverage. In rain they turn darker and glossier with the ground (`GameAssets.SetWetness`). Replacement glTF models keep their own materials;
  - health bars and selection rings (`World/UnitOverlays.cs`) have a constant size on screen at every zoom, scaled with resolution and UI scale. Bars sit above the model and show for selected, hovered or damaged units (option "Lebensbalken": also "Immer" or "Nur Auswahl"); hovering a unit shows a faint ring (red for enemies);
  - anti-aliasing option (default MSAA 4× + SMAA; also off, FXAA, SMAA, MSAA 4×, MSAA 8× + SMAA, TAA through AMD FSR 2), FSR sharpening below 100 % render resolution, and 4×/8×/16× anisotropic filtering by texture quality;
  - cost: the derived textures take about 0.3 s per level (tile set) and about 6 ms per new mesh texture. In hidden 1080p captures (RTX 3080) whole-map views cost nothing measurable (Summer Bay 300-360 FPS at Low and High, mission `!334` about 145 with every quality and AA mode); close up, High costs about 0.5 ms per frame over Low (Summer Bay cliffs 420-450 → 345-360 FPS).
- Texture upscaling (option "Texturen hochskalieren" in Optionen › Grafik: Aus (default) / waifu2x (empfohlen) / Real-ESRGAN / RealSR; `[graphics] upscale_method = off|waifu2x|realesrgan|realsr`, and the older `upscale_textures` is still read when the method is missing: true keeps Real-ESRGAN, so a finished conversion stays in use; new builds write both, `upscale_textures` true only for Real-ESRGAN. Applies at once, also in a running game; `--upscale=off|on|waifu2x|realesrgan|realsr` overrides it (on = Real-ESRGAN); `Rendering/TextureUpscale.cs`, `TextureSwitch.cs`, `TextureUpscaler.cs`, `UpscaleTool.cs`, `UpscaleMethod.cs`, `UpscaleCatalog.cs`, `UpscaleImaging.cs`, UI in `Menu/OptionsPage.Upscale.cs`):
  - the methods: three official Windows builds of free upscalers (ncnn on Vulkan: any Vulkan GPU, no Python). None is part of the port; a method can be chosen once something of it is converted. The choice's tooltip says what each looks like:
    - waifu2x (recommended: stays true to the original's look, only sharper): waifu2x-ncnn-vulkan 20250915 by nihui (MIT; waifu2x by nagadomi, MIT), model `upconv_7_photo` at noise level 0, run at 2× directly. Its result is kept as it is (`UpscaleImaging.ComposeDirect`: padding cut off, the network's colour and detail, the original's alpha), and it also upscales the player colours (SIDECOLOR, SIDECOLORB: 32 frames), whose soft pattern it keeps;
    - Real-ESRGAN (smoother, "remastered", more detail in the terrain): realesrgan-ncnn-vulkan 20220424 by Xintao Wang (BSD-3-Clause), model `realesrgan-x4plus`, 4× shrunk to 2× and finished as described below;
    - RealSR (the sharpest and most detailed, can look grainy; the slowest conversion): realsr-ncnn-vulkan 20220728 by nihui (MIT; RealSR by Xiaozhong Ji et al., Tencent YouTu Lab, Apache-2.0), model `DF2K`, 4× shrunk to 2× and finished like Real-ESRGAN (its colour noise goes with the original's chroma);
  - the downloads: the options show one block per method (status, its button, progress and cancel). Without the tool the button offers "waifu2x herunterladen (33 MB)", "Real-ESRGAN herunterladen (43 MB)", "RealSR herunterladen (61 MB)" (tooltip: licence, source and URL). Each fetches exactly one pinned asset over HTTPS (also after GitHub's redirect) and checks its size and SHA-256 before anything is unpacked:
    - waifu2x: `https://github.com/nihui/waifu2x-ncnn-vulkan/releases/download/20250915/waifu2x-ncnn-vulkan-20250915-windows.zip`, 35,497,352 bytes, SHA-256 `7425be94b94e4c8f37a1e433ac0e0100c43790e2c37418f4b65d8235adfbdc87` (the same digest GitHub lists for the asset, uploaded by the project's release workflow);
    - Real-ESRGAN: `https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip`, 45,474,481 bytes, SHA-256 `abc02804e17982a3be33675e4d471e91ea374e65b70167abc09e31acb412802d` (the size matches GitHub's asset listing by xinntao);
    - RealSR: `https://github.com/nihui/realsr-ncnn-vulkan/releases/download/20220728/realsr-ncnn-vulkan-20220728-windows.zip`, 64,005,701 bytes (as in GitHub's listing; GitHub lists no digest for this older asset, so the SHA-256 is the one of that asset as downloaded on 2026-10-22) `db77ca8247642e2b694f1ce0fed3d91f557b75464ff343f5168465fe414223b3`;
    - unpacked into `user://tools/<method>/` (only the program, its runtime DLL, README, LICENSE and the model folders; fixed names, entries outside the release folder or with `..` are skipped, no paths from the zip), then the program is started once with `-h` and must print its own usage text. A copy placed by hand is found through `--waifu2x=PATH`, `--realesrgan=PATH`, `--realsr=PATH` (program or folder; then the only candidate, and the download goes there), `EARTH2150_WAIFU2X`, `EARTH2150_REALESRGAN`, `EARTH2150_REALSR`, the tool folder or the PATH;
  - the conversion (per method, like the music and videos: one time, started by the player, in the background at below-normal priority with a hidden window, progress and cancel on the options page and in the pause menu, files already done are skipped, cancel keeps what is finished; one download or conversion runs at a time): every frame the method upscales is written as an RGB PNG with the colour behind cut-out alpha grown in from the visible texels and a mirrored border (1/8 of the size, 4-16 texels); the tool upscales batches of 160 frames in folder mode (GPU picked by the tool). Every result is checked before it is cached (`UpscaleImaging.IsPlausible`: averaged back to the original's size, its mean brightness over the visible texels may differ by at most 40 of 255, and it must keep at least a quarter of the original's contrast): on the shared machine waifu2x wrote black pictures now and then (284 and 144 of 4,120 frames in two full runs, in bursts; none in two game runs of 512 tiles or four runs of the tool alone on them), and once a run wrote 159 of 160 pictures and then hung; a run that writes nothing for 120 s is stopped. Frames that failed get up to two more runs at the end of the conversion (all came out right then, one of the 144 only in the second). Then each result is cropped, resampled to 2× and finished by its method's rule. Real-ESRGAN and RealSR (`UpscaleImaging.Compose`): 20 % of the bicubic original's luminance is mixed in, up to 80 % where the network flattened the original's local texture; the fine contrast is scaled back to the original's (Real-ESRGAN takes the painted texel noise for noise: grass and sand tiles lost about 40 % of their contrast and read as washed out; at most 1.8×); the colour (chroma) is the bicubic original's, so hues and saturation stay those of the original art. The alpha is always the original's (bicubic, cut-outs thresholded at 128 so they stay cut-outs; the ncnn builds' own alpha handling broke Real-ESRGAN's 2× model completely). Results go to `user://texture_cache/<method>/<variant>/<folder>/<texture>/<frame>.png` (variants `waifu2x-upconv_7_photo-n0-x2`, `realesrgan-x4plus-x2`, `realsr-DF2K-x2`; Real-ESRGAN's cache stays where builds with one method wrote it) with a `manifest.json` (method, tool, model, scale, pipeline version, counts, size). A manifest of another method or of older steps is not used, and that folder is converted again, so switching methods never mixes their frames. `--texture-cache=DIR` moves every cache for tests (`DIR/<variant>`; the variant names differ per method). Done means the PNG exists and is not empty;
  - what is upscaled (`UpscaleCatalog.IsEligible(tool, …)`): the textures of units, buildings, scenery and trees (`textures\*.tex`, every frame including damage states; 289 textures, 504 frames) and the seven terrain tile sets (`terrains\terenN.tex`, 3,584 tiles): 296 textures, 4,088 frames; with waifu2x also the two player-colour textures (298 textures, 4,120 frames). Not upscaled: effects (flags Special or Animated, alpha-blended sprites without damage states, and the plain effect textures exp_, laser, pysht, shock, smoke, teleport, nexstart), cursors, the interface and menus, water, lava and the tunnel walls; the player colours with Real-ESRGAN and RealSR (they turn the soft camouflage into speckle, so with them every player colour stays the original);
  - use: `GameAssets.GetTexture` loads the upscaled frame when a method is active and its cache has the frame, else the original (also per frame); the derived normal and ORM maps (`MaterialFactory.ApplyMaps`) are made from the same upscaled image, with the normal slopes scaled by the factor so the relief per original texel stays. A terrain tile set switches only when all 512 tiles are there; its normal maps and detail layers (`TerrainTextures`) come from the upscaled tiles (strength and high-pass radius scaled), and the terrain shader gets the real texel count (`tile_texels`) for its bicubic close-up filter while its zoom-dependent blends stay tuned to the original 64. Mipmaps are generated by Godot. Every texture of a map comes from one method (`TextureUpscale.ActiveMethod`);
  - switching live (`TextureUpscale.ApplyChoice`, `TextureSwitch`): picking another choice in the options (also in the pause menu, also "Standardwerte") shows „Texturen werden geladen …“ over everything (in the UI language) while the new textures are prepared in the background and the game goes on: every loaded texture with its normal and ORM maps (`GameAssets.PrepareTextureSwap`, in parallel) and every loaded tile set with its relief and detail layers (`TerrainTextures.Prepare`). Then everything is put in place in one frame (only the uploads to the GPU), the map's terrain and its outskirts take the new tile arrays (`TextureUpscale.Applied`), and the message goes. Textures loaded while it prepared are loaded again from the new source, so a map never shows two sources. A choice changed again meanwhile follows at once under the same message; a conversion of the method in use shows its new frames the same way. Presentation only: nothing of the simulation is touched (replay checkpoints match with switches during the recording, see checks). At a map load the same switch happens without the message (`TextureUpscale.SyncForLevel` in `LevelLoader.Load`);
  - the evaluation (2026-10-22, when a second method was added): candidates with an official, pinned Windows release under a permissive licence, a Vulkan build and no Python: waifu2x-ncnn-vulkan (`upconv_7_photo` and `cunet`, noise -1/0/1, 2×), realsr-ncnn-vulkan (`DF2K`, `DF2K_JPEG`, 4× shrunk to 2×) and realcugan-ncnn-vulkan (`models-se`, noise -1/0, 2×), each on the pipeline's own prepared frames (padding, hidden colour) of the samples the Real-ESRGAN work used (ED, UCS and LC headquarters, three units, a tree, a railing, both player colours, a 6×6 map window of Summer Bay's and Ice-Lands' tiles with their seams, and each set's commonest tile repeated 3×3), next to the original (nearest and bilinear) and Real-ESRGAN as in game, at 1:1 and zoomed, plus in-game captures at the nearest zoom. Measured per sample: the error of the result averaged back to 1× against the original (RMS of the luminance), the fine detail (mean |Laplacian| at 2×) and, for the tiles, the step across tile borders relative to the steps inside:
    - waifu2x is the faithful one: error 1-3 (Real-ESRGAN 5-11, bilinear 7-16), detail close to the original texels' own (edbhq 39 against 45 nearest, Real-ESRGAN 23), no colour shift, crisp cut-out edges, tile borders as in the original (seam ratio 1.9-2.1, original 2.2). `upconv_7_photo` and `cunet` look almost alike (cunet adds a slightly drawn look on the LC unit, error 5.0 against 3.0, and takes twice as long); noise levels -1, 0 and 1 differ by less than the measure resolves, 0 is the default. Chosen as the counterpart to Real-ESRGAN's smoother, detail-inventing look, and recommended;
    - RealSR `DF2K` is the sharpest (detail 2-3× the original's: 106 on edbhq, 160 on Summer Bay's sand) and invents crunchy high-frequency texture, grainy on noisy originals, but keeps cut-outs and colours with Real-ESRGAN's finishing (error 5-10). Added as the third choice for the sharpest look (the user's request). `DF2K_JPEG` adds blue-orange colour fringes (error up to 16) and was rejected;
    - Real-CUGAN (anime-trained) flattens buildings and terrain into smooth paint (with the same finishing: detail 14-27 on the buildings and units where waifu2x keeps 18-39, error 6-15) like Real-ESRGAN's anime models, and was rejected;
  - Real-ESRGAN's model and scale: tested on unit, building, tree, railing and terrain textures (Summer Bay, Ice-Lands): realesrgan-x4plus gives natural detail for these painted textures; realesrgan-x4plus-anime flattens terrain into smooth paint and line art, realesr-animevideov3 turns grain into wobbly blobs (and its x2 model returns noise for RGBA input), and realesrgan-x4plus with `-s 2` returns only a corner of the picture. 2× is the default for every method: the 4× output shrunk to 2× is sharper than any 2× model, and 4× costs five times as much memory for detail seen only at the nearest zoom (`--upscale-scale=4` keeps a separate cache for comparison; `--upscale-model=NAME` picks another network of the method `--upscale` names, e.g. `cunet-n0` for waifu2x);
  - cost (hidden 1080p, RTX 3080, shared machine; `res://scenes/debug/TextureUpscale.tscn --upscale-bench=LEVEL`): Summer Bay texture memory 203 MB off → 286 MB with each method (all store 2×; waifu2x's player colours add less than 0.1 MB), level load with terrain and units 1.33 s → 2.01-2.05 s; Ice-Lands 199 → 269 MB, 1.07 s → 1.64-1.78 s (earlier, Real-ESRGAN alone: 1.2-1.35 s → 2.1-2.8 s; 614 MB and 5.5-6.2 s at 4×). Conversion of the full set on the RTX 3080: waifu2x 77 s for 4,120 frames (159 MB; 144 frames came out black in the first pass and were converted again), Real-ESRGAN 267 s for 4,088 frames (152 MB), RealSR 336 s for 4,088 frames (186 MB). Live switch on Summer Bay (`--upscale-switch`, hidden 1080p): the new textures are prepared in 0.50-0.54 s while the game goes on (to Aus 0.16 s), then put in place in one frame in 42-55 ms (Aus 25 ms); the longest frame during a switch was 53-131 ms (Aus 38 ms), with 51 textures and 49 materials loaded at the start of the level. Ten game minutes into a skirmish (125 textures, 123 materials; headless, so without GPU uploads) preparing took 0.81-0.86 s and putting in place 5-22 ms. QA `perf` (120 down to 4 cells from the base) stayed at the 60 FPS VSync cap with Real-ESRGAN on and off;
  - checks: 29 tests in `tests/Earth2150.Rendering.Tests`: the 9 before (padding, hidden colour, resampling, cut-out alpha, contrast restore, which textures Real-ESRGAN upscales, cache layout) and 20 for the methods (names and the settings migration, a cache and manifest per method, each tool's command line and model files, the pinned downloads and the zip entries taken, the usage check, waifu2x's finishing, the plausibility check, which textures each method upscales); all 660 tests of the solution pass. The three downloads were run end to end through the game's code (size, hash, unpack, `-h`). Smoke (`--smoke-levels`) 109/109 with Aus, waifu2x and RealSR; QA `units,build` on Summer Bay 65/65 with waifu2x and with RealSR. Live switches Aus → Real-ESRGAN → waifu2x → RealSR → Aus on Summer Bay pass every check of `--upscale-switch`; five switches during the recording of `--replay-selftest=600` on Summer Bay changed nothing in the simulation: loading the save matched all 60 checkpoints and the replay all 63;
  - debug: the scene `res://scenes/debug/TextureUpscale.tscn` (`game/src/Debug/TextureUpscaleDebug.cs`) works on the method `--upscale=` names (default Real-ESRGAN): `--upscale-download` (into the tool's path argument), `--upscale-convert[=REGEX]` (into `--texture-cache=DIR`), `--upscale-bench=LEVEL` (load time and texture memory); the options page takes `--menu-upscale=METHOD` (presses that method's button when it opens); `--upscale-switch=METHOD,…` (`Debug/TextureSwitchProbe.cs`) switches live in a running game every few seconds and checks each step: the message appeared and went away, every loaded texture was replaced, every textured mesh material shows a new one, the terrain's tile size; it prints `UPSCALE SWITCH … ok|FAIL` with the timings and quits unless `--upscale-switch-stay`.
- Landscape beyond the map edge (`World/Outskirts.cs`, `World/OutskirtField.cs`; option "Umgebung jenseits des Kartenrands" in Optionen › Welt & Wetter, default on, applies on the next level load; `--outskirts=on|off`). Off brings back the black void:
  - presentation only: not in the simulation, the navigation grid, ground picking (`TerrainRenderer.RayIntersect`), selection, orders, placement or the minimap. The camera limits and zoom range are unchanged. It is a child of the `TerrainRenderer`, so the underground view hides it with the surface. The menu fly-over uses it too, so its horizon is land instead of haze over the void. If generation fails, the level loads with the void (logged);
  - shape (deterministic per level id, FNV-1a seed): the edge profile continues outward and is blurred more the further out (0.6 × the distance, from prefix sums along the edge loop), so it is not extruded into stripes. The ground keeps the edge's trend for about 10 cells, then blends within 48 cells into fractal hills plus ridged ranges. Their strength follows the edge's mountainousness (mean slope of the 12 cells inside) and the level's height spread. From 700 to 3,000 cells out, a ring of mountains 80-200 high rises, so even the lowest camera sees land against the sky on the horizon;
  - water: beyond every wet edge vertex the water continues at that vertex's own level (seas and lakes alike; the levels are blurred outward like the heights). A river or pond touching fewer than 3 % of the edge vertices (at least 8) makes no sea: on Ural (`!211`, 8 of 636) it flooded every low valley around the map with flat water slabs. The last one to three vertex rows often have no water level, or form a dry bank (Summer Bay's south-west shore), so the rows inside decide (drawn as continuing the slope inside them, see the seam). Beyond a wet edge the ground stays under water: the sea bed continues the map's own bed depth at the edge (the deeper of the bed as drawn at the edge and of the wet rows just inside the border rows, which many levels raise into a shallow rim; blurred along the edge like the heights) out to a shelf edge that wanders 15-55 cells out (two noise scales), then falls away gradually over about 60 cells to the open sea's depth, with low shoals on the way (`OutskirtField.SeaDepth`; a bank at the edge drops under the water within about two cells). A fixed depth of 1.2-2.7 next to the edge drew the playable square at far zoom as a lighter rectangle over a shallow sea (Ice-Lands, 0.6-1.3 deep at its edges) and a darker one over a deep sea (Summer Bay's south, about 3.5-4); now the sea's tone runs on across the edge with either water style. Then a noisy coast with a beach follows; the coast leaves the edge where the wet stretch ends and wanders within about 12 cells, so a pond at the edge goes on as a rounded bay. The surface is one flat level over the sea and over the bays and lakes further out; next to dry edges, where the land is not lifted above it yet, it stays under the ground along the noisy coast instead of dipping along lines across the edge (those left straight water edges and dry sea bed beside the water). The surface is the outskirts rings again, coarser (2 cells next to the map), in a copy of the level's water (or lava) material. It starts exactly at the map edge: the map's water reaches the edge at the sea's level where the sea goes on (`TerrainRenderer.SetSeam`; its last rows used to fade out), so the two meet without a seam. Until 2026-10-16 the sea overlapped the map's border cell, which drew the water twice there, as a dark band along every wet edge with either water style;
  - ground types: two generated type maps (4 cells per texel up to 1,024 cells out, 32 beyond), cleaned by a two-pass majority filter and stored as soft 3×3 shares. The shader samples them with a cubic B-spline (four bilinear taps per layer) at a mip level from the pixel's footprint (distance and viewing angle, smooth over the mesh; per-triangle derivatives made it jump between the coarse rings' triangles), warps the lookup gently in a turned frame (slope well below 1; the old, stronger warp folded the plane into straight creases) and cuts the weights into ragged borders with noise. Value noise in the outskirts uses an integer lattice hash: the sine hash lost precision thousands of cells out and broke into straight-edged facets, the stair-stepped patch edges seen on Ural at far zoom. Near the edge the types continue those two vertex rows inside the edge (many levels have a border row of their own) by their share along the edge, picked by patchy noise. Elsewhere they pick the type whose ground on this level is most like the spot: a per-type Gaussian over height and slope learned from the level's own vertices, so the rock, shore sand or snow sits where the level puts them, plus noise;
  - look: drawn with the map's own `terrain.gdshader` in its outskirts mode (`outskirts` uniform), so the remaster, weather (wetness, snow, local weather map), cloud shadows (weather pass) and day/night apply alike. For about a cell the map's tiles continue mirrored at the border (just enough to hide the seam; longer mirroring doubled roads and border rows into a frame). Then each cell shows one of its type's undecorated plain tiles (the 8 per type in `TERENn.TEX`, decoration flag from `TERENn.dat`) in a random orientation, with relief, side-projected on slopes, cross-fading into its neighbours near the cell border like the map's tiles. The snow line is frayed by noise on the coarse outer rings, and far out the tiles lean on the type's average colour. Border cue: the ground desaturates (20 %) and darkens (10 %) over the first 24 cells, a little more far out (with the map barrier 30 % and 14 % over 16 cells, see below). Fog of war: see the two styles above (the mist thins away beyond the edge, Modern eases into a mild dim); with fog off they are shown fully;
  - the seam (only with the outskirts; without them the map is drawn exactly as before): the playable square's outline showed as a thin line along the edges at far zoom. It came from the levels' own border, which the original never showed: many end in a bevel (the last two or three rows fall away by a few units; facing away from the sun it is a dark line), in a narrow dry bank between the sea inside and the sea beyond (Summer Bay's south-west shore: a straight strip of sand), and in a row or two of their own tiles (another type or a ridge: transition tiles under the water along Summer Bay's south shore, a dashed frame around Ural). With the outskirts the map now draws its last 3 rows continuing the slope of the rows inside them (`OutskirtField.VisualHeight`, mean of four rows, at most 1.5 per row) and shows the tiles of its last 4 rows mirrored from inside (`seam_rows`, also in the mirrored strip beyond). The level's objects in those rows move with the drawn ground, and `SampleHeight` (units, camera, picking) follows it. The drawn rows stay on the simulation's side of the waterline (`OutskirtField.Shoreline`): ground that is dry in the simulation is drawn no lower than just above the water beside it (and never above its real height), wet ground no higher than just below its own level. Summer Bay's south-west bank is therefore a low, straight sandbar that units visibly drive on, not a strip of sea they would seem to wade through; it is the level's real border geometry, which the original showed with the void behind it. The shading of a band 3 cells either side of each edge runs smoothly from the slope 3 rows inside to the outskirts' slope 3 cells out (`OutskirtField.SlopeAt`, shared by the map's edge rows and the outskirts' vertices through `TerrainRenderer.SetSeam`). Tile gradients follow the mirroring: taken of the folded position, they collapsed where a pixel quad straddled the fold and drew it as a thin glittering line. Presentation only: the simulation and the navigation grid keep the level's heights;
  - map barrier (option "Kartengrenze anzeigen" in Optionen › Welt & Wetter, default on, applies live, `[world] map_boundary`; `--map-boundary=on|off`; `World/MapBoundary.cs`, `shaders/map_boundary.gdshaderinc`). Only with the outskirts: with the void nothing changes. Since the seam fix removed the playable square's outline, a faint, cool white-cyan holographic survey line marks the edge, drawn by the surfaces' own shaders (terrain, both water styles, lava): a core about a tenth of a cell wide with a soft glow, small ticks every 4 cells close up and a slow shimmer along it. It is strongest close to the camera and fades with the distance to a barely visible thread at whole-map zoom (never thinner than about a pixel, dimmed instead, so it does not alias). Where the local player's units (not buildings) are within 8 cells of the edge it brightens and its glow widens over a few cells along the edge, easing in within about 0.4 s and out within about 1.2 s (one texel per edge vertex, uploaded only when it changes). On bright ground by day (snow, sand) it mostly tints the surface cyan, since added light alone washed out there; by night it glows, much more softly. Under water the ground's line fades out and the water's surface draws it (the texel carries each edge vertex's water level), so it is not drawn twice through shallow water. Beyond the edge the land and now also the sea (water and lava) are desaturated by 30 % and darkened by 14 % over 16 cells, a soft gradient by distance, rounded around the corners. The fog of war passes (render priority 98) and the weather pass (99) draw over it like over the ground: an unexplored edge stays under the mist, and the line reveals nothing. Off in the menu background. Checked in hidden captures (before/after, close, medium and whole-map zoom, 13:00 and 23:00) on Ural (`!211`, snow), Summer Bay (sea and its south-west sandbar), Deadly Heat (`_Skirmish21`, lava) and Ice-Lands (`_Skirmish16`, ice and sea), with both water styles, both fog styles and clouds;
  - scenery: the level's own nature objects (`PA_TREE…`, `PA_STONE…`, at most 3 cells wide) are scattered up to 180 cells out, at about the level's density, in noisy clusters, on dry, not too steep land. Each kind is one MultiMesh, merged with `MeshBatcher`, so it costs one draw. Levels get 0-400 instances;
  - mesh: 8 square rings around the map with vertex spacing 1, 2, 4 … 128 cells (widths 24 … 2,048, about 4,100 cells in all), split into chunks of at most 64×64 quads for culling. Skirts hide the cracks between rings, and only the three inner rings cast shadows. 43k-78k vertices in 54-66 chunks per level;
  - cost: generation takes 96-343 ms per level (median 147 ms, scenery included; after the 2026-10-16 edge fixes the smoke run averaged 184-224 ms, at most 564 ms, and after the seam and water fixes 269 ms, median 263, at most 745, while video renders shared the machine). That was measured over all 109 levels with `--smoke-levels --smoke-outskirts`, headless, in parallel over the cores, while other jobs shared the CPU. PerfBench on Summer Bay (4 Hard, 4:00, fog off, 1080p, RTX 3080) gives the same frame rates as with the void. Whole map: 194 and 201 FPS with outskirts against 191 and 171 without, with 1.9-2.2 ms GPU instead of 1.4 ms, 787-833 draw calls instead of 754-793, and 196k primitives instead of 108k. Close up: 198 and 137 FPS against 143 and 150, with 2.5 ms GPU instead of 2.3-2.4. The FPS spread is machine noise; the frames are CPU-bound; the sea shelf (2026-10-21) makes a sample of the field on sea levels about 10-30 % dearer (single thread, 290k samples around the map: Summer Bay 236 → 312 ms, Ice-Lands 261 → 344 ms on a busy machine; the bed is only computed where the sea is), and the smoke run with outskirts still passes 109 of 109 (generation mean 466-664 ms, median 436-623, while other runs shared the machine). The map barrier costs a distance and a derivative per terrain and water pixel, the rest only within 4 cells of the edge; its GPU time was not measured separately;
  - open: where a level's water ends in its last rows on ground below its level, the map's water still fades out over one cell before the outskirts' sea (a soft shading change, no line). Straight water edges where a level's lake ends on ground below its level inside the map are the known lake-edge issue (M8), not the outskirts. The horizon was checked in the menu fly-over, because in-game captures cannot tilt the camera. Ice-Lands' edge row is dry in the simulation at a few places, so those vertices are drawn just above the water (`Shoreline`) and show as small foam-lined shoals on the map barrier's line. The barrier's brightening near units was checked with test positions only: no start position on the test maps lies within 8 cells of an edge.

## Two-world campaign

What the original did, read from the campaign, base and mission scripts (`tools/re/eco_disasm.py --pseudo`), the rules
(`Earth2150.Probe transport`) and `language.lan`; tags as in [ECO.md](formats/ECO.md): **[V]** read from every relevant
script or record, **[H]** consistent evidence (texts, rules), **[M]** inferred.

- **Worlds [V].** The campaign script loads the three base worlds (`LoadBase(world, mission, owner)`: 1 = `!baseUCS`,
  2 = `!baseED`, 3 = `!baseLC`) and every mission into world 0 (`LoadMission(0, n)`). `SetAvailableWorlds` is a bit
  mask of the worlds the player may visit: UCS 3, ED 5, LC 9 (the mission world plus the own base); codes 2/3 of
  `EnableNextMission` would open an enemy base, but no script sends them (see enemy bases below). Mission scripts ask `GetWorldNum()` and
  `unit.IsInWorld(n)` (the 11 LC hero missions 312-354). The home base script keeps running in its world for the whole
  campaign: phase goals, the 125-minute reports, the deadline after 20 reports, and every 600 ticks the evacuation check
  (`GetMoneySentToOrbit`, `GetMoneyFromFinishedMissions`, `GetNumberOfBuildings(28)` = space port; LC: the hero alive).
- **Switching [H].** "Mit der Q-Taste oder dem Pfeilsymbol auf dem Spielinterface wechseln Sie die Ansicht zwischen
  Hauptbasis und Einsatzgebiet" (briefings); the key is `translateShortcutNextWorld` and the interface button
  `translateInterfaceBarNextLand`, both "Basis / Einsatzgebiet". `translateStartFirstMission`: the campaign starts in the
  main base, the globe chooses the mission, and after a successful mission the player is ordered back to the base.
- **The flow between missions [V for the code read, H for the texts].** Read from the campaign scripts and the executable
  (`Earth2150.exe` 2.9, reference only; the worlds are an array of four at `0x767AAC`, world 0 the mission area):
  - the base runs from the campaign's start; the campaign script opens the choice after 240 ticks (LC 700,
    `EnableChooseMissionButton(1)`), and the base script's opening briefings say "Bitte auf den rotierenden Globus
    klicken, um das erste Einsatzgebiet zu wählen. Sobald eine Mission erfolgreich abgeschlossen wurde, erscheint der
    Globus wieder" (`translateStartFirstMission`). The globe's button is "Einsatzgebiet wählen" (`translateChooseMission`)
    and, at the end of a mission, "Mission beenden" (`translateEndMission`; the same dialog, `0x66BBFA`);
  - starting a mission: the campaign's `StartMission(n)` closes the choice (`EnableChooseMissionButton(0)`: no second
    mission while one runs) and `LoadMission(0, n)` loads the mission area into world 0 next to the base;
  - ending it: the player's "Mission beenden" asks first (`0x4900C0`): "Mission beenden?" (`translateEndMissionQuestion`),
    or, when the player's transport bases hold resources, whether the area is secured (no unit of a hostile player left,
    `0x4CFFE0`): "… Ressourcen im Wert von %d werden zur Hauptbasis geschickt" / "… nicht zur Hauptbasis geschickt"
    (`translateEndMissionQuestionGoodResources` / `…ResourcesNotSecure`); confirmed, it saves "Missions-Ende"
    (`translateEndMissionNamePrefix`, save number 40000 + mission, `0x465980`) and ends the mission with that transfer
    (`0x572310`, per player `0x473630`). A mission script's `EndMission(result)` (a defeat) ends it without the transfer
    (`0x5722F0`);
  - at the end (`0x5714AE`): the mission world is unloaded at once (`0x4691D0` on world 0; nothing waits for transporters),
    the campaign script gets `EndMission(mission, result)`, and the next frame saves a restart point (save number 999999,
    `0x465870`); the player is back in the base, the only world left. The same restart point is saved right after a
    mission is loaded. With only one world left (a skirmish) the game ends instead;
  - restarting (`0x487870`, the in-game menu's "Neustart") asks by the worlds loaded: with a mission area "Mission
    wiederholen?" (`translateRestartMissionMessage`), in the base alone "Neustart in der Hauptbasis?"
    (`translateRestartBaseMessage`), in a single-world game "Spiel wiederholen?"; yes loads the restart point
    (`0x465910`). So a lost mission was simply lost (failed, its world gone, the player back in the base; the campaign
    script decides what follows), unless an earlier save was loaded.
- **Landing zones and transporters [V].** Every faction has a landing zone (`EDBLZ`, `UCSBLZ`, `LCBLZ`, building type
  29 `TransportCenter`, 500 CR) whose rules name the transporter, a `UnitTransporter` (`EDUTA1` "Ukraine", `UCSUTA1`,
  `LCUTA1`: 10 units, speed 10, 1500 hit points). The base levels place a landing zone; "Der über der Landezone schwebende
  Transporter kann sowohl Kampf- als auch Zivileinheiten in die Missionsgebiete befördern … auch für den Rücktransport von
  Einheiten und Ressourcen … immer VOR Beendigung einer Mission". Read from the executable (`Earth2150.exe` 2.9: the
  code that fills the command buttons, the info lines, the command handlers and the state machine; reference only):
  - every campaign player has **one** transporter for all worlds (one pointer in the player object the worlds share),
    not one per landing zone. It is made when a landing zone of the player's is finished and the player has none, and
    again at once when it is destroyed: over the active landing zone of the first world that has one (the mission area
    before the bases), apparently free;
  - each world has one **active** landing zone (the first; with more than one, every zone shows "Aktiv" / "Inaktiv",
    `translateCommandTransportCenterActive/Inactive`); the transporter lands there. Only the active zone of a world the
    transporter is not in offers "Transporter rufen" (`translateCommandCallTransporter`), which orders it there (not
    while it flies between the worlds, nor when it is already coming); the zone shows "Restzeit: m - ss" while it comes;
  - its states: between the worlds (a counter of the flight time; due at a world without a landing zone it waits in the
    air), coming down over the zone (it appears above it), rising to leave, docked ("Status: warte"), unloading ("Status:
    entladen") and a pause of 100 ticks after unloading. Its own buttons: "Zur Mission" / "Zur Basis" (and "Zur
    ED/UCS/LC Basis" for an open enemy base) while that world has an active landing zone, "Entladen" while docked with
    units on board, "5000 ein" while less than 5000 CR are on board (it fills up to 5000, as much as the player has),
    "5000 aus" (pays everything on board out). Info lines: "Einheiten: n/10", "CR an Bord: n". It does not unload by
    itself when it lands; "Zur …" given while it unloads is kept until the last unit is out;
  - units board with the units' hidden script command `Enter` (a right click on the transporter: `GetEntranceX/Y/Z`,
    `CallMoveInsideObject`) while it is docked or resting and has room. The editor manual's tips: "Es können auch
    Flugeinheiten zwischen Hauptbasis und Einsatzgebiet hin und her transportiert werden. Wählen Sie immer (!) nur eine
    Einheit an, und klicken Sie zur Beladung auf den Transporter". ED 211's briefing: "beladen Sie den
    Transport-Hubschrauber in der Hauptbasis mit Einheiten … Sobald der Hubschrauber beladen ist, wählen Sie ihn an und
    erteilen den Befehl "Zur Mission"";
  - "Landen" (`translateCommandLand`, "Sofort hier landen!") is the helicopters' and supply transporters' script command,
    not the transporter's (no `transporter` class script ships). No script reads the transporter: they only see units
    leave and appear (`IsInWorld`), and ED 211's optional goals "Landezone bauen" and "Zwei Erz-Transporter zum
    Einsatzgebiet fliegen" count `GetNumberOfBuildings(29)` and two ore carriers in the mission;
  - not found in the code read: what becomes of units on board when the transporter is shot down, or when a mission
    ends with it in the mission area [M: lost with it].

  `RegisterMission`'s `dist1..3` are the flight distances from the three bases. Missions that start with a landing zone
  only (ED 271/272, LC 312, 314, 331, 342, 344, 353, 354) expect the player to fly units in.
- **Resources [H].** "In fast allen Einsatzgebieten kann eine Transportbasis errichtet werden. Die Transportbasis sorgt
  für die automatische Versendung der Ressourcen zum Raumhafen … in der Hauptbasis". Rules: `EDBTC` "Transportbasis"
  and `UCSBTB` "Erztransportbasis" (`ResourceTransportBase`, input container/sluice, output transport sluice, 2000 CR per
  transport, transporters `EDUTO1`/`UCSUTO1`), LC's mining refinery `LCBSR` (output transport sluice, 2000, `LCUTO1`)
  with the LC main base `LCBBF` as its local receiver. The space port (`EDBSS` "Raumhafen", `UCSBSS` "Kosmodrom",
  `LCBSS`, building type 28) launches 10,000 CR per shuttle (`EDUSS`, `UCSUSS`, `LCUSS`, `TotalOrbitalMoney` 1,000,000,
  LC 500,000, an evacuation news clip every 20 launches, LC 10), shows "CR aus Mission: %d", and "5000 ein/aus" moves
  base credits into or out of its store. Money is per world: every mission sets its own credits, and transporters carry
  credits ("5000 Credits speichern / auszahlen") [M].
- **Shared players [V].** The campaign's players exist in every world: research and permissions persist (the base
  script disables 34-42 topics that missions enable later), and the LC hero is the base's script unit 0 in every world.
- **Enemy bases [V].** The campaign scripts' `EnableNextMission` handler opens the other factions' bases with codes 2
  and 3 (`SetAvailableWorlds(… | bit)`; ED: 2 the UCS base, 3 the LC base), and language.lan has the transporter's "Zur
  ED/UCS/LC Basis" for flights there. But none of the 100 campaign, mission, base and tutorial scripts sends 2 or 3
  (missions pass 0/1, the base scripts 4/5 and LC 6), and ED 233, whose next-mission list names the UCS base world
  (mission 30), is the only ED mission with such a list that never calls `EnableNextMission`, so the UCS base stayed
  locked after it. The enemy base scripts only give the base's owner 10,000 CR, switch off AI features and forbid
  research. The shipped campaigns therefore never offered an enemy base as a destination, and the port does not either
  (details in [ECO.md](formats/ECO.md#the-campaign-script-v)).

**In the port** (decisions marked [port]; code in `src/Earth2150.Simulation/SimWorld.Transport.cs`,
`SimWorld.Snapshot.cs`, `src/Earth2150.Mission/Campaigns/CampaignWorldLink.cs`, `game/src/Campaign/CampaignWorlds.cs` and
`WorldSwitchBar.cs`):

- **Two `SimWorld`s in lockstep.** A campaign mission started from the base's globe (or from a campaign's saved state, or
  loaded from its save; not skirmish, not network games, not direct `--level` starts, not a base world opened as a
  mission; `CampaignWorlds.WillRun`) loads the faction's home base level (`!baseUCS`, `!baseED`, `!baseLC`) as a second
  world with its base script, continued from where the base was when the mission started. The mission world's `SimulationView` stays the clock: each of its ticks runs PreTick (replay
  feed, checkpoint), the mission step and its hooks (mission script, computer players), then `Stepped`, where the base
  world steps once with its own hooks (base script) and `CampaignWorldLink.Tick` runs (boarding, flights, shipments,
  research sync). Both worlds always step together, also while a save is fast-forwarded: the mission world's tick is
  the link's (`CampaignWorldLink.Ticks`), the base world's goes on counting from where the base was left
  (`BaseTickAtStart` + `Ticks`, see the carried base below). The world not shown
  steps without presentation (only the simulation side of its hooks, `SimulationView.IsSimulationSide`). A base started
  for the first time runs its script's set-up tick before the mission's first tick (the campaign starts in the base).
- **Commands address a world** through the world they are issued to: each world's command gate records into the one
  command log, the base world's entries tagged `"w":1` (`LogEntry.World`, `CommandRecorder.AttachLinked`); a replay
  feeds them into that world on the same tick (`ReplayCursor.LinkedWorld`).
- **Hashes.** The mission world's `StateHash` mixes in `SimWorld.LinkedHash` = the base world's hash plus the link's
  state (flights, travellers, the base script's clock): every checkpoint, the start hash, a save's end hash and the
  replay self-test cover both worlds. Worlds without a link hash exactly as before.
- **Saves and replays** need nothing else: the launch's campaign state from before the mission holds the base world's
  snapshot, so loading rebuilds both worlds the same way and replays both logs. A save of the base on its own holds the
  campaign state the base was entered with (`SaveCampaign.Base`, `"base": true`).
- **Carrying the base between launches** [port]: when a mission starts from the base, when the player leaves the
  debriefing of a mission whose result is in the campaign (or closes the game there), and when the player leaves the
  base for the menu or closes the window there, the base is captured (`SimWorld.CaptureSnapshot`: entities with health,
  shields, ammunition, construction, production queues and standing orders; money and research with its queue; ore;
  explored cells; laser fence links; script units and unit limits; everything the player changed in the ground
  (`WorldSnapshot` version 2): the terrain vertices levelled or dug into trenches with the heights' change hash, the
  ground cost of every cell a terraform order re-derived, the trench cells, the tunnel cells dug by builders and new
  entrances with the tunnels' hash, the connected entrances (both ends), the wall, bridge and laser fence orders (a
  bridge's pieces share one deck) and the finished bridges' decks with the ground under them; and since 2026-10-21
  everything in progress (version 3, so the base simply goes on): the world's tick (it goes on counting) and random
  state, entity ids, each entity's activity (`EntityActivity`: its order with targets, the path and its progress along
  it, an attack-move's goal, a lift ride, the harvesting, repair and supply cycles, the builder's site, heat,
  disabling, weapon timers and the ticks of its last work, repair and supply), the builders' works queues with the
  works orders' ids, flatten, trench and dig orders in progress (so their cells stay taken), shots in flight, units on
  their way to a landing zone, the transport bases' stores, the space ports' launch timers, credits on board, the
  original model's transporter with its phase and what is on board, what every player sees now (the visible masks of
  the last vision rebuild), script reveals, ore cells found unreachable, the defeat bookkeeping and commands issued
  but not applied yet; plus the base script's memory, clock, timers, goals and permissions, `MissionRuntime.SaveState`,
  and the time of day, `CampaignBaseWorldState.Hour`) into `CampaignState.BaseWorld`; the next launch (the base on its
  own, or the mission next to it) loads the level and applies it (`ApplySnapshot`, `RestoreState`) instead of the
  level's start, exactly: captured again before it steps, the restored base is the same snapshot (checked with the
  original `!baseED`), and it steps on with the same state hash, tick by tick, as the base that was never carried
  (`CarriedWorldTests`: builders building, a wall line, levelling, a tunnel, a factory producing, research, harvesters
  of both kinds, units moving, a fight with shots in flight, repair, supply and the transporter unloading, 2,400 ticks;
  `CampaignFlowTests`: the original `!baseED` with its script left and entered again in both transport models, 1,200
  ticks). Saves of every launch start from such a snapshot, so loading and replays rebuild it the same way. The game
  writes the restored heights and tunnels into the level's terrain grid and tunnel map before the base's terrain, minimap
  and tunnels are drawn (`CampaignWorlds.CarryGround`, also for the base on its own: `CampaignWorlds.PrepareHome` runs
  before Main draws the level). Units in a transporter at the end of a mission land at the base, and credits in the air
  or on board a transporter go back on board the base's; units left in the mission are lost ("immer VOR Beendigung einer
  Mission"; the LC hero too, whose loss the LC base script answers with `CSKilled` and the end of the campaign, as in the
  original). Not carried: building and research permissions and script data (the campaign's carry-over and the base
  script's own state decide them, as before), the computer players' directives (the base has none). Version 1 snapshots
  (from before the ground was carried) and version 2 (from before the orders were carried: its units stop where they
  stood) still load as before, so older saves replay unchanged.
- **The campaign between missions** (as in the original; `game/src/Campaign/CampaignWorlds.Home.cs`,
  `CampaignSession.EnterBase` / `StartMissionFromBase`): the campaign page's "Kampagne starten" (a new campaign, its video
  first) or "Fortsetzen" loads the faction's home base as the game's world (`CampaignLaunchContext.IsBasePhase`): its
  base script runs (a new campaign's set-up: goals, 5,000 CR, the opening briefings with "click the rotating globe"),
  and so do its space port, the transporter's credits and the link's state (`CampaignWorldLink` without a mission world,
  `HasMission` false; its state hash is mixed into the base's own). No computer players; nothing can fly anywhere yet
  ("✈ Zur Mission" and the flight order are disabled with a hint), but "5000 ein/aus" works. Under the HUD's Earth the
  bar shows "Einsatzgebiet" disabled ("Zurzeit läuft kein Einsatz …") and "◉ Einsatzgebiet wählen", which opens the globe
  (the switch key gives the same hint). The globe's "Mission starten" captures the base, saves the campaign as the state
  before the mission (campaign time grows by the base's ticks, its research is carried) and loads the mission next to
  the base, which goes on there from exactly that state (the campaign script's chapter video first). During a mission
  the globe's choice is closed, as in the original. When the mission ends, the debriefing's "Zur Hauptbasis" loads the
  base on its own again; the mission area is left behind. The base ran on behind the debriefing (the 2.5 s before it
  appears, and the debriefing itself while the game runs), so the campaign takes it as it is when the debriefing is left
  ("Zur Hauptbasis", "Zur Kampagne", "Hauptmenü", or "Niederlage akzeptieren"; `CampaignSession.KeepBaseAfterMission`,
  `CampaignRuntime.RefreshBase`: the campaign time grows by those ticks too), and the base goes on from there. A won
  mission is first
  saved as "Missions-Ende …" (one save per mission, as the original's `translateEndMissionNamePrefix`; only where saves
  are written). "Mission beenden" asks the original's question first; a won mission's secured area sends the credits its
  transport bases collected to the space port [port: the transport bases' collected credits stand for the original's
  resources]. A defeat offers "Mission wiederholen" (from the mission's start, the base as it was then: the original's
  restart point) or "Niederlage akzeptieren" (failed, back to the base). The pause menu's "Neustart" asks the original's
  question for the worlds loaded ("Mission wiederholen?" / "Neustart in der Hauptbasis?"); leaving the base for the menu
  keeps it as it is for "Fortsetzen", and so does closing the window there (`NOTIFICATION_WM_CLOSE_REQUEST`: the base is
  captured and the campaign saved before Godot quits, a fraction of a second; only where campaign saves are written,
  never under `--no-save` without `--campaign-dir`); closing it on a debriefing keeps the base as leaving the debriefing
  does. During a mission the campaign keeps its state from before the mission, as with the pause menu. A campaign the
  base script decides between missions (evacuation paid, deadline, the LC hero) ends at once with its end screen and
  outro. Debug: `--base-autostart=[LEVEL@]SECONDS` starts a mission from the base, `--base-end=CODE@SECONDS` hands the
  campaign a base code, `--base-close=SECONDS` closes the window (the quit path).
- **The shared player**: research completed in either world is granted in the other; research permissions a mission
  script decides reach the base too (the base script disables 34-42 topics that missions enable); building permissions
  and money stay per world [port]. Units the base script keeps as script units (the LC hero) are known to the mission
  script as handles of the base world (`MissionHandles.Foreign`), and `CampaignWorldLink.Locate` follows units across
  worlds: `IsLive` is true for a unit alive in the other world or in the air, `IsInWorld(n)` tells where it is, and a
  hero who came over is the same unit for both scripts (his death in a mission ends the campaign through the base
  script's code 6).
- **Natives:** `GetWorldNum` answers 0 in the mission and 1-3 in the base, `GetMoneySentToBase` the credits the
  mission's transport bases shipped, `GetMoneySentToOrbit` the credits launched so far (campaign plus this mission),
  `GetMoneyFromFinishedMissions` the space port's store. The base script's `EnableNextMission(0, code)` during the
  mission goes to the campaign script when the mission ends (4 won, 5 lost, 6 the hero died) and picks the outro;
  between missions it ends the campaign at once (`CampaignRuntime.EndFromBase`).
- **The original's transporter** (the default, `TransportMode.Original`; `src/Earth2150.Simulation/SimWorld.Transporter.cs`
  and `TransporterRoutes.cs`): the player has one transporter, a unit of the world it is in (the landing zone's
  `EDUTA1`/`UCSUTA1`/`LCUTA1` with the rules' 1500 hit points and capacity: selectable, shown, attackable; it takes no
  movement or combat orders, and the scripts do not count it among the player's units [port]). It hovers over the active
  landing zone's pad (the meshes' `LN` slot, one cell ahead of the building, turned with it; the active zone is the one
  set "Aktiv" while it stands, else the first finished one in id order [port for the fallback]; over a zone that is
  destroyed it stays where it is [port]) and goes through the
  original's phases: arriving (5 s, in from the nearest map edge and down [port: the original appears over the zone]),
  docked, unloading (a unit every 0.5 s onto free cells around it [M]), resting (100 ticks), leaving (3 s [port]) and
  between the worlds for the mission's flight time (as the per-flight model [M]); due at a world without an active
  landing zone it waits in the air until there is one. Commands: `TravelCommand` boards (the bar's "✈ n Einheiten
  einsteigen" or a right click on the transporter): the units drive under it and get in while it is docked or resting
  and has room, and wait at the active landing zone while it is away; `TransporterMoveCommand` "Zur Mission / Zur
  Basis" (refused without an active landing zone there; while unloading it goes once the last unit is out; leaving, to
  its own world, it turns back), `TransporterUnloadCommand` "Entladen", `TransporterMoneyCommand` "5000 ein" (fills up
  to 5000 CR on board, as much as the player has) / "5000 aus" (pays all out), `CallTransporterCommand` "Transporter
  rufen" (on the active landing zone; the routes order the transporter there from the other world) and
  `ActivateLandingZoneCommand` "Aktiv". Shot down, it is lost with what is on board and a new one comes down over the
  first active landing zone, the mission area's first [V for the new one, M for the loss]. Each world's state hash
  covers its transporter (phase, units and credits on board, the landing zone set "Aktiv"), the link's hash the flight
  between the worlds and the mode. At the base when the base is left, the transporter goes on with the base: its unit,
  phase and what is on board are in the snapshot (version 3, with the zones set "Aktiv"), so one coming down, waiting,
  unloading or resting goes on doing so in the next game (base → mission, mission → base, base → base); one rising to
  fly to a mission area that is over comes back down, and nothing waits to fly there after unloading. Elsewhere,
  `CampaignBaseWorldState.Transporter` carries it with its hit points, units and credits on board: flying to the base it
  flies on and lands when it is due (`ArrivesIn`), flying to the mission area it turns back (as long as it had flown),
  and from the mission area it waits open over the base's active landing zone at once [port] (a new campaign: a new one
  there). Scripts see units on board as
  between the worlds (`IsInWorld` 0 everywhere) until they are set down; the LC hero goes in and out like any unit. A
  transporter carried by one mode is converted when the next game uses the other (its units come down at the base, its
  credits stay on board).
- **The option** "Transport zwischen den Welten" (Optionen › Welt & Wetter; `GameSettings.TransportMode`, `[world]
  transport_mode = original|auto`, test argument `--transport=original|auto`): "Original (ein Transporter an der
  Landezone)", the default, or "Automatisch (Transporter je Flug)", the per-flight model below. It applies to the next
  campaign game started (a mission or the base between missions); the mode goes into the campaign state that the game's
  saves and replays carry (`CampaignState.TransportMode`), so a save or replay plays the mode it was made with (states
  from before the option: per flight). Both modes can follow each other in one campaign.
- **Transporters per flight** ("Automatisch", `TransportMode.Auto`; rules: landing zone `TransportCenter`, unit
  transporter 10 units, speed 10): "✈ n Einheiten zum
  Einsatzgebiet / zur Hauptbasis" (`TravelCommand`) sends the selected units to the player's landing zone; within 2
  cells of it they board. A transporter waits 5 s for more (up to 30 s while more are on the way, at most 10 units),
  then flies for the mission's `RegisterMission` distance in seconds (60 s for ED 211, 360 s for the last missions [M]:
  distance / speed × 10) and lands them on free cells around the landing zone there. Without a landing zone here or
  there the order is refused; another order on the way calls the trip off. ED 211's optional goals ("Landezone bauen",
  "Zwei Erz-Transporter zum Einsatzgebiet fliegen") and the landing-zone-only missions (ED 271/272, LC 312, 314, 331,
  342, 344, 353, 354) are played this way; the home-base stand-ins are off in campaign play. Once a transporter has
  taken off it takes no more units on (before, units heading for the zone could hold back one already in the air).
- **Credits on the transporter** ("5000 ein" / "5000 aus", `translateCommandGetMoneyToTransporter` "5000 Credits
  speichern" and `…PutMoneyFromTransporter` "5000 Credits auszahlen"; `TransporterCreditsCommand`): with a landing zone
  selected, "5000 ein" puts 5000 of the player's credits on board its transporter ("CR an Bord", per player and world)
  and "5000 aus" pays 5000 on board out to the player (refused with less on board, and in a world without another one).
  When a transporter takes off from that world, everything on board flies along and lands in the destination's
  transporter, where "5000 aus" pays it out. "✈ Zur Basis" / "✈ Zur Mission" on the landing zone
  (`LaunchTransporterCommand`, the original's `MoveToBase` / `MoveToMission`) starts the transporter loading there at
  once, or one with nothing but credits on board. All of it is commands, so saves, replays and the main hash cover it
  (the link's hash mixes the credits on board and whether a flight has taken off; a world's transport hash its credits
  on board). The rules give no limit for the credits on board, and the scripts never read them [port: no limit].
- **Transporters on screen** (presentation only, `game/src/Campaign/TransporterPresenter.cs`; the simulation's timing
  is unchanged): the landing zone's rules name its transporter (`EDUTA1`, `UCSUTA1`, `LCUTA1`, built with
  `UnitComposer` from the original meshes, rotors and all). As soon as units head for a landing zone (or a flight loads
  there) one flies in from the nearest map edge, comes down over the zone to the rules' `DockingHeight` (518 = 2 cells)
  and opens with the rules' loading frames of MSH class D (ED and UCS 0-22, closing 23-50; LC 0-23 / 24-45); when the
  flight takes off it closes, rises and flies out of the map over the nearest edge. In the destination world one flies in
  from the edge so that it touches down when the units land, opens with the unloading frames (50-23, closing 22-0), and
  flies off again. Each of the player's landing zones shows the original's "Restzeit: m - ss"
  (`translateBuildingLandingTimeLong` and `…MinSec` "%d - %02d") while a transporter flies to it, and "Status: warte ·
  Einheiten: n/10" while one loads there; the bar shows the same with the zone selected. A world shown again after a
  while shows the right moment (every pose is a function of the tick and a few anchor ticks per transporter). In the
  original model the presenter poses the transporter unit's own view (after the simulation view presented it; the
  selection ring and health bar go with it): in from the map edge and down to the docking height while it arrives, the
  doors opening as it docks, open while docked, unloading and resting, closing and rising while it leaves; once it left
  the world, a model of it flies on out of the map. "Restzeit: m - ss" stands over the active landing zone of the world
  it comes to (between the worlds, or leaving the other world for this one), "Status: entladen · Einheiten: n/10" while
  it unloads or carries units there. The bar: with the transporter selected its status ("Status: warte · Einheiten:
  n/10", "CR an Bord: n") and the original's buttons "5000 ein", "5000 aus", "Entladen", "✈ Zur Mission / Zur Basis"
  (texts from language.lan); with a landing zone selected where the transporter is ("Transporter: hier / Hauptbasis /
  unterwegs", "Restzeit", what is on board) and "Transporter rufen", plus "Aktiv" / "Inaktiv" with more than one landing
  zone; with units selected "✈ n Einheiten einsteigen"; the transporter between the worlds is listed with its cargo and
  time. HUD lines tell of boarding, take-off, landing, unloading done, a new transporter and a lost one.
- **Resources and the evacuation**: in a campaign mission the transport bases (`EDBTC`, `UCSBTB`) and LC's mining
  refinery (`LCBSR`, the buildings whose output goes to a transport sluice) no longer credit the player: their output
  collects until a resource transporter's load (2000 CR) is full, which flies to the base in half the unit flight time
  and lands in the space port's store ("CR aus Mission"); "2000 ein" sends mission credits the same way. Refineries
  (`EDBRE`, `UCSBRF`) and LC's recyclers keep crediting the player. The base's space port launches 10,000 CR per shuttle
  (at most one every 15 s [port]) to orbit, which is `GetMoneySentToOrbit`: the base script's goal and phases follow it
  live; "5000 ein / 5000 aus" move credits between the base's money and the store; every 20th launch (LC 10th) plays
  the evacuation news (CS101-105, CS201-205, CS301-305) when converted.
- **Presentation and controls:** the base world has its own scene stack under `BaseWorld` (terrain and outskirts,
  scenery, units, effects, fog of war, minimap, command HUD, selection, mission panel with the evacuation goals, voices,
  tunnels and the surface / underground switch), hidden and not processed while the mission is shown; the mission's is
  hidden in turn (it keeps stepping as the clock). U and the base minimap's "Tunnel" button show the base's tunnels like
  in a mission: the base has its own `LayerView` (a standby one that becomes `LayerView.Active` while the base is shown),
  with its own tunnel renderer, minimap tunnel map and dig orders; the world left goes back to the surface on a switch.
  The switch dips to black (0.14 s out, 0.26 s in), keeps a camera per world (a script's camera request in the hidden
  world becomes its next camera position), re-attaches the day/night and weather to the world shown and replays its
  scripted weather, and shows the world's name top left. Ways to switch: the bar under the HUD's Earth ("Einsatzgebiet ⇄
  Hauptbasis", the world shown highlighted), the world map ("Zur Hauptbasis" / "Zum Einsatzgebiet", also on the base
  and mission markers) and the key "Hauptbasis / Einsatzgebiet wechseln" (Ansicht; default `` ` `` / ^ left of 1, and
  F8; Q is the camera's, its description says how to bind Q). Key names come from `InputBindings.Label` on the player's
  layout; Godot reports a dead key unchanged (the German "^" left of 1 came out as "`"), so dead keys are named from
  Windows' own character map (`Controls/DeadKeys.cs`). The bar also lists transporters in the air ("✈ 6 Einheiten
  → Hauptbasis · 0:45", "✈ 2 Einheiten + 5.000 CR → Einsatzgebiet", "wird beladen", "⬆ 2.000 CR → Raumhafen"), the
  order for the selection, the landing zone's transporter (credits on board, loading, "Restzeit", "5000 ein/aus", "✈
  Zur Basis / Zur Mission"), and the space port's and transport base's stores with their buttons. Attacks on and losses
  of the hidden world's units and buildings bring an advisor line (base or space port under attack), a toast naming the
  switch key ("… (zur Hauptbasis: ^)") and a red alert under the bar whose click switches there and looks at the spot;
  the alert wraps instead of being cut off and its tooltip repeats it with the key. New messages of the hidden world's
  script are announced the same way. Debug: `--base-world=off` keeps one world, `--world-switch=base@S[,mission@S2]`
  switches by itself (hidden captures).
- **Cost** (debug build, hidden runs on the shared machine): the base world takes 0.012-0.039 ms per tick (simulation
  0.007-0.018 ms, base script, hooks and link 0.004-0.025 ms, link alone 0.0003-0.005 ms) next to 0.024-0.064 ms for the
  early mission worlds (`TWO WORLDS PERF` lines every game minute); it is set up in 300-490 ms at mission load. Loading
  a two-world save runs at 8.5-10.6 game minutes per second.
- **Tests:** `TwoWorldTests` (simulation, 6: lockstep determinism with the main hash covering both, one log replaying
  both worlds after a JSON round trip and a blind replay caught, exact snapshot restore, a base where the player
  levelled ground, dug a trench and a tunnel, built an entrance, a bridge, a wall and a laser fence carried through JSON
  and restored exactly (the same ground cell by cell, captured again unchanged, equal hashes, and the truck drives over
  the bridge and down the new tunnel, the trench is not dug again, a bridge piece shot away drops into the river), a
  flight keeping the unit's state and refusals, shipments and launches with "5000 ein/aus"), `TransporterTests`
  (simulation, 7, the original model: units board the transporter, it flies on "Zur Mission" and comes down over the
  other world's landing zone, keeps them until "Entladen" and sets them down around the pad, then rests; "5000 ein"
  fills up to 5000 with what the player has, the credits fly along and "5000 aus" pays all out; the active landing zone
  calls it from the other world, a second zone set "Aktiv" receives it, a call where it is or from an inactive zone is
  refused; without a landing zone at the destination "Zur Mission" is refused and one whose zone was destroyed on the
  way waits in the air until a new one stands; shot down with units on board it is lost and a new one comes to the
  mission area's zone; the modes refuse each other's commands; 3000 ticks with random commands to both worlds,
  transporter commands included, are deterministic, replay from one JSON log (and a blind replay is caught), and the
  credits on board are in the main hash; the snapshot carries the transporter in the middle of unloading with the
  credits on board and the zone set "Aktiv", and it goes on unloading and resting with the same hash as the one left
  behind), `CarriedWorldTests` (simulation, 2: a busy base carried mid-activity through JSON goes on with the same state
  hash tick by tick for 2,400 ticks, see above; a version 2 snapshot still loads with its units idle),
  `CampaignWorldTests`
  (mission, 7, with the original base scripts: the ED base alongside twice with the same hash, carried into the next
  mission after a JSON round trip and restored to the same snapshot; the LC hero flown from `!baseLC` to `!312` and back
  with both scripts following him; credits on the transporter ("5000 ein/aus", a flight with only credits, credits
  flying with a unit, credits in the air at the end coming back to the base) replayed from the JSON log to the same
  state; a recorded two-world mission replayed to the same state; in the original model the LC hero boards the `LCUTA1`
  over `!baseLC`'s landing zone, flies to `!312`, is unloaded and flown back with both scripts following him and no
  "hero killed"; and ED 211 with two units and 5000 CR flown in, the base carried with the transporter, its units and
  credits through JSON into the next game (open over the base's zone; a per-flight game gets the units down at once and
  the credits on board), replayed from the log to the same state; the transporter flying back to the base when the
  mission ends flies on in the next game and comes down when it is due, with its unit on board, and one rising over the
  base to fly to the mission comes back down as far as it had risen), `CampaignFlowTests` (mission, 6: a new ED campaign
  starts in its base alone with the base script's set-up and opening briefings, refuses a flight with no mission area
  but takes credits on board, hashes the same twice, goes on next to `!211` from exactly the captured base, and after
  the won mission goes on alone from the end of the mission; a busy `!baseED` (builders on a power plant, units
  driving, in the original model the transporter unloading) left and entered again through the campaign's JSON goes on
  on the same tick with the same world hash for 1,200 ticks, and taken to the first mission instead its builders and
  transporter go on there, in both transport models; a mission area counts as secured once no hostile entity is left;
  the base's codes 4 and 5 end the campaign at once with `OutroED` / `OutroLost`). `--replay-selftest` in a
  campaign mission sends every third scripted command to the base world, including the landing zone's "5000 ein/aus"
  and "Zur Mission", and passes (ED `!211`: 18 of 52 inputs in the base, 2 transporter credit and 1 launch command; all
  checkpoints matched on load and replay); it passes too in the base on its own (`--menu-autostart`: 300 s, 88 inputs,
  30 checkpoints, loaded at 45 game minutes per second) and in `!211` started from the base's globe
  (`--base-autostart=20`: 34 of 78 inputs in the base). With the original transporter it sends its commands instead (boarding, "Zur Mission / Zur Basis", "Entladen", "5000 ein/aus", "Transporter rufen") and passes in both models (`!211` from the base, 600 s: original 145 inputs, 68 in the base; per flight 141, 66 in the base; 60 + 63 checkpoints matched on load and replay). With the base carried exactly (version 3) it passes in a base carried from a mission, whose world goes on counting from tick 3,321 (`!baseED`, 300 s, 74 inputs, 33 checkpoints), and in `!212` started from that base's globe (600 s, 136 inputs, 56 in the base, 63 checkpoints), all matched on load and replay. The QA `campaign` scenario plays the flow: the campaign starts in
  its base, the globe starts the mission next to it, the switch, the base's underground view, credits on board, a flight
  with the transporter on screen and "Restzeit", an alert with its key, the end question, then back to the base and the
  next mission from the globe (62-64 checks, see QA).

## Balance

Faction balance is measured with two headless tools (both never show a window and run at most three processes at
below-normal priority):

```
"<Godot>" --headless --path game res://scenes/debug/Balance.tscn -- --no-save [--duels] [--weapons] [--ttk] [--tiers=0,1,2,3] [--seeds=8] [--designs=catalog] [--combat-2026-10-16] [--legacy-rules]
pwsh tools/balance/Run-AiSeries.ps1 [-Seeds 3] [-Minutes 20] [-Legacy] [-Battery magazine] [-OutDir DIR]
```

`Balance.tscn` fights equal-cost armies of each faction's typical designs per tech tier (T0 no research, T1 first
energy weapons and small shields, T2 first heavy chassis and medium shields, T3 full upgrades and big shields) on open
ground and prints win rates and cost efficiency (enemy value destroyed / own value lost) per pairing and faction pair,
plus a weapon table (`--weapons`) and time-to-kill lines (`--ttk`: one attacker against a target that does not fire
back, next to the time the original's hit rules give, plus ion disable times and one-on-one duels). `Run-AiSeries.ps1` plays AI-vs-AI skirmishes on Summer Bay: every faction pair 1v1
on two start-position pairs in both orders, plus four-player free-for-alls with rotated factions.
`--legacy-rules`/`-Legacy` reproduce the conversion before the combat-model review.

Status (2026-10-16, see [PAR.md](formats/PAR.md#combat-model-damage-shields-heat-disabling) for the rules):

AI-vs-AI series on Summer Bay (normal AIs, 20 minutes, seeds 1-4, both conversions on the same build; 48 1v1 games
and 16 four-player games each; a game not decided by elimination goes to the player with the most value left):

| | 1v1 wins ED / UCS / LC | ED-UCS | ED-LC | UCS-LC | FFA wins ED / UCS / LC | kills : losses per game ED / UCS / LC |
| --- | --- | --- | --- | --- | --- | --- |
| before (`-Legacy`) | 12 / 30 / 6 | 2-14 | 10-6 | 16-0 | 2 / 11 / 3 | 51:47 / 77:26 / 31:60 |
| after | 14 / 13 / 21 | 6-10 | 8-8 | 3-13 | 4 / 6 / 6 | 59:48 / 55:53 / 58:60 |

Equal-cost duels (fixed typical designs per tier, 8 seeds with sides alternating; wins of the first faction and cost
efficiency):

| Tier | ED vs UCS before → after | ED vs LC before → after | UCS vs LC before → after |
| --- | --- | --- | --- |
| T0 | 0% (0.22) → 0% (0.15) | 50% (0.85) → 44% (0.75) | 100% (4.1) → 100% (5.3) |
| T1 | 11% (0.11) → 11% (0.12) | 31% (0.37) → 17% (0.32) | 67% (3.7) → 86% (1.6) |
| T2 | 11% (0.18) → 18% (0.17) | 57% (1.3) → 67% (1.5) | 78% (7.2) → 100% (5.8) |
| T3 | 11% (0.09) → 11% (0.15) | 28% (0.54) → 81% (2.8) | 78% (10) → 100% (18) |

Reading: in skirmishes UCS no longer dominates (it won 30 of 48 1v1 games before, 13 now); LC, which collapsed
before, is now slightly ahead (UCS-LC 3-13 is the one lopsided pairing). In straight equal-cost fights UCS still wins
at every tier. That comes from the data, not the conversion: UCS chassis cost half as much for the same hit points
and armour (Tiger 200, Spider 300, Panther 600 against ED 300/500/1200 and LC 100/300/1200), the T0 Tiger grenade
launcher fires two 30-damage grenades per second, and the dual plasma (`UCSWBHP2`) bursts 400 damage per second for
12.5 s. ED lasers are deadly to units but cannot destroy buildings; the ED AI's income stalls when its first ore field
runs dry (it earns about two thirds of UCS/LC's), which costs it most of its skirmishes.

### Combat model checked against the executable (2026-10-22)

A review of damage and armour against the code of `Earth2150.exe` (rules and addresses in
[PAR.md](formats/PAR.md#combat-model-damage-shields-heat-disabling)). Hit points, armour values and the armour formula
were already the original's: hull damage loses `Armor` percent, so a 25-damage Pamir shell does 6 to a Tiger and a
50-damage heavy shell 12 to a Panther, in the original as in the remake. What differed, and is now the original's:

| Rule | Before | Now (the exe) |
| --- | --- | --- |
| Shield absorption | 3 points per damage point (600-point shield stops 200) | 1 point per damage point (stops 600) |
| Shield regeneration | 1 % of the capacity per `ReloadTime` (small ED shield 6 points/s) | 1 point per `ReloadTime` (1 point/s) |
| Laser cooling | 1 heat per tick (20/s); explodes at the capacity | 1 heat per 10 ticks (2/s); explodes above it |
| Ion | disabled `Damage`/`DisableResist` × 10 s, at most 10 s | 10 × damage electronics damage (cap 1024), disabled above `DisableResist`, recovers 1 per tick; ED/UCS stay disabled at the cap until repaired: one small ion hit 40 s, two hits or a heavy one until repaired |
| Electro | the same disable on top of hull damage (a 30-damage bolt jammed a Pamir 1.5 s) | 1 × damage electronics damage: a single bolt never jams |
| Area weapons | `HitRange`/4 cells, full damage | `HitRange` cells, damage falling off linearly to the edge |
| Armour | on the whole salvo, at least 1 | per projectile, rounded down, no minimum |
| HP regeneration | per second | per 16 ticks |
| Displayed damage | per projectile (plasma 25, `EDWHL3` 60) | per second like the original's designer and unit info (plasma 100, `EDWHL3` 240) |

Time to kill (`Balance.tscn --ttk`, attacker against a target that does not fire back; "rules" is the original's hit
rules computed without the simulation; "never" = the magazine runs dry first):

| Attacker → target | Before | After | Rules |
| --- | --- | --- | --- |
| Pamir 25 mm (`EDUST1 # EDWCA1`) → Tiger (240 HP, 75 %) | 39.5 s | 39.5 s | 39.0 s |
| Pamir → Lunar (240 HP, 0 %, regenerates) | 9.5 s | 10.5 s | 10.0 s |
| Tiger grenades (`UCSWTSG1`) → Pamir (180 HP, 75 %) | 11.5 s | 12.5 s | 12.0 s |
| Lunar MG (`LCWCH1`) → Pamir | 59.5 s | 59.5 s | 59.0 s |
| Spider rockets (`EDUMT1 # EDWSR1`) → Tiger | 47.6 s | 47.6 s | 47.0 s |
| ED laser (`EDWSL1`) → Panther (900 HP, heat 300) | 6.0 s | 5.0 s | 5.0 s |
| ED heavy laser → Panther with medium shield (1200) | 6.0 s | 12.0 s | 12.0 s |
| UCS heavy plasma → Kaukasus (900 HP) | 4.4 s | 4.4 s | 4.3 s |
| UCS heavy plasma → Kaukasus with medium shield | 6.7 s | 10.7 s | 10.5 s |
| LC heavy electro (`LCWHL1`) → Kaukasus with medium shield | 114.6 s | 144.6 s | 144.0 s |
| ED heavy cannon → Panther / Crater | never | never | never (40 rounds × 12) |
| ED heavy laser → UCS power plant (heat 30,000) | 299 s | 254 s | 254 s |
| Tiger grenades → ED power plant (2400 HP) | 39.5 s | 39.5 s | 39.0 s |
| Small ion → Tiger: disabled after one hit / two hits | 5 s / 5 s | 40 s / until repaired | 40 s / until repaired |

One-on-one duels: the T0 tanks and the heavy cannon against the heavy plasma end as before (Tiger beats Pamir in 12.6 s,
Pamir beats Lunar, Panther plasma beats Kaukasus cannon in 4.5 s); the LC heavy electro no longer jams, so the ED heavy
laser beats it in 1.1 s instead of 6.1 s and the Panther plasma in 3.9 s instead of 9.0 s.

Equal-cost duels (8 seeds, wins of the first faction and cost efficiency), before → after: T0 unchanged (ED-UCS 0 %,
ED-LC 47 → 44 %, UCS-LC 100 %); T1 ED-UCS 11 → 22 % (0.12 → 0.14), ED-LC 15 → 28 % (0.31 → 0.55), UCS-LC 79 → 56 %
(1.6 → 1.2); T2 ED-UCS 19 → 11 %, ED-LC 64 → 67 % (1.4 → 1.7), UCS-LC 100 % (5.6 → 8.3); T3 ED-UCS 11 %, ED-LC
74 → 78 % (2.6 → 4.9), UCS-LC 100 % (18 → 57). Shields that hold three times as much hurt LC most: all its weapons but
the chain gun and rockets are energy weapons.

AI-vs-AI on Summer Bay (20 minutes, same games on both builds): Hard beats Normal in all six mirror matches (ED, UCS,
LC, seeds 2150 and 7), before 6 by elimination (8:45-16:08), now 5 by elimination (9:16-15:22) and one with Hard at
57,500 value against 450. The six Normal 1v1s all run the 20 minutes with 12-89 kills a side and end on value, ED 3,
LC 2, UCS 1 both before and after (the individual games differ). The replay self-test and the 109-level smoke test pass.

Not modelled yet (see PAR.md): experience (+10 % damage and −10 % shoot delay per level, range and sight), the base
temperature from the level's ambient, friendly fire of area weapons (the original's sonic spares allies, artillery
and bombs do not), whether the LC electro cannon's shot waits for its bolt (the original's display divides by
`ShootDelay` + `TimeOfShoot` = 20 ticks; the remake fires every 12), the laser beam's damage spread over its 20 ticks.

Open: ammunition range bonuses; supply transporter response settings; LC shield chargers/regenerators; shields on
buildings; the AI's economy expansion (ED) and design mix (it values ion cannons at a tenth, which no longer fits them).

## Milestones

1. **M0 Foundation** (done): repo, WD/TEX/MSH readers, probe tool, Godot project, modern RTS camera, model gallery.
2. **M1 World viewer** (done): LND terrain, MIS objects, water, the underground layer, original levels loading, and a camera that goes from close-ups to whole-map views.
3. **M2 Units move** (mostly done): selection, control groups, orders, A* with passability, turret traverse. Still open: movement classes (hover, air, water, walkers), walker and track animations, unit collision avoidance, and the `TrackId`/`DustId` effects.
4. **M3 Combat** (core done): weapons from PAR, projectiles, damage, armour, auto-engagement, fog of war. Still open: original effect meshes (in progress), radar (`LookRoundRange`), wrecks (`DestructedId`), and faction balance (see [Balance](#balance)).
5. **M4 Economy** (core done in the sim): harvesting, power, production, construction. Still open: the command UI (in progress), construction-stage visuals, research tree, space-station resource shipping, and choosing the shield generator in the designer (production fits the best researched one automatically).
6. **M5 Scripts** (mission scripts and the two-world campaign done): the ECO interpreter and mission runtime work, and the home base runs for the whole campaign, on its own between missions and as a second world next to every campaign mission (see [Two-world campaign](#two-world-campaign)):
   - stage 1, research and design: done;
   - stage 2, the base world running alongside the mission with switching (bar, world map, key), saves, replays and the base carried between missions: done;
   - stage 3, transfers between the worlds (landing zones, unit flights, the LC hero, resource shipments, space port launches, the base script's verdict) replacing the stand-ins in campaign play: done;
   - stage 4, tests (then 5 simulation, 3 mission), the replay self-test in campaign missions and the QA `campaign` scenario with switches, a flight and an alert: done;
   - stage 5, the carried base's ground (terraforming, tunnels, entrances, bridges and works), the base's underground view, credits on the transporter ("5000 ein/aus", "Zur Basis / Zur Mission"), the transporters on screen with "Restzeit", and the alert and key fixes: done. The enemy bases of codes 2/3 are not used by any original script (see [Two-world campaign](#two-world-campaign));
   - stage 6, the original's transporter (one per player, read from the executable: boarding, "Zur Mission / Zur Basis", "Entladen", "5000 ein/aus" up to 5000, "Transporter rufen", the active landing zone, a new one when shot down) as the default, with the per-flight model as the option "Automatisch": done;
   - stage 7, the original's campaign flow (read from the executable): the campaign starts in its base and lives there, the globe starts each mission next to the running base, after the debriefing the player is back in the base, which ran on; saves, quick saves and replays in both states; the original's end question with the secured area's resources, "Missions-Ende" save and restart questions; the campaign page as the entry point: done;
   Still open beyond that: orders in progress carried across the launches (units moving or building stop when a mission starts or ends);
   - optionally running the original unit-behaviour scripts;
   - the computer-player AI follows the original's configuration scripts (done 2026-10-21: `aiplayers\*.eco` run with the interpreter on `LoadScript` and for skirmish slots; feature bits, platoons, ship platoons, attack frequency and Hard's pauses, production limit, preference list, money top-up; see the skirmish computer players above).
7. **M6 Modern UI** (done): minimap, command HUD, menus with options, localisation from `.lan`, rebindable hotkeys. Possible later: mouse buttons as bindings, gamepad support.
8. **M7 Audio** (mostly done): effects, unit voices and advisor messages, and music and cutscenes after the one-time conversion. Still open:
   - advisor triggers for platoons, transporters, artefacts and resource fields;
   - the original's rule for picking a TALK variant group;
   - voice options on the options page;
   - managed MP2/MPEG-1 decoding, to drop ffmpeg.
9. **M8 Asset upgrades** (in progress): the glTF override loader and the in-engine remaster of the original assets are done (PBR maps derived from the original textures, terrain relief, detail and seam blending, water and lava, screen-sized overlays, anti-aliasing). Still open:
   - snow does not settle on units and buildings yet (they only turn wet and glossy in rain);
   - Blender workflow docs, and high-res textures beyond the upscaling option (done: units, buildings, scenery and terrain at 2× with waifu2x, Real-ESRGAN or RealSR, the player colours with waifu2x; open: effects, the player colours with the other two, tunnels, interface);
   - lake edges where the LND data ends a lake on ground below its level still show steps (softened by the edge fade).
10. **M9 Multiplayer** (save games, replays and a lockstep prototype done): save/load and replays work through the command log with state-hash checkpoints, and network games run in deterministic lockstep with a lobby, chat and desync detection (see above; tested on loopback). Still open:
    - LAN tests between two machines, rejoining, host migration, a collective pause, a computer player for a player who left;
    - state snapshots, so that saves survive simulation changes and load instantly;
    - seeking backwards in replays.

## Running

```
dotnet build game/Earth2150.csproj
"<Godot 4.7.1 mono>/Godot_v4.7.1-stable_mono_win64.exe" --path game                        # default view
"<Godot>" --path game -- --gallery=EDB                                                     # model gallery, filtered
"<Godot>" --path game --headless -- --export-glb=EDBHQ --out=DIR                           # export originals as .glb for Blender
"<Godot>" --path game -- --mods=DIR                                                        # load replacement models from DIR/<mod>/meshes/*.glb
"<Godot>" --path game -- --level=_Skirmish8 --player=1 --ai=hard                           # skirmish against the computer (easy|normal|hard|expert|off)
"<Godot>" --path game -- "--skirmish=_Skirmish8;money=50000;local=1;p0=hard/LC/4/1;p1=human/ED/2/2;p2=normal/UCS/6/1;p3=open"   # full setup
"<Godot>" --path game --headless res://scenes/debug/AiSkirmish.tscn -- --no-save "--skirmish=_Skirmish8;money=20000;p0=hard/ED/0/1;p1=normal/UCS/1/2;p2=normal/LC/2/1;p3=easy/ED/3/2" --ai-minutes=20 [--ai-log] [--ai-profile] [--ai-stats] [--old-defence] [--no-navy] [--no-ai-scripts]   # AI-vs-AI series game (--no-ai-scripts: without the original's computer-player scripts); --ai-stats adds stall statistics (money banked, idle factories, idle/stuck builders, harvesters and army, time defending/attacking, army mix) and a STALLS line per player; campaign levels (--level=!211) take --mission-difficulty=0|1|2
"<Godot>" --path game "res://scenes/Menu.tscn" -- --menu-demo=skirmish                     # a menu page directly (main|campaign|skirmish|options|keys|pause)
"<Godot>" --path game --position -32000,-32000 "res://scenes/Menu.tscn" -- --capture --no-save --no-intro --menu-perf [--menu-bg=_Skirmish6] [--menu-seed=N] [--menu-battle=off]   # background battle: MENU PERF / SPIKE / SHOT lines
"<Godot>" --path game --headless "res://scenes/Menu.tscn" -- --keys-selftest --no-save [--settings-file=PATH]   # hotkey self-test, prints KEYS SELFTEST ok=N failed=M
"<Godot>" --path game "res://scenes/Menu.tscn" -- --menu-demo=campaign --menu-campaign=UCS --menu-autostart=40 --base-autostart=5 --mission-end=won@10 --debrief-auto=base@30 --campaign-dir=DIR --no-save   # campaign flow test: base → mission → base → … (--base-end=4@5: the base ends the campaign)
"<Godot>" --path game --headless --max-fps 60 -- --level=_Skirmish8 --ai=off --voice-demo --no-save   # scripted voice/advisor minute, prints VOICE lines (--voice-log alone logs a normal game)
"<Godot>" --path game --headless -- --level=_Skirmish8 --replay-selftest=600 --no-save --save-dir=DIR   # save/load/replay self-test (also with --level=!111 or a campaign start)
"<Godot>" --path game -- --load=FILE.e2save | --replay=FILE.e2replay [--load-profile]       # load a save or watch a replay directly
"<Godot>" --path game "res://scenes/Menu.tscn" -- --menu-demo=campaign --menu-campaign=ED --menu-autostart=40 --base-autostart=5 [--world-switch=base@5,mission@15] [--base-world=off]   # the home base, then its first mission with the base alongside (switch by itself / one world only)
"<Godot>" --path game "res://scenes/Menu.tscn" -- --menu-demo=load|replays --save-dir=DIR   # the save/replay lists; in game --save-demo=save|load opens the pause menu's pages
"<Godot>" --path game --headless -- --no-save --save-dir=DIR --net-selftest=host --net-port=21507 --net-minutes=5 --net-speed=8   # network lockstep test: start this one ...
"<Godot>" --path game --headless -- --no-save --save-dir=DIR2 --net-selftest=join --net-port=21507 --net-minutes=5 --net-speed=8 [--net-leave-at=TICK]   # ... and this one; both print NET SELFTEST PASS with the same final hash
"<Godot>" --path game "res://scenes/Menu.tscn" -- --menu-demo=multiplayer|lobby|lobby-join --net-port=21507 [--net-autostart=2]   # the Multiplayer page; lobby hosts on the port (and starts once 2 humans are in), lobby-join joins it
dotnet run --project tools/Earth2150.Probe -- msh|tex|summary|mshinfo <path>|png <path> <out.png>
```

Automated runs (tests, screenshots) must stay invisible. Put `--position -32000,-32000` before `--`, and `--capture` and `--no-save` after it. Redirect output to a log file instead of piping it:

```
& $godot --path game --position -32000,-32000 --write-movie <dir>/frame.png --fixed-fps 30 --quit-after 60 "res://scenes/Main.tscn" -- --capture --no-save --gallery=EDU *> run.log
& $godot --path game --position -32000,-32000 -- --capture=shot.png --capture-frames=90 --no-save --camera=X,Z,DIST *> run.log
```

## Before release

Debug helpers that must not ship in a public build: none at the moment. The F10 fog of war toggle (added 2026-10-21 for checking maps) was removed on 2026-10-22; the option "Nebel des Krieges: Aus" covers the same need. List any new debug-only helper here.

## Release build and installer

`tools/installer/build.ps1` makes the Windows release in `dist\`: Godot exports the game headless (`game/export_presets.cfg`, preset "Windows Desktop", with the self-contained .NET runtime, about 190 MB), rcedit stamps `BlueHeatPort.exe` with the icon and the version from `project.godot` (`config/version`), the export runs the headless level smoke test, and the script writes `BlueHeatPort-<version>-portable-win64.zip` and compiles `tools/installer/BlueHeatPort.iss` with Inno Setup 6 into `BlueHeatPort-Setup-<version>.exe` (German and English).

- The setup looks for the original game the way the game does (`GameInstall`): an earlier choice, `EARTH2150_DIR`, the GOG registry key, the default GOG folders, then every Steam library (folders named after the game and their subfolders; the one with `Earth2150.exe` wins, because The Moon Project and Lost Souls share the archive layout). It shows the folder for confirmation or asks for it, installs for the current user without an admin prompt (all users on request), writes the folder to `HKCU\Software\Blue Heat Port\GameDir`, and offers a desktop icon and an ffmpeg install through winget. The game's first-start prompt offers the same install when ffmpeg is still missing (see the music and video conversion above).
- The game saves a folder chosen in the main menu ("Earth 2150-Ordner wählen …", the OS folder dialog; a `WDFiles` folder or a folder holding several Earth 2150 games is resolved to the right one) as `[game] dir` in settings.cfg. `--game-dir=none` shows that first-start screen on a PC that has the game.
- `tools/installer/test-install.ps1` installs the setup silently into a scratch folder for the current user, checks the files, the registry entry, the Start menu entry and Apps & features, runs the installed game's smoke test and uninstalls again.
- Godot's .NET export needs the solution next to the project or `dotnet/project/solution_directory`, which is set to `..` (the repo root).

## QA

`game/src/Debug/QaDriver.cs` plays the game end to end in hidden runs. `--qa=SCENARIO[,SCENARIO...]` implies `--capture`: the window stays off-screen, unfocusable and click-through. `RunFlags.Qa` lets the input handlers (`RunFlags.IgnoreInput`) accept the driver's synthetic mouse and key events, which it pushes into the root viewport. Per-frame mouse polling (hover, ghost following the cursor, edge scrolling) stays off. The driver lives on the root, so it survives scene changes (menu → game → debriefing). It acts like a player: clicks on units and ground, box drags, double clicks, Ctrl+1/1, right clicks, the HUD keys (B, R, Z, X, H, G, U, `,` `.` `;`, Esc) and menu buttons. Where a player would read the screen, it calls the code directly, for example to find a free building site or a bridge crossing, to give money, to grant research, or to spawn a test squad. Long waits run at 16× game speed (`Engine.TimeScale`).

Every check prints `QA PASS|FAIL scenario: check (detail)`. Rejected commands print `QA NOTE`. Screenshots go to `--qa-out=DIR` (default `user://qa`) as `scenario_step.png`, with their FPS in the `QA SHOT` line. The run ends with `QA SUMMARY pass=N fail=M` and exit code 1 on failures.

| Scenario | Start with | Checks |
|---|---|---|
| `menu` | `res://scenes/Menu.tscn` | main menu, options page with a switch toggled and restored, skirmish page, Start → game, Esc pause (tree paused), pause options round trip, Esc close/reopen, back to the main menu with confirmation |
| `units` | `--level=_Skirmish8 --player=N --ai=off` | click select, click on empty ground, box, double click (type on screen), Ctrl+1/1, right-click move, Z stop, right-click attack on an enemy spawned in sight (destroyed), X attack-move, H halt, minimap left click (camera) and right click (move) |
| `build` | same | B build menu, blocked site refused, Esc cancels, R rotates the ghost, every building type of the faction placed by click and constructed, factory production, G designer, its "Zur Liste hinzufügen" button saving a design that is then produced, Esc closes the designer, a research topic, harvesting income |
| `works` | same | `,` wall line (LC: laser fence) built, `.` bridge over the nearest water, `;` levelling (drag) and `;` again for trenches |
| `underground` | same | U into the tunnels and back, no placement underground, a tunnel entrance over a tunnel (opened), a unit ordered underground rides the lift, the minimap tunnel buttons and a dig order. LC has no entrances, which is expected |
| `assist` | same | builder stopped at 30 %: the site stays unfinished, a right click on it resumes and finishes it (`AssistBuildCommand`), the same with two builders (faster), a stopped harvester right-clicked on a refinery resumes (`HarvestCommand`) |
| `support` | same | F3 switches a repair unit's automatic repair off, a right click on a damaged tank repairs it to full health, F2 and a click repair a damaged building, a supply centre's transporter refills a tank with empty magazines and reloads at its depot, F4 asks for ammunition, a right click with the empty tank on the supply centre reloads it there (ED, UCS: 12 of 12; LC borrows the ED repair unit) |
| `naval` | `--level=_Skirmish8 --player=0 --ai=off` (an ED or UCS slot) | the shipyard in the build menu, refused inland and on open water, placed by click on the shore with its dock towards the sea and built; it offers only ships and G opens the designer on the water tab; a ship produced onto open water floats at water level, sails to a right-clicked point without leaving the water, stops at the shore when sent inland, sinks an enemy ship, and shells an enemy tank on the beach after a right click (24 checks; LC: no shipyard, as expected) |
| `fog` | same | hidden enemies, an enemy building revealed by a scout and kept as last seen, unseen units hidden |
| `night` | add `--time=22 --weather=storm` | night hour, lights on |
| `weather` | add `--weather=snow\|rain\|clear` | precipitation level, shots at the base, far and close |
| `victory`, `defeat` | same | all enemies (or all own entities) killed → SIEG/NIEDERLAGE overlay |
| `campaign` | `res://scenes/Menu.tscn` with `--menu-demo=campaign --menu-campaign=ED\|UCS\|LC --mission-end=won@150 --campaign-dir=DIR` | campaign page → "Kampagne starten" (videos skipped as by Esc) → the home base on its own: it runs with its base script (goals, the opening briefing; shot), "Einsatzgebiet" under the Earth is disabled with its tooltip and the switch key stays → the base gets busy (a builder on wall lines for some minutes, shot; LC, which builds by delivery: a research topic) → "Einsatzgebiet wählen" opens the globe, an available mission and "Mission starten" (shot) load the mission next to the base, which goes on from where it was: the builder still on its walls (or the research going on), the campaign's game time in the HUD and the time of day going on → the home base steps together with the mission (its own tick going on from where it was) → switch key, the bar under the Earth and the world map's "Zur Hauptbasis" switch to the base and back (HUD shot in each world, camera kept per world) → in the base, U shows its tunnels and the base minimap's "Tunnel" button brings it back (shot) → a landing zone in the mission; with the original transporter (the default; `--transport=original`): it waits over the base's landing zone (shot), selected, "5000 ein" puts 5000 CR on board and the bar shows its status, two base units board it with the bar's "✈ … einsteigen" (shot), "✈ Zur Mission" sends it off (shots of the take-off and of the base after it), in the mission "Restzeit m - ss" counts down over the landing zone and it comes down (shot), "Entladen" sets the units down (shot), "5000 aus" pays the credits out there, and "Transporter rufen" at the base calls it back; with `--transport=auto` (a transporter per flight) at the base's landing zone "5000 ein" puts credits on board, two base units are sent with the bar's "✈ … zum Einsatzgebiet": the transporter comes down over the zone and loads, takes off with the units and credits (shots), and in the mission one flies in under "Restzeit m - ss", lands and unloads them (shots); "5000 aus" pays the credits out there → an attack on the base shows a wrapping alert in the mission view and a toast naming the switch key ("^" on German keyboards), and a click on the alert switches there → "Mission beenden" (shown as if the script allowed it) asks the original's question and "Nein" plays on → debriefing → "Zur Hauptbasis": the base on its own again, going on from when the debriefing was left (script time at least that when the debriefing opened: the seconds behind it are kept; entities), the mission counted, the builder still on its walls (shot `base_builder_after`), the game time and the day going on (shot) → the globe starts the next mission next to it (64 checks for ED, 62 for UCS and LC; on 2026-10-21 with the transporter models: original ED 62, UCS 60, LC 62, per flight ED 58, UCS 56, LC 56, all passed; the flights leave the LC hero at home: left in a mission he is lost and the campaign with him, as in the original; with the base carried exactly, 2026-10-21 evening, original model: ED 71, UCS 69, LC 69, all passed; 2026-10-22 two more: the base's alert in the message history with its world, and a click on it there switching to the base: ED 73 of 73) |
| `campaign-lost` | as `campaign` with `--mission-end=lost@15` | the campaign starts in its base, the globe starts the first mission → the defeat debriefing offers "Niederlage akzeptieren" and "Mission wiederholen"; retry reloads the mission with the base from the mission's start → lost again, "Niederlage akzeptieren" and "Zur Hauptbasis" lead back to the base on its own (the base taken along when the defeat is accepted and again when the debriefing is left), the mission counted as failed (20 checks; passed again 2026-10-21 evening) |
| `aigame` | `--level=_Skirmish8 --player=N --ai=normal` | five game minutes at 16×: the computer players build up and nothing throws (a shot of the newest enemy building) |
| `camera` | `--level=_Skirmish8 --player=N` | W held moves the camera, Shift + W at least 1.8× as far (the keys go through Godot's `Input`, since the camera polls held actions); the "Maximaler Zoom" option stops the wheel zoom at its limit and 100 % zooms further; "Nebel des Krieges: Aus" shows the hidden enemies and the fog comes back afterwards |
| `compass` | `--level=_Skirmish8 --player=N` | the compass against the camera's own projection of the ground at the screen's centre: the needle where north is on the screen (within 1°), the disc squashed like a ground circle there (within 0.01; the tilt within 1° below 75°), for four views from straight down to the flattest (headings 0°, 35°, −120°, 200°; the compass reaches below the old 25°) and on every frame while E, F and R are held, the middle button drags and the wheel zooms; a click on it faces north (shots of each view and `compass_strip`: the compass at the four tilts, enlarged; 19 checks, passed 2026-10-22) |
| `messages` | a mission level, e.g. `--level=!211` | the message history keeps the mission's message from command and an alert with its place (an own unit lost away from the view); F7 and the HUD button open it (newest first, the button's count, its tooltip naming the key), F7 and Esc close it (Esc without the pause menu); while it is open the mission's message lines under it are hidden and come back afterwards; open it keeps the wheel from the camera, closed the wheel zooms where it was; a click on the alert moves the camera there, a click on the message shows its whole text; a save (through its JSON) loaded again brings it back (shots `messages_open`, `messages_panel`, `messages_jump`, `messages_text`; 21 checks, passed 2026-10-22) |
| `perf` | any level | frame time at the base from 120 down to 4 cells away (`QA PERF` lines, no pass/fail). Run it alone, because parallel runs share the GPU |

```
& $godot --path game --position -32000,-32000 -- --qa=units,build,works,underground,fog,victory --qa-out=DIR --level=_Skirmish8 --player=0 --ai=off --voice-log --no-save *> qa.log
& $godot --path game --position -32000,-32000 res://scenes/Menu.tscn -- --qa=menu --qa-out=DIR --no-save *> qa_menu.log
```

Scenarios can be chained in one game: `units,build,works,underground,fog,victory` (victory last). On 2026-10-16, all scenarios passed for ED (slot 0), UCS (1) and LC (3), and the campaign flow passed for all three factions; on 2026-10-21 the campaign flow between the base and its missions passed for ED, UCS and LC, and `campaign-lost` for ED. The console executable starts the game as a child process. Run at most two at a time at below-normal priority, set on the child too.

## Performance

Benchmark: `res://scenes/debug/PerfBench.tscn` (`game/src/Debug/PerfBench.cs`) puts a computer player in every slot. Both modes run hidden:

```
# Simulation and AI, headless. Per window it prints the time per tick for the sim, the AI and both together
# (avg/p95/p99/max), the sim phases, path searches (count, time, nodes), ore searches, allocations and GC. A state
# hash is printed every 60 s for determinism checks. --list-maps lists the skirmish maps by size. A computer player's
# update slower than --spike-ms prints an AI SPIKE line (with --ai-profile: the time per decision phase in that update).
& $godot --path game --headless res://scenes/debug/PerfBench.tscn -- --no-save --minutes=25 --seed=2150 "--skirmish=_Skirmish21;money=100000;p0=hard/LC/0/1;p1=hard/ED/1/2;p2=hard/UCS/2/1;p3=hard/ED/3/2;p4=hard/UCS/4/1;p5=hard/LC/5/2" [--ai-profile] [--spike-ms=25] [--verify-spatial] *> bench.log
# Frame times with the Main scene (HUD, minimap, fog, lights, effects). The sim is fast-forwarded first (--warp,
# seconds; the local slot gets a computer player too). Then FPS, frame time, GPU and render-CPU time, draw calls and
# GC are measured over --frames frames, once for the whole map and once close to the busiest fight.
& $godot --path game --position -32000,-32000 res://scenes/debug/PerfBench.tscn -- --capture --no-save --visual "--skirmish=_Skirmish21;money=100000;fog=0;p0=..." --warp=1200 --frames=600 [--shots=DIR] *> frames.log
# The close-up starts at the warp time + 60 s in every run, so faster and slower runs measure the same moment of the fight.
# A/B in one build: --no-far-models --no-mesh-batching --no-animation-driver turn the render optimisations off (see "Render
# scalability"). Diagnostics: --node-types (node classes, the trees of the most common unit types, visible geometry by node),
# --diag-no-shadows, --diag-hide-models (every unit model hidden), --diag-hide-glows (headlight flares and beams hidden).
# FRAME lines: "process" is the frame's own process time (from the bench node, which runs first, to the start of rendering);
# before 2026-10-22 it was Godot's TIME_PROCESS monitor, which is the slowest frame of the last second.
# Frame drops in any scene (menu, skirmish, campaign, the bench above): --frame-probe[=SECONDS] (game/src/Debug/FrameProbe.cs)
# prints a PROBE WINDOW line per window (frame avg/p50/p95/p99/max, frames over 17/33/50/100 ms, process/draw/other,
# deferred calls and redraws, GC and allocations, ticks, the costliest node classes, tick hooks and allocating classes) and a
# PROBE SPIKE line for every frame over --frame-probe-spike=MS (default 33). --frame-probe-uncapped turns VSync off,
# --frame-probe-select keeps the local army selected (the HUD's panels busy), --frame-probe-quit=SECONDS ends the run.
# --settings-file=PATH plays with a copy of a player's settings.cfg.
& $godot --path game --position -32000,-32000 res://scenes/Menu.tscn -- --capture --no-save --no-intro --settings-file=COPY.cfg --frame-probe=10 --frame-probe-uncapped --frame-probe-quit=75 *> menu.log
```

The probe splits the process time by node class without touching the classes: Godot processes nodes by process priority, then in tree order, so it gives every processing class its own priority band (in order of first appearance) with a gate node after each band that adds up the time since the previous gate. Nodes with a priority of their own keep it. While the probe runs, `SimulationView` times its tick hooks per subscriber (AI, mission scripts, combat presenter, replay recorder, linked worlds).

`SimWorld.Profiler` (`Simulation/Diagnostics/SimProfiler`) holds the per-phase timers. It is null by default, and `--load-profile` uses it for loading saves.

### Before and after

All figures come from a debug build run from the editor, at below-normal priority, on the shared RTX 3080 machine with other agents' runs going. Each scenario uses seed 2150 and lasts 25 game minutes. "Before" and "after" are the same source snapshot without and with these optimisations, so the AI and rules code is identical.

| ms per tick | Deadly Heat 3v3, 6 Hard, 100k (250-310 entities) | Deadly Heat FFA, 6 Hard, 30k | Egypt FFA, 8 Hard, 30k |
|---|---|---|---|
| sim avg / p95 / p99 / max, before | 30.4 / 78.2 / 199 / 1299 | 17.0 / 46.1 / 156 / 950 | 22.0 / 52.6 / 144 / 645 |
| sim avg / p95 / p99 / max, after | **0.47 / 1.13 / 3.1** / 210¹ | **0.29 / 0.82 / 2.2** / 25 | **0.33 / 0.57 / 1.9** / 37 |
| AI avg / p99, before → after | 1.13 / 26.1 → 0.23 / 2.2 | 0.74 / 20.0 → 0.17 / 1.6 | 0.91 / 19.0 → 0.18 / 1.7 |
| sim allocations per tick, before → after | 38-65 KB → 11-20 KB | | |
| state hashes before = after | 26 of 26 | 26 of 26 | not comparable² |

² The Egypt "before" run came from the working tree ten minutes before the snapshot. The AI changed in between, so the games part after 3 minutes.

¹ The single worst ticks (50-210 ms, about one per 5 game minutes) are phases that did no work in those ticks, such as "Economy 210 ms" with no searches. They come from OS preemption at below-normal priority on the loaded machine, or from a GC pause. Ticks with real work peak at 50-70 ms: a 79-unit group order that plans 79 cross-map paths (6,600 nodes each) in one tick.

On the current build (balance and AI changes included), Deadly Heat 3v3 runs at a sim of 0.54 / 1.05 / 2.19 ms (avg / p95 / p99). Late in the game, with 322 entities (252 mobile), it runs at 0.64 / 0.89 / 1.28 ms. The AI takes 0.23 ms average and 2.2 ms at p99.

Fast-forwarding 20 game minutes of the 3v3 for the visual run used to take 591 s and now takes 15-20 s. Loading saves speeds up the same way: `--replay-selftest=600` on Summer Bay loads 10 minutes in 1.15-1.43 s (7-8.7 game minutes per second, 0.7-0.8 s of it in the simulation step) and passes with every checkpoint matched.

Phase breakdown of the 3v3, minutes 10-15, in ms per tick:

| Phase | Before | After |
|---|---|---|
| Economy | 15.2 | 0.16 |
| Movement (paths) | 10.3 | 0.09 |
| Weapons | 6.6 | 0.05 |
| AutoEngage | 4.1 | 0.05 |
| Commands | 2.3 | 0.35 |

Path searches drop from 12.3 to 0.26 ms per tick (from 2,522 to 494 nodes per search).

Frame times on Deadly Heat 3v3 at 20:00, with fog off (worst case: every unit and effect visible), 1080p, 270-300 entities:

| | Before | After |
|---|---|---|
| Whole map | 36 FPS (27.8 ms, p95 46) | **107-109 FPS** (9.2 ms, p95 12) |
| Close to the fight | 48 FPS (20.9 ms, p95 33) | **126-133 FPS** (7.5-7.9 ms, p95 9.4) |

With fog on (the local player and its allies see much of the map), the whole map runs at 94 FPS (10.7 ms) and the close-up at 124 FPS (8.1 ms).

The GPU needs only 1.7-2.0 ms in both cases, so frames are bound by the CPU (C# `_Process`). For reference, Summer Bay with 35 entities runs at 274 FPS on the whole map and 226 FPS close up.

Stress test, on the current build: Egypt 4v4 with 8 Hard players and 100k credits, 30 minutes, seed 7. It peaks at 527 entities (351 mobile).

- Sim: 0.54 / 0.98 / 2.36 ms per tick (avg / p95 / p99) over the game, and 0.69 / 1.10 / 2.03 ms in the peak window. Group orders take up to 60 ms in single ticks. The AI takes 0.28 ms average and 2.1 ms at p99.
- Frames at 12:00, with about 555 entities (398 moving) and fog off:
  - whole map: 48-49 FPS (20.6 ms, p95 28), with 1,900 draw calls, 8,000 objects and 2.7-4 ms on the GPU;
  - close up: 68-86 FPS (11.6-14.8 ms).
- With about 370 entities at 20:00, the whole map runs at 73 FPS and the close-up at 121 FPS.
- A position write costs about 1 µs per unit view (16 nodes each) when measured on its own (`--node-types`), yet the main thread's samples show most of the frame inside those writes. Past about 400 entities the frame was bound by mesh instances (culling, depth prepass and colour pass, updates of moving instances) and by one script call per animated mesh. See "Render scalability" for what changed. The sun's shadows are not the cause at whole-map zoom: the camera is 300 cells away there, beyond the 220-cell shadow distance, and `--diag-no-shadows` leaves the draw calls unchanged. The earlier 48 → 59 FPS was run-to-run noise.

### What changed

All simulation changes give bit-identical results. They are covered by the before/after hashes above, by `--replay-selftest`, and by equivalence tests against the original algorithms (`FixFastPathTests`, `PathfinderEquivalenceTests`, `ResourceFieldEquivalenceTests`). `--verify-spatial` checks every indexed enemy search against the full scan. It passed in a 20-minute 8-player game with up to 367 entities.

- **Optimised sim assembly**: `Earth2150.Simulation.csproj` sets `<Optimize>true</Optimize>`, so the integer-only sim is JIT-optimised in editor (Debug) runs too. This alone makes it about 3× faster.
- **One `Step` body**: profiling only reads the clock between phases. A profiled and an unprofiled game give the same hashes.
- **Pathfinder**:
  - per-node state lives in one struct array, cell costs are cached per movement class until `NavGrid.Version` changes, and the open list is a reused 4-ary heap keyed by (f, insertion order), which keeps the same tie-break;
  - for unreachable goals, the search checks reachability with connected regions after 64 expansions. It then stops as soon as it expands the reachable cell with the smallest heuristic. The path is the same one, because nothing later can replace that cell and its parent chain is already final.
  - Attack orders on buildings (blocked centre cells, re-planned every 20 ticks) used to expand 40,000 cells per plan. In a micro-benchmark, 80 such plans now take 11 ms instead of 930 ms.
- **Targeting**: auto-engage and weapon target searches use a spatial index of 8×8-cell buckets per layer, built before those phases (`SimWorld.Spatial`). They no longer scan every unit, and ties still go to the lowest id.
- **`Fix` arithmetic**: 64-bit fast paths for `*`, `/` and `Sqrt` when the operands fit. They return exactly the 128-bit results.
- **Economy**: ore ring searches visit only the ring cells (O(R²) instead of O(R³) for the radius-64 search). Ore known to be unreachable is kept as per-cell flags instead of a tuple hash set. Idle diggers next to unreachable ore had cost about 15-22 ms per tick.
- **Separation**: flat cell buckets instead of a dictionary, with the same visiting order.
- **AI** (`AiMap`): region labels are reused while the nav grid is unchanged and shared between computer players at the same grid version. The AI's "map" phase dropped from 3.5-4.3 s to 0.25-0.5 s per player per game.
- **Unit views** (`SimulationView`/`UnitView`):
  - turret mount yaws and the construction-site flag are read once instead of being looked up as metadata every frame;
  - transforms, health-bar ratio and position, and visibility are written only when they change. Each transform write re-propagates through the model's node tree;
  - views off screen skip model poses (tilt and bob, turrets) and transform writes, and their nodes are moved only when still on screen;
  - from camera heights of 90 and 180 cells, model poses and mesh animation are staggered to every second and third frame.
- **`MeshAnimation`**: visibility is asked only when a pose has to be applied, and poses wait while their unit view shows no detail.
- **Minimap**: unit dots are redrawn 10 times a second. The view footprint is a separate overlay redrawn every frame, and its terrain ray picks are cached per camera transform.
- **Fog of war**: the vision blend is vectorised (`Vector<byte>`) and skipped once settled. Projectile sync no longer allocates per frame.

### Render scalability

Before these changes, a moving unit was 6-12 mesh instances: chassis, UCS walker legs in three animated segments per side, turret, barrels and banners. That made about 2,500 instances for 390 units. Each was culled, drawn in the depth prepass and in the colour pass, and updated whenever its unit moved. Every animated mesh also ran its own script `_Process`: about 650 in an 8-player battle, at roughly 4 µs each in editor builds, which is more than the animation itself costs. Three presentation-only changes address this. Each has a switch for A/B runs in the same build:

- **Far models** (`World/FarModels.cs`, `UnitView.SetFarModel` in `SimulationView.cs`): from a camera height of 180 cells, where units are a few pixels tall, each finished unit and building draws one merged mesh of its whole model instead of its parts. Views switch back below 165 cells.
  - Turrets sit at their mount yaw, and animated parts keep the pose they had when the mesh was built. The parts are hidden and not posed (turrets, `MeshAnimation`), and their transform notifications are off while the unit moves. Back at normal zoom, each part's current transform is pushed once.
  - The far mesh is a child of the model, so it follows tilt, altitude, the tunnel render layer, fog of war and the laser-heat overlay. It exists only while it is shown.
  - Far meshes are shared per unit type and player colour, and built on first use: 112 meshes took about 50 ms in the Egypt battle, at most 6 per frame.
  - These keep the full model: walls, bridges, laser fences, construction sites, models that cannot be merged (glTF replacements with skins or vertex colours), and views hidden or remembered in the fog.
  - Switch: `--no-far-models`.
- **Mesh batching** (`Rendering/MeshBatcher.cs`, applied in `GameAssets.InstantiateMesh`): game models merge the geometry of rigid parts into the nearest part that moves (mesh root, animated part or rotor), with one surface per material.
  - Part nodes that carry markers or children stay, so lookups by name, markers and animation parts keep working.
  - Exports (`--export-glb`) and effects keep the original parts, and mod replacements are not touched.
  - This mostly helps buildings and scenery: building views drop from 7.8 to 6.6 nodes. Units lose only 3 % of their instances, because most of their parts are animated.
  - `MeshFactory` keeps every surface's arrays on the CPU, so merging never reads them back from the GPU.
  - Switch: `--no-mesh-batching`.
- **One animation driver** (`Rendering/MeshAnimationDriver.cs`): every `MeshAnimation` is advanced from a single node's `_Process`, a root child that survives scene changes, instead of from its own.
  - Pause and process modes still apply through `CanProcess`.
  - Animations outside unit views (scenery, effects) are posed every second or third frame, staggered, from the camera heights where unit poses are staggered.
  - Switch: `--no-animation-driver`.

Results come from the Main scene at 1080p with fog off, in an editor (debug) build at below-normal priority on the shared RTX 3080 machine. Every pair ran back to back in the same build with the same simulation (identical state hashes). Each figure is the range of three runs (off) or two runs (on):

| | off (all three switches) | on |
|---|---|---|
| Egypt 4v4 at 12:00 (night), 566 entities (390 moving), whole map | 63-64 FPS, frame 15.7-15.9 ms, p95 16.7-18.1, p99 17.7-20.0; 2,016 draw calls, 8,160 objects, GPU 3.3 ms | **99-100 FPS**, frame 10.0-10.1 ms, p95 10.8-11.1, p99 12.1-12.6; 1,958 draw calls, 5,950 objects, GPU 2.4 ms |
| same, close to the busiest fight (563 entities) | 80-81 FPS, 12.4-12.5 ms, p95 14.3-14.8, p99 17.3-17.7; 1,776 draw calls, 10,052 objects | **98-100 FPS**, 10.0-10.2 ms, p95 10.6-11.1, p99 13.1-13.4; 1,740 draw calls, 9,924 objects |
| Deadly Heat 3v3 at 20:00, 300 entities, whole map | 113-114 FPS, 8.8-8.9 ms, p95 9.5-10.0, p99 10.2-11.7; 833 draw calls, 4,426 objects | **183-184 FPS**, 5.4-5.5 ms, p95 6.3-6.7, p99 6.9-7.9; 760 draw calls, 2,841 objects |
| same, close (305 entities) | 108-109 FPS, 9.2-9.3 ms, p95 9.5-9.7, p99 9.8-10.4; 834 draw calls, 4,149 objects | **126-128 FPS**, 7.8-7.9 ms, p95 8.3, p99 8.3-8.7; 828 draw calls, 4,164 objects |

- Single switches on Deadly Heat, whole map: the animation driver alone goes from 113 to 131 FPS, and far models on top of it reach 174 FPS (184 once the hidden parts stopped notifying the renderer). Mesh batching adds little there. In Egypt, all `MeshAnimation` processing together had cost about 2.7 ms per frame.
- The bench line also shows:
  - the simulation view's presentation time: 2.7 ms per frame for 566 views at whole-map zoom, 1.8 ms close up;
  - the animation time: 0.1-0.5 ms with the driver;
  - how many views draw their far model.
- Machine load moves absolute figures by about ±10 % between sessions: "off" runs on Egypt measured 54-65 FPS over two hours. Only compare pairs measured back to back.

Looks: screenshot pairs of hidden runs with the switches off and on show no visible difference. They cover the Summer Bay base by day and at night with headlights (at close, 200-cell and 320-cell zoom, fog on), the combat demo with heat, disabled and shield focus, and the Egypt whole map and close-up. The pairs differ only where animation phases and effects differ between any two runs: 0.005-0.2 % of pixels, against 0.05 % between two identical "off" runs.

### Frame drops (2026-10-22)

The player reported frame drops. Every scenario ran hidden with a copy of the player's settings, which are the defaults plus "Neues Wasser": 1080p, VSync, MSAA 4× + SMAA, SSAO, high shadows, day and night, weather systems, clouds, ground fog, unit lights, outskirts and the map barrier. The scenarios were the main menu with its battle, a Summer Bay skirmish from the start, Deadly Heat 3v3 (6 Hard, 100k) and Egypt 4v4 (8 Hard and Expert) after 20 warped minutes at whole-map zoom and close up, storm, snow and clear weather, fog on and off, and the ED campaign from its home base into `!211` with the base stepping alongside. All runs used the frame probe, uncapped, with the local army selected.

Where the drops came from:

- **Unoptimised editor build**: games started from the editor use the Debug build, and the game, AI, mission-script and format assemblies ran without JIT optimisation (only the simulation had it). That was 25-35 % of every frame's process time, and slower first-time model and effect builds.
- **First shots of each weapon**: games had no effect warm-up (only the menu's battle had one). The first explosion, muzzle flash or beam of each kind built its particles and materials and compiled shaders inside the tick: 18-55 ms in one tick, plus 10-25 ms for the first rocket of each type in flight.
- **HUD redraws**: every command tile and HUD bar redrew itself every frame. With an army selected, the deferred redraws took 1.9-2.3 ms per frame.
- **Garbage**: per-frame string arguments to `SetShaderParameter` and `GlobalShaderParameterSet` (25 in `EnvironmentController`, 2 in `FogOfWar`) created a new finalizable `StringName` each. Main's FPS label and a `NodePath` were also rebuilt every frame, and `GameSession` read the command line every frame (a new string array). In games almost every collection was a gen1, of 7-10 ms. Uncapped, they came every 2-4 s; at 60 FPS, every 5-15 s.
- **Unit lights** (night, dusk, dawn, and the gloom of storms and snow; the precipitation particles cost nothing measurable): Deadly Heat close up runs at 83 FPS with the lights, 99 without the flares and beams, and 114-126 with the option off; whole map 134, 152 and 145-164. Neither the cap on real lights (16 instead of 40) nor hiding the hidden lights' transform updates changed it. The cost is the rig nodes that move with every unit: about 2 ms for the glows (2 flares and 2 beams per vehicle) and 1.5-2 ms for the real lights.
- **One-time hitches**: the first AI update of a game (90-110 ms), the first model of a new unit type (about 36 ms), a selection change rebuilding the HUD panels (10-16 ms), and the first seconds of the main menu while its battle reads meshes and builds the computer players' catalogs (frames of 30-90 ms). A 0.9 s menu frame was machine preemption: the same setup took 85 ms in two clean runs.
- **Not the cause**:
  - the campaign's second world: process time stays near 0.9 ms per frame in `!211`, and the linked world's tick costs at most a few ms;
  - fog of war, the map barrier and the HUD clock: 0.1-0.2 ms;
  - the GPU: 3-5 ms in every scenario at 1080p with the player's settings. The frames are CPU-bound.
- **The texture upscaling**: the player's log shows the Real-ESRGAN conversion running during a skirmish for 266 s. Its GPU work competes with the game's rendering (left to the upscaling work).

What changed (presentation only; the simulation is untouched and every run printed the same state hashes):

- **Optimised assemblies**: `<Optimize>true</Optimize>` in `game/Earth2150.csproj`, `Earth2150.Formats`, `Earth2150.Mission` and `Earth2150.Scripting`, as the simulation had. Deadly Heat, back to back in one tree: whole map 66 → 93 FPS (process 8.8 → 5.6 ms), close up 62 → 80 FPS (10.6 → 7.8 ms), hash `FED8CB8D2BD7FB1F` in both. Loading a save fast-forwards at 11.2 game minutes per second (7-8.7 before). Breakpoints still work in the editor, but some locals show as optimised away.
- **Effect warm-up in games**: `CombatPresenter.WarmUp` spawns every effect of the factions on the map once, plus one of each missile body, out of sight below the first view while the level loads. It takes 45 effects in 230-380 ms. The menu's battle uses it too, which adds the missile bodies there. The combat presenter's worst tick in the measured battle stages went from 13-15 ms to 1-4 ms.
- **HUD tiles and bars redraw on change** (`HudTile`, `HudBar`): the deferred calls and redraws went from 1.9-2.3 to 0.2-0.4 ms per frame.
- **Less per-frame garbage**: cached parameter names in `EnvironmentController` and `FogOfWar`, the command line read once in `GameSession`, and Main's FPS label rebuilt only when it changes. Collections per 600-frame stage went from 12-15 to 4-6, with pauses of 26-45 ms instead of 61-71 at whole-map zoom and 12-13 instead of 32-36 close up.

Deadly Heat 3v3 at 20:00 (252 entities), the player's settings, fog on, army selected, clear weather, 1080p, uncapped. Before = the code before these changes, after = all of them; both builds ran twice, interleaved, on a quiet GPU:

| | before | after |
|---|---|---|
| whole map | 84-94 FPS, frame 10.6-11.9 ms, p99 16.7-19.9, process 6.0-6.8 | **114-115 FPS**, 8.7-8.8 ms, p99 13.3-13.4, process 3.8-3.9 |
| close up | 69-76 FPS, frame 13.2-14.6 ms, p99 20.5-23.5, worst 35-85, frames over 33 ms 1-3 | **106 FPS**, 9.4 ms, p99 13.1-14.6, worst 16-17, none over 33 ms |

The other scenarios after the changes:

- Egypt 4v4 at 20:00 (390 entities): 113 FPS at whole-map zoom and 208 FPS close up (after the fight there had moved on).
- Summer Bay from the start: 190-210 FPS.
- The menu battle: 130-180 FPS.
- `!211` with its base alongside: 200-225 FPS.

Checks: all tests, smoke 109 of 109, `--replay-selftest=600` on Summer Bay (60 + 63 checkpoints matched), QA `perf`, `menu` and `units,build` pass.

### Remaining hotspots

- **Large group orders**: one tick plans every unit's path, about 0.5-0.85 ms per cross-map path, so 80 units take 40-70 ms (41 ms for 80 base-to-base paths on Deadly Heat, `PathfindingLevelTests`). Faster options, such as one shared path per group, hierarchical search or spreading plans over ticks, would change paths and timing, so they need an agreed behaviour change. A tie-break towards deeper nodes saves only 1-4 % of the expanded cells on the real maps.
- **Presentation at 500+ entities**: the whole map now runs at about 100 FPS with 566 entities (see "Render scalability"). Of the 10 ms frame, the presentation loop over 566 views takes 2.7 ms, the animations 0.1 ms and render submission 2.4 ms. The rest goes to the HUD, overlays, effects, terrain and scenery. Next steps would be:
  - unit lights at night and in storms (see "Frame drops"): the glows, 2 flares and 2 beams per vehicle that move with it, cost about 2 ms per frame close up in a 250-entity battle, and the real lights another 1.5-2 ms. One MultiMesh per material for the glows, filled from the units' positions, would leave one instance per material instead of about 1,000. Where the real lights' cost goes needs a GPU profiler: most of it lies outside the viewport's measured CPU and GPU time;
  - views in far mode still carry their hidden part nodes. Their transforms propagate, but the renderer is no longer notified. Keeping only the far model in the tree would save the rest, but other systems hold references to those nodes (lights, effects, turrets);
  - MultiMesh for far units (one draw per type and colour) if armies grow well beyond 600;
  - pooled effect and projectile visuals. `EffectInstance` takes about 10 % of the managed frame time in big fights, and every new projectile instantiates its mesh. Even with the warm-up, a tick with many shots can spend 10-16 ms building effects in the menu's busy battle;
  - the first model of a unit type nobody built before (about 36 ms), and a selection change rebuilding the HUD panels (10-16 ms);
  - the main menu's first seconds, while its battle reads meshes and builds the computer players' catalogs on the main thread: a few frames of 30-90 ms.

  The game, AI, mission-script and format assemblies are JIT-optimised in editor runs too since 2026-10-22, as the simulation was.
- **AI**: per player over a 25-minute game, the snapshot phase takes about 0.35 s and defence 0.1-0.3 s. The first update after the start takes 70-130 ms (initialisation). On 256×256 maps a region relabel after a building change takes 20-30 ms in the update of the first player to refresh (`AiMap.Refresh`; later players copy it); an incremental relabel or one spread over ticks would remove these spikes (2026-10-21: Deadly Heat 3v3 AI p99 3.1 ms, max outside preemption 30 ms).
- **GC**: 20-40 gen0/1 collections per 5 game minutes, totalling 10-40 ms of pauses. No gen2 storms. In games a collection is usually a gen1 of 7-10 ms. Most of the garbage left in a battle comes from the simulation tick and the AI (20-40 KB per frame at about 110 FPS); the HUD's selection read adds 4-7 KB per frame.
