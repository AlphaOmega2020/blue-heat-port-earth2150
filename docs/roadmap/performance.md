# Performance

Part of the [roadmap](../ROADMAP.md).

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
# --diag-no-shadows, --diag-hide-models (every unit model hidden), --diag-hide-glows (headlight flares and beams hidden),
# --diag-no-glows and --diag-no-light-nodes (unit lights built without flares and beams or without real light nodes),
# --diag-max-lights=N (at most N real lights on; 0: built, never on), --diag-unit-lights=off (the options menu's switch),
# --diag-check-lights (the transform the flares and beams are drawn from against the engine's model transform, in the
# measured frames; the check adds to the process time, so such runs are not timed).
# A MEDIAN line per stage gives the medians of frame, process, drawing (start to end, the GPU wait included), GPU and
# render CPU time and the renderer's frame setup CPU time (setup: the updates of moved instances and lights, which the
# viewport's render CPU time leaves out), and a LIGHTS line the darkness, the lights' counts, the time the batches take to
# fill and hand over and the managed bytes that handing over allocates, averaged over the same frames as the MEDIAN line
# (only the bench times them; the game does not).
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

## Before and after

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

## What changed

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
- **Cell grid** (issue #36; it replaced the soft separation of units): who holds which cell is a flat array per layer, cleared through the list of the cells set. It is rebuilt from the units' state twice a tick, about 0.05 ms each time with 300 units.
- **AI** (`AiMap`): region labels are the pathfinder's own (`Pathfinder.Region`: one flood a movement class and grid version, shared by all computer players of a world, over the open steps in 8 directions since #108); a map copies them when the nav grid changed and keeps them while it does not. The AI's "map" phase dropped from 3.5-4.3 s to 0.25-0.5 s per player per game (measured with the map's own 4-neighbour flood shared between players; not measured again since #108).
- **Unit views** (`SimulationView`/`UnitView`):
  - turret mount yaws and the construction-site flag are read once instead of being looked up as metadata every frame;
  - transforms, health-bar ratio and position, and visibility are written only when they change. Each transform write re-propagates through the model's node tree;
  - views off screen skip model poses (tilt and bob, turrets) and transform writes, and their nodes are moved only when still on screen;
  - from camera heights of 90 and 180 cells, model poses and mesh animation are staggered to every second and third frame.
- **`MeshAnimation`**: visibility is asked only when a pose has to be applied, and poses wait while their unit view shows no detail.
- **Minimap**: unit dots are redrawn 10 times a second. The view footprint is a separate overlay redrawn every frame, and its terrain ray picks are cached per camera transform.
- **Fog of war**: the vision blend is vectorised (`Vector<byte>`) and skipped once settled. Projectile sync no longer allocates per frame.

## Render scalability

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
  - Process modes (the Esc menu, the hidden home base) still apply through `CanProcess`. The time is the world's (rendering.md, #112): on a pause no loop advances. The driver runs after the simulation view, which publishes that time.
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

## Frame drops (2026-10-22)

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

## Unit lights: where the cost goes (issue #22, 2026-11-12)

Deadly Heat 3v3 (6 Hard, 100k, fog off) at 20:00, held at night (`--time=22 --daynight=off`), in clear weather (`--weather=clear`), the player's settings (1080p, MSAA 4× + SMAA, SSAO, high shadows), on a laptop with an RTX 4060 Laptop GPU: the visual benchmark above with `--skirmish=_Skirmish21;money=100000;fog=0;p0=hard/LC/0/1;…` (the six slots as in the headless run), `--warp=1200 --frames=1500` and the variant's flags. 378 rigs: 790 flares and beams, 365 real lights, 40 of them on. Every variant ran five times, interleaved, 1,500 frames per stage; the times are the medians over the runs of each run's median (`MEDIAN` line), the draw calls the medians over the runs of each run's average (`FRAME` line; the `MEDIAN` line has none). The storm at night is the same run with `--weather=storm` instead of `--weather=clear` (lights on and option off), in the same rounds. Every run printed the same state hash.

On this machine the frame time cannot show a difference of a millisecond: the picture goes to the screen through the integrated graphics, so frame times settle on whole periods of the display (6.9, 8.3, 16.7 ms) whatever the work. The figures below are the parts of the frame that do not wait for the screen: the frame's process time, the viewport's render CPU time and the GPU time. The time from the start to the end of drawing is not among them: it holds both the renderer's own work (updates of moved instances and lights) and the wait for the GPU and the display, and the timer alone cannot split them (the renderer's setup time, measured after the batching, is under "The renderer's own setup" below). With the lights batched its median rose by 0.19 ms close up (3.27 to 3.46) and fell by 0.31 ms at whole-map zoom (5.71 to 5.40), probably because it fills the frame up to the display's period; the whole frame, which contains everything, rose on average by 0.31 ms close up (6.15 to 6.46) and 0.15 ms at whole-map zoom (9.64 to 9.79). Before the batching no drawing medians were taken across the series; a single run gave lights on 3.32 against option off 2.99 close up, 5.15 against 5.32 at whole-map zoom.

| ms per frame | process close | render CPU close | process whole map | render CPU whole map | draw calls whole map |
|---|---|---|---|---|---|
| lights on | 3.39 | 1.78 | 4.77 | 2.58 | 1,318 |
| option off | 2.95 | 1.62 | 4.19 | 2.02 | 846 |
| no flare or beam nodes | 3.43 | 1.72 | 4.42 | 2.03 | 847 |
| no real light nodes | 2.98 | 1.65 | 4.67 | 2.56 | 1,318 |
| neither | 3.00 | 1.66 | 4.21 | 2.03 | 840 |
| real lights built, none on | 3.15 | 1.70 | 4.51 | 2.52 | 1,300 |

- **GPU** (`--gpu-profile`, one run each, close up): 5.38 ms with the lights, 5.08 without; the opaque pass takes 0.24 ms more (the 40 lights in the clusters) and the transparent pass 0.06 ms more (flares and beams). At whole-map zoom no difference shows (8.55 against 8.80). The GPU medians of the series differ by less than their spread (close 6.23 against 6.24).
- **The flares and beams** cost render CPU: about 470 draw calls at whole-map zoom, 0.55 ms. Close up their nodes moving with the units cost nothing measurable in the process time (lights on 3.39 against no flare or beam nodes 3.43); at whole-map zoom the pairs show 0.35-0.46 ms more with them (4.77 against 4.42, 4.67 against 4.21), within the spread of this series.
- **The real lights** cost process time: about 0.4 ms close up (lights on 3.39 against no real light nodes 2.98 and neither 3.00), of it about 0.15 ms from the nodes existing (built, none on: 3.15) and about 0.24 ms from switching the 40 on, all within the spread of a few tenths. At whole-map zoom the pairs disagree (lights on 4.77 against no real light nodes 4.67; built, none on 4.51 against no real light nodes 4.67), so no split can be read there. On the GPU they cost the 0.24 ms above.
- **In all**: about 0.9 ms per frame close up (process 0.44, render CPU 0.16, GPU 0.3) and 1.1 ms at whole-map zoom (0.58 and 0.56). A storm at night measured 1.1 and 2.3 ms; its GPU medians (0.67 and 0.73 ms more) lie within the spread of the clear runs.

These are about a quarter of the 4-6 ms measured on 2026-10-22, which were taken before the optimised assemblies of "Frame drops" and on another machine, from frame times.

**Flares and beams batched** (issue #22): two MultiMeshes, one for the flares and one for the beams, filled every frame (`UnitLights`, `GlowBuffer`; rendering.md). The real lights stay nodes on the models. The same series, five rounds, on a quieter machine:

| ms per frame | lights on | option off | difference | before |
|---|---|---|---|---|
| close: process / render CPU / GPU | 2.50 / 1.38 / 5.45 | 2.28 / 1.31 / 5.17 | 0.22 / 0.07 / 0.28 | 0.44 / 0.16 / 0.3 |
| whole map: process / render CPU / GPU | 3.64 / 1.59 / 8.86 | 3.33 / 1.57 / 8.82 | 0.31 / 0.02 / 0.04 | 0.58 / 0.56 / about 0 |
| whole map: draw calls | 835 | 835 | 0 (two batches; the averages round them away) | about 470 |

- **In all**: about 0.6 ms per frame close up and 0.4 ms at whole-map zoom; these sums cover process, render CPU and GPU only (with the renderer's setup, measured in the next series, about 0.6 and 0.5 ms, below). A storm at night, close up: process +0.02, render CPU -0.01, GPU +0.25; whole map: process +0.34, render CPU +0.01, GPU -0.01 (the GPU within the spread). Filling the batches takes 0.10 ms per frame at whole-map zoom (790 flares and beams of 380 units) and 0.03 ms close up; handing them to the renderer 0.03 ms.
- **The renderer's own setup** (`RenderingServer.GetFrameSetupTimeCpu`, the `setup` field of the MEDIAN line: its CPU work before the viewports are drawn, with the updates of moved instances and lights that the viewport's render CPU leaves out), measured in a second series of five rounds after the review fixes: 0.41 ms with the lights against 0.16 ms without close up, 0.55 against 0.41 at whole-map zoom (a storm at night: 0.43 against 0.18 and 0.58 against 0.46). With it, every part the frame spends on the lights in that series: close up process +0.11, render CPU +0.03, setup +0.25, GPU +0.19, about 0.6 ms; whole map +0.34, +0.05, +0.14, +0.01, about 0.5 ms; a storm at night about 0.6 and 0.4 ms. The rest of the drawing interval is mostly the wait for the GPU and the display, plus renderer work the lights do not change. Handing the batches over allocates nothing on the managed heap (0 bytes per frame in every run, LIGHTS line).
- **The arithmetic**: written with Godot's `Transform3D` and `Basis` operators, the same filling took 1.0 ms per frame at whole-map zoom, ten times what the same loop takes in a test outside the engine; worked out on the components (`TransformMath`, `GlowBuffer.Add`) and with each unit's model transform composed only after it changed, it takes 0.10 ms. Why the operators are that slow inside the game was not found.
- **Checks**: the transform the flares and beams are drawn from matches the engine's model transform in every view of every measured frame (`--diag-check-lights`, 280,000 view frames, largest difference below 0.000001); on the Deadly Heat close-up the flares matched a screenshot of the code before the change, and the beams first drew visibly dimmer (MultiMesh instances get their normals turned by the instance basis, not its inverse transpose, and the beams' basis is scaled unevenly) and match it again after the correction in the beam shader (2026-11-12); every run printed the same state hash. The mirror check and the screenshots ran on the Deadly Heat skirmish only: the campaign transporter and the tunnel lift, which write the view after it is presented, were not exercised, and fog, platoon lights and tunnels at night were not checked in a window.
- **Sorting**: each batch is one transparent object, sorted by the centre of its bounding box, so against the alpha-blended smoke (`blend_mix` effects, priority 0) it could switch between drawn over and under it as the camera moves. The batches have render priority 0 with a sorting offset of 1000: they draw after the alpha-blended effects (whose offsets are hundredths) and the rain and snow, under the overlays at priority 1 and above (selection rings, HUD marks on the ground) and before fog of war (98) and the weather pass (99). A light behind smoke is therefore not dimmed by it (before, each flare was sorted on its own). This is the owner's choice (2026-11-12): one MultiMesh cannot be sorted per instance, so either order changes the look in one case, and drawing under the smoke would dim every light standing in front of it, the more frequent case near a fight. Not checked against smoke in a window.

## Effect and projectile pools (2026-11-12, issue #23)

Before, the combat presenter built every effect, stand-in flash and beam and projectile visual when a shot needed it and freed it afterwards. In the menu's busy battle that was 350-980 builds per 10 s: 130-460 ms in building the nodes, materials, lights and particles and 30-80 ms in adding them to the tree. A build usually took 0.2-0.8 ms (a rocket about 0.75 ms), but at times one took 10-31 ms (kill explosions, the plain flash about 15 ms every time) without a garbage collection, and frames with 6-24 builds took 5-9 ms. One to nine frames per 10 s spent more than 5 ms building, the worst 12-42 ms.

Now they come from pools (`Effects/EffectPool.cs`, `Effects/KeyedPool.cs`, `World/CombatPresenter.Pools.cs`):

- An effect is pooled by its mesh and whether it has lights and sparks; a flash by its blending; a projectile visual by its missile's mesh, its exhaust and its trail (a tracer's material follows the weapon's colour, one shared material per colour). A free one stays a hidden child of the presenter with processing off. A finished effect goes back by itself once its sparks have died out; its holder (a tracked beam) keeps the number of returns it got it with and lets go when that changes.
- While a level loads, the warm-up builds a reserve per key, sized from the most at once in the menu's battle: shots and impacts 28, missile bodies 16, kill explosions 4, flashes 8, plain beams 4. Estimated, not measured like these: every part of an impact's explosion at the shot reserve (28), the rockets' smoke trails 24 per trail key (they linger for their puffs' lifetime after the rocket is gone) and the explosions' smoke 4 per smoke key. Every presenter has its own pools, so in a campaign mission the home base's presenter (`CampaignWorlds`) builds its reserve too, for the factions in the base. One effect of each key and one missile body of each kind (with its rocket trail) are shown below the ground until a frame has been drawn, so their shaders compile; the explosions' smoke emitters and the other reserved trails are only built and parked, not shown (they use the same sprite-particle shader as the shown trail, but a puff mesh with the other blending compiles at its first use); the reserved flashes (8 per blending) and plain beams (4) are all played there too. Then they go to the free ones, before the next tick's shots at the latest, except the shown rocket trail: it goes back only once its puffs' lifetime has passed. In the menu that happens when the battle is shown, because the presenter is disabled until then; in the home base, hidden until switched to, its first tick (the mission's warm-up has compiled the shaders).
- Not pooled: effects on a unit's view (the shield bubble, the disabled sparks), effects of the other presenters (super weapons, stealth, works, HUD), including the super-weapon presenter's puff emitters: one per missile in flight, built once when the missile appears, on its first live frame: none while its world is hidden or a save fast-forwards (`SuperWeaponPresenter.BuildTrail`; not per puff or per frame), moved with it, and freeing itself once its last puffs have faded after the missile is gone; the impacts' standing smoke is one emitter per impact that frees itself. The combat presenter's own puff emitters (rocket trails, explosions' smoke) are pooled in `World/CombatPresenter.Trails.cs`, keyed by puff, rate, speed, lifetime and rise (trails) or puff and Smoke entity (smoke).
- `--no-effect-pool` builds and frees per spawn (A/B in one build; its warm-up spawns each rocket's exhaust and trail and each impact's standing smoke once, so the shaders compile there too); the flash sphere, beam cylinder, tracer capsule and one tracer material per colour are shared in both modes. A flash built per spawn (the other presenters, the HUD, or this switch) gets a light only when it is lit, as before; a pooled one has its light from the start, hidden when unlit. `--frame-probe` prints an `EFFECT POOL` line per window: the spawns, the worst frame's spawn time, frames over 5 ms, and the pools' counts.

The menu's battle (`_Skirmish4`, ED×3 and UCS, seed 2150), three interleaved pairs of 120 s, 12 windows each:

| | without pools | with pools |
|---|---|---|
| worst frame's spawn time per window | 2.2-42.0 ms | 0.2-2.8 ms |
| frames over 5 ms per window | 0-5 | 0 |
| effects built after the warm-up | every spawn | 0-10 per run |
| effect warm-up while loading | 269-383 ms | 553-652 ms |
| nodes | 1,750-2,600 | 6,600-7,100 |

The spawn time is the time a frame spends taking or building effects, flashes, beams and projectile visuals (`AddTiming`), which is what issue #23 is about ("busy ticks still spend 10-16 ms creating effects"). Updating the effects that play is not in it: it is listed under "Remaining hotspots". Process time per frame stayed the same (2.2-3.9 ms in quiet windows with or without pools). The GPU time moved between about 7.5 and 17 ms with the director's shots in both modes; the hidden instances showed no cost there.

Checks: all tests (but the two that need a German installation, issue #20), smoke 109 of 109, `--replay-selftest=600` on `_Skirmish8` passed, QA `menu` and `units` pass. After the review fixes (2026-11-17: the home base warmed, the warm-up's flashes and beams given back after the first frame, stacks sized to the cap): all tests, QA `campaign` for ED 73 of 73 (the base's presenter warmed: 19 effects in 62-71 ms) and QA `menu` 14 of 14.

## Remaining hotspots

- **Large group orders**: one tick plans every unit's path, about 0.5-0.85 ms per cross-map path, so 80 units take 40-70 ms (41 ms for 80 base-to-base paths on Deadly Heat, `PathfindingLevelTests`). Faster options, such as one shared path per group, hierarchical search or spreading plans over ticks, would change paths and timing, so they need an agreed behaviour change. A tie-break towards deeper nodes saves only 1-4 % of the expanded cells on the real maps.
- **Presentation at 500+ entities**: the whole map now runs at about 100 FPS with 566 entities (see "Render scalability"). Of the 10 ms frame, the presentation loop over 566 views takes 2.7 ms, the animations 0.1 ms and render submission 2.4 ms. The rest goes to the HUD, overlays, effects, terrain and scenery. Next steps would be:
  - views in far mode still carry their hidden part nodes. Their transforms propagate, but the renderer is no longer notified. Keeping only the far model in the tree would save the rest, but other systems hold references to those nodes (lights, effects, turrets);
  - MultiMesh for far units (one draw per type and colour) if armies grow well beyond 600;
  - the effects that are playing: building them is pooled now (see "Effect and projectile pools"), but updating them (`EffectInstance`, every record's shader parameters every frame) takes 0.6-1.5 ms per frame on average and up to 10 ms in a frame of the menu's busy battle;
  - the first model of a unit type nobody built before (about 36 ms), and a selection change rebuilding the HUD panels (10-16 ms);
  - the main menu's first seconds, while its battle reads meshes and builds the computer players' catalogs on the main thread: a few frames of 30-90 ms.

  The game, AI, mission-script and format assemblies are JIT-optimised in editor runs too since 2026-10-22, as the simulation was.
- **AI**: per player over a 25-minute game, the snapshot phase takes about 0.35 s and defence 0.1-0.3 s. The first update after the start takes 70-130 ms (initialisation). On 256×256 maps a region relabel after a building change takes 20-30 ms in the update of the first player to refresh (`AiMap.Refresh`; later players copy it); an incremental relabel or one spread over ticks would remove these spikes (2026-10-21: Deadly Heat 3v3 AI p99 3.1 ms, max outside preemption 30 ms).
- **GC**: 20-40 gen0/1 collections per 5 game minutes, totalling 10-40 ms of pauses. No gen2 storms. In games a collection is usually a gen1 of 7-10 ms. Most of the garbage left in a battle comes from the simulation tick and the AI (20-40 KB per frame at about 110 FPS); the HUD's selection read adds 4-7 KB per frame.
