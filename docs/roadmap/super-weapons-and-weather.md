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
- **From a contributor's IDA notes (2026-10-24), checked against the code** (`Earth2150.exe` IEO 2.9; tags as above):
  - **Clear sky shortens one cloud [V].** „Klarer Himmel“ (the weather manager's 0x56EA30) removes nothing. Of the rain
    and snow clouds whose disc holds the point (in blocks) and the storms (in cells) it takes the one with the most hold
    time left and moves its clock to the start of its fade, or, when it is fading already, halfway through the rest of
    the fade; the front with the same id (a thunderstorm's storm) gets the same. The cloud then fades out over its down
    time (300 ticks for a weather control centre's rain); other clouds over the point stay. (PAR.md's "removes the
    clouds at the cell" is too strong.)
  - **Wind [V].** While wind fronts exist, the wind is worked out only every 91 ticks (a countdown from 90, 0x56DD40):
    the fronts' current strength × the sine and −cosine of their direction (byte-angle tables 0xA69D00, 0xA69900),
    summed; with L the length of the sum, the wind is that direction at min(15, 15 × L / 10). One full front (intensity
    10) blows at 15, more fronts only turn it; a cloud then drifts a block every 4096 / 15 ≈ 273 ticks. Rain and snow
    particles use the wind with a jitter of ±4, renewed every 21 ticks (0x570260), which moves no cloud.
  - **The season [V].** The climate byte 0x78B098 has a single writer: 0x562030 reads it from byte 0 of the level's
    `TERENn.dat` (0..6). The port's use of the tile set is therefore the original's rule; 7 (city ruins) never occurs,
    so „Wind“ is offered on every map.
  - **The computer player fires every centre (#18) [V].** The computer player numbers its buildings per role (+0x2EC =
    role << 16 | the lowest number free, 0x5857B0); super weapon centres have role 0x17, so LC's four weather control
    centres are 0x170000-0x170003. Each attack check walks these four tags (0x580B30, the loop ends at 0x170004) and
    orders every centre it finds: a charged weather control centre makes its thunderstorm (where it may rain) or meteor
    shower, an ED or UCS centre gets „Angreifen“. The target is picked inside the loop the same way each time, so all
    of them strike the same target in the same check. [PAR.md](../formats/PAR.md#the-computer-players-super-attack)'s
    "the first centre of each kind" is wrong there: the port's behaviour reported in #18 is the original's.
  - **The port:** clear sky removes every cloud group over the cell (`SimWorld.ClearSky`); the wind is the fronts' sum
    every tick, at most 10 for one front and unbounded with several.
- **HUD.** Command card: „Silo hinzu“ / „Kanone hinzu“ (slot 2), „Angreifen“ (slot 1, a target cursor; the hint says the
  reach), the weather orders on slots 1, 2, 4 and 5 as the season allows (a toast while not charged enough). The panel
  shows the original's „Status: Bereit / Leer / lade auf“, „Plasmakanonen: %d/%d“, „Status: %d%% aufgeladen“, and how
  many add-ons are ready. The original has no advisor line or warning for super weapons (none in its message list).
- **Presentation.** The original's models and effects from the install: the ballistic missile `NEMHR4` on its arc with
  its smoke `SMOKE_HR`, the plasma blast `NEMPLB` after the cannon's `SHT_PL_BIG`, meteors `NEMMETEOR*` with their
  trails, the explosions `EXP_AT_SM1`, `EXP_PL_BIG1`, `EXP_FIRE_BIG1` (a ring of them over the big areas), lightning
  bolts with flash and thunder (`EXP_EL1` where they hit), SDI beams to the missile. Sounds from the rules' packs.
- **Computer players [V, timing: port].** With the „super attack“ bit (on for every computer player; the skirmish
  scripts `Easy` and `medium` switch it off, `hard` for odd IFF numbers, so in a skirmish every other Hard player and
  every Expert; the campaign's `single*` keep it) ED and UCS build one centre and fill it with 4 add-ons, LC up to 4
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
