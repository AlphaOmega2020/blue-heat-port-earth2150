# ED campaign

Part of the [roadmap](../ROADMAP.md). The Eurasian Dynasty campaign's own data and missions. How every campaign runs, with
its two worlds, transporter and evacuation, is in [Campaign and mission scripts](campaign.md); tags as there.

## Base and buildings

- **Home base [V]:** `!baseED`, world 2 (`LoadBase`); `SetAvailableWorlds` 5, the mission area and the own base. The
  campaign script opens the mission choice after 240 ticks.
- **Landing zone and transporter [V]:** `EDBLZ`; its transporter is `EDUTA1` "Ukraine".
- **Resources [H]:** the transport base `EDBTC` "Transportbasis" ships to the home base with the resource transporter
  `EDUTO1`; the refinery `EDBRE` keeps crediting the player.
- **Evacuation [V]:** the space port `EDBSS` "Raumhafen" launches the shuttle `EDUSS`; `TotalOrbitalMoney` 1,000,000;
  the evacuation news `CS201`-`CS205` play one every 20 launches.
- **End of the campaign [V]:** after 20 reports the base script's `Timer0` calls `EnableNextMission(0, 5)`, and the
  campaign is lost; the port does the same. Codes 4 and 5 pick `OutroED` and `OutroLost` (`CampaignFlowTests`).
- **Enemy bases [V]:** the campaign script's `EnableNextMission` handler would open the UCS base with code 2 and the LC
  base with code 3; no script sends either (see [Two-world campaign](campaign.md#two-world-campaign)).
- **Direct starts:** home-base delivery gives a mission without a builder one.

## Missions

- **ED 211**, the first mission:
  - its briefing has the player load the transport helicopter in the main base and send it with "Zur Mission";
  - its optional goals "Landezone bauen" and "Zwei Erz-Transporter zum Einsatzgebiet fliegen" count
    `GetNumberOfBuildings(29)` and two ore carriers in the mission;
  - with transporters per flight its flight takes 60 s;
  - the replay self-tests in a campaign mission and the QA `campaign` scenario play it.
- **ED 233** names the UCS base world (mission 30) in its next-mission list, but it is the only ED mission with such a
  list that never calls `EnableNextMission`, so the UCS base stayed locked after it.
- **ED 271, 272** start with a landing zone only: the player flies units in.
- **Playability fixes** ([ECO.md](../formats/ECO.md#mission-playability)): `GetAttacker` answers from the simulation's
  attacker tracking (ED 253, 261), `SetAlly` is mutual (ED 264), and `!244` starts with the UCS units in the tunnels
  neutral (`MissionRuntime.Fixups.cs`).
