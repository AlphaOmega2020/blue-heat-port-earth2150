# Economy, production and research

Part of the [roadmap](../ROADMAP.md).

## Status

- Economy in the sim: ore field from LND, mines, container transporters (ED), digging harvesters (UCS), refineries, LC mining refineries, power balance (shortages slow production), starting credits.
- Production and construction in the sim: factory queues paid at start with cancel/refund and rally points. Building placement is validated against footprints; builders construct (LC buildings come down under their building transporter, `SimWorld.LcDelivery`, issue #14); unfinished buildings stay inert.
- Building footprints are the original ones: the rotated 4×4 occupancy masks in the MSH header ([MSH.md](../formats/MSH.md)), turned with the building (`LevelLoader.ShapeOf` gives a building's four shapes to its rules, `StructureStats.Footprint`; the simulation computes the cells from it, `SimWorld.FootprintOf`, and `LevelLoader.FootprintCells` does the same for level loading, the ghost, the AI and the starting kits). They are read from the original mesh even when a mod replaces the model, and fall back to the model's bounds only for meshes without a mask. They were checked on all 88 building meshes and on the 109 levels: no placed unit stands on a footprint, no two buildings overlap, and all 13 door slots open next to the footprint (`Earth2150.Probe footprints`, 3 `FootprintTests`). The headless mission tests use the masks too.
- Research in the sim: the original tree (225 topics; skirmish or campaign costs and times), a queue with the original's chains, pauses and cancelling, powered research centres (up to three speed it up), and requirements enforced on production and construction. Game-mode gates are never researchable. Missions can grant or disable topics. The research window and the interface tabs: see [Research window and interface tabs](interface.md#research-window-and-interface-tabs).

## Economy and production

Rules read from Earth2150.exe on 2026-10-22 (addresses and evidence in [PAR.md](../formats/PAR.md#economy-and-production-rules-read-2026-10-22));
tags: **[V]** read from the code, **[H]** consistent evidence, **[M]** inferred, **[port]** the port's own decision.

- **Military unit limit [V].** A credit budget per player, not a unit count: what a player's military units (a weapon
  in any slot, or a minelayer) are worth together, at their design price. The engine's default is 150,000 CR, enabled;
  the campaign scripts set 15,000-40,000 for the player (UCS 114-153, ED 215-265, LC 331-362 and the base scripts), the skirmish AI
  scripts switch their own off. A factory reserves an item's price when it starts it and waits while less is left
  („Einheitenlimit erreicht!“); a destroyed unit or a cancelled item frees its credits; orders are never refused.
  Factories, shipyards and the LC base show „CR für Einheiten: %d“.
  - **The option [port].** The user decided (2026-10-22) that armies may be bigger than in 1999: the limit binds only
    with „Einheitenlimit wie im Original“ (Optionen › Welt & Wetter, `GameSettings.OriginalUnitLimit`, `[world]
    original_unit_limit`, default off). It is a launch setting (`SimWorld.OriginalUnitLimit`, in the state hash when on):
    skirmish setups carry it (`unitlimit=1`, so the network start message gives every peer the host's), campaign and
    level launches carry `GameLaunch.OriginalUnitLimit`, saves and replays record it (`"unitLimit": true`); the campaign's
    base world takes the mission world's. Off, nothing limits armies (the old unit-count reading is gone too); on, the
    weapons factory shows „CR für Einheiten“ and the computer players stop queueing combat units that would not fit.
    Units placed by the level or created by scripts do not count [M].
- **Add-ons [V].** A building with `SlaveBuildingId` takes up to `MaxSubBuildingCount` add-ons by its own command, each
  placed next to the building or one of its add-ons: the LC solar power plant 10 solar cells („Solarzelle“, 100 CR, 100
  power each; the plant gives none of its own), the UCS nuclear plant 4 reactors („Atomreaktor“, 500 CR, 200 power each
  on top of its 400). Their power counts only while they are attached to their finished master of the same owner.
  `AddOnCommand` (generic: ED silos and UCS plasma cannons use the same mechanism once their buildings work), paid when
  placed, self-assembling (LC solar cells come down under the building transporter, `SimWorld.LcDelivery`); the HUD's command card offers „Solarzelle“ / „Atomreaktor“ on slot 2 for a selected plant with
  room, placed like a building (the ghost checks the touching rule). Levels attach their solar cells and reactors by
  the MIS link (540 of 611 cells, 200 of 203 reactors; the others stay without power, as in the original). Before
  (until 2026-10-22) every `LCBPP` counted a full field of 1,000 for free and the level's cells counted again, and UCS
  plants were stuck at 400.
  - **Batteries [V, per player: port].** LC's battery `LCBBA` stores `FullEnergyPowerInDay` for one day (500 × 16,384
    ticks): surplus charges the batteries that are not full, a shortfall is covered by those with energy, shared out
    evenly („%d%% aufgeladen“, „Status: lade auf...“ / „entladen...“). The original does it per power network; the port
    has one network per player.
  - **Starting kit [port].** An LC slot the map did not prepare for LC gets its solar power plant with 5 cells, as
    Summer Bay's LC slot.
  - **Computer players [port].** Power comes first from a free add-on slot (a solar cell at 100 CR for 100 power, a
    reactor at 500 CR for 200), one at a time per plant, on the free touching site nearest home; then a new plant.
- **Balance (2026-10-22).** AI series before and after the add-ons (the same working tree, only the power model
  reverted for "before"): Summer Bay and Nests, seeds 2150 and 7, 25 minutes, p0 against p3; per map 6 Hard-vs-Normal
  mirrors and 12 Normal 1v1s in both faction orders. Hard beats Normal 12/12 before and after. Normal 1v1 wins
  before → after: ED 12 → 9, UCS 8 → 6, LC 4 → 9 of 16 games (Summer Bay LC 2 → 4 of 8, Nests 2 → 5 of 8); average
  income in the 1v1s ED 61,000 → 56,500, UCS 87,300 → 83,000, LC 62,800 → 70,600 CR. ED mirrors are identical (ED
  has no add-ons). LC plays: its computer players add solar cells as the base grows (one at a time per plant) and
  win more than before; UCS spends 500 CR per 200 power instead of 1,500 per 400 on new plants.
- **Night and clouds [V, not implemented].** In the original a solar plant's output follows the game clock:
  `t = (tick >> 6) & 255` (a day of 16,384 ticks = 13 min 39 s, starting at 09:00) gives 0 % until t = 70 (06:34), rising to 100 %
  at 95 (08:54), 100 % until 180 (16:52), 0 % again from 210 (19:41); on average 44 % of the nominal power, none for 45 %
  of the day. Clouds scale each cell further to 40-100 % by the local density of the weather map. That is why LC has
  batteries („deliver it at night or during cloudy periods“, ReadMe). The port ties nothing in the simulation to the
  visible time of day, which is a per-player presentation option. Proposal for a deterministic version: a solar clock
  in the simulation from the tick alone, exactly the original's (`((tick + 6144) >> 6) & 255`, the table above in
  integer percent), independent of the visible day length (with „Original (13 Min. 39 s)“ the sky matches it; with other
  lengths the plant's panel would show the solar percentage); clouds either left out or a sim-side cloud factor per map
  region from the game seed, updated every 64 ticks. Balance cost: LC would need batteries and about twice the cells.
  Open for the user to decide. (Since 2026-10-22 the clouds of the simulation's own weather, scripted or made by a
  weather control centre, do dim solar cells; see [Super weapons and weather](super-weapons-and-weather.md#super-weapons-and-weather).)
- **Self-destruction and cancelled sites [V, refund: port].** „Zerstörung“ (`translateCommandAutodestruction`, slot 0 of
  the command card for own buildings) starts a 10-second countdown („Selbstzerstörung: %ds“ in the panel); pressed again
  it stops. At zero the building is destroyed (it takes 32,767 damage in the original). A construction site destroyed
  that way gives back the credits of its part not built yet (ReadMe: „Any unused resources will be returned“; the
  original's ED/UCS sites pay as they are built, the port's are paid when placed, so the refund is the price × the
  build time left). No key: the original had none. `SelfDestructCommand`, `ConstructionCancelled` event (floating
  credits).
- **Production loop [V].** „Wiederholen“ (`translateCommandProductionContinuous`, „Produktionsschleife“; slot 1 for
  factories) makes a factory put each finished item at the back of its queue, so the queue repeats. `SetProductionLoopCommand`.
- **Building info [V].** Mines, LC recyclers and mining refineries show the ore left within reach as the credits it
  will still make („%d Rohstoffe“, or „Mine erschöpft“): the 7 × 7 cells' ore in whole containers, the last rounded up.
  ED refineries show „Container übrig: %d“, UCS refineries (fed through a sluice) „Verbleibende Rohstoffe: %d“. Power
  plants show their output with their add-ons and „Solarzellen: %d/%d“ or „Reaktoren: %d/%d“; add-ons „Strom: %d“ (or
  that they have no plant).
- **Tests:** 12 in `AddOnTests` (cells only on their plant, the touching rule and the room, reactors, batteries,
  self-destruction and the refund, the loop, no limit without the option, the credit budget and its reservation, the
  new state through a world snapshot and in the state hash), 4 in `EconomyRulesTests` (the original data: masters,
  powers, the battery, the add-ons kept out of the build menus, the levels' links) and `MissionUnitLimitTests` (the 25
  campaign missions that set a limit run their first minute with the original limit on, without a script fault: the
  local player gets 15,000-40,000 CR, the level's own units count nothing); QA `economy` (see QA).
