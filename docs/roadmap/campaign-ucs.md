# UCS campaign

Part of the [roadmap](../ROADMAP.md). The United Civilized States campaign's own data and missions. How every campaign
runs, with its two worlds, transporter and evacuation, is in [Campaign and mission scripts](campaign.md); tags as there.

## Base and buildings

- **Home base [V]:** `!baseUCS`, world 1 (`LoadBase`); `SetAvailableWorlds` 3, the mission area and the own base. The
  campaign script opens the mission choice after 240 ticks.
- **Landing zone and transporter [V]:** `UCSBLZ`; its transporter is `UCSUTA1`.
- **Resources [H]:** the transport base `UCSBTB` "Erztransportbasis" ships to the home base with the resource
  transporter `UCSUTO1`; the refinery `UCSBRF` keeps crediting the player [port].
- **Evacuation [H]:** the space port `UCSBSS` "Kosmodrom" launches the shuttle `UCSUSS`; `TotalOrbitalMoney` 1,000,000.
  - The evacuation news `CS101`-`CS105` [V] are five clips: the first at half of the shuttle's
    `ShowVideoPerTransportersCount` (20) launches, then one each time that many more have flown (`0x471490`), so at
    launches 10, 30, 50, 70 and 90.
  - [port, differs; issue to open]: the port plays them at launches 20, 40, 60, 80 and 100.
- **End of the campaign [V]:** after 20 reports, at the 21st `Timer0` (3,150,000 ticks), the base script calls
  `EnableNextMission(0, 5)`, and the campaign is lost. The port runs the same script, but a mission that ends past
  3,000,000 ticks already loses the campaign unless the base script has decided it or the evacuation target is reached
  [port, differs], see [Campaign and mission scripts](campaign.md).
- **Without the base alongside** (direct starts, free play): a mission with a landing zone and units but no builder
  gets a builder (home-base delivery).

## Missions

UCS 123 starts with a base but without units. Nothing else specific to a single UCS mission
in the two-world campaign is recorded here yet; the missions were not checked for it one by one. What each mission
needs to be won is in the playability table of
[ECO.md](../formats/ECO.md#mission-playability).
