# LC campaign

Part of the [roadmap](../ROADMAP.md). The Lunar Corporation campaign's own data and missions. How every campaign runs,
with its two worlds, transporter and evacuation, is in [Campaign and mission scripts](campaign.md); tags as there.

## Base and buildings

- **Home base [V]:** `!baseLC`, world 3 (`LoadBase`); `SetAvailableWorlds` 9, the mission area and the own base. The
  campaign script opens the mission choice after 700 ticks.
- **Landing zone and transporter [V]:** `LCBLZ`; its transporter is `LCUTA1`.
- **Resources [H]:** the mining refinery `LCBSR` (output transport sluice, 2000 CR per transport) ships to the home base
  with the resource transporter `LCUTO1`; the LC main base `LCBBF` is its local receiver. The recyclers keep crediting
  the player.
- **Evacuation [V]:** the space port `LCBSS` launches the shuttle `LCUSS`; `TotalOrbitalMoney` 500,000; the evacuation
  news `CS301`-`CS305` play one every 10 launches.
- **Direct starts:** in home-base delivery an LC landing zone orders buildings, also in campaign play.

## The hero

- The hero is the base script's script unit 0 in every world, and every 600 ticks the base script checks that he is
  alive, next to the evacuation [V].
- 11 missions ask for him (312-354; `GetWorldNum`, `unit.IsInWorld(n)`) [V].
- In direct starts he lands with the delivered units and is flown home from a landing zone while the goal to bring him
  back to the main base is open. In campaign play he goes in and out of the transporter like any unit, and both scripts
  follow him (`MissionHandles.Foreign`, `CampaignWorldLink.Locate`).
- Left in the mission area when it ends, he is lost. The base script answers with `CSKilled` and code 6, which ends the
  campaign, as in the original.

## End of the campaign

- **Deadline [V]: the original never ends the LC campaign by it.**
  - After 20 reports the LC base script's `Timer0` adds the failure briefing (`translateCampaignLCFailed`), sets its
    result to 5 and returns 5, but does not switch the script to its losing state `S5`.
  - The engine discards what a timer event returns: `0x5906A0` (a world script's timers 0-7) and `0x571440` (the
    campaign script) call the handler through `0x6CE3A0` and do not use the result.
  - Code 5 reaches the campaign only from `S5`, and only the branches of `S4` lead there: too little money at
    `CustomEvent0`, the space port lost, the hero dead.
  - So the original shows the failure briefing, repeats it with every later report, and goes on. UCS and ED call
    `EnableNextMission(0, 5)` at that point instead.
- **[port, differs]:** `CampaignRuntime` ends the campaign as lost after `ReportInterval` × 20 for all three factions,
  LC included. Whether to keep the original's flaw is a parity question still open.

## Missions

- **LC 312, 314, 331, 342, 344, 353, 354** start with a landing zone only: the player flies units in.
- **Playability fixes** ([ECO.md](../formats/ECO.md#mission-playability)): `SetAlly` is mutual (LC 312, 323, 341).
