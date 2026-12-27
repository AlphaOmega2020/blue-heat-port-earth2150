# To do

Open work on Blue Heat Port, in this order: features, performance, multiplayer, then mod ideas. Each point is a GitHub issue; tick it off and discuss it there. What already works, and the goal of parity with the original: [FEATURES.md](FEATURES.md). Code rules: [CONTRIBUTING.md](CONTRIBUTING.md).
Architecture, status and every finished feature with its evidence are in [docs/ROADMAP.md](docs/ROADMAP.md).

Labels: `features`, `performance`, `multiplayer` and `mods` sort the issues by area; `bug` marks known bugs, `from-original` something the original had that the port still lacks.

## Features

### Controls

- [#1](https://github.com/N2Devil/blue-heat-port-earth2150/issues/1) Alternative control scheme as an option (right button and both buttons: done with the original mouse scheme, #76; left: middle-button pan, numpad)
- Lost Souls' `interface.ReverseMouse` (swap the left and right buttons for the whole game; LostSouls.exe 0x684270): issue to open
- [#2](https://github.com/N2Devil/blue-heat-port-earth2150/issues/2) Tutorial texts for the new controls
- [#39](https://github.com/N2Devil/blue-heat-port-earth2150/issues/39) All controls rebindable, including the mouse

### Finish features started on 2026-10-22

- [#3](https://github.com/N2Devil/blue-heat-port-earth2150/issues/3) Finish: stealth, detection and the teleporter
- [#4](https://github.com/N2Devil/blue-heat-port-earth2150/issues/4) Finish: building shields, building upgrade dialog, power network, HQ automation
- [#5](https://github.com/N2Devil/blue-heat-port-earth2150/issues/5) Finish: Original / Blue Heat Port play-style switch (it must also hand its rules to the simulation, which no game sets yet: repair step, Profi default, computer alliances, night sight; the solar day and night is no rule any more but always on, since 2026-12-02), original key layout, Shift queue
- [#7](https://github.com/N2Devil/blue-heat-port-earth2150/issues/7) Finish: mods and custom maps, cutscene archive

### From the original, still missing

- [#9](https://github.com/N2Devil/blue-heat-port-earth2150/issues/9) Fog of war as the original's "fog box"
- [#176](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/176) Under the fog: the placement preview's height and picked cell, the tunnel-digging preview, and what a tunnel entrance's preview says of the cells below, still follow the map as it is
- Ship platoons for the computer players (the navy is still ordered ship by ship; issue to open)
- The advisor's message when a world cannot pay its share of research (the original's 0x4CB420, codes 4 and 5; issue to open)
- [#11](https://github.com/N2Devil/blue-heat-port-earth2150/issues/11) Map editor
- [#83](https://github.com/N2Devil/blue-heat-port-earth2150/issues/83) Super missiles' and meteors' area hits as a wave (the rest of #80)
- [#211](https://github.com/N2Devil/blue-heat-port-earth2150/issues/211) Movement on cells, the rest: aircraft slowed by strong wind, a limit on route planning per tick, workers waiting instead of stopping short
- [#66](https://github.com/N2Devil/blue-heat-port-earth2150/issues/66) Aircraft over bridges and tall scenery (and walls, UCS building sites): the height bands they take, as buildings' already do
- [#68](https://github.com/N2Devil/blue-heat-port-earth2150/issues/68) Supply and harvest routes, the corners left from #6: digging only on the surface, aircraft routing around taken cells on the way to a pad, the computer player's wave staging while a member rearms, empty supply trips behind an unpaid request
- [#84](https://github.com/N2Devil/blue-heat-port-earth2150/issues/84) Anti-missile weapons as in the original: SDI's hit after `TimeOfShoot`, the anti-rocket's own flight (the rest of #80)
- [#91](https://github.com/N2Devil/blue-heat-port-earth2150/issues/91) The weapons' give-up timer: a weapon that has not fired for its `ReloadDelay` + 100–200 ticks drops its target (0x44F706; the rest of #89)
- [#85](https://github.com/N2Devil/blue-heat-port-earth2150/issues/85) Aircraft in the line of fire: the trace meets an aircraft the line passes within half a cell of, as the original's point test does (the rest of #80)
- [#94](https://github.com/N2Devil/blue-heat-port-earth2150/issues/94) Units and buildings destroyed as in the original: the destruction effect's parts with their delays, directions and distances, flying debris with smoke trails, fires and smoke columns through their phases, the building sinking (the rest of #93)
- [#44](https://github.com/N2Devil/blue-heat-port-earth2150/issues/44) Building placement, the rest: a tunnel entrance's plan shown underground as well
- [#189](https://github.com/N2Devil/blue-heat-port-earth2150/issues/189) ED builders: a started site goes on building after the builder leaves, as UCS's do since #99 (to check in the running original first)
- [#191](https://github.com/N2Devil/blue-heat-port-earth2150/issues/191) UCS buildings with built-in equipment (UCSBST, UCSBBT, UCSBSD, UCSBFO, UCSBSH) take the equipment's build time on top of their own, as every building's `BuildTicks` do; the original takes the building's own (0x42AD00)
- [#109](https://github.com/N2Devil/blue-heat-port-earth2150/issues/109) UCS air harvesters land to dig, as in the original, and then play their drilling animation
- [#122](https://github.com/N2Devil/blue-heat-port-earth2150/issues/122) Self-lit surfaces (building windows and lamps, engine glow, meteors) keep their brightness at night, as in the original
- [#222](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/222) Building lamps' pools light the meshes at half strength, the ground plus the pool is limited, tunnels get the 5 × 5 stamp and only the lamps of the building's mask light, as in the original (the pools themselves: #220)
- [#135](https://github.com/N2Devil/blue-heat-port-earth2150/issues/135) The arm of the supply transporters (ED, UCS and LC) moves while they hand over ammunition
- [#214](https://github.com/N2Devil/blue-heat-port-earth2150/issues/214) Ranges and shots count the height aircraft really fly at (on level ground 1.75 cells more than they count now)
- [#215](https://github.com/N2Devil/blue-heat-port-earth2150/issues/215) Landing and take-off take the original's time: a climb by its height, and a take-off with a way to go climbs on along it
- [#105](https://github.com/N2Devil/blue-heat-port-earth2150/issues/105) Enemy units can be clicked to see their information
- Builders, the rest of #56: flattening from the eight cells around the cell (the port still reaches two cells), and the working angle for tunnel digging, trenches and flattening (issue to open)
- [#127](https://github.com/N2Devil/blue-heat-port-earth2150/issues/127) A new transporter comes only to the home base, and a mission's end brings the one in the mission area or in flight home at once, or loses it with everything on board when the home base has no active landing zone
- [#213](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/213) The original's camera limit and minimap crop at the map's border (the camera's target stays inside the margin, 0x5FA7B0, 0x7510A0; the minimap draws only what lies inside it, 0x569DE0, 0x569F30; the port's camera and minimap are unchanged; see docs/roadmap/simulation.md "Passability")
- With the original's unit limit on, a unit whose value counts keeps counting on board the transporter and in the other world (inferred); the port counts each world on its own and frees the value when the unit boards (issue to open)
- The evacuation news clips at the original's launches: 10, 30, 50, 70 and 90 (LC 5, 15, 25, 35 and 45) instead of 20, 40, 60, 80 and 100 (LC 10, 20, 30, 40 and 50) (issue to open)
- The home base's verdict on the campaign (evacuation paid, space port or LC hero lost, the deadline for ED and UCS) ends the campaign at once during a mission too; the port waits for the mission's end, after a lost mission until the defeat is accepted (issue to open)
- The port's own deadline check at a mission's end (3,000,000 ticks, all factions): the original has none, only the base script's report timer ends the campaign, at 3,150,000 ticks for ED and UCS and never for LC (issue to open)
- The campaign's end when no mission is left: the original goes on, and from then on also loses the campaign when the launched money, the base's credits and the credits in the space port's store together fall short of the target; the port decides at the mission's end, after its other checks, by whether a mission of the final chapter was accomplished (issue to open)

### Interface and look

- [#224](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/224) The command card takes less of the screen with combat units selected
- [#225](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/225) The rest of the in-game interface follows the interface size
- [#226](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/226) The left side of the interface moves to the corners: message history top left, panel tabs bottom left
- [#229](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/229) The right side of the interface moves to the corners: minimap top right, command card bottom right
- [#230](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/230) A check that the design being edited survives a new build of the interface
- [#228](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/228) Network games: a malformed text from another player can raise an error, and a received chat line has no length limit
- [#106](https://github.com/N2Devil/blue-heat-port-earth2150/issues/106) Daylight a little too bright; a building's exit marks hard to see by day (the day is fitted to the original on four pairs; open: the exit marks on light ground against the original)
- [#183](https://github.com/N2Devil/blue-heat-port-earth2150/issues/183) The transport centre's destination (the original's building command 0xFB for its type; no reader of it found yet; the rest of #182)
- [#184](https://github.com/N2Devil/blue-heat-port-earth2150/issues/184) Fire at the ground for buildings: the original hands a point to each of a building's four cannons (building command 9, 0x424100); the port's Ctrl+click fires units only (the rest of #182)
- [#185](https://github.com/N2Devil/blue-heat-port-earth2150/issues/185) The order click on an enemy with a tower selected (both mouse schemes: the original's left click, the modern right click) orders the tower's attack (the rest of #182)

### Known bugs

- [#15](https://github.com/N2Devil/blue-heat-port-earth2150/issues/15) Edge scrolling in windowed mode and in the editor's embedded game view
- [#16](https://github.com/N2Devil/blue-heat-port-earth2150/issues/16) Buildings handed over by mission scripts lose shield and energy state
- [#17](https://github.com/N2Devil/blue-heat-port-earth2150/issues/17) Research tree: the leftmost column can be cut off
- [#18](https://github.com/N2Devil/blue-heat-port-earth2150/issues/18) AI fires all its weather control centres at the same target
- [#59](https://github.com/N2Devil/blue-heat-port-earth2150/issues/59) Players' sides guessed from their units at the start: headquarters automation, saves, effect warm-up and the replay viewer when a game starts without units; the campaign's side for the interface
- [#71](https://github.com/N2Devil/blue-heat-port-earth2150/issues/71) Passengers' state is missing from the state hash while they are aboard a transporter
- [#72](https://github.com/N2Devil/blue-heat-port-earth2150/issues/72) Repair units take vehicles of neutral players, not only own and allied ones (the original's rule to check first)
- [#73](https://github.com/N2Devil/blue-heat-port-earth2150/issues/73) Vehicle lights on automatic stay off underground by day
- [#74](https://github.com/N2Devil/blue-heat-port-earth2150/issues/74) A unit given to another player by a script loses its behaviour settings (lights, modes)
- [#145](https://github.com/N2Devil/blue-heat-port-earth2150/issues/145) Transporters per flight: units that land in the mission area in the 2.5 seconds between its end and the debriefing are lost
- [#146](https://github.com/N2Devil/blue-heat-port-earth2150/issues/146) A unit a mission script gave to the player counts as dead once it boards a transporter (ED 215 is lost, UCS 142 fails its second goal)
- [#154](https://github.com/N2Devil/blue-heat-port-earth2150/issues/154) A damaged command still breaks a game when it is loaded or carried out: a missing builder list, a damaged campaign base restored halfway, a pending command without a type
- [#217](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/217) A damaged save can place units far off the map: the game freezes or stops with an error
- [#218](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/218) An aircraft on attack runs finishes its old way before it attacks a new target
- [#173](https://github.com/N2Devil/blue-heat-port-earth2150/issues/173) A laser-heated unit loses its glow on the far model made while it is hot (read from the code, to be confirmed in a run)
- Platoons of the computer players moving in opposite directions through a one-unit lane block each other for a while (issue to open; see docs/roadmap/ai.md)
- [#186](https://github.com/N2Devil/blue-heat-port-earth2150/issues/186) A vehicle's ordered attack target is not in the state hash (buildings' is since #182)
- [#192](https://github.com/N2Devil/blue-heat-port-earth2150/issues/192) A jammed member of a platoon takes the orders given to its whole platoon
- [#193](https://github.com/N2Devil/blue-heat-port-earth2150/issues/193) QA `assist`: the check "right click on a refinery resumes harvesting" always fails
- [#194](https://github.com/N2Devil/blue-heat-port-earth2150/issues/194) The lobby's version check leaves out `Earth2150.Formats`

### Later

- [#19](https://github.com/N2Devil/blue-heat-port-earth2150/issues/19) Support for older systems (decision pending)
- [#20](https://github.com/N2Devil/blue-heat-port-earth2150/issues/20) Test with English, Polish and Russian installs of the original

## Performance

- [#21](https://github.com/N2Devil/blue-heat-port-earth2150/issues/21) FPS optimization: map generation beyond the edge, the increased camera distance and maybe the cloud generation
- [#24](https://github.com/N2Devil/blue-heat-port-earth2150/issues/24) Remove one-time hitches
- [#25](https://github.com/N2Devil/blue-heat-port-earth2150/issues/25) Large group orders: shared paths and spread-out re-planning
- [#31](https://github.com/N2Devil/blue-heat-port-earth2150/issues/31) Try ReadyToRun compilation to cut JIT hitches
- [#147](https://github.com/N2Devil/blue-heat-port-earth2150/issues/147) Scripts asking about a unit in the campaign's other world allocate on every call

## Multiplayer

- [#26](https://github.com/N2Devil/blue-heat-port-earth2150/issues/26) Multiplayer over the internet
- [#27](https://github.com/N2Devil/blue-heat-port-earth2150/issues/27) LAN game list, password, random start positions, map transfer
- [#28](https://github.com/N2Devil/blue-heat-port-earth2150/issues/28) Shared pause and game speed in network games
- [#29](https://github.com/N2Devil/blue-heat-port-earth2150/issues/29) Continue a saved multiplayer game
- [#30](https://github.com/N2Devil/blue-heat-port-earth2150/issues/30) Player profiles

## Mods

Mod ideas from players, with what the port needs to support them.

- [#33](https://github.com/N2Devil/blue-heat-port-earth2150/issues/33) Mod idea: 1v1 hotkey battle (UCS vs ED, squads spawned by key). Planned as the last item for 1.0, as a mod or a built-in option.
