# Features

**Goal:** parity with the original *Earth 2150: Escape from the Blue Planet*, as close as possible. Rules, units, AI, missions and the interface behave as in the original wherever its data, scripts and code show how; every finding and its evidence is documented in [docs/ROADMAP.md](docs/ROADMAP.md) and [docs/formats/](docs/formats/). Modern additions (camera, controls, visuals, quality-of-life features) never change the original's gameplay rules and are optional where they would change how the game plays.

**Legend:** ✅ done · 🚧 started, not finished · ⬜ missing. Every 🚧 and ⬜ links to its issue; the open work is listed in [TODO.md](TODO.md).

Status: pre-alpha, build 0.3.0. Features dated 2026-10-21 and later are in the current build and land in the repository with the next code push.

## Original content
- ✅ All 109 levels: the ED, UCS and LC campaigns, the three tutorials, every skirmish map.
- ✅ The original mission and campaign scripts, run by an x86 interpreter ([docs/formats/ECO.md](docs/formats/ECO.md)).
- ✅ The original rules, models, textures, sounds, voices, music, videos and texts, read from the player's installation.
- ✅ [#125](https://github.com/N2Devil/blue-heat-port-earth2150/issues/125) Every painted building and vehicle wears its player's colour, also after a repaint; the UCS supply transporter and the LC building transporter have their right models.
- ⬜ [#9](https://github.com/N2Devil/blue-heat-port-earth2150/issues/9) Fog of war as the original's full-height "fog box".
- ⬜ [#11](https://github.com/N2Devil/blue-heat-port-earth2150/issues/11) Map editor.

## Campaign
- ✅ The campaign lives in its running home base; missions start next to it from the globe.
- ✅ Switching between home base and mission area; the transporter flies units and credits between them (the original's single transporter). Not done ([#127](https://github.com/N2Devil/blue-heat-port-earth2150/issues/127)): where a new one comes (the original: only to the home base) and what a mission's end does with the one in the mission area or in flight (the original brings it home at once, or loses it when the home base has no active landing zone).
- ✅ Evacuation money, space port, deadline countdown, debriefings, the original's end-mission and restart questions. Still different from the original: when the campaign ends (the base script's verdict during a mission, the deadline, no mission left) and the launches that play the evacuation news (see [TODO.md](TODO.md)).
- ✅ [#12](https://github.com/N2Devil/blue-heat-port-earth2150/issues/12) Research paid gradually and shared between home base and mission area.

## Units and combat
- ✅ Armour, shields, laser heat, ion and electro paralysis, area damage: values and formulas from the original's code.
- ✅ Weapon range and line of fire over the terrain; beams and shots drawn from barrel to target.
- ✅ [#80](https://github.com/N2Devil/blue-heat-port-earth2150/issues/80) Shots fly as in the original: bullets and shells hit at once, an enemy in the line of fire takes the shot and an own unit holds it; rockets leave along the barrel and turn, guided ones look at their target every 8/4/1 ticks; grenades arc; ion and plasma balls fly straight at their own speed; a miss flies on and can hit someone else, own units where it comes down; lasers and electro bolts deal their damage in parts and break off; weapons' area hits spread as a wave over friend and foe; artillery and super missiles climb, wait hidden and dive; researched ammunition adds its range. Still outside it: super missiles' and meteors' area hits as a wave (they still strike at once, [#83](https://github.com/N2Devil/blue-heat-port-earth2150/issues/83)), SDI's delayed hit and the anti-rocket's own flight ([#84](https://github.com/N2Devil/blue-heat-port-earth2150/issues/84)), and aircraft in the line of fire ([#85](https://github.com/N2Devil/blue-heat-port-earth2150/issues/85)).
- ✅ [#89](https://github.com/N2Devil/blue-heat-port-earth2150/issues/89) Weapons fire at the original's pace: an aimed weapon looks for its shot every 11 ticks, turns again after a quarter cell's move, lasers and electro cannons hold their beam before their delay starts, only whole salvos are fired; units hold the air's laser heat by season and time of day (SDI's interception keeps its own loop until [#84](https://github.com/N2Devil/blue-heat-port-earth2150/issues/84)).
- ✅ [#102](https://github.com/N2Devil/blue-heat-port-earth2150/issues/102) The plasma shots of the UCS units and towers glow as in the original: they stay bright at night and cast no shadow.
- ✅ Experience levels from kills, and banners.
- ✅ Mines and minelayers (single mines, fields, lines; only enemy minelayers uncover them). Under the fog of war their preview judges by what the player knows; with or without it, the preview marks no mine the player cannot see ([#171](https://github.com/N2Devil/blue-heat-port-earth2150/issues/171), a port decision like the placement's).
- ✅ Unit scripts and stances: Normal and Profi scripts, fire modes, hold area/position, target choice, automatic retreat; patrol, escort, retreat, ground fire; recording and repeating orders; Shift order queue.
- ✅ Repair units: repair, capture of paralysed enemies, upgrade to the best researched parts, repaint.
- ✅ Changing and upgrading building weapons.
- ✅ Rockets burn their exhaust and leave a row of smoke puffs; the super missiles and meteors leave their trails; a hit plays its whole explosion with its smoke (the atomic hit's fireball, shockwaves and mushroom, the ground smoke after heavy hits).
- ⬜ [#94](https://github.com/N2Devil/blue-heat-port-earth2150/issues/94) Units and buildings destroyed with debris, fires and smoke (the port shows the first explosion only).
- 🚧 [#3](https://github.com/N2Devil/blue-heat-port-earth2150/issues/3) Stealth and detection (shadow generators, screamer, LC detector, radar), teleporter.
- ✅ [#6](https://github.com/N2Devil/blue-heat-port-earth2150/issues/6) Aircraft landing and rearming mid-attack: "Landen" puts combat aircraft and supply transporters down on the cell under them (not on water or buildings), where ground weapons can hit them, until an order lifts them off (a supply transporter also by its supply centre's call). Combat aircraft out of ammunition break off, rearm over a supply centre's landing pad and come back to their target.
- ✅ [#10](https://github.com/N2Devil/blue-heat-port-earth2150/issues/10) Platoons and formations: a leader and a line, square or four-to-a-row layout, one shared path walked in formation, a fight as a group (pursue or hold, defensive platoons answering threats at the base), saves, replays and network play.
- ✅ [#36](https://github.com/N2Devil/blue-heat-port-earth2150/issues/36) Movement on cells as in the original: units step from cell to neighbouring cell (time by terrain; a start from the centre and a stop at it; at rest they turn on the spot, under way along arcs inside the cells, always facing the way they go), one unit to a cell, a standing unit in the way is pushed aside, buildings stand on cells their shape gives, aircraft fly in 15 height bands. Not done ([#211](https://github.com/N2Devil/blue-heat-port-earth2150/issues/211)): aircraft slowed by strong wind, a limit on route planning per tick, workers waiting instead of stopping short; landing came with [#6](https://github.com/N2Devil/blue-heat-port-earth2150/issues/6).
- ✅ [#103](https://github.com/N2Devil/blue-heat-port-earth2150/issues/103) Aircraft start, turn, climb and stop as in the original: curves under way and up to 90° off from rest, turns on the spot beyond, more time the more a stretch climbs or sinks, a level line over hills instead of following every bump. Not done: ranges and shots at the height they fly at ([#214](https://github.com/N2Devil/blue-heat-port-earth2150/issues/214)), the original's landing and take-off times ([#215](https://github.com/N2Devil/blue-heat-port-earth2150/issues/215)).
- ✅ [#13](https://github.com/N2Devil/blue-heat-port-earth2150/issues/13) Night lowers sight by one level, by the original's day clock and with the "Original" rules (in games once the play-style switch, [#5](https://github.com/N2Devil/blue-heat-port-earth2150/issues/5), passes the rules on). With [#54](https://github.com/N2Devil/blue-heat-port-earth2150/issues/54) the rest of the night: the sky follows the game's clock (in every game since 2026-12-02), which mission scripts set as in the original; every vehicle has its own lights button, and with its lights off it is seen at night only from half range and drives slower at night and underground; units search for targets in their whole sight, veterans' too, among what their side sees.

## Economy and buildings
- ✅ Mines, harvesters, container transporters, refineries, LC mining refineries, transport bases.
- ✅ ED's containers as in the original: one at a time on the mine's crane, on the transporter's grabber and into the refinery, two loading points, one transporter at a time ([#38](https://github.com/N2Devil/blue-heat-port-earth2150/issues/38)); the air transporter goes down over its own loading point to load and unload ([#6](https://github.com/N2Devil/blue-heat-port-earth2150/issues/6)).
- ✅ [#101](https://github.com/N2Devil/blue-heat-port-earth2150/issues/101) UCS ground harvesters play their drilling animation while they dig, with each harvester's ranges from the rules: the start once, the work looped, the end shortly after the digging stops. The original lands its air harvesters to dig; the port digs in flight and plays nothing for them yet ([#109](https://github.com/N2Devil/blue-heat-port-earth2150/issues/109)).
- ✅ Ore deposits glint on the ground and on the minimap, as in the original; mine placement shows its catchment (port addition).
- ✅ Power add-ons: LC solar cells (with their panels) and UCS reactors on their power plant; LC batteries.
- ✅ LC solar power follows the game's clock as in the original: none at night, the batteries carry the base; the day lasts as long as the option „Tageslänge“ says (a single player changes it live as a command carried by saves and replays; a network game fixes the host's length at the start; a battery holds a day's worth at that length), and the computer players build batteries for the night. The cells' panels turn with the sun and fold at night as in the original.
- ✅ [#56](https://github.com/N2Devil/blue-heat-port-earth2150/issues/56) UCS and ED builders work on a site, a wall or a bridge only from a cell beside it along a side, never from its corners, as in the original: a free cell first, then the flattest, then the nearest (the port first tries the cells it can reach, also through tunnel lifts); choosing the site's own exit, landing pad or loading points only as a port fallback when no other side cell is left or can be reached.
- ✅ [#87](https://github.com/N2Devil/blue-heat-port-earth2150/issues/87) A building's site goes up when its builder gets there and has turned to work, as in the original, not at the click; the place is checked again then and a refused one drops the order. Port: the price is paid in full when the site goes up (the original pays it in parts while building); an order with builders is accepted without the money (the original's check at the order was not read; the interface still refuses a click without it) and the builder waits beside the site while the money is short, as the original's scaffold waits while the money is 0.
- ✅ [#99](https://github.com/N2Devil/blue-heat-port-earth2150/issues/99) A UCS building's site goes on by itself once it is up, at the building's own pace however many builders are there; its builder is held only while the scaffold closes and its crane goes down, then takes new orders and the next building of its Shift list, as in the original. Builders of both sides raise their crane before a site goes up and lower it before they drive on. Port: health and ground already rise while the scaffold closes. ED's sites still need their builder ([#189](https://github.com/N2Devil/blue-heat-port-earth2150/issues/189)).
- ✅ [#100](https://github.com/N2Devil/blue-heat-port-earth2150/issues/100) A UCS building goes up inside its scaffold: the dome closes over the site, stands while the work goes on and opens again over the building, which is ready only then, as in the original (read from its code and data, not compared with the running original).
- ✅ [#196](https://github.com/N2Devil/blue-heat-port-earth2150/issues/196) The dome over a UCS site has its sounds and the dust at its edges: a sound as it starts to close and as it opens, a loop while the work goes on, and the effect at the edges in two passes as it closes; only where the player sees the site, as in the original (read from its code and data, not compared with the running original). Port: the pause key holds the loop, and a site seen just after a moment stays silent for it (the original may still sound).
- ✅ Self-destruct, cancelling a construction site with refund, production loop, building info (ore left, containers, battery).
- ✅ The original's unit limit (a credit budget) as an option, off by default. Probably different in the campaign (inferred from the original's code): the port counts the base and the mission area separately, and units on board the transporter not at all (see [TODO.md](TODO.md)).
- ✅ [#108](https://github.com/N2Devil/blue-heat-port-earth2150/issues/108) Passability as in the original: slopes, twisted ground, cliff rock, banks, shallows, lava and the map's closed border, for cells and for single steps, at load and after every change of the ground; bridges open to each other and at their ends only. Still different: scenery, pockets of one or two cells, the border underground ([simulation.md](docs/roadmap/simulation.md)).
- ✅ Walls, bridges, trenches, flattening, the tunnel layer with entrances and digging.
- ✅ [#34](https://github.com/N2Devil/blue-heat-port-earth2150/issues/34) Buildings level the ground under them as in the original: a site levels it as it is built, a building put down complete (a level's buildings, an LC building touching down, a starting kit) at once, and a site on ground too uneven around it is refused.
- 🚧 [#4](https://github.com/N2Devil/blue-heat-port-earth2150/issues/4) Building shields, building upgrade dialog, power network with transmitter range, HQ automation.
- ✅ [#6](https://github.com/N2Devil/blue-heat-port-earth2150/issues/6) Player-set harvest points, mines, refineries and supply routes. The order click sets a container transporter's mine and refinery, which it then keeps (a mined-out mine is waited at), and a harvester's point, where it digs and near which it stays. Supply runs as in the original: units ask their supply centre, which calls an empty transporter in to load over its pad for the queued requests (paid at the loading) and hand them over; the centre's "Reaktion" sets how long it lets units with a dry weapon wait, and its rally point where its transporters wait. Nothing reloads by standing next to a centre.
- ✅ LC buildings ordered into the side's queue and lowered onto their site by the building transporter, as in the original: paid when the queue gets to them, at most six transporters in flight, cancelling before the start, losses and the fall on the way down; laser fences post by post, solar cells under their plant; the computer players order them too.

## Research
- ✅ The research tree window: chain queueing, pause, cancel with dependants, chain totals.
- ✅ Several research centres speed research up as in the original (100 / 85 / 70 %).
- ✅ The unit designer.

## Super weapons and weather
- ✅ ED missile silos, UCS plasma cannons, LC weather control (rain, snow, wind, storm, meteor rain, clear sky).
- ✅ Weather affects play: snow lowers sight, clouds dim solar power.
- ✅ Anti-missile defence (SDI, ED anti-rocket launcher).

## Computer players
- ✅ Driven by the original AI configuration scripts: platoons (real platoons that the AI forms and orders as wholes), attack frequency, rush, research and money settings.
- ✅ Easy, Normal, Hard and Expert; campaign difficulty reaches the AI.
- ✅ The AI refits its buildings, uses super weapons, plays naval where there is sea, and doesn't cheat on fog of war.

## Skirmish and game types
- ✅ The six original game types (Kill 'em All, Destroy Structures, MoneyMoneyMoney, Arena, Capture the Flag, Uncle Sam) with their setup options.
- ✅ Bonus artefacts on the maps (ammo, energy, repair, money, shield, map reveal), with respawn.
- ✅ Diplomacy during play: alliances, neutrality, gifts of credits and vehicles.
- ✅ End-of-game statistics with the original's tabs and score.
- 🚧 [#5](https://github.com/N2Devil/blue-heat-port-earth2150/issues/5) The "Original / Blue Heat Port" play-style switch.

## Interface and controls
- ✅ HUD with command card, selection panel, minimap, compass (true camera heading and tilt), clock (24-hour or the original's 12-hour).
- ✅ Interface tabs in the bottom left corner ([#226](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/226)): buildings list, unit roster, platoons, build, selected.
- ✅ Message history of the last 50 messages and alerts, opened from the top left corner.
- ✅ [#129](https://github.com/N2Devil/blue-heat-port-earth2150/issues/129) Space goes through the places of the last three alerts, with the original's stepping.
- ✅ Game speed and a pause in which orders can still be given, by key and by buttons in the top bar ([#104](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/104)); the models' animations follow both ([#112](https://github.com/N2Devil/blue-heat-port-earth2150/issues/112)); autosave.
- ✅ Select all visible units, follow camera, centre on selection, 10 control groups.
- ✅ [#10](https://github.com/N2Devil/blue-heat-port-earth2150/issues/10) Platoons in the interface: form, add, remove, dispose and rotate on the command card or with the original's keys (P, K, =, -, Shift+\, [ ]); the platoons tab of the panel (Alt+C), the platoon icons in the top left corner and Alt+1…0 to select one; whole-platoon selection, leader mark, type, mode, headlights and walls; voices.
- 🚧 [#182](https://github.com/N2Devil/blue-heat-port-earth2150/issues/182) Building commands with the original's keys: add-on Shift+B, super attack Strg+X, show destination Shift+V, call the transporter Alt+T; attack, ammunition, lights and destinations for buildings, teleporters and tunnel entrances (units drive on to the destination's point). Still missing: the transport centre's destination ([#183](https://github.com/N2Devil/blue-heat-port-earth2150/issues/183)), fire at the ground for buildings ([#184](https://github.com/N2Devil/blue-heat-port-earth2150/issues/184)), the order click on an enemy with a tower selected, in both mouse schemes ([#185](https://github.com/N2Devil/blue-heat-port-earth2150/issues/185)).
- ✅ Rebindable keys; the original cursor as an option.
- 🚧 [#44](https://github.com/N2Devil/blue-heat-port-earth2150/issues/44) Building placement as in the original: the plan on the ground with the verdict and power symbols, exit, landing and loading pads and a facing arrow; the shipyard's spots on the coast (option; for the heading it is turned to); the cells that block tinted red (port addition); the buildings a builder heads for or has in its order list (Shift), and LC's buildings and solar cells waiting for delivery, planned on the ground the same way ([#87](https://github.com/N2Devil/blue-heat-port-earth2150/issues/87)). With the fog of war on ([#159](https://github.com/N2Devil/blue-heat-port-earth2150/issues/159)), these plans and the lines and areas of walls, laser fences, bridges, trenches and levelling are judged by what the player has seen, and unexplored land shows as refused (a port decision; the original does that too, but judges explored land by what stands there now); the order itself is decided by the map as it is. Still missing: a tunnel entrance's plan shown underground; under the fog the preview's height, the cell picked under the cursor and the tunnel-digging preview still follow the map as it is ([#176](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/176)).
- 🚧 [#5](https://github.com/N2Devil/blue-heat-port-earth2150/issues/5) The original key layout as a choice.
- ✅ [#76](https://github.com/N2Devil/blue-heat-port-earth2150/issues/76) Mouse as in the original (option "Maussteuerung", the default): the left button selects and gives the order the cursor shows, a short right click cancels or clears the selection, the right button held turns and tilts the camera (with the left button as well: zoom), the middle button zooms (as in Lost Souls; Earth2150.exe tilts with it). The minimap keeps its right click move order in both schemes. The port's earlier scheme stays as "Modern". Not yet: Lost Souls' option to swap the two buttons.
- 🚧 [#1](https://github.com/N2Devil/blue-heat-port-earth2150/issues/1) Alternative control scheme: the right button rotates and both buttons zoom in the original mouse scheme (#76); still missing: the middle button pans, numpad.
- ✅ [#107](https://github.com/N2Devil/blue-heat-port-earth2150/issues/107) Passable terrain shown as in the original: while Alt+G is held, lines on every cell of the layer in view show where ground units can go from there, on the surface and in the tunnels (cyan with a dark rim, a port decision: the original's thin green ones hardly show on grass); the minimap switch „Wege“ keeps them on (port addition). With the fog of war on they show the player's copy of the map: every cell as the player last saw it since the map was loaded (the copy is not kept in saves), nothing where the player has never looked (a port decision; the original shows the live map everywhere).
- ⬜ [#2](https://github.com/N2Devil/blue-heat-port-earth2150/issues/2) Tutorial hints for the new controls.

## Presentation (port additions)
- ✅ Free camera with rotation, tilt and deep zoom; landscape beyond the map edge with a light map barrier.
- ✅ Day and night cycle with unit and building lights; rain, snow, storms, ash, clouds, ground fog. The day is fitted to the original on four pairs of captures ([#106](https://github.com/N2Devil/blue-heat-port-earth2150/issues/106)); open: the exit marks on light ground against the original.
- ✅ Remastered terrain, water, lava and materials.
- ✅ Optional AI-upscaled textures (waifu2x, Real-ESRGAN or RealSR), switchable live.
- ✅ Background battle behind the main menu.

## Languages
- ✅ German, English, French, Polish and Russian, chosen automatically from the installation; the original's texts come from the player's copy.

## Saves, replays and modding
- ✅ Save and load, quick save, automatic replays of every game.
- ✅ glTF model overrides.
- 🚧 [#7](https://github.com/N2Devil/blue-heat-port-earth2150/issues/7) Mods and custom maps (load order, `CustomWDFiles`, loose levels), cutscene archive.

## Multiplayer
- ✅ LAN or same-PC lockstep: host and join, lobby with teams, chat with targets, diplomacy.
- 🚧 [#27](https://github.com/N2Devil/blue-heat-port-earth2150/issues/27) LAN game list, password, random start positions, map transfer.
- 🚧 [#28](https://github.com/N2Devil/blue-heat-port-earth2150/issues/28) Shared pause and game speed.
- ⬜ [#26](https://github.com/N2Devil/blue-heat-port-earth2150/issues/26) Multiplayer over the internet.
- ⬜ [#29](https://github.com/N2Devil/blue-heat-port-earth2150/issues/29) Continuing a saved multiplayer game.
- ⬜ [#30](https://github.com/N2Devil/blue-heat-port-earth2150/issues/30) Player profiles.

## Installation
- ✅ Windows installer that finds GOG and Steam installations, desktop icon, optional ffmpeg; portable zip.
- ⬜ [#19](https://github.com/N2Devil/blue-heat-port-earth2150/issues/19) Support for older systems (decision pending).
