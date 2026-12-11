# LC campaign

Part of the [roadmap](../ROADMAP.md). The Lunar Corporation campaign's own data and missions. How every campaign runs,
with its two worlds, transporter and evacuation, is in [Campaign and mission scripts](campaign.md); tags as there.

## Base and buildings

- **Home base [V]:** `!baseLC`, world 3 (`LoadBase`); `SetAvailableWorlds` 9, the mission area and the own base. The
  campaign script opens the mission choice after 700 ticks.
- **Landing zone and transporter [V]:** `LCBLZ`; its transporter is `LCUTA1`.
- **Resources [H]:** the mining refinery `LCBSR` (output transport sluice, 2000 CR per transport) ships to the home base
  with the resource transporter `LCUTO1`; the LC main base `LCBBF` is its local receiver. The recyclers keep crediting
  the player [port].
- **Evacuation [H]:** the space port `LCBSS` launches the shuttle `LCUSS`; `TotalOrbitalMoney` 500,000.
  - The evacuation news `CS301`-`CS305` [V] are five clips: the first at half of the shuttle's
    `ShowVideoPerTransportersCount` (10) launches, then one each time that many more have flown (`0x471490`), so at
    launches 5, 15, 25, 35 and 45.
  - [port, differs; issue to open]: the port plays them at launches 10, 20, 30, 40 and 50.
- **Without the base alongside** (direct starts, free play): LC has no builder to deliver. Its buildings are ordered
  from the side's own panel, whatever is selected (`GameHud.LcBuildPanel`), with and without the base.

## The hero

- The hero is the base script's script unit 0 in every world, and every 600 ticks the base script checks that he is
  alive, next to the evacuation [V].
- 11 missions ask for him (312-354; `GetWorldNum`, `unit.IsInWorld(n)`) [V].
- Where no base runs alongside (direct starts, free play, `--base-world=off`) he is put next to the landing zone
  (without one, next to the player's start position), alone or with the delivered units, and is flown home from a landing
  zone while the goal to bring him back to the main base is open. With the base he goes in and out of the transporter
  like any unit, and both scripts follow him (`MissionHandles.Foreign`, `CampaignWorldLink.Locate`).
- He keeps his number when the base is carried into the next game, in both transport models: standing in the base he is
  in its snapshot as the entity he is now (unloaded, he is a new one); on board a transporter
  `CampaignBaseWorldState.ScriptUnitsOnBoard` names his place among the units on board. A campaign saved before this
  (2026-12-11), after he had travelled and the base had been carried, has lost him already: it loads, and the base
  script still ends it with code 6.
- Left in the mission area when it ends, he is lost. The base script answers with `CSKilled` and code 6, which ends the
  campaign, as in the original. In the port the worlds run on for the 2.5 s until the debriefing appears, which pauses
  the game: on board a transporter by then, he comes along like any unit.

## End of the campaign

- **Deadline [V]: the original never ends the LC campaign by it.**
  - At the 21st `Timer0` (3,150,000 ticks) the LC base script adds the failure briefing (`translateCampaignLCFailed`),
    sets its result to 5 and returns 5, but does not switch the script to the state `S5`, which sends the result to the
    campaign.
  - The engine discards what a timer event returns: `0x5906A0` (a world script's timers 0-7) and `0x571440` (the
    campaign script) call the handler through `0x6CE3A0` and do not use the result.
  - Code 5 reaches the campaign only through `S5`, where `S4` goes when the money falls short after `CustomEvent0` or
    the space port is lost. `S5` also sends 4 (target reached) and 6 (the hero dead, through `S6`).
  - So the original shows the failure briefing; from then on it comes instead of the report every 150,000 ticks, and
    the campaign goes on. UCS and ED call `EnableNextMission(0, 5)` at that point instead.
- **[port, differs]:** the base script ends nothing at the deadline in the port either, but a mission that ends past
  3,000,000 ticks loses the campaign unless the base script has decided it or the evacuation target is reached
  (`CampaignRuntime`, for all three factions). Whether to keep the original's flaw is a parity question still open
  (issue to open).

## Missions

- **LC 312, 314, 331, 342, 344, 353, 354 [V]** start with a landing zone only: the player flies units in.
- **Playability fixes** ([ECO.md](../formats/ECO.md#mission-playability)): `SetAlly` is mutual (LC 312, 323, 341).
