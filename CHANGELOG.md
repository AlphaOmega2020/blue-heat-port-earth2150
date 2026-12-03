# Changelog

## [0.3.0] — 2026-12-03

### Gameplay and simulation
- Every kind of shot flies and hits by the original's rules. Machine guns and cannons hit at once; rockets leave along the barrel and turn towards their target, guided ones looking at it again every few ticks; grenades arc; ion and plasma fly straight at the original's speed. A shot that misses flies on and can hit whoever stands where it comes down. Lasers and electro weapons deal their damage in parts and break off when the target is lost. Area hits spread as a wave and strike friend and foe. Artillery and the super missiles climb, wait high above and dive, and anti-missile weapons can only take them in the dive. Units and buildings stand in the line of fire, and aircraft are ranged in space. Older saves still load. (#82, closes #80)
- Weapons fire at the original's pace: an aimed weapon looks for its shot every 11 ticks, re-aims after the shooter or the target has moved, holds its beam to the end and fires only whole salvos. The air has a temperature by season and time of day, so lasers overheat units sooner in the heat of the day. (#90, closes #89)
- Ground units turn and move along the original's segments: they turn on the spot, start, cross each cell along an arc into the new direction and stop at the centre. The hull always faces the way the unit goes, and units no longer slide sideways between cells. (#97)
- LC solar power follows the day and night: full power by day, nothing at night, when the base runs on its batteries. The default length of a day is now the original's, 13 min 39 s. In a network game the host's day length is fixed for the match. (#96, related to #5)

### Buildings and construction
- A building ordered with a builder goes up when the builder gets there and has turned to work, not at the click. The site is checked again at that moment, and the price is paid when it goes up. Several builders given the same order put up one site together. Until then the planned building shows its plan on the ground, also for buildings in a builder's Shift list and in LC's delivery queue. (#88, closes #87)
- LC deliveries: the building transporters hang where the original puts them, one above a small building and three around a larger one, and the construction beams meet near the building's middle. (#86, related to #14)
- The panels on LC's solar cells fold at nightfall, turn towards the sun at dawn and follow it through the day. (#96)

### Effects
- Rockets have a flickering flame at the tail and leave a row of grey puffs from the game's data that grow and fade. The ballistic missile, the meteors and the silo's launch now show their smoke. Explosions play all their parts in order, so the atomic missile shows its fireball, shockwaves and mushroom cloud, and heavy hits leave smoke on the ground. (#93)

### Computer players
- The computer players build energy batteries for a solar base, enough to bridge the night at the set length of day, and plan their power over a whole day. (#96)

### Interface
- The mouse works as in the original by default: the left button selects and gives orders, a short right click cancels or clears the selection, and holding the right button turns and tilts the camera. The port's earlier controls stay available as "Modern". (#77, closes #76)
- The options are split into five tabs — game, gameplay, graphics, sound and controls — in the main menu and in the pause menu. No setting changes. (#79, closes #78)

### Development
- Documentation of how the original's projectiles fly and hit, kind by kind. (#81, related to #80)
- The QA scenario for the super weapons waits in game time and clicks where the camera has settled. (#92)

## [0.2.0] — 2026-11-22

### Gameplay and simulation
- Units move from cell to cell, one unit per cell, with steps timed as in the original. They wait for moving units, push aside standing ones and go round units that cannot be pushed. Sand, banks and water slow them down, rain doubles step time, and a unit turns on the spot before driving off. Up to five aircraft hover above one cell at different heights. (#37, closes #36, #42)
- Platoons and formations as in the original: line, square and four-to-a-row layouts, shared formation paths, group target search and the original's hotkeys. Platoons are carried through saves, replays and lockstep. (#35, closes #10)
- Harvesters waiting in a queue re-plan their trip after one second instead of every tick. (#43, related to #42)
- Aircraft fly to the ordered cell over water, buildings and cliffs and hover there. In mixed groups, ground units keep the cells nearest the target. (#63, closes #62)
- Aircraft land and take off on order. When a weapon runs dry, combat aircraft rearm over a supply centre's landing pad and return to their target. Supply transporters serve the supply centre's queue, and harvest and supply routes work as in the original. (#61, closes #6)
- Night lowers sight by one level (4 cells), and snow lowers it by one more. This is part of the "Original" play style. (#53, closes #13)
- Night follows the game's clock. Days last as long as in the original, and mission scripts that set the time move the clock, which is shared between a campaign's home base and mission area. Every vehicle has a lights button (auto, on, off). At night, vehicles with their lights off are seen at half range and drive slower at night and underground. (#69, closes #54)
- Research is paid in instalments as in the original. It pauses without credits, and cancelling refunds what was paid. A campaign's home base and mission area share one research queue and its permissions. (#51, related to #12)

### Buildings and construction
- Building placement as in the original: the plan lies on the ground and shows one verdict for the whole site (allowed, blocked, no power network, no spare power). Exits, landing pads, loading points and a facing arrow are shown. A blocked exit refuses the site, and these cells stay reserved afterwards. (#45, related to #44)
- LC buildings are delivered by building transporters. LC has its own build panel and order queue, and each order is paid when the queue reaches it. At most six transporters fly at once, and a building can be shot down while it is lowered. (#46, closes #14)
- ED mining uses real containers: the mine's crane, the transporter's grabber and refinery smelting. ED computer players open mines sooner. (#49, closes #38)
- UCS and ED builders work only from cells beside a site's sides, and they turn their back to the site before starting. (#57, closes #56)
- Buildings level the ground under them, step by step during construction. Sites the original refuses are refused: uneven ground, a neighbour at a very different height, steep exits, a bridge deck. (#65, closes #34)

### Computer players
- The LC computer player builds in skirmishes that start with only a builder. It no longer gives up when its only unit is the probe. (#70)

### Interface
- LC players can build in "only a builder" skirmishes. The interface takes the side from the skirmish setup, and music and compass follow it. (#58, related to #59)
- Building selection is a rounded frame round the whole building. Every cell of a building picks it, also on slopes. (#48, closes #47)
- Building selection frames lie on the ground and follow slopes and the surfaces of water and lava. (#67, closes #60)
- Display: exclusive fullscreen is the default, and borderless fullscreen remains as a separate option. Resolution works in every mode; in fullscreen it sets the render scale. (#41, closes #40)

### Performance
- Unit lights at night and in storms are drawn in two batches instead of about 800 objects, and cost under 2 ms per frame in large night battles. Lights now shine through smoke, rain and snow. (#52, closes #22)
- Effects and projectiles are pooled and prepared while a level loads, so busy fights no longer stall. Levels load slightly longer. (#55, closes #23)

### Development
- Build rules: central package versions, a shared Directory.Build.props, and warnings treated as errors. (#32)
- New documentation: AGENTS.md, CONTRIBUTING.md, FEATURES.md and TODO.md, and the roadmap is split by area into docs/roadmap/.

## [0.1.0] — 2026-10-22
- Initial import.
