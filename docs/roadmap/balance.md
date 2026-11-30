# Balance

Part of the [roadmap](../ROADMAP.md).

Faction balance is measured with two headless tools (both never show a window and run at most three processes at
below-normal priority):

```
"<Godot>" --headless --path game res://scenes/debug/Balance.tscn -- --no-save [--duels] [--weapons] [--ttk] [--tiers=0,1,2,3] [--seeds=8] [--designs=catalog] [--combat-2026-10-16] [--legacy-rules]
pwsh tools/balance/Run-AiSeries.ps1 [-Seeds 3] [-Minutes 20] [-Legacy] [-Battery magazine] [-OutDir DIR]
pwsh tools/balance/Run-AiMatchups.ps1 [-Matchups hard:normal,normal:easy,expert:hard] [-Maps _Skirmish8:4:0:3,_Skirmish14:2:0:1] [-Seeds 1,2] [-Minutes 25] [-Extra "--no-ai-platoons"] [-ProjectDir COPY_OF_game] [-OutDir DIR]
```

`Run-AiMatchups.ps1` plays two levels against each other (every ordered pair of two factions, on each map, per seed) and prints wins per
level, waves per game, the median time of the first wave and the stall statistics of every game (`summary.txt`). Games run in seconds
each (a 25-minute game takes seconds headless), so a before/after comparison is cheap: run it on a copy of `game/` (with `.godot`)
so that rebuilds do not disturb the runs, or on one build with and without an AI switch (`--no-ai-platoons`).

`Balance.tscn` fights equal-cost armies of each faction's typical designs per tech tier (T0 no research, T1 first
energy weapons and small shields, T2 first heavy chassis and medium shields, T3 full upgrades and big shields) on open
ground and prints win rates and cost efficiency (enemy value destroyed / own value lost) per pairing and faction pair,
plus a weapon table (`--weapons`) and time-to-kill lines (`--ttk`: one attacker against a target that does not fire
back, next to the time the original's hit rules give, plus ion disable times and one-on-one duels). `Run-AiSeries.ps1` plays AI-vs-AI skirmishes on Summer Bay: every faction pair 1v1
on two start-position pairs in both orders, plus four-player free-for-alls with rotated factions.
`--legacy-rules`/`-Legacy` reproduce the conversion before the combat-model review.

Status (2026-10-16, see [PAR.md](../formats/PAR.md#combat-model-damage-shields-heat-disabling) for the rules):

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

## Combat model checked against the executable (2026-10-22)

A review of damage and armour against the code of `Earth2150.exe` (rules and addresses in
[PAR.md](../formats/PAR.md#combat-model-damage-shields-heat-disabling)). Hit points, armour values and the armour formula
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

Not modelled yet (see PAR.md): the base
temperature from the level's ambient (done in #89, see below), friendly fire of area weapons (done in #80, see below; the original's sonic spares allies, artillery
and bombs do not), whether the LC electro cannon's shot waits for its bolt (done in #89, see below; the original's display divides by
`ShootDelay` + `TimeOfShoot` = 20 ticks; the remake fired every 12 before #89), the laser beam's damage spread over its 20 ticks (done in #80, see below: parts every 5 ticks).

Open: supply transporter response settings; LC shield chargers/regenerators; shields on
buildings; the AI's economy expansion (ED) and design mix (it values ion cannons at a tenth, which no longer fits them).

## Weapon range, line of fire and shots on screen (2026-10-22)

Reported from the menu's background battle: long laser beams running far past their targets and ending in mid-air,
beams over and through hills, and many parallel beams from far away. Causes:

- **Drawing (the main one):** the beam effect takes its endpoint in its own local space, but `CombatPresenter` passed
  the target's world position. Every beam ran from the muzzle to muzzle + target position, tens of cells long, and all
  beams pointed the same way. Beams also started 0.45 cells above the shooter's position (tanks' turrets stand
  0.13-0.41 cells high) and ended 0.3 cells above the target's position on the ground; projectiles followed the
  terrain at 0.45 cells instead of flying straight; the LC electro cannons' bolts were drawn as a 6-cell lightning
  sideways from the shot.
- **Simulation:** range was the distance on the ground between the two positions (Pythagoras), buildings were aimed at
  their anchor cell, and nothing stopped a shot through a hill.

What the original does, read from `Earth2150.exe` (addresses and evidence in
[PAR.md](../formats/PAR.md#combat-model-damage-shields-heat-disabling)): `RangeOfFire` cells × 256 units (sonic three
quarters), measured from the barrel to the target's hit-target marker (`HT1` of a unit, the nearest `HT1-4` of a
building) in space with an integer octagonal distance; lasers, electro, chain guns and cannons, ion and plasma trace
their shot in quarter-cell steps and hold fire when the ground is in the way (the unit scripts then move aside); an
enemy in the way takes the shot, an own unit holds it. Lasers do not miss: they only fire with a clear line, and the
beam follows its target.

Now (`SimWorld.LineOfFire`, `RulesAdapter.BarrelHeight/AimPointsOf`, `CombatPresenter.Shots`, `ShotGeometry`):

- the original's range rule with the meshes' barrel heights and hit-target markers; aircraft are measured in space at their band's height;
- the terrain line of fire for those five weapon types, bilinear over the deterministic vertex heights, blocking once
  the ground rises 1/8 cell above the line (bumps between two units whose barrels stand 0.1-0.4 cells high do not
  block). On four skirmish maps 22-30 % of random pairs of driveable cells 3-7 cells apart are blocked, 8-10 % by more
  than half a cell. Units with an attack close in until the line is clear and give up where no way leads closer; idle
  units and towers take the nearest enemy they can hit. Units in the way do not block (not modelled; done in #80, see the section below);
- shots on screen: from the weapon model's muzzle markers (`MI1-4`, one beam per barrel fired) on the turret as shown
  to the target's aim point on its model as shown (following hover, flight and tilt; buildings at the marker the
  simulation chose). Beams stay attached to both ends while they last and run at the game speed; projectiles fly the
  straight line from muzzle to aim point as far as the simulated shot has flown (rockets and artillery kept above the
  ground); electro bolts reach from the shot back to the muzzle; impacts show on the unit hit, misses on the ground.

Checks: time to kill (`--ttk`, the table above) and the one-on-one duels are unchanged to the tenth of a second (they
stand on flat ground in a straight line). Equal-cost group duels (6 seeds) keep their winners except ED rockets
against LC lasers (3-3 → 1-5), ED lasers against the LC Moon (5-1 → 4-2) and ED's T3 laser/rocket tank against LC
heavy lasers (1-5 → 2-4): the octagonal range is shorter on diagonals. 18 tests in `LineOfFireTests` (the distance,
range at diagonals and up a plateau, flat range, a ridge blocking a laser but not a rocket, bumps, closing in with an
order and idle, giving up below a cliff, a tower choosing the enemy it can see, buildings' markers turned with the building, the events' aim
point and height, determinism over hills) and 9 in `ShotGeometryTests` (the beam's local endpoint, muzzles per barrel,
the aim on the model's pose, projectile progress). Two processes running PerfBench (Summer Bay, 4 Hard, 15 minutes)
printed the same 15 state hashes; the replay self-test (60 + 63 checkpoints), smoke 109/109 and QA `units,build`
(65/65) pass. Captures: `--hud-demo=combat --combat-arena=60,99 --combat-weapons=laser` on Grey Valley (lasers across
a ridge: before, fired through it with beams running off the screen; now, they meet on the crest and the beams end on
the tanks) and the menu battle on Grey Valley with `--menu-seed=7` (movie at 2 frames per second, about four minutes
in: before, a laser at the lava river ran across the whole valley into the air; now the ED lasers end on the
building they hit). Sim cost (that PerfBench game): 0.25 → 0.28 ms per tick on average, auto-engage and weapons phases
0.014/0.015 → 0.022/0.022 ms. AI-vs-AI on Grey Valley (Hard ED against Hard UCS, seed 2150): UCS wins both before (on
value at 20:00, kills 33/87) and now (by elimination at 12:16, kills 35/77).

Not modelled yet: units in the line of fire (done in #80, see the section below), the rockets' own flight check (done in
#80, see the section below) and the ammunition's `PlusRangeOfFire` (done in #80, see the section below; the experience
range bonus goes through the same range rule since the experience work below).

## Experience, banners and mines (2026-10-22)

Rules in [PAR.md](../formats/PAR.md#experience-and-banners). Units start at level 0, so nothing changes until the first
kills: the T0 duels and the TTK lines at level 0 are the same as before. Time to kill (`Balance.tscn --ttk`, VET lines)
with the attacker at levels 0, 2 (a level-0 unit under a banner), 4 and 8:

| Attacker → target | L0 | L2 | L4 | L8 |
| --- | --- | --- | --- | --- |
| Pamir 25 mm → Tiger (240 HP, 75 %) | 39.5 s | 27.7 s | 17.9 s | 4.7 s |
| Lunar MG → Pamir (180 HP, 75 %) | 59.5 s | 35.7 s | 21.5 s | 6.3 s |
| ED laser → Panther (heat 300) | 5.0 s | 4.0 s | 3.0 s | 2.0 s |
| UCS heavy plasma → Kaukasus | 4.4 s | 3.0 s | 2.0 s | 0.6 s |
| LC heavy electro → Kaukasus with medium shield | 144.6 s | 111.6 s | 90.6 s | 63.6 s |
| ED heavy laser → UCS power plant | 254 s | 211 s | 180 s | 140 s |

Small weapons against armour gain most: +80 % damage lifts the Lunar's 15 to 27 per bullet, 6 instead of 3 through 75 %
armour, and the shoot delay falls from 20 to 4 ticks. Duels (DUELVET, the first unit at a higher level): Pamir against
Tiger still loses at levels 1, 2 and 4, but leaves the Tiger with 59 %, 44 % and 3 % instead of 67 %; Pamir against
the Tiger chain gun wins in 35.6 / 27.7 / 17.9 s instead of 39.5 s; Pamir against Lunar in 8.6 / 6.9 / 4.1 s instead
of 10.5 s.

AI-vs-AI on Summer Bay, Hard against Normal mirror matches (ED, UCS, LC × seeds 2150 and 7, 25 minutes): Hard wins all
six by elimination after 9:20-18:09 (before the experience work: all six after 8:50-16:24): ED 16:25 and 18:09, UCS 11:14
and 9:20, LC 17:17 and 13:27, with 59-91 kills for Hard. No stalls (factories busy, armies attacking 62-83 % of the
time); the computer players build no minelayers (neither did the original's). Smoke 109/109 and `--replay-selftest=600`
with Hard computer players (59 + 63 checkpoints) pass.

Since issue #54 (2026-11-21) the units' scripted searches (the nearest or weakest enemy, the repairer's damaged units and
captures) take the whole sight radius with the experience bonus, as the original's searches read the sight level
(0x40ED30) and not the night- and snow-lowered one; before, they took the base radius. Veterans with a sight bonus now
pick targets further away in every play style (whether the port adds the bonus where the original does is not checked,
see simulation.md); the AI balance set has not been run again since.

## Unit behaviour as the original's unit scripts (2026-10-22)

Idle units used to chase any enemy within weapon range + 4 cells with no limit and stay where the fight ended. Now they
follow their unit script (see Status, `SimWorld.Behaviour`, and [ECO.md](../formats/ECO.md#combat-unit-scripts-tank-advancedtank-aitank-helicopter)):
the nearest enemy unit in their own sight (a building only when no unit is in sight), the attacker otherwise; back to
where the fight began beyond 12 cells; idle artillery waits for orders; computer players' units answer their attacker
first and flee with empty ammunition weapons. Same build, the old idle engagement switched back on with
`--legacy-behaviour=1` for "before".

AI-vs-AI, Summer Bay, Hard (slot 0) against Normal (slot 3), mirror matches ED, UCS and LC, seeds 2150 and 7, 25 minutes,
money 20 000:

| | Before (old idle engagement) | Now (unit scripts) |
| --- | --- | --- |
| Result | Hard 6 of 6, all by elimination at 7:48-15:22 (UCS 7:48 / 8:38, LC 10:59 / 13:16, ED 15:22 / 15:21) | Hard 6 of 6, all by elimination at 8:34-17:22 (UCS 10:22 / 8:34, LC 9:56 / 11:32, ED 17:22 / 15:02) |
| Hard's kills / units lost (6 games) | 397 / 112 | 418 / 123 |
| Armed units idle 3+ minutes | 0 % for every player | 0-3 % |
| Units stuck (unit-seconds per player and game) | 0-54 (a Hard ED's three repair units waiting with an attack order for 64-84 s) | 0-7 |

No stalls in either; the fights last a little longer (the defenders now go for the attackers' units first and return to
their posts) and the winner is the same in every game. The replay self-test (Summer Bay, Hard computer players, 60 + 63
checkpoints), smoke 109/109 and QA `units,build` (65/65) pass.

## Shots as in the original (2026-11-27, #80)

What changed: missile speeds in position units per tick (rockets, plasma and ion four times slower than before), bullets
and shells hit at once, units in the line of fire hold or take the shot, misses fly on, area hits strike friend and foe,
beams deal their damage in parts (PAR.md "Projectile flight"). Compared on two pinned builds, `main` 940b449 and the
branch, with `tools/balance/Run-AiMatchups.ps1` (72 games each: hard:normal, normal:easy, expert:hard on `_Skirmish8` and
`_Skirmish14`, all side pairs, seeds 1 and 2, 25 minutes):

| Matchup and map | Before | After |
| --- | --- | --- |
| hard:normal `_Skirmish8` / `_Skirmish14` | 12-0 / 6-6 | 12-0 / 8-4 |
| normal:easy `_Skirmish8` / `_Skirmish14` | 12-0 / 12-0 | 12-0 / 12-0 |
| expert:hard `_Skirmish8` / `_Skirmish14` | 8-4 / 9-3 | 12-0 / 9-3 |
| Wins by side (ED / LC / UCS, of 48 each) | 21 / 19 / 32 | 22 / 21 / 29 |

The difficulty levels keep their order and the sides come a little closer, so the AI's weapon valuation
(`FactionCatalog.Dps`, which still counts every shot as a hit) was left as it is: no measurement showed a wrong order. The
AI's range reads take the unit's range with experience and researched ammunition (`SimWorld.MaxRangeOf`); that change
came after the series above. The replay self-test (Summer Bay) and smoke 109/109 pass.

## The original's weapon pace and the air's heat (2026-11-30, #89)

What changed (PAR.md "Weapon pace", "Base temperature"): an aimed weapon looks for its shot every 11 ticks instead of every
tick, turns again after a quarter cell's move, lasers and electro cannons hold their beam for `TimeOfShoot` + 1 ticks before
their delay starts (the original's SDI does too, but the port's SDI keeps its own anti-missile loop until
[#84](https://github.com/N2Devil/blue-heat-port-earth2150/issues/84)), salvos are whole or not at all, and units hold the air's laser heat ((air + 45) × capacity / 345; 30 °C
on a summer morning is 22 % of the capacity). Damage per projectile and the ammunition were the original's already. The
designer's "Schaden" (the original's own formula, `CombatMath.RatedDamage`) is unchanged and now overstates what a
weapon deals, as in the original.

Time to kill (`Balance.tscn --ttk`, same weapons and targets as above; "rules" is `FormulaTtk`, which now follows the
original's pace and heat too):

| Attacker → target | Before (main 7edb533) | After | Rules |
| --- | --- | --- | --- |
| Pamir 25 mm (`EDWCA1`) → Tiger | 39.0 s | 42.9 s | 42.9 s |
| Lunar MG (`LCWCH1`) → Pamir | 59.0 s | 64.9 s | 64.9 s |
| Tiger grenades (`UCSWTSG1`) → Pamir | 14.2 s | 15.4 s | 13.2 s |
| Spider rockets (`EDWSR1`) → Tiger | 49.1 s | 53.8 s | 51.7 s |
| ED laser (`EDWSL1`) → Panther (heat 300) | 5.0 s | 6.4 s | 6.4 s |
| ED heavy laser → Panther with medium shield | 12.8 s | 19.5 s | 19.2 s |
| UCS plasma (`UCSWTSP1`) → Pamir | 2.3 s | 4.4 s | 3.9 s |
| UCS heavy plasma (`UCSWBHP1`) → Kaukasus | 4.9 s | 10.0 s | 9.4 s |
| UCS heavy plasma → Kaukasus with medium shield | 11.2 s | 23.8 s | 23.1 s |
| LC electro (`LCWSL1`) → Pamir | 3.3 s | 8.0 s | 7.8 s |
| LC heavy electro (`LCWHL1`) → Kaukasus | 39.0 s | 42.4 s | 42.4 s |
| Tiger grenades → ED power plant | 40.9 s | 44.8 s | 42.9 s |
| UCS heavy plasma → ED power plant | 12.4 s | 26.5 s | 25.9 s |
| ED heavy laser → UCS power plant | 254 s | over 300 s | over 300 s |

The "rules" column is a separate computation of the original's rules only in the timing of the shots, the cooling and the
shields: `FormulaTtk` takes the ambient temperature (`AmbientOf`), the base heat (`BaseHeat`) and the delay rule
(`RulesDelay`) from the same code as the simulation, so those functions are not checked by it. The two differ by
design in two places: `FormulaTtk` deals a beam's damage at once, the simulation spreads it over the beam (five parts over a
laser's 20 ticks), so beam rows may differ by up to the beam's length (the heavy laser against the Panther, for one); and
the rule computation leaves out the projectiles' flight times and the turret's turn, so the grenade and rocket rows differ
by those too, not only the beam rows. `FormulaTtk` also times the cooling and the shield regeneration with counters of its
own, while the simulation runs them on its common tick grid, so the laser and shield rows can differ for that reason too.

Bullets, shells and rockets lose about a tenth (a 20-tick delay becomes 22), plasma and the LC electro cannons more than
half: plasma fired every 5 ticks while its battery lasted and now every 11, the electro cannon every 12 and now every 31.
Lasers fire every 32 ticks instead of 20 but find their targets a fifth heated already. The heavy plasma still beats the
Kaukasus' heavy cannon one on one (10.1 s instead of 5.0 s), the ED heavy laser still beats the LC heavy electro cannon
(2.0 s). The sonic cannon (20.8 s against a rule of 4.4 s: its wave weakens with the distance, which the rule leaves out)
and the LC Moon's rockets (no kill in 50 rounds) are as before.

AI-vs-AI on two pinned builds, main 7edb533 and the branch, with `tools/balance/Run-AiMatchups.ps1` (72 games each:
hard:normal, normal:easy, expert:hard on `_Skirmish8` and `_Skirmish14`, all side pairs, seeds 1 and 2, 25 minutes):

| Matchup and map | Before | After |
| --- | --- | --- |
| hard:normal `_Skirmish8` / `_Skirmish14` | 12-0 / 6-6 | 12-0 / 5-7 |
| normal:easy `_Skirmish8` / `_Skirmish14` | 12-0 / 11-1 | 12-0 / 12-0 |
| expert:hard `_Skirmish8` / `_Skirmish14` | 11-1 / 9-3 | 12-0 / 11-1 |
| Wins by side (ED / LC / UCS, of 48 each) | 24 / 19 / 29 | 25 / 19 / 28 |
| Games ended by the last building | 49 | 47 |

The stronger level wins 64 of 72 (61 before); on `_Skirmish14` Hard and Normal stay even, as before (the map's long way
round). The sides barely move: slower plasma and electro cannons cost UCS and LC about as much as slower lasers cost ED.
The AI's valuation of designs (`FactionCatalog.Dps`, from `CombatMath.DamagePerSecond`) follows the pace on its own; its
counter-design rating (`AiPlayer.Production.CounterPower`) still divides by `ShootDelay` and was left as it is, since no
measurement showed a wrong order. The replay self-test (Summer Bay) and smoke 109/109 pass.
