# Blue Heat Port

A modern Godot 4 (C#) reimplementation of *Earth 2150: Escape from the Blue Planet*. It runs the original game from your own installation with a new engine: a modern RTS camera with much further zoom, modern controls and UI, a remastered look, and the original missions running from their own scripts.

You need your own copy of the game (GOG or Steam). The remake reads the original data at runtime from your installation. No original assets are part of this repository.

Blue Heat Port is a fan project. It is not affiliated with or endorsed by TopWare Interactive, Reality Pump or ZUXXEZ Entertainment. Earth 2150 is a trademark of its respective owner.

- Architecture, status, milestones and every run/test command: [docs/ROADMAP.md](docs/ROADMAP.md)
- File formats and how they were verified: [docs/formats/](docs/formats/)

## Installing the game

Blue Heat Port needs your own copy of *Earth 2150: Escape from the Blue Planet* (GOG or Steam). It reads the original data from there and changes nothing in it.

1. Download `BlueHeatPort-Setup-<version>.exe` from the releases page and run it. Windows SmartScreen may warn about an unknown publisher, because the installer is not code-signed yet: choose "More info" › "Run anyway".
2. The setup finds your GOG or Steam installation and shows its folder. Confirm it, or point it at the folder that contains `Earth2150.exe`.
3. Optional: a desktop icon, and installing ffmpeg (through winget) so the game can convert the original music and videos.
4. Start Blue Heat Port from the desktop or the Start menu. If the original was not found, the main menu offers "Earth 2150-Ordner wählen …" with a normal folder dialog.
5. On the first start the main menu asks whether to convert the original music and videos now ("Jetzt umwandeln" or "Später"): a one-time conversion of 30 music tracks and 58 videos, about 500 MB in the game's data folder, which takes a few minutes while the game stays playable. If ffmpeg is missing, it offers "ffmpeg installieren" through winget. "Später" leaves the conversion in Optionen › Musik & Videos.

Portable alternative: unzip `BlueHeatPort-<version>-portable-win64.zip` anywhere and start `BlueHeatPort.exe`. Settings, saves, replays and the converted music and videos live in `%APPDATA%\Godot\app_userdata\Blue Heat Port`.

To build the installer yourself, run `tools\installer\build.ps1` (Godot 4.7.1 .NET, the .NET SDK, Inno Setup 6 and rcedit; see the script's header).

## Getting started from source

Requirements: Godot 4.7.1 .NET, .NET 8 SDK or newer. Clone with `--recursive`, because `third_party/EarthTool` is a submodule.

1. Open `game/project.godot` in Godot 4.7.1 .NET and press Play (or run `dotnet build game/Earth2150.csproj` and start Godot with `--path game`).
2. The game finds a GOG or Steam installation automatically; otherwise choose the folder in the main menu or pass `--game-dir=PATH` after `--`.
3. The main menu opens: Kampagne, Skirmish, Multiplayer, Spiel laden, Wiederholungen, Optionen (in your installation's language: German, English, French, Polish or Russian).
4. Music and videos: the original MP2 music and MPEG videos need a one-time conversion with ffmpeg. The first start asks whether to convert them now (and offers to install ffmpeg through winget when it is missing); otherwise start it from Optionen › Musik & Videos. ffmpeg is found on the PATH, in winget's, scoop's or Chocolatey's folders, in `C:\ffmpeg\bin`, or through `--ffmpeg=PATH` or `EARTH2150_FFMPEG`.

## What is in the game

- **The original content**: all 109 levels, the three campaigns run by their original mission and campaign scripts (compiled x86 code executed by a small interpreter, see [docs/formats/ECO.md](docs/formats/ECO.md)), the original rules, models, textures, sounds, voices and German texts.
- **The campaign as in the original**: a campaign starts in its home base, which runs with its base script for the whole campaign (the evacuation money, the space port, the deadline). The Earth in the HUD opens the globe, which starts the next mission next to the running base; switch between the two worlds with a key, the bar under the Earth or the globe, and fly units and credits between them by transporter. After the debriefing you are back in the base, which ran on meanwhile.
- **Gameplay**: economy (mines, transporters, harvesters, refineries, LC solar power), construction, research tree, the unit designer (Konstruktionszentrum), shields, laser heat, ion/electro paralysis, repair units and ammunition supply, walls, bridges, trenches, the underground tunnel layer with entrances and digging, fog of war, ships and aircraft.
- **Skirmish** against computer players (Leicht / Mittel / Schwer) with teams, faction choice per slot and starting credits.
- **Modern presentation**: free camera with rotation, tilt and deep zoom; day/night cycle with unit and building lights; rain, snow, storms and ash; remastered terrain, water, lava and materials; optional sharper textures for units, buildings, scenery and terrain, upscaled once on your PC with a free AI upscaler of your choice: [waifu2x](https://github.com/nihui/waifu2x-ncnn-vulkan) (recommended: true to the original, only sharper), [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) (smoother, "remastered", more terrain detail) or [RealSR](https://github.com/nihui/realsr-ncnn-vulkan) (sharpest, can look grainy) (Optionen › Grafik › "Texturen hochskalieren": downloads the official tool, 33-61 MB, on request and checks it; switches live; the originals stay the default); unit voices and advisor announcements.
- **Modern conveniences**: rebindable keys, options for graphics/audio/controls, pause menu, save/load with quick save, automatic replays, campaign progress with debriefings.
- **Five languages, picked automatically**: the port's own menus, options, HUD texts and hints come in German, English, French, Polish or Russian, the five editions GOG sells. The default "Automatisch" follows your installation (GOG's info file, else the language of the game's texts, else your Windows language; any other language gets English); Optionen › Steuerung & Oberfläche › "Sprache der Oberfläche" / Options › Controls & Interface › "Interface language" picks one by hand. Texts of the original game (unit names, commands, briefings, and the menu terms the original had) always come from your installation, in its language. Numbers follow the language ("20.000", "20,000", "20 000"). Translations are welcome: see "Adding a language" in [docs/STYLE.md](docs/STYLE.md#adding-a-language). The installer speaks the same five languages.
- **Multiplayer prototype**: deterministic lockstep on LAN or the same PC (host/join, lobby, chat).

Not yet: the original unit-behaviour scripts, multiplayer over the internet. Saves load only on the build that wrote them. See the roadmap for details.

## Controls (defaults)

| Action | Keys |
| --- | --- |
| Scroll / rotate / tilt / zoom | WASD or arrows, edge scrolling · Q/E · R/F · mouse wheel, Bild↑/↓ |
| Rotate and tilt with the mouse | hold the middle mouse button (Shift + middle button drags the map) |
| Select | left click, drag a box, double-click for all of a type · Strg+1–9 stores a group, 1–9 recalls it |
| Orders | right click: move, attack, continue building a site, harvest, repair, supply |
| Commands | the command card in the lower right; its letters show your current keys |
| Designer, tunnel view, last alert | G · U · Space |
| Messages and alerts (the last 50; also the ✉ button at the bottom left) | F7 |
| Help, quick save, quick load, menu | F1 · F5 · F9 · Esc |

All keys can be changed in Optionen › Tastenbelegung. On a German keyboard the labels follow the printed keys.

## For developers

- `dotnet test` runs the format, script interpreter, simulation, mission, designer and controls tests (some need the game installed).
- Automated and visual test runs, the QA driver, the AI and balance runners and the performance benchmark are described in [docs/ROADMAP.md](docs/ROADMAP.md).

Credits: [EarthTool](https://github.com/Arkezar/EarthTool) (MIT) for the MSH decoder and format research, the [InsideEARTH](https://wiki.insideearth.info) community, and, for the optional texture upscaling (none of them included, each downloaded only when the player asks for it), [waifu2x-ncnn-vulkan](https://github.com/nihui/waifu2x-ncnn-vulkan) by nihui (MIT; waifu2x by nagadomi, MIT), [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) by Xintao Wang et al. (BSD-3-Clause) and [realsr-ncnn-vulkan](https://github.com/nihui/realsr-ncnn-vulkan) by nihui (MIT; RealSR by Xiaozhong Ji et al., Tencent YouTu Lab, Apache-2.0).

## Licence

Blue Heat Port's own code and documentation are licensed under the GNU General Public License v3.0, see [LICENSE](LICENSE). Third-party parts keep their own licences (EarthTool: MIT). The original game's data is not covered: it remains its owners' property and is read from your own installation.

Contact: lucschalzdev@gmail.com
