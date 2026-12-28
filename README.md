<p align="center">
  <img src="docs/media/header.png" alt="Blue Heat Port" width="100%">
</p>

<b>DISCLAIMER:
- HEAVY AI/LLM USE WITH CLAUDE OPUS 5.5 <b>
- I'm a professional software developer focused on web and game design and the port follows conventional software architecture practices

C#/Godot 4.8 reimplementation of *Earth 2150: Escape from the Blue Planet*, running the original missions, campaigns and rules from their own data and scripts. **No game assets are shipped; you need your own copy of the game (GOG or Steam).**
Playable: all 109 levels, the three campaigns in their home bases, skirmish against computer players driven by the original AI settings, saves and replays, and a LAN multiplayer prototype, with a modern camera, controls and look.

Architecture, status and every run/test command: [roadmap](docs/ROADMAP.md) · file formats and how they were verified: [docs/formats](docs/formats/)

Blue Heat Port is a fan project. It is not affiliated with or endorsed by TopWare Interactive, Reality Pump or ZUXXEZ Entertainment. Earth 2150 is a trademark of its respective owner.

**Status: pre-alpha.** Playable from start to finish, but features are still being added, balance is in flux, and saves and replays only load on the build that wrote them.

## Screenshots

<p align="center">
  <img src="docs/media/screenshots/main-menu.jpg" width="49%" alt="Main menu with a computer battle on a random showcase map behind it">
  <img src="docs/media/screenshots/laser-fight.jpg" width="49%" alt="Laser tanks fighting over a ridge on Grey Valley">
</p>

<p align="center">
  <img src="docs/media/screenshots/night-base.jpg" width="49%" alt="An ED base at night: unit lights and the glinting ore field">
  <img src="docs/media/screenshots/weather-control.jpg" width="49%" alt="LC weather control calling down a thunderstorm">
</p>

<p align="center">
  <img src="docs/media/screenshots/research-tree.jpg" width="49%" alt="The research tree with a queued chain">
  <img src="docs/media/screenshots/statistics.jpg" width="49%" alt="End-of-game statistics after a skirmish">
</p>

## Download and requirements

The easiest way to get the game is the installer: download `BlueHeatPort-Setup-<version>.exe` from the [latest release](https://github.com/N2Devil/blue-heat-port-earth2150/releases/latest) and run it.

1. Windows SmartScreen may warn about an unknown publisher, because the installer is not code-signed yet: choose "More info" › "Run anyway".
2. The setup finds your GOG or Steam installation and shows its folder. Confirm it, or point it at the folder that contains `Earth2150.exe`.
3. Optional: a desktop icon, and installing ffmpeg (through winget) so the game can convert the original music and videos.
4. Start Blue Heat Port from the desktop or the Start menu. If the original was not found, the main menu offers "Earth 2150-Ordner wählen …" with a normal folder dialog.
5. On the first start the main menu asks whether to convert the original music and videos now: a one-time conversion of 30 music tracks and 58 videos, about 500 MB in the game's data folder, which takes a few minutes while the game stays playable. "Später" leaves it in Optionen › Spiel › Musik & Videos.

By hand: unzip `BlueHeatPort-<version>-portable-win64.zip` from the [releases](https://github.com/N2Devil/blue-heat-port-earth2150/releases) anywhere and start `BlueHeatPort.exe`. Both need no separate .NET install. Settings, saves, replays and the converted music and videos live in `%APPDATA%\Godot\app_userdata\Blue Heat Port`.

Needs Windows 10 or 11 (64-bit), a graphics card with Vulkan support, and *Earth 2150: Escape from the Blue Planet* from GOG or Steam. GOG installs are found through GOG's registry entry and default folders, Steam installs in every Steam library; otherwise choose the folder in the main menu, set `EARTH2150_DIR`, or pass `--game-dir=PATH`. ffmpeg is found on the PATH, in winget's, scoop's or Chocolatey's folders, in `C:\ffmpeg\bin`, or through `--ffmpeg=PATH` or `EARTH2150_FFMPEG`.

## Build and run

Requirements: [Godot 4.8 .NET](https://godotengine.org/download) and the .NET 11 SDK. Clone with `--recursive`, because `third_party/EarthTool` is a submodule.

```text
git clone --recursive https://github.com/N2Devil/blue-heat-port-earth2150.git
dotnet build Earth2150.sln
dotnet test Earth2150.sln
godot --path game                          # the main menu
godot --path game -- --level=_Skirmish8    # straight into a map ("Summer Bay")
tools\installer\build.ps1                  # installer and portable zip
```

Or open `game/project.godot` in Godot 4.8 .NET and press Play. Some tests need the game installed. Automated and visual test runs, the QA driver, the AI and balance runners and the performance benchmark are described in the [roadmap](docs/ROADMAP.md). The installer build needs Inno Setup 6 and rcedit (see the script's header).

## What is in the game

- **The original content**: all 109 levels, the three campaigns run by their original mission and campaign scripts (compiled x86 code executed by a small interpreter, see [docs/formats/ECO.md](docs/formats/ECO.md)), the original rules, models, textures, sounds, voices and texts from your installation.
- **The campaign as in the original**: a campaign starts in its home base, which runs with its base script for the whole campaign (the evacuation money, the space port, the deadline). The Earth in the HUD opens the globe, which starts the next mission next to the running base; switch between the two worlds with a key, the bar under the Earth or the globe, and fly units and credits between them by transporter. After the debriefing you are back in the base, which ran on meanwhile.
- **Gameplay**: economy (mines, transporters, harvesters, refineries, LC solar power), construction, research tree, the unit designer (Konstruktionszentrum), shields, laser heat, ion/electro paralysis, repair units and ammunition supply, walls, bridges, trenches, the underground tunnel layer with entrances and digging, fog of war, ships and aircraft. Ore fields glitter as in the original (bigger glints for richer cells, rich fields white on the minimap), and a mine being placed shows the cells it will mine and what their ore is worth. Combat follows the original's rules for armour, shields, heat, paralysis and area damage.
- **Skirmish** against computer players (Leicht / Mittel / Schwer / Expert) configured by the original's AI scripts, with teams, faction choice per slot and starting credits.
- **Modern presentation**: free camera with rotation, tilt and deep zoom; day/night cycle with unit and building lights; rain, snow, storms and ash; remastered terrain, water, lava and materials; optional sharper textures for units, buildings, scenery and terrain, upscaled once on your PC with a free AI upscaler of your choice: [waifu2x](https://github.com/nihui/waifu2x-ncnn-vulkan) (recommended: true to the original, only sharper), [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) (smoother, "remastered", more terrain detail) or [RealSR](https://github.com/nihui/realsr-ncnn-vulkan) (sharpest, can look grainy) (Optionen › Grafik › "Texturen hochskalieren": downloads the official tool, 33-61 MB, on request and checks it; switches live; the originals stay the default); unit voices and advisor announcements.
- **Modern conveniences**: rebindable keys, options for graphics/audio/controls, pause menu, save/load with quick save and the original's autosave, the original's game speed keys and its pause in which orders can still be given, automatic replays, a history of the last messages and alerts, campaign progress with debriefings.
- **Five languages, picked automatically**: the port's own menus, options, HUD texts and hints come in German, English, French, Polish or Russian, the five editions GOG sells. The default "Automatisch" follows your installation (GOG's info file, else the language of the game's texts, else your Windows language; any other language gets English); Optionen › Spiel › "Sprache der Oberfläche" / Options › Game › "Interface language" picks one by hand. Texts of the original game (unit names, commands, briefings, and the menu terms the original had) always come from your installation, in its language. Numbers follow the language ("20.000", "20,000", "20 000"). Translations are welcome: see "Adding a language" in [docs/STYLE.md](docs/STYLE.md#adding-a-language). The installer speaks the same five languages.
- **Multiplayer prototype**: deterministic lockstep on LAN or the same PC (host/join, lobby, chat).

Not yet: the original unit-behaviour scripts, multiplayer over the internet. Saves load only on the build that wrote them. See the [roadmap](docs/ROADMAP.md) for details.

## Controls (defaults)

| Action | Keys |
| --- | --- |
| Scroll / rotate / tilt / zoom | WASD or arrows, edge scrolling · Q/E · R/F · mouse wheel, Bild↑/↓ |
| Mouse scheme (Optionen › Bedienung › "Maussteuerung") | **Original** (default, as in Earth 2150): left click selects and gives orders, a short right click cancels or clears the selection, the right button held turns and tilts the camera · **Modern**: right click gives orders, the middle button turns the camera |
| Rotate and tilt with the mouse | Original: hold the right mouse button and drag (with the left button as well: zoom), drag with the middle button to zoom (as in Lost Souls) · Modern: hold the middle mouse button · both: Shift + middle button drags the map |
| Select | left click (Original: on an own unit), drag a box, double-click for all of a type · Strg+1–9, 0 stores a group (ten, as in the original), 1–9, 0 recalls it |
| Select all visible units: all / combat / ground / air / civil (Shift adds) | F10 · F11 · - (German keyboard; / on US) · F12 · Ä (' on US) |
| Camera to the selection, follow camera on/off | Num 0 · Ende (End) |
| Orders | the order click (Original: left, Modern: right): move, attack, continue building a site, harvest, repair, supply, board, connect a teleporter; with a factory or supply centre selected: its rally point · with Shift (moves, attacks, repairs, supplies, building, harvesting): at the end of the unit's order list |
| Move on the minimap | right click on the minimap (in both mouse schemes; the original's minimap buttons were not checked) |
| Hold position · patrol · escort · retreat (Profi script) | H (as in the original) · Strg+P · Strg+G · Strg+H |
| Fire at the ground (artillery) | X, then Strg + left click on the ground |
| Order list: record on/off · play back · repeat on/off · quick recording (hold) | Shift+C · Shift+X · Shift+Z (the original's R, X, Z) · Feststell (Caps Lock, as in the original) |
| Unit behaviour: script, reaction, fire mode, target, retreat mode, lights (auto, on, off) | the buttons under the command card (left click: next, right click: previous) · Strg+K · Strg+B · Strg+O · Strg+T · Strg+U · Alt+L |
| Commands | the command card in the lower right; its letters show your current keys |
| Designer, tunnel view, last alert (again: the two before it) | G · U · Space |
| Research window (the whole tree, from anywhere; left click queues a topic with its missing prerequisites or pauses it, right click cancels) | Strg+F2 (the original's F2 repairs here) · also the "Forschungsbaum" tile of a research centre |
| Interface tabs: Selektiert · Bauen · Gebäude · Einheiten · Züge · next tab | Alt+Z · Alt+B · Alt+X · Alt+V · Alt+C · Num 7 (as in the original) · also the strip in the bottom left corner |
| Messages and alerts (the last 50; also the envelope button at the top left) | F7 |
| Pause (orders can still be given; they run on resume) | Num (NumLock) or Pause |
| Game speed: faster / slower / normal (25–250 %, single player) | Einfg (Ins) · Entf (Del) · Num * |
| Help, quick save, quick load, menu | F1 · F5 · F9 · Esc |

All keys can be changed in Optionen › Bedienung › Tastenbelegung. On a German keyboard the labels follow the printed keys. Where the original's key is free in the port, it is the default (NumLock, Num *, Num 0, 0, -, Ä); where the port uses it already (F for tilting, Num +/- for zooming, Komma/Punkt/Ö for walls, bridges and terraforming), a free key stands in.

## Credits

[EarthTool](https://github.com/Arkezar/EarthTool) (MIT) for the MSH decoder and format research, and the [InsideEARTH](https://wiki.insideearth.info) community. For the optional texture upscaling (none of them included, each downloaded only when the player asks for it): [waifu2x-ncnn-vulkan](https://github.com/nihui/waifu2x-ncnn-vulkan) by nihui (MIT; waifu2x by nagadomi, MIT), [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) by Xintao Wang et al. (BSD-3-Clause) and [realsr-ncnn-vulkan](https://github.com/nihui/realsr-ncnn-vulkan) by nihui (MIT; RealSR by Xiaozhong Ji et al., Tencent YouTu Lab, Apache-2.0). Cover and icon: [docs/media/CREDITS.md](docs/media/CREDITS.md).

## Releases and licence

GPL-3.0, see [LICENSE](LICENSE). Third-party parts keep their own licences (EarthTool: MIT). The original game's data is not covered: it remains its owners' property, is read from your own installation and is never distributed; no original assets or code are part of this repository.

Contact: lucschalzdev@gmail.com
