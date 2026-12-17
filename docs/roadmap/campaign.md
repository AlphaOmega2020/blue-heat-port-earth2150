# Campaign and mission scripts

Part of the [roadmap](../ROADMAP.md). What holds for every campaign; each faction's own data and missions are in
[ED campaign](campaign-ed.md), [UCS campaign](campaign-ucs.md) and [LC campaign](campaign-lc.md).

## Status

- Campaign missions run their original scripts (`src/Earth2150.Mission`):
  - all 103 mission scripts' engine functions are covered: 68 implemented, 10 presentation and 27 recorded, with none missing;
  - 92 scripts on 82 levels run fault-free;
  - the scripts drive goals, briefings, money, spawns, diplomacy, research grants, AI configuration and mission end;
  - `MissionPanel` shows goals and messages.
- Campaign progression (`src/Earth2150.Mission/Campaigns`, `game/src/Campaign`, see [ECO.md](../formats/ECO.md#campaign-flow)):
  - the original campaign scripts run on a persistent per-faction state (`user://campaign_<faction>.json`; `--campaign-dir=DIR` for tests; nothing is written into user:// under `--no-save`);
  - the script's own logic decides unlocking, chapters (7 per campaign), chapter videos, mission results and the outros; the mission scripts' `EnableNextMission` calls are replayed in order;
  - carried between missions: the local player's research, research permissions (seeded from the home base script), script data (evacuation target, shared flags), mission time and the evacuation money (`GetMoneySentToOrbit`);
  - the campaign as in the original: it starts in its home base and lives there; the HUD's Earth (globe) chooses each mission, which loads next to the running base, and after the debriefing the player is back in the base (see [Two-world campaign](#two-world-campaign), "The campaign between missions"). The base simply goes on across these switches: it is carried exactly with every order in progress (builders, factories, research, harvesters, units on the move, the transporter), its own clock, the time of day and the campaign's game time; the seconds behind the debriefing and a window closed in the base are kept too;
  - campaign page, the campaign's entry point: progress per faction, mission states (erfüllt, gescheitert, verfügbar, später, gesperrt) as information, campaign status with the evacuation bar, "Kampagne starten" / "Fortsetzen" (into the home base), free play, new campaign with difficulty;
  - debriefing after every campaign mission: goals, statistics (units built/lost/destroyed, buildings, research, credits, time, the score) with „Statistik …“ opening the original's statistics window over it (every player of the mission, all five tabs, see [End-of-game statistics](interface.md#end-of-game-statistics)), newly available missions, back to the home base, retry or accept a defeat, outro;
  - campaign intro, chapter, mission and outro videos play when converted (skipped otherwise);
  - all three campaigns play through to their victory outro in tests (15 campaign tests); `--mission-end=won|lost[@S]` and `--debrief-auto=ACTION[@FRAMES]` drive hidden test runs;
  - the home base runs for the whole campaign: on its own between missions and as a second world next to every
    campaign mission (see [Two-world campaign](#two-world-campaign)): its base script, mining, research, transporters
    between the worlds and the space port's launches to orbit. A campaign mission without it (`--base-world=off`)
    keeps the stand-in that mission money counts as launched to orbit. The base script's verdict (evacuation paid, the
    space port lost, the LC hero dead, for ED and UCS also the deadline) ends the campaign at once between missions;
    during a mission it waits for the mission's end (a lost mission: until the player accepts the defeat) [port,
    differs: the original ends it at once during a mission too; issue to open]. Unless it decided the campaign, the
    port then checks for itself: the evacuation target reached wins the campaign, and otherwise more than 3,000,000
    ticks (20 reports) lose it for all three factions [port] (see [LC campaign](campaign-lc.md#end-of-the-campaign)).
    When no mission is left, the port wins the campaign if a mission of the final chapter was accomplished and loses it
    otherwise [port, differs: the original goes on, and from then on its base script also loses the campaign when the
    launched money, the base's credits and the credits in the space port's store together fall short of the target;
    issue to open].
- Every campaign mission can be won (audit and table in [ECO.md](../formats/ECO.md#mission-playability)). Of the 76 missions, 21 could not be won before; now:
  - home-base delivery (only where no base runs alongside: direct `--level` starts, free play, `--base-world=off`;
    otherwise campaign missions fly units in from the running base): a mission that starts with an empty landing zone
    gets the home base level's starting units next to the zone; one with a landing zone and units but no builder gets a
    builder (UCS, ED); the LC missions that ask for the hero get him;
  - artefacts are shown with their original meshes (`NEALOC`, `NEAALIEN1`) on their layer, glow, and vanish when taken. Since 2026-10-22 they are the simulation's (see the bonus artefacts below): any player's vehicle on the cell asks the script's Artefact event, which takes it only for the right player, as in the original;
  - `GetAttacker` answers from the sim's attacker tracking, `SetAlly` is mutual, and a mission's start can be fixed up (`MissionRuntime.Fixups.cs`); the missions concerned are in the faction files;
  - in-mission videos play over the paused game when converted and are skipped otherwise;
  - `MissionPlayabilityTests` (14 tests) play the first two missions of each campaign and the fixed ones through their goals headless, check that every underground artefact is reachable, and print the per-mission audit; debug `--mission-camera=off` keeps `--camera` for captures.
- Sim support for scripts:
  - diplomacy-aware combat and attacker tracking;
  - building permissions and the military unit limit (a credit budget; it binds only with the option „Einheitenlimit wie im Original“, see [Economy and production](economy.md#economy-and-production));
  - economy calibrated to the mission data (12.5 CR per ore unit).
  - 42 mission tests pass.
- Script runtime (`src/Earth2150.Scripting`): a C# interpreter for the ECO x86 subset. All 279 original scripts run fault-free against a stub host; 72 tests.

## Faction campaigns

| File | Contents |
|---|---|
| [ED campaign](campaign-ed.md) | `!baseED`, its buildings and evacuation, the end of the campaign, ED 211, 233, 271/272 and the playability fixes |
| [UCS campaign](campaign-ucs.md) | `!baseUCS`, its buildings and evacuation, the end of the campaign, what is recorded about its missions |
| [LC campaign](campaign-lc.md) | `!baseLC`, its buildings and evacuation, the hero, the deadline the original never applies, the landing-zone-only missions |

## Two-world campaign

What the original did, read from the campaign, base and mission scripts (`tools/re/eco_disasm.py --pseudo`), the rules
(`Earth2150.Probe transport`) and `language.lan`; tags as in [ECO.md](../formats/ECO.md): **[V]** read from every relevant
script or record, **[H]** consistent evidence (texts, rules), **[M]** inferred.

- **Worlds [V].** The campaign script loads the three base worlds (`LoadBase(world, mission, owner)`: 1 = `!baseUCS`,
  2 = `!baseED`, 3 = `!baseLC`) and every mission into world 0 (`LoadMission(0, n)`). `SetAvailableWorlds` is a bit
  mask of the worlds the player may visit: UCS 3, ED 5, LC 9 (the mission world plus the own base); codes 2/3 of
  `EnableNextMission` would open an enemy base, but no script sends them (see enemy bases below). Mission scripts ask `GetWorldNum()` and
  `unit.IsInWorld(n)` (the LC hero missions, see [LC campaign](campaign-lc.md#the-hero)). The home base script keeps
  running in its world for the whole campaign: phase goals, the 125-minute reports, the deadline after 20 reports (which
  the LC script never applies), and every 600 ticks the evacuation check (`GetMoneySentToOrbit`,
  `GetMoneyFromFinishedMissions`, `GetNumberOfBuildings(28)` = space port; LC: the hero alive).
- **Switching [H].** "Mit der Q-Taste oder dem Pfeilsymbol auf dem Spielinterface wechseln Sie die Ansicht zwischen
  Hauptbasis und Einsatzgebiet" (briefings); the key is `translateShortcutNextWorld` and the interface button
  `translateInterfaceBarNextLand`, both "Basis / Einsatzgebiet". `translateStartFirstMission`: the campaign starts in the
  main base, the globe chooses the mission, and after a successful mission the player is ordered back to the base.
- **The flow between missions [V for the code read, H for the texts].** Read from the campaign scripts and the executable
  (`Earth2150.exe` 2.9, reference only; the worlds are an array of four at `0x767AAC`, world 0 the mission area):
  - the base runs from the campaign's start; the campaign script opens the choice after a few hundred ticks
    (`EnableChooseMissionButton(1)`; the delay per faction in the faction files), and the base script's opening
    briefings say "Bitte auf den rotierenden Globus klicken, um das erste Einsatzgebiet zu wählen. Sobald eine Mission
    erfolgreich abgeschlossen wurde, erscheint der Globus wieder" (`translateStartFirstMission`). The globe's button is
    "Einsatzgebiet wählen" (`translateChooseMission`) and, at the end of a mission, "Mission beenden"
    (`translateEndMission`; the same dialog, `0x66BBFA`);
  - starting a mission: the campaign's `StartMission(n)` closes the choice (`EnableChooseMissionButton(0)`: no second
    mission while one runs) and `LoadMission(0, n)` loads the mission area into world 0 next to the base;
  - ending it: the player's "Mission beenden" asks first (`0x4900C0`): "Mission beenden?" (`translateEndMissionQuestion`),
    or, when the player's transport bases hold resources, whether the area is secured (no unit of a hostile player left,
    `0x4CFFE0`): "… Ressourcen im Wert von %d werden zur Hauptbasis geschickt" / "… nicht zur Hauptbasis geschickt"
    (`translateEndMissionQuestionGoodResources` / `…ResourcesNotSecure`); confirmed, it saves "Missions-Ende"
    (`translateEndMissionNamePrefix`, save number 40000 + mission, `0x465980`) and ends the mission with that transfer
    (`0x572310`, per player `0x473630`). A mission script's `EndMission(result)` (a defeat) ends it without the transfer
    (`0x5722F0`);
  - at the end (`0x5714AE`): the mission world is unloaded at once (`0x4691D0` on world 0; nothing waits for transporters),
    the campaign script gets `EndMission(mission, result)`, and the next frame saves a restart point (save number 999999,
    `0x465870`); the player is back in the base, the only world left. The same restart point is saved right after a
    mission is loaded. With only one world left (a skirmish) the game ends instead;
  - restarting (`0x487870`, the in-game menu's "Neustart") asks by the worlds loaded: with a mission area "Mission
    wiederholen?" (`translateRestartMissionMessage`), in the base alone "Neustart in der Hauptbasis?"
    (`translateRestartBaseMessage`), in a single-world game "Spiel wiederholen?"; yes loads the restart point
    (`0x465910`). So a lost mission was simply lost (failed, its world gone, the player back in the base; the campaign
    script decides what follows), unless an earlier save was loaded.
- **Landing zones and transporters [V].** Every faction has a landing zone (building type 29 `TransportCenter`, 500 CR)
  whose rules name the transporter, a `UnitTransporter` (10 units, speed 10, 1500 hit points; the names per faction in
  the faction files). The base levels place a landing zone; "Der über der Landezone schwebende
  Transporter kann sowohl Kampf- als auch Zivileinheiten in die Missionsgebiete befördern … auch für den Rücktransport von
  Einheiten und Ressourcen … immer VOR Beendigung einer Mission". Read from the executable (`Earth2150.exe` 2.9: the
  code that fills the command buttons, the info lines, the command handlers and the state machine; reference only):
  - every campaign player has **one** transporter for all worlds (one pointer in the player object the worlds share),
    not one per landing zone, and it is only ever made in the player's **own base** world. That world's per-world player
    has byte +38 = 1 (set by `0x46D030` when a world is loaded: 1 for the base's owner, 2 for other players' bases, 0 in
    the mission area). One is made when a landing zone is finished there and the player has none (`0x4CBAE0`, called by
    `0x41B990`, which registers a building with its world's player). When it is destroyed, a new one comes at once, free:
    the shared player's removal handler (`0x4709E0`) looks through the worlds for the own base with an active landing
    zone (`0x4CF3D0`) and puts it there (`0x4CF8A0`). With no active zone at the own base, no new one comes until a
    landing zone is finished there; a mission area's zone never gets one;
  - each world has one **active** landing zone (the first; with more than one, every zone shows "Aktiv" / "Inaktiv",
    `translateCommandTransportCenterActive/Inactive`); the transporter lands there. Only the active zone of a world the
    transporter is not in offers "Transporter rufen" (`translateCommandCallTransporter`), which orders it there (not
    while it flies between the worlds, nor when it is already coming); the zone shows "Restzeit: m - ss" while it comes;
  - its states: between the worlds (a counter of the flight time; due at a world without a landing zone it waits in the
    air), coming down over the zone (it appears above it), rising to leave, docked ("Status: warte"), unloading ("Status:
    entladen") and a pause of 100 ticks after unloading. Its own buttons: "Zur Mission" / "Zur Basis" (and "Zur
    ED/UCS/LC Basis" for an open enemy base) while that world has an active landing zone, "Entladen" while docked with
    units on board, "5000 ein" while less than 5000 CR are on board (it fills up to 5000, as much as the player has),
    "5000 aus" (pays everything on board out). Info lines: "Einheiten: n/10", "CR an Bord: n". It does not unload by
    itself when it lands; "Zur …" given while it unloads is kept until the last unit is out;
  - units board with the units' hidden script command `Enter` (a right click on the transporter: `GetEntranceX/Y/Z`,
    `CallMoveInsideObject`) while it is docked or resting and has room. The editor manual's tips: "Es können auch
    Flugeinheiten zwischen Hauptbasis und Einsatzgebiet hin und her transportiert werden. Wählen Sie immer (!) nur eine
    Einheit an, und klicken Sie zur Beladung auf den Transporter"; ED 211's briefing describes the same (see
    [ED campaign](campaign-ed.md#missions));
  - "Landen" (`translateCommandLand`, "Sofort hier landen!") is the helicopters' and supply transporters' script command,
    not the transporter's (no `transporter` class script ships). No script reads the transporter: they only see units
    leave and appear (`IsInWorld`), and ED 211's optional goals count the landing zones and the ore carriers in the
    mission;
  - shot down, it takes what is on board with it (`0x557840`, the transporter's `OnKilled`, vtable `0x7398F0`): while
    the unit limit is on, the military units on board give their value back to the limit's credit budget (`0x4734F0`,
    the value from `0x4CBA20`), so on board they still count, as do the units in the other world [M] [port,
    differs: each world counts on its own, and a unit's value is free as soon as it boards; issue to open]; its load
    is let go (`0x56CEE0`), nothing falls onto the map, and the credits on board (+0x150) are gone. Between the worlds
    it is off every map (`0x557AC0`, which hands it through `0x4CF5A0` and `0x472BF0` to the flight list that
    `0x46DF20` runs) and cannot be hit;
  - when a mission ends (world unload `0x4691D0` → the shared player's `0x46D0D0`), a transporter in the mission area,
    or flying to or from it, moves to the player's own base world (`0x55A0A0`) and appears over its active landing zone
    coming down at once (`0x558B70`), with its units and credits on board; a flight in progress is cut short. With no
    active landing zone at the own base it is lost with everything on board. Units left in the mission area are lost.

  `RegisterMission`'s `dist1..3` are the flight distances from the three bases. Missions that start with a landing zone
  only (listed in the faction files) expect the player to fly units in.
- **Resources [H].** "In fast allen Einsatzgebieten kann eine Transportbasis errichtet werden. Die Transportbasis sorgt
  für die automatische Versendung der Ressourcen zum Raumhafen … in der Hauptbasis". Rules: the ED and UCS transport
  bases (`ResourceTransportBase`, input container/sluice, output transport sluice, 2000 CR per transport, each with its
  resource transporter) and LC's mining refinery (output transport sluice, 2000) ship; the buildings per faction are in
  the faction files. The space port (building type 28) launches a shuttle for every 10,000 CR in its store, without an
  upper limit (`0x423F50`), with an evacuation news clip every few launches; the faction's `TotalOrbitalMoney`
  does not limit the launches (both per faction in the faction files). It shows "CR aus Mission: %d", and "5000 ein/aus" moves
  base credits into or out of its store. Money is per world: every mission sets its own credits, and transporters
  carry credits ("5000 Credits speichern / auszahlen") [M].
- **Shared players [V].** The campaign's players exist in every world: research and its permissions persist (the base
  script disables 34-42 topics that missions enable later), building permissions are kept for each world, and the LC
  hero is the base's script unit 0 in every world.
- **Enemy bases [V].** The campaign scripts' `EnableNextMission` handler opens the other factions' bases with codes 2
  and 3 (`SetAvailableWorlds(… | bit)`; which base each code opens is listed in
  [ECO.md](../formats/ECO.md#the-campaign-script-v)), and language.lan has the transporter's "Zur ED/UCS/LC Basis" for
  flights there. But none of the 100 campaign, mission, base and tutorial scripts sends 2 or 3 (missions pass 0/1, the
  base scripts 4/5 and LC 6); the one mission in the three campaigns' `RegisterMission` tables whose next-mission list
  names an enemy base world never calls `EnableNextMission` (ED 233, see [ED campaign](campaign-ed.md#missions)). The
  enemy base scripts only give the base's owner 10,000 CR, switch off AI features and forbid research. The shipped
  campaigns therefore never offered an enemy base as a destination, and the port does not either (details in the same
  section of ECO.md).

**In the port** (decisions marked [port]; code in `src/Earth2150.Simulation/SimWorld.Transport.cs`,
`SimWorld.Snapshot.cs`, `src/Earth2150.Mission/Campaigns/CampaignWorldLink.cs`, `game/src/Campaign/CampaignWorlds.cs` and
`WorldSwitchBar.cs`):

- **Two `SimWorld`s in lockstep.** A campaign mission started from the base's globe (or from a campaign's saved state, or
  loaded from its save; not skirmish, not network games, not direct `--level` starts, not a base world opened as a
  mission; `CampaignWorlds.WillRun`) loads the faction's home base level (`!baseUCS`, `!baseED`, `!baseLC`) as a second
  world with its base script, continued from where the base was when the mission started. The mission world's `SimulationView` stays the clock: each of its ticks runs PreTick (replay
  feed, checkpoint), the mission step and its hooks (mission script, computer players), then `Stepped`, where the base
  world steps once with its own hooks (base script) and `CampaignWorldLink.Tick` runs (boarding, flights, shipments,
  the shared research). Both worlds always step together, also while a save is fast-forwarded: the mission world's tick is
  the link's (`CampaignWorldLink.Ticks`), the base world's goes on counting from where the base was left
  (`BaseTickAtStart` + `Ticks`, see the carried base below). The world not shown
  steps without presentation (only the simulation side of its hooks, `SimulationView.IsSimulationSide`). A base started
  for the first time runs its script's set-up tick before the mission's first tick (the campaign starts in the base).
- **Commands address a world** through the world they are issued to: each world's command gate records into the one
  command log, the base world's entries tagged `"w":1` (`LogEntry.World`, `CommandRecorder.AttachLinked`); a replay
  feeds them into that world on the same tick (`ReplayCursor.LinkedWorld`).
- **Hashes.** The mission world's `StateHash` mixes in `SimWorld.LinkedHash` = the base world's hash plus the link's
  state (flights, travellers, the base script's clock): every checkpoint, the start hash, a save's end hash and the
  replay self-test cover both worlds. Worlds without a link hash exactly as before.
- **Saves and replays** need nothing else: the launch's campaign state from before the mission holds the base world's
  snapshot, so loading rebuilds both worlds the same way and replays both logs. A save of the base on its own holds the
  campaign state the base was entered with (`SaveCampaign.Base`, `"base": true`).
- **Carrying the base between launches** [port]: when a mission starts from the base, when the player leaves the
  debriefing of a mission whose result is in the campaign (or closes the game there), and when the player leaves the
  base for the menu or closes the window there, the base is captured (`SimWorld.CaptureSnapshot`: entities with health,
  shields, ammunition, construction, production queues and standing orders; money and research with its queue; ore;
  explored cells; laser fence links; script units (one on board a transporter: `ScriptUnitsOnBoard`, see
  [LC campaign](campaign-lc.md#the-hero)) and unit limits; everything the player changed in the ground
  (`WorldSnapshot` version 2): the terrain vertices levelled or dug into trenches with the heights' change hash, the
  ground cost of every cell a terraform order re-derived, the trench cells, the tunnel cells dug by builders and new
  entrances with the tunnels' hash, the connected entrances (both ends), the wall, bridge and laser fence orders (a
  bridge's pieces share one deck) and the finished bridges' decks with the ground under them; and since 2026-10-21
  everything in progress (version 3, so the base simply goes on): the world's tick (it goes on counting) and random
  state, entity ids, each entity's activity (`EntityActivity`: its order with targets, the path and its progress along
  it, an attack-move's goal, a lift ride, the harvesting, repair and supply cycles, the builder's site, heat,
  disabling, weapon timers and the ticks of its last work, repair and supply), the builders' works queues with the
  works orders' ids, flatten, trench and dig orders in progress (so their cells stay taken), shots in flight, units on
  their way to a landing zone, the transport bases' stores, the space ports' launch timers, credits on board, the
  original model's transporter with its phase and what is on board, what every player sees now (the visible masks of
  the last vision rebuild), script reveals, ore cells found unreachable, the defeat bookkeeping and commands issued
  but not applied yet; plus the base script's memory, clock, timers, goals, research and building permissions, `MissionRuntime.SaveState`,
  and the time of day, `CampaignBaseWorldState.Hour`) into `CampaignState.BaseWorld`; the next launch (the base on its
  own, or the mission next to it) loads the level and applies it (`ApplySnapshot`, `RestoreState`) instead of the
  level's start, exactly: captured again before it steps, the restored base is the same snapshot (checked with the
  original `!baseED`), and it steps on with the same state hash, tick by tick, as the base that was never carried
  (two exceptions: units on board the transporter that boarded in the mission area hash differently until they are set
  down, as they come back with placeholder ids, and orders to board are dropped with transporters per flight, see below)
  (`CarriedWorldTests`: builders building, a wall line, levelling, a tunnel, a factory producing, research, harvesters
  of both kinds, units moving, a fight with shots in flight, repair, supply and the transporter unloading, 2,400 ticks;
  `CampaignFlowTests`: the original `!baseED` with its script left and entered again in both transport models, 1,200
  ticks). Saves of every launch start from such a snapshot, so loading and replays rebuild it the same way. The game
  writes the restored heights and tunnels into the level's terrain grid and tunnel map before the base's terrain, minimap
  and tunnels are drawn (`CampaignWorlds.CarryGround`, also for the base on its own: `CampaignWorlds.PrepareHome` runs
  before Main draws the level). Units in a transporter at the end of a mission come back to the base: with transporters
  per flight they land there, with the original's transporter they stay on board (see below); units still driving to
  the landing zone for the mission area stay in the base, and a game with transporters per flight drops their orders to
  board when it restores the base. Credits in the air or on
  board a transporter go back on board the base's; units left in the mission are lost ("immer VOR Beendigung einer
  Mission"; the LC hero too, see [LC campaign](campaign-lc.md#the-hero)). Research permissions travel with the base
  (version 6, issue #12: they are the shared player's, see below) and win over the base script's replayed decisions; a
  base carried before that takes them from the campaign's carry-over. The base's building permissions travel with its
  script's state (`MissionRuntimeState`, not the snapshot: its version stays); a base carried before that takes them
  from its script again (`HomeBaseRecorder`). Not carried with the base: script data (the campaign's carry-over and the
  base script's own state decide it, as before), the computer players' directives (the base has none). Version 1
  snapshots (from before the ground was carried) and version 2 (from before the orders were carried: its units stop
  where they stood) still load as before. Saves replay only on the build that wrote them (see saves-and-multiplayer.md): research paid in
  parts (issue #12) changes the money and the research hash, so a save from before it loads its base but its replay's
  checkpoints no longer match.
- **The campaign between missions** (as in the original; `game/src/Campaign/CampaignWorlds.Home.cs`,
  `CampaignSession.EnterBase` / `StartMissionFromBase`): the campaign page's "Kampagne starten" (a new campaign, its video
  first) or "Fortsetzen" loads the faction's home base as the game's world (`CampaignLaunchContext.IsBasePhase`): its
  base script runs (a new campaign's set-up: goals, 5,000 CR, the opening briefings with "click the rotating globe"),
  and so do its space port, the transporter's credits and the link's state (`CampaignWorldLink` without a mission world,
  `HasMission` false; its state hash is mixed into the base's own). No computer players; nothing can fly anywhere yet
  ("✈ Zur Mission" and the flight order are disabled with a hint), but "5000 ein/aus" works. Under the HUD's Earth the
  bar shows "Einsatzgebiet" disabled ("Zurzeit läuft kein Einsatz …") and "◉ Einsatzgebiet wählen", which opens the globe
  (the switch key gives the same hint). The globe's "Mission starten" captures the base, saves the campaign as the state
  before the mission (campaign time grows by the base's ticks, its research is carried) and loads the mission next to
  the base, which goes on there from exactly that state (the campaign script's chapter video first). During a mission
  the globe's choice is closed, as in the original. When the mission ends, the debriefing's "Zur Hauptbasis" loads the
  base on its own again; the mission area is left behind. The base ran on behind the debriefing (the 2.5 s before it
  appears, and the debriefing itself while the game runs), so the campaign takes it as it is when the debriefing is left
  ("Zur Hauptbasis", "Zur Kampagne", "Hauptmenü", or "Niederlage akzeptieren"; `CampaignSession.KeepBaseAfterMission`,
  `CampaignRuntime.RefreshBase`: the campaign time grows by those ticks too), and the base goes on from there. A won
  mission is first
  saved as "Missions-Ende …" (one save per mission, as the original's `translateEndMissionNamePrefix`; only where saves
  are written). "Mission beenden" asks the original's question first; a won mission's secured area sends the credits its
  transport bases collected to the space port [port: the transport bases' collected credits stand for the original's
  resources]. A defeat offers "Mission wiederholen" (from the mission's start, the base as it was then: the original's
  restart point) or "Niederlage akzeptieren" (failed, back to the base). The pause menu's "Neustart" asks the original's
  question for the worlds loaded ("Mission wiederholen?" / "Neustart in der Hauptbasis?"). [port] A mission loaded from
  a save belongs to the campaign in that save, wherever the faction's campaign is by now (what the original does after
  an older save is loaded is not verified): a retry, "Neustart" and the saves made in it start from the state before
  the mission in the save (`CampaignLaunchContext.BeforeMission`), with the options (transporter model, unit limit) as
  at any start. None of them changes the faction's campaign on disk; the mission's result does, won or accepted as
  lost, and the campaign then goes on from the one in the save (issue #155, QA `campaign-reload`). Leaving the base for the menu
  keeps it as it is for "Fortsetzen", and so does closing the window there (`NOTIFICATION_WM_CLOSE_REQUEST`: the base is
  captured and the campaign saved before Godot quits, a fraction of a second; only where campaign saves are written,
  never under `--no-save` without `--campaign-dir`); closing it on a debriefing keeps the base as leaving the debriefing
  does. During a mission the campaign keeps its state from before the mission, as with the pause menu. A campaign the
  base script decides between missions (evacuation paid, the space port lost, for ED and UCS the deadline, the LC
  hero) ends at once with its end screen, which offers the outro (code 6, the hero dead, has none). Debug:
  `--base-autostart=[LEVEL@]SECONDS` starts a mission from the base, `--base-end=CODE@SECONDS` hands the campaign a base
  code, `--base-close=SECONDS` closes the window (the quit path).
- **The shared player** (issue #12): as the original's player object, both worlds hold one research
  (`SharedResearch`, `src/Earth2150.Simulation/SharedResearch.cs`): one queue, which either world's research window,
  tray and commands change, paid in parts by both worlds by their research centres (see [the research
  queue](interface.md#research-window-and-interface-tabs)), with its completion heard in both worlds. Research
  permissions are the shared player's too: a script in either world changes them for both, as the original's
  `EnableResearch` does (0x4CF940 → 0x473380, which notifies all four worlds); so the base script's 34-42 disabled
  topics stay disabled in a mission until the mission enables them. Building permissions stay per world, as the
  original keeps them, and so does money: `EnableBuilding` (0x4733D0 → 0x52D750) changes only the lists of the world its
  script runs in; a world that is added starts with every building the player knows on offer and nothing forbidden
  (0x46D030 → 0x5289B0), and unloading one empties only its own lists (0x46D0D0 → 0x528A30). So a mission starts without
  bans and only its own script forbids buildings, while the base keeps its script's (UCS `UCSBEN1` and `UCSBTE`, ED
  `EDBTC`, LC `LCBSR` and `LCLASERWALL`; set in the base scripts' set-up only). Until 2026-12-11 the port carried them
  along like research permissions: after UCS 112 the base could not build about 20 building types, and 113 started with
  the same bans. `CampaignWorldTests` checks the three campaigns over three missions, with the campaign's JSON written
  and read and the base entered again between them, and a campaign saved before the fix. `SharedResearch` takes the base's research (it carries the
  queue between missions, `WorldSnapshot` version 6) and adds the mission's completed topics (a queued topic now
  completed leaves the queue and its payments go back, as with a cancel); it runs in
  `CampaignWorldLink.Tick`, after both worlds stepped, so neither world's money changes in the middle of the other's
  step and both scripts hear of a completed topic on the same tick. Between missions it runs for the base alone. Units the base script keeps as script units (the LC hero) are known to the mission
  script as handles of the base world (`MissionHandles.Foreign`), and `CampaignWorldLink.Locate` follows units across
  worlds: `IsLive` is true for a unit alive in the other world or in the air, `IsInWorld(n)` tells where it is, and a
  hero who came over is the same unit for both scripts (his death in a mission ends the campaign through the base
  script's code 6).
- **Natives:** `GetWorldNum` answers 0 in the mission and 1-3 in the base, `GetMoneySentToBase` the credits the
  mission's transport bases shipped, `GetMoneyCollectedByNow` the refined credits (shipped ones included),
  `IsPointLocated` whether the point's 4 x 4 block was ever explored (evidence:
  [ECO.md](../formats/ECO.md#money-and-explored-points)), `GetMoneySentToOrbit` the credits launched so far
  (campaign plus this mission),
  `GetMoneyFromFinishedMissions` the space port's store. The base script's `EnableNextMission(0, code)` during the
  mission goes to the campaign script when the mission ends (4 won, 5 lost, 6 the hero died) and picks the outro (none
  for 6); between missions it ends the campaign at once (`CampaignRuntime.EndFromBase`) [port, differs: the original
  runs the campaign script's handler at once during a mission too (`0x5722C0`), and its `EndGame` (`0x5724D0`) ends the
  campaign there and then; issue to open].
- **The original's transporter** (the default, `TransportMode.Original`; `src/Earth2150.Simulation/SimWorld.Transporter.cs`
  and `TransporterRoutes.cs`): the player has one transporter, a unit of the world it is in (the landing zone's
  transporter unit with the rules' 1500 hit points and capacity: selectable, shown, attackable; it takes no
  movement or combat orders, and the scripts do not count it among the player's units [port]). It hovers over the active
  landing zone's pad (the meshes' `LN` slot, one cell ahead of the building, turned with it; the active zone is the one
  set "Aktiv" while it stands, else the first finished one in id order [port for the fallback]; over a zone that is
  destroyed it stays where it is [port]) and goes through the
  original's phases: arriving (5 s, in from the nearest map edge and down [port: the original appears over the zone]),
  docked, unloading (a unit every 0.5 s onto free cells around it [M]), resting (100 ticks), leaving (3 s [port]) and
  between the worlds for the mission's flight time (as the per-flight model [M]); due at a world without an active
  landing zone it waits in the air until there is one. Commands: `TravelCommand` boards (the bar's "✈ n Einheiten
  einsteigen" or a right click on the transporter): the units drive under it and get in while it is docked or resting
  and has room, and wait at the active landing zone while it is away; `TransporterMoveCommand` "Zur Mission / Zur
  Basis" (refused without an active landing zone there; while unloading it goes once the last unit is out; leaving, to
  its own world, it turns back), `TransporterUnloadCommand` "Entladen", `TransporterMoneyCommand` "5000 ein" (fills up
  to 5000 CR on board, as much as the player has) / "5000 aus" (pays all out), `CallTransporterCommand` "Transporter
  rufen" (on the active landing zone; the routes order the transporter there from the other world) and
  `ActivateLandingZoneCommand` "Aktiv". Shot down, it is lost with what is on board [V]. A game starts with the
  transporter at the base when the base has a landing zone (one still flying there flies on, see below). Later, a
  player without one (after a loss, or when the base had no landing zone) gets a new one over the first active landing
  zone, the mission area's first [port, differs: the original makes one only at the player's own base, see above; issue
  #127]. Each world's state hash covers
  its transporter (phase, units and credits on board, the landing zone set "Aktiv"), the link's hash the flight
  between the worlds and the mode. At the base when the base is left, the transporter goes on with the base: its unit,
  phase and what is on board are in the snapshot (version 3, with the zones set "Aktiv"), so one coming down, waiting,
  unloading or resting goes on doing so in the next game (base → mission, mission → base, base → base); one rising to
  fly to a mission area that is over comes back down, and nothing waits to fly there after unloading. Elsewhere,
  `CampaignBaseWorldState.Transporter` carries it with its hit points, units and credits on board: flying to the base it
  flies on and lands when it is due (`ArrivesIn`), flying to the mission area it turns back (as long as it had flown),
  and from the mission area it waits open over the base's active landing zone at once (a new campaign: a new one
  there); without a landing zone at the base, it waits in the air with what is on board until there is one, and an
  empty one from the mission area is gone [port, differs: the original puts it over the base's active landing zone
  coming down at once in all three cases, cutting a flight short, and loses it with its load when the base has no
  active landing zone; see above; issue #127]. Scripts see units on board as between the worlds (`IsInWorld` 0
  everywhere) until they are set down; the LC hero goes in and out like any unit. A transporter carried by one mode is
  converted when the next game uses the other (its units come down at the base, its credits stay on board).
- **The option** "Transport zwischen den Welten" (Optionen › Spielablauf; `GameSettings.TransportMode`, `[world]
  transport_mode = original|auto`, test argument `--transport=original|auto`): "Original (ein Transporter an der
  Landezone)", the default, or "Automatisch (Transporter je Flug)", the per-flight model below. It applies to the next
  campaign game started (a mission or the base between missions); the mode goes into the campaign state that the game's
  saves and replays carry (`CampaignState.TransportMode`), so a save or replay plays the mode it was made with (states
  from before the option: per flight). Both modes can follow each other in one campaign.
- **Transporters per flight** ("Automatisch", `TransportMode.Auto`; rules: landing zone `TransportCenter`, unit
  transporter 10 units, speed 10): "✈ n Einheiten zum Einsatzgebiet / zur Hauptbasis" (`TravelCommand`) sends the
  selected units to the player's landing zone; within 2 cells of it they board. A transporter waits 5 s for more (up to
  30 s while more are on the way, at most 10 units), then flies for the mission's `RegisterMission` distance in seconds
  (60 s for ED 211, 360 s for the last missions [M]: distance / speed × 10) and lands them on free cells around the
  landing zone there. Without a landing zone here or there the order is refused; another order on the way calls the
  trip off. ED 211's optional goals and the landing-zone-only missions (listed in the faction files) are played this
  way; the home-base stand-ins are off where the base runs alongside. Once a transporter has taken off it takes no more
  units on (before, units heading for the zone could hold back one already in the air).
- **Credits on the transporter** ("5000 ein" / "5000 aus", `translateCommandGetMoneyToTransporter` "5000 Credits
  speichern" and `…PutMoneyFromTransporter` "5000 Credits auszahlen"; `TransporterCreditsCommand`): with a landing zone
  selected, "5000 ein" puts 5000 of the player's credits on board its transporter ("CR an Bord", per player and world)
  and "5000 aus" pays 5000 on board out to the player (refused with less on board, and in a world without another one).
  When a transporter takes off from that world, everything on board flies along and lands in the destination's
  transporter, where "5000 aus" pays it out. "✈ Zur Basis" / "✈ Zur Mission" on the landing zone
  (`LaunchTransporterCommand`, the original's `MoveToBase` / `MoveToMission`) starts the transporter loading there at
  once, or one with nothing but credits on board. All of it is commands, so saves, replays and the main hash cover it
  (the link's hash mixes the credits on board and whether a flight has taken off; a world's transport hash its credits
  on board). The rules give no limit for the credits on board, and the scripts never read them [port: no limit].
- **Transporters on screen** (presentation only, `game/src/Campaign/TransporterPresenter.cs`; the simulation's timing
  is unchanged): the landing zone's rules name its transporter (`EDUTA1`, `UCSUTA1`, `LCUTA1`, built with
  `UnitComposer` from the original meshes, rotors and all). As soon as units head for a landing zone (or a flight loads
  there) one flies in from the nearest map edge, comes down over the zone to the rules' `DockingHeight` (518 = 2 cells)
  and opens with the rules' loading frames of MSH class D (ED and UCS 0-22, closing 23-50; LC 0-23 / 24-45); when the
  flight takes off it closes, rises and flies out of the map over the nearest edge. In the destination world one flies in
  from the edge so that it touches down when the units land, opens with the unloading frames (50-23, closing 22-0), and
  flies off again. Each of the player's landing zones shows the original's "Restzeit: m - ss"
  (`translateBuildingLandingTimeLong` and `…MinSec` "%d - %02d") while a transporter flies to it, and "Status: warte ·
  Einheiten: n/10" while one loads there; the bar shows the same with the zone selected. A world shown again after a
  while shows the right moment (every pose is a function of the tick and a few anchor ticks per transporter). In the
  original model the presenter poses the transporter unit's own view (after the simulation view presented it; the
  selection ring and health bar go with it): in from the map edge and down to the docking height while it arrives, the
  doors opening as it docks, open while docked, unloading and resting, closing and rising while it leaves; once it left
  the world, a model of it flies on out of the map. "Restzeit: m - ss" stands over the active landing zone of the world
  it comes to (between the worlds, or leaving the other world for this one), "Status: entladen · Einheiten: n/10" while
  it unloads or carries units there. The bar: with the transporter selected its status ("Status: warte · Einheiten:
  n/10", "CR an Bord: n") and the original's buttons "5000 ein", "5000 aus", "Entladen", "✈ Zur Mission / Zur Basis"
  (texts from language.lan); with a landing zone selected where the transporter is ("Transporter: hier / Hauptbasis /
  unterwegs", "Restzeit", what is on board) and "Transporter rufen", plus "Aktiv" / "Inaktiv" with more than one landing
  zone; with units selected "✈ n Einheiten einsteigen"; the transporter between the worlds is listed with its cargo and
  time. HUD lines tell of boarding, take-off, landing, unloading done, a new transporter and a lost one.
- **Resources and the evacuation**: in a campaign mission with the base alongside, the transport bases and LC's mining
  refinery (the buildings whose output goes to a transport sluice) no longer credit the player: their output collects
  until a resource transporter's load (2000 CR) is full, which flies to the base in half the unit flight time and lands
  in the space port's store ("CR aus Mission"); "2000 ein" sends mission credits the same way. Refineries and LC's
  recyclers keep crediting the player. The base's space port launches 10,000 CR per shuttle (at most one every 15 s
  [port]) to orbit, which is `GetMoneySentToOrbit`: the base script's goal and phases follow it live; "5000 ein / 5000
  aus" move credits between the base's money and the store; on every 20th launch (LC every 10th), five times in all
  [port, differs from the original's launches], the faction's evacuation news plays when converted, not while a save
  loads (the buildings, clips and launches per faction are in the faction files).
- **Presentation and controls:** the base world has its own scene stack under `BaseWorld` (terrain and outskirts,
  scenery, units, effects, fog of war, minimap, command HUD, selection, mission panel with the evacuation goals, voices,
  tunnels and the surface / underground switch), hidden and not processed while the mission is shown; the mission's is
  hidden in turn (it keeps stepping as the clock). U and the base minimap's "Tunnel" button show the base's tunnels like
  in a mission: the base has its own `LayerView` (a standby one that becomes `LayerView.Active` while the base is shown),
  with its own tunnel renderer, minimap tunnel map and dig orders; the world left goes back to the surface on a switch.
  The switch dips to black (0.14 s out, 0.26 s in), keeps a camera per world (a script's camera request in the hidden
  world becomes its next camera position), re-attaches the day/night and weather to the world shown and replays its
  scripted weather, and shows the world's name top left. Ways to switch: the bar under the HUD's Earth ("Einsatzgebiet ⇄
  Hauptbasis", the world shown highlighted), the world map ("Zur Hauptbasis" / "Zum Einsatzgebiet", also on the base
  and mission markers) and the key "Hauptbasis / Einsatzgebiet wechseln" (Ansicht; default `` ` `` / ^ left of 1, and
  F8; Q is the camera's, its description says how to bind Q). The key that jumps to the last
  alerts (Space) also switches, to the world and layer of the alert. Key names come from `InputBindings.Label` on the player's
  layout; Godot reports a dead key unchanged (the German "^" left of 1 came out as "`"), so dead keys are named from
  Windows' own character map (`Controls/DeadKeys.cs`). The bar also lists transporters in the air ("✈ 6 Einheiten
  → Hauptbasis · 0:45", "✈ 2 Einheiten + 5.000 CR → Einsatzgebiet", "wird beladen", "⬆ 2.000 CR → Raumhafen"), the
  order for the selection, the landing zone's transporter (credits on board, loading, "Restzeit", "5000 ein/aus", "✈
  Zur Basis / Zur Mission"), and the space port's and transport base's stores with their buttons. Attacks on and losses
  of the hidden world's units and buildings bring an advisor line (base or space port under attack), a toast naming the
  switch key ("… (zur Hauptbasis: ^)") and a red alert under the bar whose click switches there and looks at the spot;
  the alert wraps instead of being cut off and its tooltip repeats it with the key. New messages of the hidden world's
  script are announced the same way. Debug: `--base-world=off` keeps one world, `--world-switch=base@S[,mission@S2]`
  switches by itself (hidden captures).
- **Cost** (debug build, hidden runs on the shared machine): the base world takes 0.012-0.039 ms per tick (simulation
  0.007-0.018 ms, base script, hooks and link 0.004-0.025 ms, link alone 0.0003-0.005 ms) next to 0.024-0.064 ms for the
  early mission worlds (`TWO WORLDS PERF` lines every game minute); it is set up in 300-490 ms at mission load. Loading
  a two-world save runs at 8.5-10.6 game minutes per second.
- **Tests:** `TwoWorldTests` (simulation, 6: lockstep determinism with the main hash covering both, one log replaying
  both worlds after a JSON round trip and a blind replay caught, exact snapshot restore, a base where the player
  levelled ground, dug a trench and a tunnel, built an entrance, a bridge, a wall and a laser fence carried through JSON
  and restored exactly (the same ground cell by cell, captured again unchanged, equal hashes, and the truck drives over
  the bridge and down the new tunnel, the trench is not dug again, a bridge piece shot away drops into the river), a
  flight keeping the unit's state and refusals, shipments and launches with "5000 ein/aus"), `TransporterTests`
  (simulation, 7, the original model: units board the transporter, it flies on "Zur Mission" and comes down over the
  other world's landing zone, keeps them until "Entladen" and sets them down around the pad, then rests; "5000 ein"
  fills up to 5000 with what the player has, the credits fly along and "5000 aus" pays all out; the active landing zone
  calls it from the other world, a second zone set "Aktiv" receives it, a call where it is or from an inactive zone is
  refused; without a landing zone at the destination "Zur Mission" is refused and one whose zone was destroyed on the
  way waits in the air until a new one stands; shot down with units on board it is lost and a new one comes to the
  mission area's zone; the modes refuse each other's commands; 3000 ticks with random commands to both worlds,
  transporter commands included, are deterministic, replay from one JSON log (and a blind replay is caught), and the
  credits on board are in the main hash; the snapshot carries the transporter in the middle of unloading with the
  credits on board and the zone set "Aktiv", and it goes on unloading and resting with the same hash as the one left
  behind), `CarriedWorldTests` (simulation, 2: a busy base carried mid-activity through JSON goes on with the same state
  hash tick by tick for 2,400 ticks, see above; a version 2 snapshot still loads with its units idle),
  `CampaignWorldTests`
  (mission, 19, with the original base scripts; issue #12 added the research permissions a continued base keeps, from a
  version 6 snapshot and from an older one, and permissions set by either world's script seen in both; 2026-12-11 added
  the building permissions that stay in their world, that a continued base keeps and that a base from before gets from
  its script again, as does one whose script state is missing or has the wrong size: the ED base alongside twice with the same hash, carried into the next
  mission after a JSON round trip and restored to the same snapshot; the LC hero flown from `!baseLC` to `!312` and back
  with both scripts following him; credits on the transporter ("5000 ein/aus", a flight with only credits, credits
  flying with a unit, credits in the air at the end coming back to the base) replayed from the JSON log to the same
  state; a recorded two-world mission replayed to the same state; in the original model the LC hero boards the `LCUTA1`
  over `!baseLC`'s landing zone, flies to `!312`, is unloaded and flown back with both scripts following him and no
  "hero killed"; and ED 211 with two units and 5000 CR flown in, the base carried with the transporter, its units and
  credits through JSON into the next game (open over the base's zone; a per-flight game gets the units down at once and
  the credits on board), replayed from the log to the same state; the transporter flying back to the base when the
  mission ends flies on in the next game and comes down when it is due, with its unit on board, and one rising over the
  base to fly to the mission comes back down as far as it had risen), `CampaignFlowTests` (mission, 41: a new ED campaign
  starts in its base alone with the base script's set-up and opening briefings, refuses a flight with no mission area
  but takes credits on board, hashes the same twice, goes on next to `!211` from exactly the captured base, and after
  the won mission goes on alone from the end of the mission; a busy `!baseED` (builders on a power plant, units
  driving, in the original model the transporter unloading) left and entered again through the campaign's JSON goes on
  on the same tick with the same world hash for 1,200 ticks, and taken to the first mission instead its builders and
  transporter go on there, in both transport models; a mission area counts as secured once no hostile entity is left;
  the base's codes 4 and 5 end the campaign at once with `OutroED` / `OutroLost`; the LC hero stays the base's script
  unit in the next game after every kind of trip, in both transport models (also as the second unit on board, given to
  another player and back by the mission's script, also in the very tick he is set down, in the air or on board when the
  next game runs the other model, waiting in the air while the base has no landing zone, or still driving to a landing
  zone to board when the mission ends, also when the next game runs a transporter per flight after the original's; the
  base script finds him on every tick, also the one he boards in; the base captured in the tick he boards in the mission
  area, or the original's transporter leaves it, takes him along without changing anything, and the transporter that
  leaves in that tick keeps its whole flight), and left in the mission area, shot down on board (also when the mission's
  script destroys the transporter in the tick that ends the mission), or on board in a base saved before the list of
  script units on board existed, he is lost with code 6). `--replay-selftest` in a
  campaign mission sends every third scripted command to the base world, including the landing zone's "5000 ein/aus"
  and "Zur Mission", and passes (ED `!211`: 18 of 52 inputs in the base, 2 transporter credit and 1 launch command; all
  checkpoints matched on load and replay); it passes too in the base on its own (`--menu-autostart`: 300 s, 88 inputs,
  30 checkpoints, loaded at 45 game minutes per second) and in `!211` started from the base's globe
  (`--base-autostart=20`: 34 of 78 inputs in the base). With the original transporter it sends its commands instead (boarding, "Zur Mission / Zur Basis", "Entladen", "5000 ein/aus", "Transporter rufen") and passes in both models (`!211` from the base, 600 s: original 145 inputs, 68 in the base; per flight 141, 66 in the base; 60 + 63 checkpoints matched on load and replay). With the base carried exactly (version 3) it passes in a base carried from a mission, whose world goes on counting from tick 3,321 (`!baseED`, 300 s, 74 inputs, 33 checkpoints), and in `!212` started from that base's globe (600 s, 136 inputs, 56 in the base, 63 checkpoints), all matched on load and replay. The QA `campaign` scenario plays the flow: the campaign starts in
  its base, the globe starts the mission next to it, the switch, the base's underground view, credits on board, a flight
  with the transporter on screen and "Restzeit", an alert with its key, the end question, then back to the base and the
  next mission from the globe (see QA).
