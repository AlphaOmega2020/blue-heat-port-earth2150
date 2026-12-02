# Economy, production and research

Part of the [roadmap](../ROADMAP.md).

## Status

- Economy in the sim: ore field from LND, mines, container transporters (ED), digging harvesters (UCS), refineries, LC mining refineries, power balance (shortages slow production), starting credits.
- Production and construction in the sim: factory queues paid at start with cancel/refund and rally points. Building placement is validated against footprints; builders construct (LC buildings come down under their building transporter, `SimWorld.LcDelivery`, issue #14); unfinished buildings stay inert.
- Building footprints are the original ones: the rotated 4×4 occupancy masks in the MSH header ([MSH.md](../formats/MSH.md)), turned with the building (`LevelLoader.ShapeOf` gives a building's four shapes to its rules, `StructureStats.Footprint`; the simulation computes the cells from it, `SimWorld.FootprintOf`, and `LevelLoader.FootprintCells` does the same for level loading, the ghost, the AI and the starting kits). They are read from the original mesh even when a mod replaces the model, and fall back to the model's bounds only for meshes without a mask. They were checked on all 88 building meshes and on the 109 levels: no placed unit stands on a footprint, no two buildings overlap, and all 13 door slots open next to the footprint (`Earth2150.Probe footprints`, 3 `FootprintTests`). The headless mission tests use the masks too.
- The ground under buildings is levelled as in the original (issue #34, `SimWorld.SiteGround`): the vertices of a building's rectangle go to one level, a site's step by step while it is built, a building put down complete (a level's buildings, an LC building touching down, a starting kit) at once; a site the ground around refuses is not placed, and buildings stand at their level. Rules and evidence in [simulation.md](simulation.md), "Ground under buildings".
- Research in the sim: the original tree (225 topics; skirmish or campaign costs and times), a queue with the original's chains, pauses and cancelling, powered research centres (up to three speed it up), the price paid in parts while a topic is researched and, in a campaign, one research for the home base and the mission area paid by both (issue #12, see the research window's section), and requirements enforced on production and construction. Game-mode gates are never researchable. Missions can grant or disable topics. The research window and the interface tabs: see [Research window and interface tabs](interface.md#research-window-and-interface-tabs).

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
    with „Einheitenlimit wie im Original“ (Optionen › Spielablauf, `GameSettings.OriginalUnitLimit`, `[world]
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
  the MIS link (540 of 611 cells, 200 of 203 reactors; the others stay without power, as in the original). The add-on
  is placed with its built-in equipment (`InitCannonId1`): every add-on whose slave building has such equipment gets its
  parts (`RulesAdapter.AddOnOf`), not only LC's solar cell `LCBSB`, which carries its panel `LCCSB`, as a level's
  and the starting kit's cells do (until 2026-12-02 the command placed the bare stand). Before
  (until 2026-10-22) every `LCBPP` counted a full field of 1,000 for free and the level's cells counted again, and UCS
  plants were stuck at 400.
  - **Batteries [V].** LC's battery `LCBBA` stores `FullEnergyPowerInDay` for one day (500 × 16,384
    ticks): surplus charges the batteries that are not full, a shortfall is covered by those with energy, shared out
    evenly („%d%% aufgeladen“, „Status: lade auf...“ / „entladen...“). The original does it per power network; the port
    too (`SimWorld.Power` balances each network on its own, see [PAR.md](../formats/PAR.md)).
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
- **Night and clouds [V; length of day: port].** Always on since 2026-12-02 (before, it was the rule
  `PlayRules.SolarDayNight`, which no game set, so solar cells gave full power at any hour and batteries never
  discharged; a saved or typed `solar` rule is now ignored): solar plants and cells scale their power by
  `SimWorld.DaylightOf` of the simulation's clock (`ClockStep`), which a script's `SetTime` moves (issue #54,
  [Simulation](simulation.md): "The rest of the night"), and the sky shows that clock in every game
  ([World and rendering](rendering.md)).
  - **Length of day [port].** The options' „Tageslänge“ (and the cycle switch: off stops the clock) sets how many ticks
    the clock's day lasts: live in a single-player game, `SetDayClockCommand` (`World.DayClockSync`, also
    `--day-length`, `--daynight=off` and `--time`), so replays and saves (`DayLengthTicks`) carry it; a network game
    fixes the host's length at the start (the setup's `daylength=`, set on every peer, the command refused:
    `SimWorld.DayClockLocked`), as a client option must not change the shared rules mid-match. The
    original's day is 16,384 ticks (13 min 39 s); the option's default since 2026-12-02 too (before, 24 min). A battery holds `FullEnergyPowerInDay`
    for one day at that length (`SimWorld.BatteryCapacityOf`: × the length, the original's × 16,384) and its charge is
    scaled with a change, so a night costs a battery the same share at any length.
  - **Computer players [port; the original's AI scripts were not read for it].** They plan with the power their cells give
    over a day (`AiPlayer.ProjectedPower`: nominal × the day's share of sun, Σ daylight percent / 256 / 100, about 44 %)
    and build batteries (`FactionCatalog.Battery`, `AiPlayer.BuildBattery`) once the base has solar power, right after the
    first power want, when the day's share is short of the nominal: enough to carry what the base needs beyond its other
    plants through the night at the set length, counted as the energy the cells fall short of the need over the day's 256
    steps (`SimWorld.SolarShortfall`: the 117 dark steps and the dawn and dusk ramps, where the cells give less than the
    need; 26 cells against a need of 1,050 come to 8,548,736, more than one battery's 8,192,000), at most 8, one at a time,
    beside the network; and more cells when the day's share falls short of the need. AI runs (`_Skirmish8`, LC vs ED, 25 min) show
    the second battery once the base grows; no balance series has been run with the night yet.
  - **The panels [V].** A cell's panel (`LCCSB`, the cell's equipment on Turret1) moves as in the original
    (`World.SolarPanelPose`, Earth2150.exe 0x4C86B0 → 0x423250 → 0x4233C0 on each clock step, 0x4272A0 every tick): at
    night (t ≤ 70 or t > 210) it folds (class C backwards a frame a tick to 0) without turning; at dawn (t = 71) it turns
    to `t − h` (h: the building's heading) at its `MaxAlphaPerTick` (1/256 of a turn a tick, the shortest way), then
    unfolds over its 39 frames; open, its yaw is `t − h` on every step, so all panels point the same way and follow the
    sun. Only the picture: the power does not depend on it (0x423020). The port derives the pose from the clock alone
    (no state): a cell attached during the day takes the pose of the hour at once (the original's starts closed and
    opens on the next step); the yaw follows the clock again from the first step after the turn at dawn ended, as the
    original sets it on a step.
  - Tests: `PowerNetworkTests.The_solar_shortfall_*` (the batteries' energy over the day), `PowerNetworkTests.At_night_solar_cells_give_nothing_and_the_battery_covers_the_base`,
    `A_longer_day_gives_the_battery_a_longer_night_to_bridge`, `A_battery_charged_above_the_original_days_capacity_survives_a_snapshot`;
    `SolarPlanningTests` (the batteries wanted, a cell's daily share and what a cell is expected to give with the clock stopped: the daylight it stopped at); `NightClockTests` for the clock's length, its lock and the tick origin across a snapshot; `CampaignClockTests` for the two worlds' clock; `SolarPanelPoseTests` (Controls.Tests: the panel's fold, dawn turn and yaw); `GameTypeTests.Setup_text_carries_a_network_games_length_of_day`.
    Checked 2026-12-02: `--smoke-levels` (all 109 levels), `--replay-selftest=600` on `_Skirmish8` at the original day and
    with `--day-length=24` (the command recorded and replayed, all checkpoints matched), QA `clock` and `economy` (LC).
    `--net-selftest` host and join with `daylength=24576`: both peers set the length before the first tick with the clock
    locked, the guest's day clock command at tick 100 is refused, and the final hashes match on both peers. The self-test checks
    the final length against the setup's on every peer, that the refusal was seen (each peer's simulation raises a `CommandRejected`
    "the length of day is fixed for this game"; the guest fails if it issued the command and saw none, the host if it saw none in a
    game of two humans who both stayed that ran to tick 400 or later, and the `day length` line prints the count of refusals), and the hashes; in the run
    both peers counted one refusal.
  The account as first written:
  In the original a solar plant's output follows the game clock:
  `t = (tick >> 6) & 255` (a day of 16,384 ticks = 13 min 39 s, starting at 09:00) gives 0 % until t = 70 (06:34), rising to 100 %
  at 95 (08:54), 100 % until 180 (16:52), 0 % again from 210 (19:41); on average 44 % of the nominal power, none for 45 %
  of the day. Clouds scale each cell further to 40-100 % by the local density of the weather map. That is why LC has
  batteries („deliver it at night or during cloudy periods“, ReadMe). The port ties nothing in the simulation to the
  visible time of day, which is a per-player presentation option. Proposal for a deterministic version: a solar clock
  in the simulation from the tick (the game's clock now adds `ClockOffset`), exactly the original's (`((tick + 6144) >> 6) & 255`, the table above in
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
- **Containers [V; issue #38].** ED's cycle (`SimWorld.Containers.cs`, on screen `ContainerAnimator`), read from the
  carrier script `units\Carrier.eco` (the AI's `units\Ai\Carrier.eco` runs the same trip) and from Earth2150.exe
  (0x459C50, 0x45A720, 0x423670-0x423850, 0x4260A0, 0x426580, 0x42E850; details in
  [PAR.md](../formats/PAR.md#containers-read-2026-11-04)):
  - **Mine.** It holds one container (the port had six). `TickPerContainer` (160), then the crane runs the container out
    (class B of the mesh, 32 frames, one a tick); a transporter can take it only when the crane has stopped, and the next
    one starts only when this one is taken. One mine gives a container in 218 ticks at the most (160 + 32 + 26 of the
    grabber up to the hand-over) instead of 160.
  - **Transporter.** It carries one container (the port had two, the script only asks whether it has one). At the mine or
    refinery it drives to a loading point: TR1 and TR2 in turn, the other when that one is blocked, TR3 for aircraft. It
    turns its back to the container (the slot's heading, at its chassis' turn rate) and waits for its turn: a building
    serves one transporter at a time, and a transporter that is lost there frees it after 400 ticks. The grabber runs down
    (`AnimContainerDown`, EDSCA1 24 frames after the first, one a tick: 0x45BFC0, 0x45C030), reports the run done a tick
    after its last frame, and on the next tick the container changes hands and the building is free for the next
    transporter (states 0x1C-0x1D of 0x459C50); then it runs up (23 frames) and is done a tick after the last. It unloads
    with the same ranges backwards (states 0x23-0x26). Loading takes 50 ticks with EDSCA1. An order frees the building
    at once.
  - **Refinery.** It takes a container in (32 frames) before it counts it as waiting, then smelts it: from the next tick it
    pays 500 / `ContainerSmeltingTicks` credits a tick for that many ticks and what is left over a tick later (0x426580;
    ED's 50 ticks pay 10 each and nothing at the end). `CreditsEarned` comes every tick with what came in, so money, statistics and missions agree
    when a refinery is lost halfway, and carries the whole load's `Total` on the last tick for the HUD. UCS's refineries
    are fed through a sluice: no transporter unloads there (`StructureStats.Sluice`). Snapshots before version 5 smelt
    the container in hand again, because they had paid nothing for it yet.
  - **On screen.** The container stands with its base on the MI1 mark of the moving part; SS1 gives its heading. Measured
    in the QA run the crane and the grabber meet at the hand-over within 0.01 cells on the ground and 0.12 in height.
  - **Routes (issue #6, stage 4; `SimWorld.Routes`).** An order click (the left one in the original mouse scheme, the right one in the modern) with transporters on a mine makes it their mine
    (`SetContainerSourceCommand`), on a refinery or transport base their refinery (`SetContainerDestinationCommand`), as
    the original's script takes these orders (a Shift+order click keeps queueing the old harvest order instead [port]);
    so do the original's command card buttons "mining place" and "processing place" (`translateCommandSetMine`,
    `translateCommandSetRefinery`; slots 4 and 5, a click on the building, for digging harvesters on ore; stage 6). The
    selected units' routes show as dashed lines (mine or harvest point to refinery) and as "Feste Route" / "Erntepunkt
    x, y" in the panel; the missions' `CommandSetContainerSource` and `…Destination` do the same. From such an order on
    a transporter keeps its route: the missing half is the nearest the original's search finds (own buildings,
    switched-on ones first, 0x412F80), kept for every later trip
    ([PAR.md](../formats/PAR.md#containers-read-2026-11-04), "Trips" [V]); a mined-out mine on the route is waited at
    for good; a building destroyed or no longer usable is dropped and the nearest taken again (a transporter takes its
    own player's mines and refineries only [port]: its container cycle treats any other building as lost, so an ally's
    is refused); with both loading points blocked it waits for its building. Saved and hashed (`EntityActivity.Route`).
  - **Not the original's [port].** A transporter without a route order still picks mine and refinery anew on every trip,
    leaves a mined-out mine, and starts by itself, where the original's waits for an order [V]: the computer players'
    transporters work that way, so their economy is unchanged by #6. A captured building is dropped from a route; the
    original's transporter would go on using it [H]. Loose containers on the ground (`FindSingleContainer`) are
    not implemented: no level or script places any.
    With both loading points of a building blocked the transporter takes another building or waits; only a building
    without points (a mod) is served from any side.
  - **Open.** The original's `building.moneyPerContainer` defaults to 250 CR, the port's container pays 500, for all
    factions (`CreditsPerContainer`). A transporter lost with a container loses it; whether the original drops it is not
    known.
  - **Air transporters (issue #6, stage 3) [V].** A Thor loads and unloads only on the TR3 cell and goes down over it
    first, as the original does (states 0x19 and 0x21 of 0x459C50): band by band to the lowest free band over TR3, without
    a ground cell (`SimWorld.Containers.DownOverLoadingPoint`, `AirPhase.PadDescending`/`OnPad`); then it turns and its
    grabber runs, and its next trip lifts it off ([PAR.md](../formats/PAR.md#containers-read-2026-11-04), "Aircraft at
    TR3"). The port holds band 0 over the point, not the original's building + TR3 height; a second Thor waits a band
    higher until the building is free. The supply centres' LN pad (supply transporters and rearming aircraft, issue #6,
    `SimWorld.SupplyQueue`, `SimWorld.Rearm`) is the same [port] choice: the lowest free band over the pad instead of
    "building + LN", and no turn to the pad heading before the 40-tick wait.
  - **Harvesters in the original (`units\Harvester.eco` 2.8.7, read 2026-11-19 for #6) [V].** One harvest point, which
    is also the cell it works: an order (`SetHarvestPoint`, "Ernten" on the ground) sets it and sends the harvester
    there; each cell it moves on to becomes the new point. When the cell runs dry it asks the engine for ore
    (`FindResource`) and takes the found cell only within 12 cells of its current point or 10 cells of its refinery's
    unloading point (largest + smallest / 2); otherwise it stands idle. Full, it drives to its refinery; without one it
    stores the nearest it finds (`SetHarvesterBuilding`), and `SetContainerDestination` (the transporters' "Raffinerie"
    order) sets it. After unloading it goes back to its point. It starts idle and waits for an order; the point is
    cleared only when the script ends (`InvalidateCurrentHarvestPoint`). Where the engine's `FindResource` searches
    from was not read.
  - **Harvest points in the port (issue #6, stage 4; `SimWorld.Routes`).** An order click with digging harvesters on ore
    sets their point (`SetHarvestPointCommand`, the missions' `CommandSetHarvestPoint`; a Shift+order click keeps
    queueing a move there instead [port]); an order click on a refinery sets their refinery. With a point the harvester
    digs there while ore is left on it, then takes the nearest ore (searched from where it stands [port]) only within 12
    cells of its point or 10 of its refinery (measured from the refinery's anchor cell [port]; the original measures
    from its unloading point, which the port picks anew at each unloading), else it unloads what it has and stands until
    it is given an order. Its refinery is kept like a transporter's. Harvesters without a point work as before.
    A digger in a tunnel (also one a mission script sends to a point there) still digs the surface ore above it, as it did
    before issue #6 ([#68](https://github.com/N2Devil/blue-heat-port-earth2150/issues/68)).
  - **Balance (72 AI games, 2026-11-05: Summer Bay and No way out, seeds 1 and 2, three pairs of difficulties, 25 minutes,
    against the same set before the change, with the computer players tuned as in [ai.md](ai.md)).** ED's income falls
    8.0 % over all games (48,800 → 44,900 CR; 14.6 % without the tuning), UCS's and LC's stay (+1.3 %, +2.1 %). The stronger
    side wins 62 of 72 instead of 64: Expert with ED 5 of 8 instead of 8 of 8 (few games), Hard and Normal with ED as
    before (6 of 8, 8 of 8). At 10:00 Expert with ED has 37,500-41,000 CR on Summer Bay (52,500-57,500 before) and
    26,700-27,000 on No way out (36,500-37,000 before). On No way out it had one mine at 10:00 in all eight games, at that
    mine's ceiling. In the one game traced the search found no site for a second one near the home field (of 529 sites
    229 blocked, 74 kept clear for the base, others taken by units or the base's power reach); that is this base's layout
    at that moment, other layouts were not tried. Stuck units fell from 342 to 2 unit-seconds: the queues at the mines
    are gone.
- **Tests:** 38 in `ContainerTests`; 12 in `AddOnTests` (cells only on their plant, the touching rule and the room, reactors, batteries,
  self-destruction and the refund, the loop, no limit without the option, the credit budget and its reservation, the
  new state through a world snapshot and in the state hash), 4 in `EconomyRulesTests` (the original data: masters,
  powers, the battery, the add-ons kept out of the build menus, the levels' links) and `MissionUnitLimitTests` (the 25
  campaign missions that set a limit run their first minute with the original limit on, without a script fault: the
  local player gets 15,000-40,000 CR, the level's own units count nothing); QA `economy` (see QA).
