# To do

Open work on Blue Heat Port, in this order: features, performance, multiplayer. Architecture, status and every finished feature with its evidence are in [docs/ROADMAP.md](docs/ROADMAP.md).

## Features

### Controls
- [ ] **Alternative control scheme** (option, next to the current one):
  - hold the right mouse button to rotate the camera;
  - left + right mouse button together to move the camera closer or further;
  - middle mouse button to pan the camera (left/right/up/down);
  - numpad keys enabled for camera and commands.
- [ ] Tutorial texts for the new controls (own hint texts; the tutorials' original messages describe the original controls).

### Finish the features started on 2026-10-22
- [ ] Stealth and detection (shadow generators, screamer, LC detector, radar range) and the UCS teleporter.
- [ ] Building shields, the building upgrade dialog, the ED/UCS power network with transmitter range, HQ automation.
- [ ] The "Original / Blue Heat Port" play-style switch on the main menu, the original key layout, and the Shift order queue for build, repair and supply orders.
- [ ] Aircraft landing and rearming mid-attack; player-set harvest points, mines, refineries and supply routes.
- [ ] Mods and custom maps (load order, `CustomWDFiles`, loose levels), the cutscene archive.
- [ ] Translate the new texts of the buildings package (HQ automation, power network, building upgrades) into English, French, Polish and Russian.

### From the original, still missing
- [ ] Fog of war as the original's "fog box": unexplored areas covered from the ground up to the map's highest point.
- [ ] Platoons and formations.
- [ ] Map editor.
- [ ] Research paid gradually and shared between home base and mission area.
- [ ] Night lowers sight by one level.
- [ ] LC buildings flown in by the LC builder transporter.

### Known bugs
- [ ] Edge scrolling in windowed mode and in the editor's embedded game view (the "keep the mouse in the window" option is not yet confirmed in play).
- [ ] Buildings handed over by mission scripts lose their shield and energy state.
- [ ] Research tree: the leftmost column can be cut off.
- [ ] The AI fires all its weather control centres at the same target.

### Later
- [ ] Support for older systems: a fallback renderer for older graphics cards, a 32-bit build (decision pending).
- [ ] Tests with English, Polish and Russian installs of the original.

## Performance
- [ ] **FPS optimization**, probably stemming from the map generation beyond the map edge and the increased zoom range: profile far views, reduce draw calls, level of detail and culling for the outskirts.
- [ ] Unit lights at night and in storms (4–6 ms in big battles): draw headlight flares and beams batched (MultiMesh).
- [ ] Reuse effect and projectile objects (pooling) instead of creating them on busy ticks.
- [ ] One-time hitches: the AI's first update, the first model of a unit type, the HUD rebuild when selecting units, the main menu's first seconds.
- [ ] Large group orders: shared paths and spread-out re-planning to avoid single slow ticks; path smoothing.

## Multiplayer
- [ ] Multiplayer over the internet (today LAN only).
- [ ] LAN game list, password and random start positions; sending a missing map to a player in the lobby (started on 2026-10-22).
- [ ] Shared pause and game speed in network games, with the original's pause limit (started on 2026-10-22).
- [ ] Continuing a saved multiplayer game.
- [ ] Player profiles.
