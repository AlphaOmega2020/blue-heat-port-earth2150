# Audio and video

Part of the [roadmap](../ROADMAP.md).

## Status

- Music and video conversion (`game/src/Audio/MediaConverter.cs`, `MediaCache`): ffmpeg turns the original MP2 music and MPEG/AVI videos into Ogg once, into `user://media_cache` (a file counts as done when it exists, is non-empty and was made from the current source: a sidecar `.src` holds the source's size and a hash of its first and last 64 KB, so switching the install's language reconverts the other dub's videos, while a file check or reinstall that only rewrites dates converts nothing; older caches without sidecars count as current; `--media-cache=DIR` for tests). The menus share one converter on the scene tree's root (`MediaConverter.Shared`), so a conversion started in the menu goes on in a game, and the options pages in the menu and the pause menu show its progress.
  - First start (`game/src/Menu/MediaPrompt.cs`): with the original mounted, while the cache has fewer files than the install has sources and the player has not answered yet (`[audio] media_prompt_done`, never written under `--no-save`), the main menu asks once whether to convert now: what it does (30 tracks and 58 videos, about 500 MB in the data folder, a few minutes, the game stays playable), "Jetzt umwandeln" or "Später" (Esc; the options button stays). "Jetzt umwandeln" starts the shared converter and shows its progress; "Im Hintergrund weiter" or Esc hides it while the conversion goes on, "Abbrechen" stops it.
  - Without ffmpeg it says so and offers "ffmpeg installieren": the setup's `winget install --id Gyan.FFmpeg --exact --silent --accept-source-agreements --accept-package-agreements`, run hidden (`FfmpegSetup`, no console window) with winget's last output line as progress; afterwards it looks for ffmpeg again (winget's package folder) and continues with "Jetzt umwandeln", or shows winget's exit code. Without winget it names the manual way in one sentence (`C:\ffmpeg\bin\ffmpeg.exe`).
  - It waits for the main page to fade in and never shows over a video, another page (the campaign page after a mission) or a running conversion. The intro autoplay waits for it: it plays when the prompt closes, or after the conversion it started finished if the main page is still open.
  - Test args: `--media-prompt=on|off|auto` (force, suppress, or force and press the main button; "ffmpeg installieren" only together with `--winget=PATH`, so a test never installs ffmpeg), `--ffmpeg=PATH` (pinned: a path that does not exist means "no ffmpeg"), `--winget=PATH` (pinned the same way). Never shown in `--capture` or `--qa` runs unless forced.
- Voices from the rules' voice tables (`game/src/Audio/VoicePresenter.cs`, see [AUDIO_TEXT.md](../formats/AUDIO_TEXT.md#voice-tables-in-the-rules-high)):
  - unit responses to selection and orders, plus enemy sightings and calls for help, with each unit type's own voice set;
  - the faction advisor (EDM/UCM/LCM) for attacks on the base, shortages, production, research, losses and a located enemy base, with the original repeat intervals and German HUD lines;
  - the advisor gives way to mission messages, and Space jumps the camera to the last alert;
  - the advisor's lines, enemy sightings and calls for help also go into the message history ("Nachrichten und Meldungen", see the HUD instruments below); with unit voices off, sightings and calls for help still count as alerts (the history, Space), as if they had been spoken.
- The original's films and HUD instruments:
  - The intro (`intro1` + `intro3`) plays once per start of the game (skippable as a whole; "Intro beim Start" in Optionen › Musik & Videos). The main menu has "▶ Intro" and "▶ Credits" (`credits`). Each campaign card has "▶ Video" for the faction's campaign video (`VideoED/UCS/LC`). All need the one-time video conversion; without it a hint says so (`game/src/Menu/MenuVideos.cs`).
  - Compass (`game/src/UI/HudCompass.cs`, geometry in `CompassGeometry.cs`) from the faction's `Interface\compass*.tex` (frame 0 dial, frame 1 needle). It shows the camera's real orientation 1:1, read from the Camera3D itself (after zoom, tilt, turn and the ground clearance): the needle points north as the view turns, and the disc lies on the ground as the camera sees it at the centre of the screen (orthographically: the needle turned by the heading, the disc squashed to sin(tilt), its rim showing below the face), over the camera's whole range from straight down (89°) to its flattest angle (8°; a little steeper where the clearance lifts the camera). Face and rim stay inside the compass's square at every tilt. Before (2026-10-22), it followed the zoom's nominal pitch and stopped squashing at sin(tilt) = 0.42, about 25°, the original camera's range. A click faces north; the tooltip names the heading and tilt in degrees ("Blickrichtung 35° (0° = Norden) · Neigung 57° (90° = von oben)"). Tests: 5 in `CompassGeometryTests` (heading and tilt over 80 views, needle and squash against the orthographic view of the ground, the square at every 0.1° of tilt) and the QA scenario `compass`.
  - Mouse cursor (`game/src/UI/GameCursor.cs`) from `Interface\Cursors{ED,UCS,LC}.tex`: 36 frames of 64×64, each one cursor as four 32×32 animation steps, played at about 5.5 frames per second. The menus use LC, which is the file the executable names; a game uses the player's faction. Context comes from `GameHud.Cursor.cs` and `SelectionController.Cursor.cs`: attack on an enemy, select on an own unit, move on the ground, and repair, supply, load or unload, or build on an own target the selection would serve. The HUD modes have their own cursors: build or forbidden while placing, wall, bridge, trench, dig, crosshair, move, repair. The tunnel mode shows dig, a camera turn shows spinning arrows, and the screen edges show scroll arrows in 8 directions (frame 2, turned). It scales with the UI in half steps. Option "Mauszeiger" (Original / Normal (System), `[interface] original_cursor`, applies live) and test arg `--cursor=original|system`. Without game data it falls back to the system cursor.
  - Small Earth (`HudGlobe`, `GlobeView`) from the original `meshes\NEXEARTH1..7.msh` (one per campaign chapter, with the three home bases marked on the model). A click opens the world map (`WorldMapOverlay`), with the campaign's opened missions at the longitude and latitude the campaign script registers, coloured by state; in the home base between missions it is the campaign's mission choice ("Einsatzgebiet wählen" under the Earth, "Mission starten"), as the original's rotating globe was. The longitude/latitude mapping was measured from the model's own base markers (see `GlobeView`). Debug: `--world-map`.
  - Messages from command: while one is open, the mouse wheel scrolls its text instead of zooming (`MissionPanel`).
  - Message history „Nachrichten und Meldungen“ (`game/src/UI/HudMessageLog.cs`, model `MessageHistory.cs`) [port, decided 2026-10-22]. The original had no message log: its mission-goals button (`EnableMissionGoalsButton`) opened a window with „Ziele“ and „Einsatzbesprechung“ (`ShowBriefing`, `translateDialogGoals`, `translateDialogBriefings`), where, as far as the executable's strings and the SDK's `AddBriefing` ("adds a new mission briefing and shows briefing window") tell, the mission's briefings could be read again; none of its 171 `translateShortcut*` keys opened it, and of the alerts only the last could be reached again (Space, `translateShortcutShowLastTalkEvent`). The port's history:
    - a button at the bottom left, under the mission's message lines („✉“, with the number of entries since it was last open), and the key F7 (Ansicht › „Nachrichten und Meldungen“; every letter is taken by the camera, the commands and the tray) open a panel with the last 50 entries, newest first;
    - entries: messages from command (briefings and message boxes; a click shows the whole text with its sender), the script's console lines, and alerts and advisor notes (attacks, losses, enemy sighted, calls for help, units and buildings ready, research done, shortages, transporters), each with the game time of the HUD clock and, in a two-world campaign game, its world („Hauptbasis“ / „Einsatzgebiet“);
    - a click on an entry with a place moves the camera there, switching worlds first like the alert under the world bar; Esc or the key close it (Esc then does not open the pause menu);
    - it sits on a canvas layer of its own (4) above both worlds' HUDs, opaque, and the mission's message lines under it give way while it is open; it takes the mouse only over itself (also the wheel), scales with the HUD and follows the UI language and the key bindings (the button's tooltip names the key);
    - save games carry it (`"messages"` in the save file); loading one shows it again, and older saves get the mission messages replayed during the load. A scene change (the next mission, the base after the debriefing) starts a new one;
    - presentation only: nothing reaches the simulation, so replays are unchanged. Tests: 6 in `MessageHistoryTests` (order, the 50, unread count, the save format) and the key's default in `KeyBindingTests`; QA scenario `messages`, and the `campaign` scenario checks the base's alert in it.
  - In-game clock (`game/src/UI/HudClock.cs`, research in [AUDIO_TEXT.md](../formats/AUDIO_TEXT.md#in-game-clock-and-screen-info-bildschirminfos)). The original showed the time of day by default ("Bildschirminfos: Uhr"): a 12-hour text, "09:20 AM", in 10-minute steps, on a 16,384-tick day (about 13:39 min), starting at 09:00. Its campaign home base showed "Verbleibende Tage: 183" (UCS: "Countdown: 183 Tage"); there was no mission timer. The top bar now shows, after credits and power:
    - the clock, read from the day/night cycle: by default in the 24-hour format ("14:30"); the option "12-Stunden-Uhr (AM/PM)" (Optionen › Steuerung & Oberfläche, `[interface] clock_12h`, default off, applies live) shows the original's format and texts (`translateClockTimeAM/PM`) [port, decided 2026-10-22], with a small dial (hands at the time, amber by day, blue by night). With the cycle off it shows the fixed hour, dimmed. In a campaign the day goes on across its games: each game (the home base between missions, a mission next to it) starts at the hour its last game left the base (`CampaignBaseWorldState.Hour`, `EnvironmentController.ContinueDay`; `--time` and a frozen clock win). The original's clock read each world's own tick counter, and its base world ran from the campaign's start. The weather follows each world's own clock, so the base's random weather goes on where it was (its world's tick goes on counting), while a mission area's starts with the mission;
    - the game time, the remake's addition: since the start of the level, and in campaign play the campaign's time (the time before this game, `CampaignState.CampaignTicks`, plus this game's ticks), so it goes on across the base and the missions like the time of day instead of starting at 0:00 in every game [port, decided 2026-10-21: the campaign's time rather than the time of the current game, since the countdown below counts it too]; the tooltip adds the mission's own time ("Dieser Einsatz");
    - in a campaign (its home base between missions and its missions), the home base's countdown: (3,000,000 − campaign time) / 16,383 ticks, where campaign time is the base on its own and the missions so far plus this launch.

    Tooltips explain each number. Option "Uhrzeit anzeigen" (Optionen › Steuerung & Oberfläche, `[interface] clock`, default on, applies live); test argument `--clock=on|off`.

## The original's sound mixing and intro

From a contributor's IDA notes (2026-10-24), checked against the code of `Earth2150.exe` 2.9 (reference only; V = read
in the code, H = consistent evidence, M = inferred).

- **Positional effects [V].** The sound pump (0x674190) collects the sound requests of objects near the camera. It looks from 20 cells before to 24 cells after the camera's position, in blocks of 4×4 cells. It takes only
  objects on the layer the camera shows (surface or tunnels), and only those that pass a test for the local player
  (vtable slot 0x4C0; H: whether the player sees them), unless `Sound.AllUnitsAudible` is set.
  - Hearing: two ears sit 3 cells either side of a point derived from the camera (`Sound.Ear.Diff` −3) [H: the exact
    axes]. Each ear hears `Sound.Ear.Mul` / d², that is 30 / d² with d in cells (positions / 256), clamped to 0..1
    (0x5FB6C0) and scaled by 127.
  - Volume: an effect plays on each ear at ear × entry volume × effects volume / 51,200 (0x673EA0). So it is at full
    volume only within √30 ≈ 5.5 cells of an ear and at a quarter at 11 cells, and the stereo picture comes from the two
    ears.
- **Speech and messages [V].** Unit speech (0x675530) and advisor messages (0x6755B0) are not positional: both channels
  get entry volume × speech or message volume / 200, and `Sound.Talks` switches both. A unit's speech group follows its
  hit points in integer thirds of the maximum (0x410690, 0x410720):
  - group 0 above two thirds;
  - group 1 at two thirds or less;
  - group 2 at one third or less.

  Messages always use group 0. Within a group the line is `rand() % count`, seeded from the clock each time (0x6773B0),
  so it is pure presentation. This answers two open questions of
  [AUDIO_TEXT.md](../formats/AUDIO_TEXT.md#open-questions): the WPK entry value is a volume in percent that the players
  multiply in, and the TALK groups follow health.
- **Default volumes [V]** (0x752678-0x752688, kept in the player profile, 0x404960): music (`Sound.Track.Volume`) 102,
  effects 204, unit speech 102, messages 127. With the formulas above, a message at full entry volume comes out at 63
  (of 127), unit speech at 51 and the loudest effect at 51, so messages are about a quarter louder than speech.
- **Sample banks [V].** The sample loader (0x6765B0) reads from `Wave22KH\` when the mixing rate
  (registry `Sound\Frequency`, default 22050) is 22050 and from `Wave44KH\` at 44100; any other rate loads nothing.
  Only Wave22kH ships, so the original always mixed the 22 kHz samples.
- **Intro [V].** At start, unless the registry value `Intro\ShowOnStart` is 0 (written as 1 when it is missing), WinMain
  (0x409920) queues `video\intro0.wd1` to `intro7.wd1` in order; the player (0x5C25A0) skips a file that does not
  open. The install has intro1 and intro3.
- The port:
  - effects use Godot's `AudioStreamPlayer3D` with inverse-distance attenuation (`UnitSize` 10, `MaxDistance` 120, both
    growing with the zoom; one listener on the view ray, `Audio/AudioService.cs`). Sounds fall off with 1/d rather
    than 1/d² and are heard much further away;
  - the speech groups switch at 60 % and 30 % of the hit points (`VoicePresenter.VariantGroup`) instead of two thirds
    and one third;
  - unit speech and advisor messages share the Voice bus at one level;
  - the intro list is fixed to intro1 and intro3 (`Menu/MenuVideos.cs`). For the shipped install this is the same; an
    install with other `intro<n>` files would play them in the original.
