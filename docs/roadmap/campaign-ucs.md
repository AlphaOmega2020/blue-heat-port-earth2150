# UCS campaign

Part of the [roadmap](../ROADMAP.md). The United Civilized States campaign's own data and missions. How every campaign
runs, with its two worlds, transporter and evacuation, is in [Campaign and mission scripts](campaign.md); tags as there.

## Base and buildings

- **Home base [V]:** `!baseUCS`, world 1 (`LoadBase`); `SetAvailableWorlds` 3, the mission area and the own base. The
  campaign script opens the mission choice after 240 ticks.
- **Landing zone and transporter [V]:** `UCSBLZ`; its transporter is `UCSUTA1`.
- **Resources [H]:** the transport base `UCSBTB` "Erztransportbasis" ships to the home base with the resource
  transporter `UCSUTO1`; the refinery `UCSBRF` keeps crediting the player.
- **Evacuation [V]:** the space port `UCSBSS` "Kosmodrom" launches the shuttle `UCSUSS`; `TotalOrbitalMoney` 1,000,000;
  the evacuation news `CS101`-`CS105` play one every 20 launches.
- **End of the campaign [V]:** after 20 reports the base script's `Timer0` calls `EnableNextMission(0, 5)`, and the
  campaign is lost; the port does the same.
- **Direct starts:** home-base delivery gives a mission without a builder one.

## Missions

Nothing specific to a single UCS mission in the two-world campaign is recorded here yet; the missions were not checked
for it one by one. What each mission needs to be won is in the playability table of
[ECO.md](../formats/ECO.md#mission-playability).
