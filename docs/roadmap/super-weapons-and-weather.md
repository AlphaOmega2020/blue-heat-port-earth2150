# Super weapons and weather

Part of the [roadmap](../ROADMAP.md).

Rules read from Earth2150.exe on 2026-10-22 (addresses and evidence in [PAR.md](../formats/PAR.md#super-weapons-and-weather-read-2026-10-22));
tags as above.

- **Missile silos [V, supply: port].** The ED missile control centre (`EDBBC`) takes up to 4 silos („Silo hinzu“, the
  generic add-on command). A silo starts empty; a supply transporter brings its ballistic missile (`MIS_HR4`, 5000 CR,
  only once „ballistische Atomrakete“ is researched), it arms for 90 ticks and is ready. „Angreifen“ on the centre (or a
  silo) and a click anywhere on the map: the centre hands the shot to its first silo and moves that one to the back; a
  shot for an empty silo waits until it is armed. The missile flies half a cell per tick and hits everything within 7
  cells, 5000 at the centre down to nothing at the edge, the owner's own units too. Reach 255 + 45 cells (the
  ammunition's `PlusRangeOfFire`): every map.
- **Plasma cannons [V].** The UCS plasma control (`UCSBPB`) takes up to 4 plasma cannons („Kanone hinzu“). A cannon
  charges for 4000 ticks (200 s) after it is built and after every shot, then fires `MIS_PCP` (2000, 5 cells, energy
  damage: shields first, no armour). Same command and firing order as the silos.
- **SDI [V flags, H what they engage].** SDI lasers (`LCBSD`, `UCSBSD`) and the ED anti-rocket launchers (`EDWANTI`,
  `EDCANTI`) shoot down missiles only: the ballistic missile on its way down, and the rockets and artillery shells of the
  ordinary weapons (`IsAntiRocketTarget`), never units. One hit destroys a missile. Before (until 2026-10-22) they fired
  their 40-damage laser at units like a tower.
- **Weather control [V].** The LC weather control centre (`LCBWC`) charges for 18,000 ticks (15 min, „Status: %d%%
  aufgeladen“). From half charge „Regen“, „Schnee“, „Wind“; fully charged „Gewitter“, „Meteoriten“, „Klarer Himmel“; each
  uses the whole charge. The level's season decides what is possible (snow in winter, rain and thunderstorms in the
  three temperate seasons, meteors on volcanic maps, wind everywhere but the city ruins). A thunderstorm strikes about
  220 bolts in 90 s over 30 cells, each on the highest ground near a random point (mostly 800 damage to what stands
  there); a meteor shower drops about 160 meteors (mostly 800 over 2 cells). Rain and snow lay clouds that dim LC solar
  cells to as little as 40 %, snow takes one sight level from units in it, wind blows the clouds away, clear sky removes
  them.
- **The weather in the simulation [port].** Fronts, the cloud map, lightning and meteors are simulation state, with
  each front's own random sequence from the game seed: deterministic, in the state hash, saves and replays. The mission
  scripts' `Rain`, `Snow`, `Storm`, `Wind`, `MeteorRain`, `Meteor` and `Lighting` create these fronts too, so a winter
  mission's snow now takes a sight level and dims solar cells as in the original. The visual weather follows the
  simulation's fronts (`EnvironmentController.SimWeather`); the random climate weather stays presentation only.
- **HUD.** Command card: „Silo hinzu“ / „Kanone hinzu“ (slot 2), „Angreifen“ (slot 1, a target cursor; the hint says the
  reach), the weather orders on slots 1, 2, 4 and 5 as the season allows (a toast while not charged enough). The panel
  shows the original's „Status: Bereit / Leer / lade auf“, „Plasmakanonen: %d/%d“, „Status: %d%% aufgeladen“, and how
  many add-ons are ready. The original has no advisor line or warning for super weapons (none in its message list).
- **Presentation.** The original's models and effects from the install: the ballistic missile `NEMHR4` on its arc with
  its smoke `SMOKE_HR`, the plasma blast `NEMPLB` after the cannon's `SHT_PL_BIG`, meteors `NEMMETEOR*` with their
  trails, the explosions `EXP_AT_SM1`, `EXP_PL_BIG1`, `EXP_FIRE_BIG1` (a ring of them over the big areas), lightning
  bolts with flash and thunder (`EXP_EL1` where they hit), SDI beams to the missile. Sounds from the rules' packs.
  Trails and explosions as the rules give them (2026-11-30, `World/ExplosionParts.cs`): the trail is one GPU puff
  emitter per missile (as the rockets', see [rendering.md](rendering.md)), built once when the missile appears (not while the world is not shown or fast-forwards a save: then no visual is built, the missile gets it on its first live frame and starts mid-flight there), moved with
  it and freeing itself after its last puffs have faded. It puffs the Smoke entity's first mesh (`SMOKE_HR1`,
  `SMOKE_METEOR1-4`) once per `NewSmokeDistance` / 64 cells of flight [M] at the missile's speed (the ballistic path's, the
  rules' `Speed` / 256 cell a tick; a meteor's own `Speed` / 64), half a cell for the missile and the first three meteors,
  a cell for the big ones, at most one puff a tick (the spacing is the target: a missile that flies more than that
  spacing a tick leaves its puffs one tick's flight apart instead). The port does not apply `SmokeFrequency` to these moving trails (100 for
  these entities: read as ticks, one puff every 5 s); which field the original uses for them was not read [M]. The puffs live and rise as the drawn entity says (`SmokeTime1`, `SmokeUpSpeed`; `SMOKE_METEOR5` has its own 50
  ticks, not the 40 of `SMOKE_METEOR4`, whose mesh it lists). None are puffed while the missile is hidden (its wait at the
  top of the climb), while the world is not shown or fast-forwards a save, or while the game is paused (the puffs freeze
  with the missile; the speed is the clock's view's), nor while the world stands still at a speed above 0 (a network
  game waiting for its peers: puffs only while the world advances, whatever the frame rate). Before, it was a puff every 0.045 s of the entity's own mesh, `SMOKE_NULL`, the
  original's invisible "no mesh" dot, so no trail showed; the silo's launch cloud had the same fault. The atomic hit
  `EXP_AT_SM1` plays all four parts at their ticks (sphere and first shockwave at once, mushroom after 20, second
  shockwave after 25; before, the sphere only), and `EXP_FIRE_BIG1` leaves its `SMOKE_GROUND` (a puff every 4 ticks for
  17 ticks [M: the fields' meanings are EarthTool's, from their names and values, not read from the executable]; the explosion smoke runs at the game speed it started with, so it does not freeze on a later pause; the
  super weapons' other effects play at normal speed).
- **Computer players [V, timing: port].** With the „super attack“ bit (on for every computer player; the skirmish
  scripts `Easy` and `medium` switch it off, `hard` for odd IFF numbers, so in a skirmish Hard players with an
  even one and every Expert keep it; the campaign's `single*` keep it) ED and UCS build one centre and fill it with 4 add-ons, LC up to 4
  weather control centres; they fire at the enemy's
  power plants first, then its solar plants, then whatever they know; LC makes a thunderstorm where it may rain, else
  a meteor shower. The port builds from minute 10 / 14 / 20 (Hard and Expert / Normal / Easy; research 5 minutes
  before), researches what it needs first and keeps a supply centre for the silos.
- **AI series (2026-10-22, Summer Bay, seeds 2150 and 7).** Hard against Normal, 30 minutes: Hard won all 6 by
  elimination (ED 16:21 and 18:09, UCS 11:14 and 9:20, LC 19:00 and 13:30), no stalls; no super weapon is reached
  that early (only LC Hard researches towards the weather control, done at 15:43 in one game). With 150,000 CR,
  Hard against Hard, 40 minutes: LC Hard builds its 4 weather control centres at 20-21 min and makes 4 thunderstorms
  over the enemy's solar plants at 35-37 min; UCS Hard builds the plasma control and 4 cannons at 33-35 min (the enemy
  was already gone); ED Hard is still on the rocket research towards the missile control centre (`RES_ED_WHR1`) when
  the game ends. Expert against Expert, UCS: the plasma control at 27 min, 4 cannons, the first shot at 31:30. Normal
  never uses them (its script switches the bit off).
- **Missions.** `!262`: player 4's two centres and 8 silos (no supply: they stay empty, as in the original); the goal
  „Alle Silos und Gebäude zerstören“. `!354`: the UCS plasma control with 2 cannons, charging under player 6 from the
  start, handed to the player when the hero reaches it; three seconds later the script gives the unit on its marker back
  to the UCS and blows it up (`ChangePlayer`, `KillArea`), so the player has just time to fire both cannons. Given
  buildings keep their add-on links and charge (before, the port's re-created buildings lost both).
  Weather control centres of computer players in `!144`, `!165`, `!171`, `!213`, of a disabled player in `!312`, `!323`.
- **Tests:** 15 in `SuperWeaponTests` (silos attached and loaded by supply only with the missile researched, the price;
  flight time and the area damage by distance, own units included; a shot waiting for an empty silo; plasma recharge
  times and the centre's firing order; a charged centre given to another player keeps its cannons, links and charge; energy damage through armour; SDI shooting a missile down and never a unit, and
  ordinary rockets;
  reach and ownership; the weather control's half and full charge and the seasons; a thunderstorm's strike count and
  bolt strengths; a meteor shower; snow's sight and the clouds' solar factor; clear sky and wind drift; determinism and a
  world snapshot mid-flight and mid-storm); QA `superweapons` and `supermissions` (see QA).
