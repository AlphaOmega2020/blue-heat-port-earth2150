# Blue Heat Port: roadmap

Goal: a modern reimplementation of *Earth 2150: Escape from the Blue Planet* in Godot 4.7 (C#), with a modern camera and controls, much further zoom, and support for upgraded Blender models. The remake contains no original assets. It reads them at runtime from the player's own installation (GOG/Steam), like OpenRA/OpenE2140.

The roadmap is split by area. Each file has the status of its area (what works, how, and the evidence from the
original) and the area's detailed sections. Code comments that cite a part by name (e.g. "docs/ROADMAP.md,
Two-world campaign" or "Ore deposits") find its file in the table below: a section by its link, a status entry
by the topics under Contents.

| File | Contents | Sections |
|---|---|---|
| [Architecture](roadmap/architecture.md) | Project layout, key decisions, format coverage against the GOG install | [Architecture](roadmap/architecture.md#architecture), [Format coverage](roadmap/architecture.md#format-coverage) |
| [World and rendering](roadmap/rendering.md) | Models, terrain, levels, animation, effects, fog of war, ore deposits, day and night, weather visuals, remaster, texture upscaling, the landscape beyond the map edge | — |
| [Simulation](roadmap/simulation.md) | Deterministic simulation, pathfinding and movement, naval play, combat model, unit behaviour, experience, mines, stealth, teleporters, repair and supply, refits, underground, builder works, platoons | — |
| [Economy, production and research](roadmap/economy.md) | Ore, mines, harvesters, production and construction, building footprints, research in the simulation, power | [Economy and production](roadmap/economy.md#economy-and-production) |
| [Campaign and mission scripts](roadmap/campaign.md) | Mission scripts, campaign progression, mission playability, the ECO script runtime, the two-world campaign: what holds for every faction | [Faction campaigns](roadmap/campaign.md#faction-campaigns), [Two-world campaign](roadmap/campaign.md#two-world-campaign) |
| [ED campaign](roadmap/campaign-ed.md) | The ED campaign's base, buildings, evacuation and end, and its missions with their own needs | [Missions](roadmap/campaign-ed.md#missions) |
| [UCS campaign](roadmap/campaign-ucs.md) | The UCS campaign's base, buildings, evacuation and end, and what is recorded about its missions | [Missions](roadmap/campaign-ucs.md#missions) |
| [LC campaign](roadmap/campaign-lc.md) | The LC campaign's base, buildings and evacuation, the hero, the deadline, its missions with their own needs | [The hero](roadmap/campaign-lc.md#the-hero), [End of the campaign](roadmap/campaign-lc.md#end-of-the-campaign) |
| [Audio and video](roadmap/audio-video.md) | Music and video conversion, voices, the original's films and HUD instruments | — |
| [Interface, menus and languages](roadmap/interface.md) | Camera and selection, command HUD, menus, texts and UI languages, hotkeys, the original's game flow, the unit designer, platoons, end-of-game statistics, research window and interface tabs | [End-of-game statistics](roadmap/interface.md#end-of-game-statistics), [Research window and interface tabs](roadmap/interface.md#research-window-and-interface-tabs) |
| [Computer players](roadmap/ai.md) | Skirmish computer players (also their platoons) and the simulation's support for them | — |
| [Super weapons and weather](roadmap/super-weapons-and-weather.md) | ED missile silos, UCS plasma cannons, LC weather control, anti-missile defence; how weather affects play | — |
| [Diplomacy](roadmap/diplomacy.md) | Alliances, neutrality, gifts of credits and vehicles, chat targets, the computer players' answers | — |
| [Balance](roadmap/balance.md) | Balance runs, the combat model checked against the executable, weapon range and line of fire, experience, banners and mines, unit behaviour | [Combat model checked against the executable (2026-10-22)](roadmap/balance.md#combat-model-checked-against-the-executable-2026-10-22), [Weapon range, line of fire and shots on screen (2026-10-22)](roadmap/balance.md#weapon-range-line-of-fire-and-shots-on-screen-2026-10-22), [Experience, banners and mines (2026-10-22)](roadmap/balance.md#experience-banners-and-mines-2026-10-22), [Unit behaviour as the original's unit scripts (2026-10-22)](roadmap/balance.md#unit-behaviour-as-the-originals-unit-scripts-2026-10-22) |
| [Saves, replays and multiplayer](roadmap/saves-and-multiplayer.md) | Save games and replays, the lockstep multiplayer prototype | — |
| [Running, release and QA](roadmap/running-and-qa.md) | Build and run commands, debug helpers before release, the release build and installer, the QA driver | [Running](roadmap/running-and-qa.md#running), [Before release](roadmap/running-and-qa.md#before-release), [Release build and installer](roadmap/running-and-qa.md#release-build-and-installer), [QA](roadmap/running-and-qa.md#qa) |
| [Performance](roadmap/performance.md) | Simulation, AI and frame-time benchmarks and their commands, render scalability, frame drops, remaining hotspots | [Before and after](roadmap/performance.md#before-and-after), [What changed](roadmap/performance.md#what-changed), [Render scalability](roadmap/performance.md#render-scalability), [Frame drops (2026-10-22)](roadmap/performance.md#frame-drops-2026-10-22), [Remaining hotspots](roadmap/performance.md#remaining-hotspots) |

## Milestones

1. **M0 Foundation** (done): repo, WD/TEX/MSH readers, probe tool, Godot project, modern RTS camera, model gallery.
2. **M1 World viewer** (done): LND terrain, MIS objects, water, the underground layer, original levels loading, and a camera that goes from close-ups to whole-map views.
3. **M2 Units move** (mostly done): selection, control groups, orders, A* with passability, turret traverse. Still open: movement classes (hover, air, water, walkers), walker and track animations, unit collision avoidance, and the `TrackId`/`DustId` effects.
4. **M3 Combat** (core done): weapons from PAR, projectiles, damage, armour, auto-engagement, fog of war. Still open: original effect meshes (in progress), wrecks (`DestructedId`), and faction balance (see [Balance](roadmap/balance.md#balance)).
5. **M4 Economy** (core done in the sim): harvesting, power, production, construction. Still open: the command UI (in progress), construction-stage visuals, research tree, space-station resource shipping, and choosing the shield generator in the designer (production fits the best researched one automatically).
6. **M5 Scripts** (mission scripts and the two-world campaign done): the ECO interpreter and mission runtime work, and the home base runs for the whole campaign, on its own between missions and as a second world next to every campaign mission (see [Two-world campaign](roadmap/campaign.md#two-world-campaign)):
   - stage 1, research and design: done;
   - stage 2, the base world running alongside the mission with switching (bar, world map, key), saves, replays and the base carried between missions: done;
   - stage 3, transfers between the worlds (landing zones, unit flights, the LC hero, resource shipments, space port launches, the base script's verdict) replacing the stand-ins in campaign play: done;
   - stage 4, tests (then 5 simulation, 3 mission), the replay self-test in campaign missions and the QA `campaign` scenario with switches, a flight and an alert: done;
   - stage 5, the carried base's ground (terraforming, tunnels, entrances, bridges and works), the base's underground view, credits on the transporter ("5000 ein/aus", "Zur Basis / Zur Mission"), the transporters on screen with "Restzeit", and the alert and key fixes: done. The enemy bases of codes 2/3 are not used by any original script (see [Two-world campaign](roadmap/campaign.md#two-world-campaign));
   - stage 6, the original's transporter (one per player, read from the executable: boarding, "Zur Mission / Zur Basis", "Entladen", "5000 ein/aus" up to 5000, "Transporter rufen", the active landing zone, a new one when shot down) as the default, with the per-flight model as the option "Automatisch": done (where a new one comes and what a mission's end does with it: #127);
   - stage 7, the original's campaign flow (read from the executable): the campaign starts in its base and lives there, the globe starts each mission next to the running base, after the debriefing the player is back in the base, which ran on; saves, quick saves and replays in both states; the original's end question with the secured area's resources, "Missions-Ende" save and restart questions; the campaign page as the entry point: done;
   - optionally running the original unit-behaviour scripts;
   - the computer-player AI follows the original's configuration scripts (done 2026-10-21: `aiplayers\*.eco` run with the interpreter on `LoadScript` and for skirmish slots; feature bits, platoons, ship platoons, attack frequency and Hard's pauses, production limit, preference list, money top-up; see the skirmish computer players above).
7. **M6 Modern UI** (done): minimap, command HUD, menus with options, localisation from `.lan`, rebindable hotkeys. Possible later: mouse buttons as bindings, gamepad support.
8. **M7 Audio** (mostly done): effects, unit voices and advisor messages, and music and cutscenes after the one-time conversion. Still open:
   - advisor triggers for transporters and resource fields (artefacts: done 2026-10-22; platoons: done 2026-10-24, [interface.md](roadmap/interface.md));
   - the original's rule for picking a TALK variant group;
   - voice options on the options page;
   - managed MP2/MPEG-1 decoding, to drop ffmpeg.
9. **M8 Asset upgrades** (in progress): the glTF override loader and the in-engine remaster of the original assets are done (PBR maps derived from the original textures, terrain relief, detail and seam blending, water and lava, screen-sized overlays, anti-aliasing). Still open:
   - snow does not settle on units and buildings yet (they only turn wet and glossy in rain);
   - Blender workflow docs, and high-res textures beyond the upscaling option (done: units, buildings, scenery and terrain at 2× with waifu2x, Real-ESRGAN or RealSR, the player colours with waifu2x; open: effects, the player colours with the other two, tunnels, interface);
   - lake edges where the LND data ends a lake on ground below its level still show steps (softened by the edge fade).
10. **M9 Multiplayer** (save games, replays and a lockstep prototype done): save/load and replays work through the command log with state-hash checkpoints, and network games run in deterministic lockstep with a lobby, chat (to all, allies, neutral players or one player) and desync detection (see above; tested on loopback); alliances change during the game and allies give each other credits and units ([Diplomacy](roadmap/diplomacy.md#diplomacy)). Still open:
    - LAN tests between two machines, rejoining, host migration, a collective pause, a computer player for a player who left;
    - state snapshots, so that saves survive simulation changes and load instantly;
    - seeking backwards in replays.
