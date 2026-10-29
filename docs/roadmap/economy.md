# Economy, production and research

Part of the [roadmap](../ROADMAP.md).

## Status

- Economy in the sim: ore field from LND, mines, container transporters (ED), digging harvesters (UCS), refineries, LC mining refineries, power balance (shortages slow production), starting credits.
- Production and construction in the sim: factory queues paid at start with cancel/refund and rally points. Building placement is validated against footprints; builders construct (LC sites self-assemble); unfinished buildings stay inert.
- Building footprints are the original ones: the rotated 4×4 occupancy masks in the MSH header ([MSH.md](../formats/MSH.md)), turned with the building (`LevelLoader.FootprintCells`, used by level loading, the ghost, the AI and the starting kits). They are read from the original mesh even when a mod replaces the model, and fall back to the model's bounds only for meshes without a mask. They were checked on all 88 building meshes and on the 109 levels: no placed unit stands on a footprint, no two buildings overlap, and all 13 door slots open next to the footprint (`Earth2150.Probe footprints`, 3 `FootprintTests`). The headless mission tests use the masks too.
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
  placed, self-assembling; the HUD's command card offers „Solarzelle“ / „Atomreaktor“ on slot 2 for a selected plant with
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

## Research

From a contributor's IDA notes (2026-10-24), checked against the code of `Earth2150.exe` (IEO 2.9; tags as above). The
queue rules (chains, pause, cancel, the centres' 100 / 85 / 70 %) are in
[interface.md](interface.md#research-window-and-interface-tabs); these are the price, the time and the payment.

- **Which price and time [V].** Each topic has two pairs in the rules (`CampaignCost`/`CampaignTime` and
  `SkirmishCost`/`SkirmishTime` in EarthTool's names; the topic record keeps them in file order at +0x0C/+0x14 and
  +0x10/+0x18). The original picks by the number of worlds loaded, not by the game type (the four terrain slots
  0x767AAC-0x767AB8; 0x531EB0, 0x531EF0, 0x531F20): two or more (a mission area open next to the home base) take the
  first pair, one world (a skirmish, or the home base alone between missions [H]) the second. The price is divided by the
  price divider (0x748E9C); the time is time × 1200 ticks / the time divider (0x748E98), so its unit is a minute. Both
  are fixed when the topic is queued (0x46E880): the time then also × the centres' factor (player +0x144), truncated.
- **Paid in instalments [V] (#12).** The topic researched pays at its first tick and then every 21 ticks (a countdown
  from 20 at player +0x148; 0x46F200). The instalment (0x46F0F0) is what is left divided by the 20-tick windows left
  (time left / 20), or all of it once 20 ticks or less remain; with more than one centre, an instalment that their
  number does not divide becomes instalment / centres + centres, so with two or three centres it is about a half or a
  third, and once less than 19 ticks are left the whole rest is asked for at once. When the centres change (0x46EF20)
  the time left and the full time of every queued topic are rescaled by new / old factor, the instalment becomes
  rest / windows + 1, and with no centre left the topic goes back to waiting.
- **Shared between the worlds [V] (#12).** One queue per player for all its worlds. Each instalment is split over the
  worlds by their research centres: world i pays centres(i) × amount / all centres, at least 1, from its own credits
  (counts at player +0x134 + 4i, the total at +0x130; 0x46F5C0). A world short of money pays what it has and the rest is
  asked of the worlds again, up to 10 rounds, the order of the worlds alternating from one instalment to the next
  (player +0x154). If it still is not complete, a message goes out once (event 4 or 5, 0x4CB420) and the research
  clock stands (player +0x14C) until an instalment is paid in full; a topic whose time has run out waits at 0 until its
  price is complete. The world without a centre pays nothing, while the centres of all worlds set the speed [H].
- **Done [V].** The topic leaves the queue, joins the researched set (0x529640) and is applied in each of the player's
  worlds (up to four, 0x4CD800); the computer player re-plans (0x576EB0); the first waiting topic whose prerequisites
  are met starts.
- **The port:** pays a topic in full when it starts (and refunds it in full); picks the pair by the level
  (`LevelLoader`: `_Skirmish*` levels the second, all others the first, `RulesAdapter.ResearchCatalog`), so the home
  base alone pays the first (campaign) price where the original asks the second; each world has its own queue, money
  and centres, and only finished topics are copied between home base and mission (`CampaignWorldLink.SyncResearch`).
