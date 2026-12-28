# Interface, menus and languages

Part of the [roadmap](../ROADMAP.md).

## Status

- RTS camera, box/click/double-click selection, control groups, move orders, and a minimap with view footprint.
  - Mouse scheme (issue #76, option "Maussteuerung", `[controls] mouse_scheme`, `GameSettings.MouseScheme`; `Controls/SelectionController.Mouse.cs`, `Camera/RtsCamera.cs`). **Original** (the default) as Earth2150.exe and LostSouls.exe have it [V] (the interface class has the same vtable slots in both; an Earth2150.exe address found by its slot position only, not by reading its code, is marked [H]):
    - the mouse goes through DirectInput: button 0 left, 1 right, 2 middle; the window messages the interface gets are made from it (LostSouls.exe 0x6845D0, Earth2150.exe 0x66EF40 with the same limits and distance tests [V]; Earth2150.exe's dispatcher of the messages to the interface is 0x6570D0 [V]): a press and a release each, a click when the button is released within 200 ms (0xC8) of the press and the cursor moved less than 2 px, a double click when a second click follows within 400 ms (0x190) and 3 px;
    - left button (Earth2150.exe: press 0x487E70 [V], which ignores it while the right button is down; release 0x487F10 [H], drag 0x487C80 [H], double click 0x4882C0 [H], click on an object 0x488D60 [H], click on the ground 0x4889F0 [V], see simulation.md): a press marks the start of a box, dragging draws it (0x489810), the release ends the box or, without one, clicks (0x489A80 → 0x489F80): the interface asks the cursor's action for the object or ground under it and gives that order; only "select" over an own unit selects (0x48A760 over an object: Shift adds, Strg toggles; 0x48A510 over the ground: nothing when there is no order, so it never clears the selection). The port lets `SelectionController.CursorAt` decide (the same cursor it shows): anything but `Select` is the order `OrderMove` gives (attack, take over, repair, supply, load, unload, build, board the campaign transporter, teleporter, harvest point, move, rally point of a factory or supply centre), with Shift (moves, attacks, repairs, supplies, building, harvesting) at the end of the unit's order list; the teleporter and boarding orders ignore Shift and start at once; with Shift the route and harvest-point orders are not given, the harvesters queue a harvest order (on a mine or refinery) or a move (on ore) instead. With vehicles selected an allied teleporter's model reads as a non-own unit (the attack cursor and order, as before #76), so allied pads are reached by connecting selected teleporters; vehicles drive onto own pads, or onto an allied pad's cell where its model does not cover the cursor. The cursor and the order share their conditions (`CursorAt` and `OrderMove` go through the same predicates for the rally point, the teleporter and the building under a picked model), so a left click does what the cursor showed. A double click selects the type (0x489DE0; the port's Original scheme uses the original's 400 ms / 3 px limits, the Modern scheme 0.35 s without a distance);
    - right button (Earth2150.exe: press 0x488410, click 0x488430 → cancel 0x487AC0 [V]): its click cancels (0x489630, by the interface's state): a box being drawn, a targeting mode, a building placement, and with none of them the selection is cleared. The port passes it to the HUD's modes (`ModalInput`), to the tunnel digging (`RightClickCancel`), then clears the selection. In the Original scheme the short-click rule is time-based only (released within 200 ms): the original holds the cursor on the press point, so a quick flick that turns the view is a click there too. In tunnel digging the first cell is taken on the left press, so a right click right after steps it back, as in the original. The minimap's own right click stays a move order in both schemes [port: the original's minimap buttons were not checked]; the GUI takes it before the selection sees it;
    - the right button held (LostSouls.exe 0x668880, Earth2150.exe 0x657EC0, the same code [V]): the cursor stays on the press point (and its cursor number is set to 3, probably the turning arrows [H]); the sideways travel turns the view like the turn keys (right = turn right: the keys 147/148 → 0x605680 with − / +, read as „turn left / right“ from the order of the shortcut names [H]), the vertical travel tilts it like the tilt keys (0x605740), with the left button held as well it zooms (0x605620, down = out). A left press while the right button is down is ignored by the interface (0x4899E0, 0x489810 test the right button) and only makes the vertical travel zoom. The port also covers the other order, the left button already down when the right one goes down [port]: that left press ends without effect, whichever button comes up first: the selection box is dropped, a line (wall, bridge, trench) or mine field drag in progress steps back as a right press did in the modern scheme (`GameHud.StepBackDrag`; a mode without a drag, e.g. a building placement, stays), the left release is swallowed (no order or selection at the release point, the window's centre once the mouse is captured) and the right release is no cancelling click. The port captures the mouse at the press (Godot hides the cursor meanwhile; not on the first motion, which a GUI control under the cursor could take) and puts it back on the press point; turn and tilt use the speeds of the modern middle drag. The turn ends by itself when the game pauses (the pause menu in single player, a cutscene) or the camera is disabled (the multiplayer chat), when the window loses focus and when the right button is no longer down (`RtsCamera._Notification` and `_Process`); a press made while the camera is disabled turns nothing and does not capture the mouse, but a left press is still swallowed. A right press made while the camera is disabled still cancels on a short release (the turn state is kept); a release after the camera ended the turn by itself (pause, focus loss) is no click; nor is a right release after the left button went down during the turn (the both-button zoom) or was held from before it [port: the original counts the right click by time alone];
    - middle button dragged up and down: zoom in Lost Souls (0x668880: 0x605620), tilt in Earth2150.exe (0x657EC0: function 0x5FA730) [V]; the port zooms, as Lost Souls does (one wheel step per 30 px). Shift + middle drag still drags the map [port];
    - the wheel zooms in Lost Souls only (`interface.UseWheel` 1, `interface.WheelZoomFactor` 36 = the wheel's travel divided by it, 0x667B70); the port's wheel zoom stays as it was;
    - not done: Lost Souls' `interface.ReverseMouse` (default 0; it swaps DirectInput buttons 0 and 1 for the whole game, menus included, 0x684060 and 0x684270).

    **Modern**: the port's earlier controls: right click orders, middle drag turns and tilts. The QA scenarios from before #76 run in it; scenario `mouse` checks the original scheme (also a left press held when the right button goes down, a selected supply centre's rally point by left click, the minimap's right click). The hints that name the order click (command card tooltips, F1 help) follow the scheme and are rebuilt when the option changes (`GameSettings.MouseSchemeChanged`).
  - Picking (`SelectionController.PickAt`, used by clicks, hovering and orders on a target): a unit within a radius of its position on screen, an own one before an enemy one; only then a building, the nearest along the view ray of those whose model or one of whose cells the ray meets. The model is the triangles of its shown meshes (`UnitView.ModelHit`; the merged far model while that is shown), a cell is the ground under the cursor, also on a slope. So a building is picked where it is drawn: a click on its top picks it and not the building whose cell lies behind it on screen, and a neighbour's model takes a building's cell only where it covers it on screen. Hovering takes own and enemy ones in one pass, so an enemy unit goes before an own building. Until 2026-11-02 a building was picked only near its position, the middle of its anchor cell, so its other cells could not be clicked, hovered or attacked. Box selection and the double click aim at the middle of a building's frame (`UnitView.PickPoint`).
- Command HUD (`game/src/UI/Hud*`):
  - selection panel with model portraits, German names, status and queue progress;
  - 3×3 command card with hotkeys (Stop, Angreifen = attack-move, Ernten, Bauen, Zielort);
  - issue #6: "Landen" (slot 7, Strg+D) for combat aircraft and supply transporters; harvesters' mining and processing
    place (slots 4 and 5, `translateCommandSetMine`, `…SetRefinery`, click modes; no keys, as in the original) with their
    routes as dashed lines and a panel chip; a supply centre's rally point (slot 4, `translateCommandSetSuppliersLandingZone`,
    also an order click on the ground), "Zeigen" (slot 2, Shift+V, the camera to it; slot 6 before issue #182) and "Reaktion" (slot 5, quick, average, slow);
  - production, construction and research trays with original names, costs, research locks and tooltips;
  - LC's build panel is the side's own, as in the original (0x4EE0F0, issue #14): B, the command card's "Bauen" and the
    "Bau-Register" open it whatever is selected, and it shows while nothing is; the laser fence's line comes from it too.
    A building is ordered without the money (the queue pays it); its tile counts the orders of its type still waiting
    (also in the tooltip, "Bestellt"), and a right-click takes the newest back (which button the original uses was not
    traced). The selection panel shows a building on its way down as „Wird geliefert – N %“ or „Stürzt ab“, the
    "Bau-Register" as „Wird geliefert“; the building transporters cannot be selected and are not in the unit lists.
    The landing zone and bases no longer stand in as LC's "builders";
  - placement ghost with rotation and the original's plan on the ground: the verdict on the building's cells, the exit,
    landing and loading pads, the facing arrow and the shipyard's spots on the coast; the same plan for every building
    waiting in a builder's order list (see [Building placement](#building-placement)); a tunnel entrance's plan
    underground is still missing ([#44](https://github.com/N2Devil/blue-heat-port-earth2150/issues/44), see
    [Building placement](#building-placement));
  - rally flag, floating credit gains and German feedback messages;
  - faction-coloured styling that scales with resolution; F1 toggles help.
- Menus (`game/src/Menu`, `scenes/Menu.tscn`). A plain start opens the main menu, which shows a battle on a random showcase map behind it (or the plain level fly-over). The pages are:
  - campaign: three factions with their progress and campaign videos, missions by chapter with their state, map preview, goals, briefing and campaign status; "Kampagne starten" / "Fortsetzen" enters the home base, where the campaign runs;
  - skirmish setup, per start position: human, computer (Leicht/Mittel/Schwer) or open, plus faction, colour and team; the game type and its options for the game (see Game types below; the port's own starting credits only when the archives have no game types);
  - options, in five tabs (`Menu/OptionsPage.Tabs.cs`, #78): **Spiel** (UI language and size, health bars, cursor, clock, autosave, music & videos), **Spielablauf** (game speed and its message, pause in the designer and the research window, day/night cycle and day length, fog of war, transport between the worlds, unit limit, shipyard spots, ore deposits), **Grafik** (display, textures, menu battle, "Welt & Wetter"), **Audio** (volumes, voices, advisor, weather sounds) and **Bedienung** (camera, mouse, key bindings). The tabs Grafik, Audio and Bedienung take the original's own names where the install has them (`translateSettingsTabGraphics`, `translateSettingsTabSound`, `translateSettingsTabKeyboard` in language.lan; fallbacks „Grafik“, „Audio“, „Bedienung“). A tab's two columns stand under each other where they don't fit side by side (at 150 % UI size). The open tab is kept until the game quits and is not saved. Debug: `--menu-demo=keys`, `--menu-convert` and `--menu-upscale=METHOD` open their tab once per run.
  - what the options hold: audio, camera (edge scrolling; "Mauszeiger im Fenster halten", default on, `[controls] confine_mouse`: during a game the mouse is confined to the game window while it has focus, so edge scrolling also works in a window, beside a second monitor and in the editor's embedded game view, never in capture or QA runs; scroll speed, "Maximaler Zoom": how far the camera may zoom out, 19-100 % of the 320-cell maximum, `[controls] camera_max_distance`, `RtsCamera.ZoomOutLimit`; the tilt over the zoom range stays the same), UI scale, health bars, display ("Anzeigemodus", `[graphics] display_mode`: "Vollbild" is exclusive fullscreen and the default since 2026-10-28 (#40), "Vollbild (randlos)" a borderless window over the screen, "Fenster (maximiert)", "Fenster"; a settings file from before #40 that saved "Vollbild" (then borderless) now opens in exclusive fullscreen; a start goes straight into the saved mode (`RunFlags`), and while the OS folder dialog for the game's folder is open, exclusive fullscreen gives way to the borderless mode; "Auflösung" is the window size in windowed mode and otherwise the 3D render size in steps of 50-100 % of the screen (of the window's inside in "Fenster (maximiert)"), the same setting as the render scale, whose slider moves in 5 % steps; a real change of the monitor's video mode does not exist in Godot 4), shadows, SSAO, render scale, anti-aliasing, texture quality, the menu's background battle and texture upscaling with waifu2x, Real-ESRGAN or RealSR (download, conversion, a choice that switches live; see the visual remaster), key bindings ("Tastenbelegung", see below), plus the music/video conversion;
  - an in-game pause menu on Esc.

  The background battle (attract mode; `Menu/MenuBattle`, `MenuDirector`, `MenuBackground`; option "Gefecht im Hintergrund" in Optionen › Grafik, `[graphics] menu_battle`, default on, applies at once; `--menu-battle=off|on|sync`):
  - 2-4 computer players (Normal, a third of them Hard) on neighbouring start positions of the showcase map, each with the base the map places there, 50 000 credits, free for all, with the normal skirmish AI. Nothing is recorded: no game session, replay recorder, save, campaign state, network session or setting; the simulation code is unchanged (the battle uses the game-layer hooks only);
  - pre-warm: the level loads as before (about a second, behind the menu's fade-in from black), and the battle's combat presenter builds its reserves of every effect the factions' weapons can show out of sight then, one of each shown so its shaders are ready (see performance.md, "Effect and projectile pools"). While the orbit shows the starting bases, the battle reads the meshes and builds the players' catalogs a slice per frame (about 1.2 s, 158-203 meshes), then steps the world with the AI on a background thread (below-normal priority) until at least 4 game minutes have passed and a fight is going on (at most 8; a 6 s real-time cap outside capture runs): 4:00 game minutes took 0.5-1.5 s here. The AI's rules lookups that may decode meshes are memoised and, on a miss, run on the main thread (0-3 per warm-up). Then the models it needs are built a few per frame, the backdrop (not the menu) dips to black for half a second and the battle runs on at 1.5× speed;
  - camera (`MenuDirector`): shots of 20-28 s with a slow sweep (1.2-1.8°/s) around a fight (where shots and kills were recent), an army on the move, a harvester or transporter on its way, or the next player's base, never the same spot twice in a row and at most two fights in a row; a big fight cuts a calmer shot short. It glides between subjects (at most 14 cells/s), looks inward over the map from within 4 cells of it, keeps the subject right of centre and stays clear of hills. The plain orbit is the fallback (campaign levels, maps with fewer than two start positions, a failed warm-up);
  - audio: the menu music only; battle sounds are off (`CombatPresenter.Sounds`), no voices or advisor;
  - the battle stops when the menu leaves the tree (a game starts, the scene changes, quit) and waits for its warm-up thread ("Menu battle stopped" in the log);
  - measured (RTX 3080, 1080p, Canyon with 4 players, hidden runs at below-normal priority alongside other runs): 160-275 frames per second uncapped (the fly-over: about 300), GPU 2.8-3 ms per frame; simulation 4-5 ms and AI 2-4 ms per second of menu time (under 1 % of one core); with VSync the whole process uses 27-41 % of one core (fly-over 9-22 %). Frame spikes: the first frame after loading (130-150 ms, as before, behind the fade-in), the frame that builds the battle's views (40-80 ms, behind the dip) and new unit models (50-70 ms); the menu itself stays under 100 ms. Switching the option reloads the backdrop behind a dip (about 0.5 s);
  - `--menu-perf[=vsync]` prints MENU PERF lines (frame rate, worst frame, GPU, simulation, AI, CPU, current shot) every 10 s, MENU SPIKE lines for frames over 50 ms and MENU SHOT lines; `--menu-seed=N` repeats a battle; movie captures (`--write-movie`) pre-warm on the main thread so the battle is there from the first frame.

  Skirmish setups are honoured by the loader:
  - open slots stay empty;
  - a slot playing another faction than the map placed gets that faction's starting base (`StartingKit`);
  - colours, team alliances and credits follow the setup;
  - allies win together.

  Game types (2026-10-22; evidence and details in [ECO.md](../formats/ECO.md#game-types-skirmish-and-multiplayer)): the
  original runs every skirmish and multiplayer game through a game-type script, and so does the remake:
  - the skirmish setup lists `Scripts\Gametypes\Single\*.eco` (Kill'em all, Gebäude zerstören, Uncle Sam), the
    network lobby `Scripts\Gametypes\*.eco` (also MoneyMoneyMoney, Capture the Flag, Arena), with the install's names;
    the default is Kill'em all [assumption: the original's first selection was not read];
  - each Combo command of the script is a choice in the setup, labelled with the script's translate ids (the port's own
    words when the UI language differs, translated in the four tables), its defaults from the script's Initialize
    command and every change read back from the script (MoneyMoneyMoney's two money choices adjust each other); the
    lobby's host sets them, guests see them. Code: `Mission.GameType`/`GameTypeCatalog`, `Menu/GameTypeSetup`;
  - the setup text carries `type=` and `opts=`, so saves, replays and the network start message have them; specs
    without a type run without one as before (test specs, older saves);
  - at the start: the script's Initialize, Combo1..6 and the RemoveUnits/RemoveResources events (the loader drops the
    level's player units and buildings or its ore), then its states and timers; `ResourcesPerContainer` (ore per
    container 16/8/4/2: a container takes 40 × n / 8 of the port's ore and pays the same credits),
    `SetTimeDivider`/`SetPriceDivider` (research time and price) apply exactly as the executable does;
  - Victory/Defeat count per player for every player (`SimWorld.DeclareOutcome`: PlayerWon/PlayerDefeated, the skirmish
    banner for the local player); the script keeps running for everyone, also in network games. GetPlayer answers only
    for the game's players, IsAlive is the original's alive flag, GetRace/CreateDefaultUnit follow the chosen race,
    GetNumberOfBuildings leaves out walls and bridges (passive objects in the original). The interface (build panel,
    style, cursor, compass, music, advisor voices) takes the player's side from the setup's choice, not from the units, since
    an "only a builder" start leaves the player without units until the first tick; what still guesses the side from
    units is [#59](https://github.com/N2Devil/blue-heat-port-earth2150/issues/59);
  - the unit-limit choices set the original's credit budget, which binds only with "Einheitenlimit wie im Original"
    (default off);
  - computer players run their `AIPlayers` scripts as in a plain skirmish;
  - AI-vs-AI runs on Summer Bay (`AiSkirmish.tscn --skirmish=…;type=…`, which prints `GAMETYPE … RESULT`): Kill'em
    all ended at 15:45 (Expert ED over Normal UCS), Gebäude zerstören (power plants) at 8:35, MoneyMoneyMoney at 2:25
    (25 000 CR), Arena at its 15-minute limit (best score), Capture the Flag at 14:45, Uncle Sam (1000 CR every 5
    minutes) at 67:30 (Normal LC over Expert ED; with 10 000 CR a minute the loser rebuilt for 75 minutes); a network
    self-test (two processes) with Arena kept equal hashes (180 checks), the replay self-test with Kill'em all passes;
  - not done: Arena's `CreateUnitEx` shield argument (no shield fitted).

  Bonus artefacts (2026-10-22; [ECO.md](../formats/ECO.md#artefacts)): the levels' `NEAAMMO` (346), `NEAENERGY` (137),
  `NEAMAXHP` (88), `NEAGIVEMONEY` (58), `NEAGIVESHIELD` (34) and `NEASHOWMAP0/1` (11) are simulated
  (`SimWorld.Artefacts`) instead of scenery: every 11 ticks an artefact looks for a unit on its cell (any player's
  vehicle, or a building standing there; aircraft in flight not), applies its `ArtifactMask` with `ArtifactParam`
  (ammunition, energy weapons and shield, full repair, 10 000 credits, a shield generator, the surface or tunnel map)
  and is taken only when that changed something; it comes back after RespawnTime / 4 ticks (75 s for ammunition and
  energy, 6:15 for repair), never with RespawnTime -1. Mission artefacts go to the script's Artefact event as
  before. The advisor says "Artefakt entdeckt"/"aufgenommen" (ArtifactLocated/Recovered, the original's messages
  0x11/0x12) with a HUD line; the model shows its own animation and flashes away. Deterministic, part of the state
  hash. Not modelled: a minelayer's mines from the ammunition artefact.
- Texts and languages: the port's own texts are German ("Sie", the original's terms first; glossary and rules in
  [STYLE.md](../STYLE.md)); texts of the original come from the install's language.lan through `MenuText.T(id, fallback)`.
  Other editions (English, French, Polish, ...): ids instead of words, fallbacks, code page detection (1250/1251), font
  coverage and install detection are in [AUDIO_TEXT.md](../formats/AUDIO_TEXT.md#other-language-installs);
  `tests/Earth2150.Mission.Tests/LanguageTests.cs` checks every id the code names. Debug `--lang-test=upper` shows the
  install's texts in capitals.
- UI languages (Optionen › Spiel › „Sprache der Oberfläche“: Automatisch, Deutsch, English, Français,
  Polski, Русский; `[interface] language = auto|de|en|fr|pl|ru`; rules and how to add a language:
  [STYLE.md](../STYLE.md#languages)):
  - gettext style, German stays the source text: code wraps its literals in `UiText.L("…")` (a text),
    `UiText.F("{0} von {1} Dateien umgewandelt", done, total)` (a whole sentence with placeholders, never stitched),
    `UiText.P("{0} Mission", "{0} Missionen", n)` (a count: `msgid_plural` and `msgstr[i]`, per-language plural rules:
    de/en `n != 1`, fr `n > 1`, pl and ru gettext's three forms) or `UiText.N("…")` (marked where a table is built,
    translated later with `UiText.L`: key action names, column titles, key names, texts sent to other peers). The literal
    fallback of `MenuText.T(id, fallback)` (and the helpers built on it) is shown through `UiText.L` too.
    `game/src/Core/UiText.cs` is Godot-free (the tables, plural rules, number formats, the language choice and a .po
    reader, also linked into the tests); `UiText.Godot.cs` loads `res://i18n/<code>.po` (exported through the preset's
    include filter);
  - the tables are `game/i18n/<code>.po` (en, fr, pl, ru; 951 msgids on 2026-10-21, 39 of them with plural forms),
    keyed by the German text; `game/i18n/template.pot` lists every msgid and is rewritten by `dotnet test`. A text a table
    lacks shows in English, else German; a missing table falls back to English, then German. `UiText.F`, `UiText.P` and
    `UiText.Number` format numbers in the UI language (German „20.000“ and „1,5“, English "20,000" and "1.5", French,
    Polish and Russian „20 000“ and „1,5“ with U+00A0; also `HudStyle.Number`, `MenuText.Number`);
  - default „Automatisch (wie das Originalspiel: Deutsch)“: the install's language from GOG's `goggame-*.info`
    ("language": "German"), else language.lan's common words (`LanguageFile.GuessLanguage`, for Steam), else the
    system's; a language without a table becomes English (`GameSettings.AutoUiLanguage`, `UiText.Detect`). A language the
    player picks stays picked. Choosing a language rebuilds the main menu and the options page at once (in a game the
    pause menu and the HUD; the F1 help follows). `--ui-lang=de|en|fr|pl|ru|auto` forces it for a run (QA and
    captures). Texts of the original (language.lan: unit and building names, commands, briefings, and the port's labels
    that use the original's term through `MenuText.T`: 199 language.lan ids in all, `LanguageTests`) follow the install, so with a UI language other
    than the install's both languages show side by side;
  - network texts that travel between peers (refusals, chat system lines) carry the German source and its arguments
    (`NetText.Pack`), so every peer shows them in its own UI language; saved replay results are stored as German source
    text and shown with `UiText.L`;
  - `tests/Earth2150.Mission.Tests/UiTextTests.cs` scans `game/src` and `src` and checks every table in `game/i18n`:
    valid PO with the language's `Language` and `Plural-Forms` header, an entry for every wrapped literal, no unused
    entry, placeholders that match and stay valid formats, the language's number of plural forms; a wrapped argument
    that is not a constant (an interpolated string, a literal joined with a variable) fails. It also covers the plural
    rules, the number formats and the automatic choice (`LanguageTests` the language guess of Polish cp1250, Russian
    cp1251, Czech, French, English and German samples). English terms and style: [STYLE.md](../STYLE.md#english).
  - not translated on purpose: log lines and debug tools (`GD.Print`, `--qa`, self-tests, galleries), the brand and title
    texts, and the mission runtime's fallback player name („Spieler N“, `src/Earth2150.Mission`), which the scripts read.
- Rebindable hotkeys (`game/src/Controls`):
  - one action map for every gameplay key (`KeyActions`: id, German name, category, scope, up to two default chords). Keys are physical positions (US layout), so they stay in place on QWERTZ/AZERTY. Labels show the key printed on the player's own layout (`DisplayServer.KeyboardGetLabelFromPhysical`): physical Z shows "Y" on a German keyboard, physical `;` shows "Ö". Chords may need Strg, Shift or Alt; Shift is otherwise left to the action (Shift+tray key builds five, Shift+rotate turns back) unless another action is bound to Shift+key;
  - every handler asks `InputBindings.Is(action, event)`: camera keys (mirrored into the InputMap and polled), control groups (Strg stores, Shift adds), halt, the command card, works, designer, tray tiles and tab, building rotation (it suspends the camera key on the same key while placing), tunnel view, jump to the last alert, F1 help, quick save/load and the replay controls. The mouse and Esc are fixed;
  - conflicts are checked per scope: the global keys clash with everything; the live HUD's commands and the replay controls never run together (P is the platoon key and replay pause); building rotation shares R with the camera tilt by design;
  - options → Bedienung → "Tastenbelegung" (`Menu/KeyBindingsPage`): grouped Kamera, Auswahl & Befehle, Bauen, Ansicht, System, with two fields per action. Click a field, press a key (Esc cancels, right click clears). A key already in use asks "Tauschen" (the other action gets the old key), "Dort entfernen" or "Abbrechen"; leftover clashes are shown in red. ↺ resets one action, "Alle zurücksetzen" all of them. The fixed mouse controls are listed for reference;
  - the HUD rebuilds on a change, so the command card's corner letters, tray tiles, tooltips, the mode hints, the tunnel button, the replay bar and the F1 help always show the current keys;
  - saved in the settings file's `[keys]` section, only actions that differ from their defaults (`cmd_stop=PackedStringArray("X", "")`; a plain `"K, Ctrl+J"` string also works); unknown or invalid entries are skipped with a warning; nothing is written under `--no-save`;
  - defaults (US key position, German label in brackets): camera W A S D / arrows, Q E rotate, R F tilt, Bild↑ Bild↓ and Num +/- zoom, Pos1 / Rücktaste reset, Shift fast, follow camera Ende, camera to the selection Num 0; groups 1-9 and 0 (group 10), select visible F10, military F11, ground `/` [-], air F12, civil `'` [Ä], halt H, stop Z [Y], attack X, harvest C, rally V, show destination Shift+V, super attack Strg+X; build menu B, add-on Shift+B, wall `,`, bridge `.`, terraform `;` [Ö], rotate R, designer G, next tab Tab, tray T Y [Z] I O P J K L N M, research window Strg+F2; tunnel view U, last alert Space, interface tabs Alt+Z [Alt+Y] / Alt+B / Alt+X / Alt+V and Num 7, call the transporter Alt+T, messages and alerts F7 (the original had no such key), help F1, home base / mission area `` ` `` [^] or F8 (the original used Q, which turns the camera here; its description says so); quick save F5, quick load F9, pause NumLock or Pause, game speed Einfg / Entf / `Num *`, replay pause P, faster `]` or `=` [+ or ´], slower `/` or `-` [- or ß]. Changed from the hard-coded keys: keyboard zoom lost `=`/`-` (´/ß on German keyboards) to the replay speed, and the replay speed keys moved off Num +/- (which also zoomed the camera), so German keyboards now use + and -;
  - tests: 13 tests in `tests/Earth2150.Controls.Tests` (default table without clashes, scopes, swap/clear, modifiers, the settings format), and `res://scenes/Menu.tscn -- --keys-selftest --no-save` (14 headless checks through Godot: ConfigFile round trip, key events, InputMap mirror, suspension, `--no-save`). Debug: `--menu-demo=keys --menu-keys=capture:ACTION|conflict:ACTION=KEY|press:ACTION=KEY[=swap|clear]`.
- The original's game flow (2026-10-22; read from `Earth2150.exe` 2.9 as reference only, V = seen in the code, H = inferred). Its default key table (0x7422A8, 20-byte rows of command id, flags, name, DirectInput scan code and modifier; the layout and its evidence are in [ECO.md](../formats/ECO.md), "Shortcuts") gave the keys; where the port already uses the original's key, a free one stands in (all rebindable, names from the install's `translateShortcut*`, hints in the tooltips):
  - game speed (`World/GameSpeed`, `World/GameClock`): the original's `gamerate` is ticks per real second, default 20 (0x740F20) [V]; "faster" adds 5 up to 50, "slower" takes 5 down to 5, "Grundeinstellung" sets 20 (0x65A860, 0x65A890, 0x65A8C0) [V], so 25-250 % in steps of 25 %. Keys: the original's `Num +` / `Num -` / `Num *` (DIK 0x4E, 0x4A, 0x37) [V]; `Num +` and `Num -` zoom the port's camera, so Einfg / Entf, and `Num *` stays. In single player the original shows `translateMessageSpeedUp|Down|Default` while `interface.ShowSetSpeedTextInSingle` (default 1, 0x74570C) is on [V] (option „Meldung bei Geschwindigkeitswechsel“, `[interface] speed_messages`); the port shows it for 3.2 s in the line under the top bar instead of a toast ([#104](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/104)). The bar has buttons for the same three commands (`UI/HudGameTime`): slower, the percentage (always shown; a click sets 100 %) and faster; slower is off at 25 % and faster at 250 %. Option „Spielgeschwindigkeit“ (`[game] speed`, the rate 5..50) is the speed a game starts at and applies live. The port's simulation always runs 20 ticks per game second; only `SimulationView.TimeScale` (ticks per real second) changes, so a game plays the same ticks at any speed, and the day, the clock, the weather and mission timers follow the ticks;
  - pause (`PauseReason`, `GameClock`): the original's NumLock (DIK 0x45) [V], and the ReadMe and tips: orders, research and production can still be given [V: text]. The port's view stops stepping (time scale 0) while the camera, selection, HUD and designer keep working; the models' animations stand still with the world (#112, rendering.md). Orders go into the world's queue as always, are recorded at the paused tick and run with the next tick on resume, exactly as a replay feeds them. Keys NumLock or Pause, or the pause button in the top bar, lit while the player's pause is on ([#104](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/104)). No banner covers the field: the line under the bar says „PAUSE“ (`translatePauseMode`), that orders run on resume, and the key to continue. While an option below holds the game, the line names the option instead and promises no key, because the key and the button end only the player's own pause (`TopBarLayout.LineOf`). The original's options „Pause im Konstruktionsfenster“ and „Pause im Forschungsfenster“ (`[game] pause_in_designer`, `pause_in_research`, default off [H: their defaults were not found]) pause while the unit designer or a research centre's topics in the tray or the research window (Strg+F2) are shown;
  - the top bar (`UI/ResourceBar`, `UI/TopBarLayout`; [#104](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/104)) follows the resolution and the interface size like the command card: `GameHud.Build` has the bar beside it built again. The bar (36 units) and its line together end within 60 units, where the designer, the building window and the research window begin, so nothing of them lies over a window; the level's name, the F1 help, the mission's goals and end button, the toasts and the network game's texts keep clear of the bar too (their own size does not follow yet, [#225](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/225)). Where the bar does not fit centred left of the compass, it takes smaller gaps, then moves left, then leaves out the game time, which the clock's tooltip shows then. The line is as wide as its text needs, centred under the bar and ending at the compass; only where the window is too narrow even so is its head shortened (the options' names, the speed message), never the hint about orders or the key. The message history's button and the level's name each move below the bar only when the bar or the widest line the clock can say would cover them (so they do not move when the line comes and goes); the help and the goals follow, and the toasts follow only a shown help. The platoon strip begins below the help and the goals, the research window below the help, and the alliance window below the toasts. A hidden help keeps no room. The home base's bar works in the same way;
  - network games: the original paused and changed the speed for everyone (`translateNetMessagePauseOn` „%s hat das Spiel angehalten“, a per-player pause limit `translateNetMessagePauseLimitExeeded`, and „%s hat die Spielgeschwindigkeit erhöht“: the key handlers send a network command, 0x4862A0, and every peer changes its rate on receipt, 0x492FC5) [V]. The port keeps both off in network games for now (the keys say so in a toast, the bar shows no buttons): the lockstep has no message for it yet. Since the lockstep decouples the simulation from wall time, a shared pause and speed would not risk a desync, only need a new message type;
  - autosave (`Persistence/GameSession.Autosave.cs`, `AutosaveSlots`): the original's `Game.UseAutoSave` (default 1) and `Game.AutoSaveTime` (default 5 minutes) [V]; it saves when the tick count is a multiple of rate × minutes × 60, so every N minutes of play at the running speed, not in network games (0x4696BD, 0x464BB5), named „Autosave: `Spielzeit`“ with the message `translateAutosaveMessage` [V]. The port counts real playing time (not while paused, in the pause menu or while a save loads), writes between ticks like every save (a campaign mission's home base goes into the same log), and rotates three slots `saves/autosave1-3.e2save` („Autosave 1-3“), replacing the oldest. Option „Automatisch speichern“ (Aus, 2, 5, 10, 15, 30 minutes; `[game] autosave_minutes`, default 5); never under `--no-save` without `--save-dir`, in replays, network games, after the game ended or in the replay self-test. `--autosave-seconds=N` for tests;
  - selection and camera: „Alle sichtbaren Einheiten auswählen“ and its air, ground, military and civil variants (the original's `,` `.` `/` `;` `'`: Komma, Punkt, - , Ö, Ä on a German keyboard) [V]. Komma, Punkt and Ö build walls, bridges and terraform here, so F10 (all), F11 (military), F12 (air); ground keeps - and civil Ä. They pick the own units on screen, without buildings and works; Shift adds; not while watching a replay. The follow camera (`translateShortcutFollow`, the original's F [V], tips.htm: pressed again it ends) is on Ende: the camera glides after the selected units' middle until the key is pressed again, the camera is moved by hand (keys, screen edge, dragging), it jumps elsewhere or the units are gone (`RtsCamera.Follow`). „Ausgewählte Einheit zeigen“: Num 0 as in the original (DIK 0x52) [V]. Control group 10 on 0 (Strg+0 stores it), as the original's `SelectGroup10`/`CreateGroup10` (DIK 0x0B) [V];
  - music by situation (`Audio/MusicRules`, `MusicDirector`, `MusicPlayer`): the original's rule (0x4B89C0, every 60 ticks) [V]: a hit on one of the player's units or buildings (0x40D880 → 0x4B89B0) switches to war at the next check, cutting a day or night track short; otherwise the music changes only at the end of a track: war again if the last hit was less than 20 s ago, else day for day phases 64-202 of 256 (06:00 to about 19:00) and night otherwise. Each mood plays a playlist from the rules' `MUSIC_PACK_ED|UCS|LC` in order and starts over (0x4B8A80) [V]: day = day_1, day_2 and three times the ambient track, night = night_1, night_2 and three times ambient, war = war_1-3 (UCS has no ambient track: its slots name the generic theme `Main`). So all 20 situation tracks play now (before: day only). The first check, 60 ticks into a game, picks the first track (the menu's music plays on until then). Screens ask for a mood with `MusicPlayer.RequestMood(MusicMood.Statistics)` (the faction's `*stat` track) and give it back with `MusicPlayer.ReleaseMood()`; the in-game rule leaves a requested mood alone;
  - small options: „Gamma-Korrektur“ (Grafik, 0.5-2, `[graphics] gamma`; a per-channel colour-correction lookup on the game world's picture, so the HUD and menus keep their colours; the original set the hardware gamma ramp), „Wettergeräusche“ (Audio, `[audio] weather_sounds`: rain, wind and thunder), „Untertitel“ (Spiel › Musik & Videos, `[audio] subtitles`);
  - tests: 6 in `tests/Earth2150.Controls.Tests/GameClockTests.cs` (the default keys against the original's table and without clashes, the speed steps and limits, the pause reasons, the autosave rotation, the music rule and pack layout), `TopBarLayoutTests.cs` beside it (the bar's place and form, the line's place, width and parts), 2 in `tests/Earth2150.Simulation.Tests/PauseTests.cs` (orders given during a pause run on resume exactly as without one, recorded at the paused tick; such a recording replays tick for tick); the replay self-test pauses once in its first phase for 30 frames while two orders are given (`--replay-selftest=600` on Summer Bay: recorded at the paused tick 1200, load and replay matched every checkpoint); QA scenarios `clock`, `topbar`, `topbar-campaign` and `topbar-net` (see QA).
- The left side of the HUD (`game/src/UI/HudCornerLayout.cs`, no Godot in it; [#226](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/226)): the message history's button stands in the top left corner with the level's name right of it, the panel tabs stand in the bottom left corner with the selection panel or a list right of them, 16 pixels from the edges (the button's top higher where it would pass the bar's edge).
  - top to bottom: button and name, F1 help, goals, platoon icons (in rows, as many to a row as the column holds, and as many rows as the room above the lists and the hint leaves: the rest is named in a "+N" tile); from the lists upwards: the hint of an order mode, the mission's message lines. The history opens downwards from its button and ends above the lists, so the top bar's buttons stay free (below the replay bar too, while a replay is watched);
  - help, goals, message lines and hint wrap left of the command card at its widest (450 units: combat units with recorded orders in French take 444). `WrappedLabel` gives the height of its text at once, and the HUD has the mission's panel place the goals before it places the icons (`MissionPanel.PlaceGoals`), so what is below them is right in the same frame, also in the frame of F1. The texts, the level's name and the platoon icons are no wider than that column (`HudCornerLayout`): the icons wrap into rows (`IconGrid`, their height known at once), the level's name is cut with "…" (`FitName`); the panel and the lists have a width of their own (`PanelWidth`, below);
  - the platoon icons are no higher than the room from their top to the hint of an order mode or, without one, to the lists, and leave the room of six message lines of one row (`MessageRoom`) above that limit, but are one row at the least (`PlatoonsRoom`; `GameHud.LayoutPlatoons` runs after `LayoutHint`, in the same frame as `MissionPanel.PlaceGoals`). If not all fit, the lowest numbers show and the last place of the grid is a tile "+N", N the platoons left out (`PlatoonMoreTile`: a left click shows the platoons tab and never closes it, the tooltip is that tab's); where not even one row fits, no icon shows. When an order mode begins, its hint takes room and icons that showed may fold into the tile;
  - the message lines take the room between the platoon icons and the lists or the hint; where six do not fit, the oldest are left out (the platoon icons keep their rows above the room of six lines, so more platoons do not take it beyond their first row, with a hint as without). With the F1 help shown that happens at 150 % at 1280 × 720, and at 1440 × 1080 in the longer languages while an order mode shows its hint (of six lines with a list open French shows three, Russian two, German five; with it closed Russian five);
  - the panel and the lists are 640 units wide; where the command card reaches them they end at its left edge (`HudCornerLayout.PanelWidth`), as far as their content still fits (its minimum size, as the engine measures it). Where it does not fit, they keep their width and still cover the card: seen at 1440 × 1080 and 150 % while combat units are selected, with the panel and with the buildings list ([#224](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/224) makes the card smaller);
  - an open window keeps its top when F1 shows or hides the help; the next one opened begins below it;
  - button, goals and message lines are in the mission's own layer before the HUD, so they lie under its windows. That layer stays shown in the home base, so the same button serves both worlds;
  - the selection panel is 184 units high; the tiles of a selection of many types or platoons and the chips of one unit scroll inside it and do not make it higher (the position is kept while the content is rebuilt and no unit joined the selection); the tabs and the lists end at the screen's margin;
  - tests: `HudCornerLayoutTests.cs` in `tests/Earth2150.Controls.Tests`; QA scenarios `corners` and `corners-campaign` (see QA).
- The windows over the field (`game/src/UI/GameHud.Windows.cs`, `HudWindowLayout.cs`; [#205](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/205)): the construction center, the building upgrade window and the research window have one placement rule, and one is open at a time (opening another drops upgrade choices not yet applied, as Esc does):
  - height: between the top bar's line (the research window: the F1 help) and the top of the lists, whether a list is open or not, so a window does not move with the tab or the selection. Where the smallest height does not fit there, the window goes down over the list, which stays open behind it: the construction center at 150 % interface size (not in narrow, tall windows), the research window (360 units) at 1280 × 720 and 150 % but not at 1080 lines, the upgrade window where its contents need more than the room;
  - width: up to the command card where the window's full width fits, else to the minimap, and where even the smallest width does not fit, to the screen's edge. The edge is chosen when the window opens or the HUD is built again, and kept while the card grows with the selection;
  - their contents fit into 938 × 495 units (pixels at 1080p and 100 %): the width left at 1440 × 1080 and 150 %, the height left at 1280 × 720 and 125 %. In a window narrow for its height (1280 × 1440 from 100 % up, where the larger interface sizes then look the same), where 938 units would not fit between the margins across, the HUD takes a smaller scale than chosen (`HudWindowLayout.Scale`); a window of 16:9 or wider keeps the scale it had. The construction center takes 1300 × 660 where there is room; below that its tiles and cards take fewer columns, the preview gets lower and the values scroll. Name, warning and buttons never scroll;
  - order: the windows are above every other part of the HUD (lists, tabs, platoon icons, command card, minimap, compass, globe, the mode hint, the message history's button, the mission's goals, message lines and "end mission" button, the bar between the worlds). The mission's goals, message lines and button lie behind the lists, tabs and selection panel too, and the tray covers the bar between the worlds where they meet. Above the windows are only briefings, the question at the end of a mission, its result, the skirmish's result banner (`GameOver`), the toasts, the network game's texts (layer 3), the replay's bar (layer 6), and the message history and alliance window. The production tray begins below the "end mission" button and ends above the command card: where the room between them is short (1280 × 720 at 150 % with the button showing), its list of tiles gets fewer rows and scrolls, at least one row. Exception: with a factory and combat units selected together at a large interface size (150 %) the card alone takes almost the whole height, and the tray lies over its upper rows until the card is smaller ([#224](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/224));
  - tests: `HudWindowLayoutTests.cs` in `tests/Earth2150.Controls.Tests` (the construction center's place only, with a simplified minimap, at nine window sizes, two of them narrow and tall, and every interface size; the HUD's scale); QA scenarios `windows`, `windows-minimum` and `windows-campaign` (see QA).
- Unit designer, the EFTBP "Konstruktionszentrum" (`game/src/UI/Designer`):
  - opened from a factory's production tray ("Konstruktion" tile) or with G;
  - pick a chassis, then a part for each slot and sub-slot. Each upgrade line offers its newest researched level; locked lines are greyed and name the missing research;
  - a turning 3D preview of the assembled unit, with cost, build time, HP, armour, speed and each weapon's damage, range and air capability;
  - automatic names ("Kaukasus Schw. Lasergeschütz") that can be changed;
  - saved designs show up in the faction's production list at once and can be deleted. They are kept per faction in `user://designs.json` (not written with `--no-save`) and produced like any other blueprint;
  - the slot and part rules are in [PAR.md](../formats/PAR.md#unit-designer-rules-konstruktionszentrum). All 84 objdef loadouts pass them, and the self-test builds 1874 designs; 8 designer tests;
  - debug: `--hud-demo=designer|designer-unit|designer-check`.
- Platoons in the interface (issue #10, 2026-10-24; `game/src/UI/*Platoons*.cs`, `Controls/PlatoonSelection.cs`, `UI/PlatoonInfo.cs`): the original's keys (read from the shortcut table, [ECO.md](../formats/ECO.md#platoons-in-the-engine-h-read-from-earth2150exe-2026-10-24)): **P** forms a platoon from the selected combat units, **K** cycles line / square (the port's use of the key: in the original it is `KeepFormation`, which no shipped script implements, so it does nothing there), **=** and **-** add or remove a unit (a targeting mode with a hint, Shift for several: the add mode keeps to its platoon while the selection grows by the units added, `PlatoonSelection.KeepsAddMode`), **Shift+\\** disbands, **[** and **]** turn the formation by a step (64 of 256), **Alt+1…0** select the platoon with that number (twice: camera there; Shift adds), **Alt+C** the platoons tab. The keys are a "Züge" category of the key bindings page and are rebindable; Alt is strict, so Alt+digit never reaches the control groups (`InputBindings.GroupOf` ignores Alt). Tray tiles 5 and 7 (the build keys P and K of before) are on **Alt+P** and **Alt+K** now; F10 and F11 select the visible units. **Command card**: a 4 × 3 block of tiles when a platoon is selected (form, add, remove, dispose, turn left / right, line, square, normal / defensive, pursue / hold, lights auto / on / off, walls) with the original's lan texts (`translateCommandPlatoon*`, `translateCommandState*`) and German fallbacks. **Platoon icons** (`HudPlatoonStrip`, top left under the F1 help): one small icon per platoon, in rows (a "+N" tile names those that do not fit, see the left side of the HUD), with the platoon's number and the colour of its banner (the member count small in the corner); a left click selects the platoon (a second click, or a right click, looks at it; Shift adds), the tooltip names it and its type, mode and key. The numbers are the HUD's own (`PlatoonNumbers`, `Controls/PlatoonNumbers.cs`; the simulation's banner and number name the platoon, counted per banner, so they would repeat): a platoon gets the lowest number no other platoon of the player has when it is first seen and keeps it; a number that became free goes to the next platoon formed. The icons stay in order of the numbers, lowest first, as platoons are formed, lost or disbanded; the same numbers are the keys Alt+1…0 and the order of the tab. **Panel**: the platoons tab, the fifth tab of the panel (`HudPanel.Platoons`, `HudRoster.Platoons.cs`): one tile per platoon by number (name "Banner Number" from `PLATOON_*` and the platoon number, badge with the member count, type · mode, health bar); a left click selects the platoon, a right click looks at its leader. **Selection**: clicking, box-selecting or Shift-adding any member selects the whole platoon (`PlatoonSelection.Expand`; `Close` re-closes the set when platoons change, with no allocation); the selection panel lists platoons first, then loose units by type; the leader wears a second ring (`SelectionRing` instance uniform). Platoon lights: the platoon's button sets each member's own lights (`UnitBehaviour.Lights`, issue #54; a single vehicle has its own button), so off hides a member's headlights, on keeps them lit by day as well (`PlatoonInfo.LightStrength`, at least 60 %; `UnitLights` draws their flares and beams lit by day as well, the brightness being per instance), automatic follows the darkness. Shift orders to a whole platoon go into its own list (simulation.md); the order count of the stance strip adds them. Voices and HUD lines for the local player's `PlatoonCreated` / `Disbanded` / `Lost` (events carry banner, number and, for a loss, the last unit and place). Firing at the ground is main's `FireAtPointCommand` (Ctrl+click in attack mode); to a whole platoon it is an order to the platoon. What the HUD reads every frame (the numbers and order of the icons, the selection's split into platoons and loose units, the layout the command card highlights, the weakest member's health) allocates nothing: indexed loops over `SimWorld.Platoons`, comparisons kept in fields, the layout compared point by point instead of with LINQ (a test measures it). Tests: 16 in `KeyBindingTests`, `PlatoonSelectionTests` and `PlatoonNumbersTests` (the keys, the selection closure, the add mode while the selection grows, the formation read back from the offsets, the lights, the numbers, no allocation per frame); QA scenario `platoons` (28 checks: P, K, [, Alt+C and the tile, Alt+1, a member's click, = with two Shift+clicks, two Shift+right clicks into the platoon's list, Shift+\\, the icons while platoons come and go, a click on an icon; screenshots `platoons_card`, `platoons_tab`, `platoons_strip`).
- Building commands (issue #182, 2026-12-21; `UI/GameHud.BuildingCommands.cs`, `UI/HudCommandCard.cs`, `Controls/KeyActions.cs`): the original's key table (0x7422A8, 20-byte rows) has rows for commands of buildings the port had no key for [V]; the rows are the evidence for the keys below. Four new actions, rebindable, named from the install's lines: **Shift+B** places the add-on the selected building offers (power plants, missile and plasma control centres; the original's B is the port's build menu; `translateShortcutUpgrade`, row Upgrade 0x742B04); **Strg+X** fires the super weapon of a missile or plasma control centre or of its add-on (command 0xF8 for types 14, 15, 20, 21, 0x42F0C0 [V]; the tile shows where it showed before, `SuperShooters`; `translateShortcutSuperAttack`, row SuperAttack 0x742AF0); **Shift+V** moves the camera to the selected building's destination (`translateShortcutShowAssemblyPoint`, row ShowAssemblyPoint 0x742B40: a factory's, teleporter's or tunnel entrance's point, the supply centre's assembly point; „Kein Zielort festgelegt“ without one; setting it is the row SetAssemblyPoint 0x742B2C, which the port's V does); **Alt+T** presses „Transporter rufen“ on the world switch bar while it is offered (`translateShortcutCallTransporter`, row CallTransporter 0x742B18, global). `UpgradeAllWeapons` takes its name from `translateCommandUpgradeAllWeapons` now: `translateShortcutUpgrade` is the add-on's line. The units' keys reach buildings as in the original, where the same command ids go to buildings (0x424100) [V]: X (row Attack 0x742974) with an armed building selected (a tower: a click on an enemy orders the attack, which ends when the target is destroyed, no longer hostile or takes off where the building cannot hit it [port], and is kept while out of reach, simulation.md; the order goes only against a unit seen now that the simulation takes it against, `SimWorld.TakesAttackOrder` (a hostile one; a building refuses an aircraft it cannot hit [port]): with buildings alone selected the hint names no ground fire or Shift, and the cursor over anything else (ground, ally, neutral, own unit, a remembered view, such an aircraft) is the forbidden one, the click gives no order and no mark); F4 (row SupplyRequest 0x7429C4) asks for ammunition for buildings with ammunition weapons; Alt+L (row SetLights 0x7429EC) switches a finished building's lights (not walls, bridges or sites; the stance strip shows only the lights row for buildings); V sets the destination of factories, teleporters and tunnel entrances (0xFB accepts types 6, 32, 5, 7, 8, 29, 25, 16 [V]), on the layer in view (its third value is the layer, 0x430150 [V]). Command card (fixed slots): attack slot 1 and ammunition slot 2; a teleporter's „Zielort“ slot 1 (ahead of attack; 4 and 5 hold its target), a tunnel entrance's slot 4; „Zielort zeigen“ slot 2 (the supply centre's „Zeigen“ moved there from slot 6, which LC hides, and shows instead only where the selection's first building with a destination is a supply centre); „Credits an Verbündete“ slot 5 on refineries (row GiveMoneyToAlly 0x7423FC). These two names are too long for a tile: it shows „Zeigen“ and „CR senden“, the tooltip the full name [port]. Where another command holds slot 1 or 2 (a factory's, a headquarters', a teleporter's, a control centre's, an add-on, „Zielort zeigen“) attack and ammunition fall back to slot 5, behind its other entries; where that is taken too (a headquarters' mode, the supply centre's „Reaktion“, a connected teleporter's „Ziel zeigen“, a factory with both commands: attack only) there is no tile and only X / F4 works [port]. [port] No default destination: the original sets one when the building is finished (0x41B520 → 0x433AD0: the nearest suitable free cell 4 from a factory's door, 3 from a teleporter's or tunnel entrance's) [V]; the port's units come out as before without one, and „Zielort zeigen“ then shows nothing. Open: firing at the ground for buildings (command 9; [#184](https://github.com/N2Devil/blue-heat-port-earth2150/issues/184)), the transport centre's destination (no reader of it found; [#183](https://github.com/N2Devil/blue-heat-port-earth2150/issues/183)), the order click on an enemy with a tower selected, in both mouse schemes (the original's left click, the modern right click; [#185](https://github.com/N2Devil/blue-heat-port-earth2150/issues/185)). Tests: `KeyBindingTests` (the new keys and lines, no clashes), the simulation's in `TeleportTests`, `UndergroundTests`, `CombatTests`, `NightClockTests`, `SupplyQueueTests` (a tower short of rounds queues at its centre); the card's tiles and the HUD's predicates are not covered by xUnit.
- Edge grid (issue #107, 2026-12-07; `UI/EdgeGridMasks.cs`, `UI/HudEdgeGrid.cs`, `UI/GameHud.EdgeGrid.cs`):
  - the original [V]: `translateShortcutShowEdgeGrid` is command 216 on Alt+G (DIK 0x22, modifier 0x38, flags 0x35). No command handler runs it: the renderer asks every frame whether the key and its modifier are both down (0x483C70), so the grid shows only while both are held. It is also drawn while the setting `Graph.Web` (0xA3088C) is on;
  - its renderers (0x612F30 and 0x615A90 on the surface, from the cell's passability bits 4-7; 0x60D7A0 underground, bits 8-11) draw two quads per cell with `Textures\Arrows.tex` (16 frames of 64×64; the frame is a 4-bit mask). The first holds the steps north (1), west (2), north-west (4) and north-east (8), the texture's top to the north; the second south (1), east (2), south-east (4) and south-west (8), turned by 180°. Texture coordinates run from 1/32 to 31/32 [V];
  - what they draw [V]: every renderer walks the cells of the patch the camera shows, rows [0x751900] to [0x751904] and columns [0x7518F8] to [0x7518FC], a cell being `(row << 8) + col`. 0x60A630 sets these bounds every frame: it clears the 256 × 256 vertex marks at 0xA20474, flood-fills from the vertex the camera looks at (0x9DC854/858) over the vertices that project on screen within the view distance [0x7518BC] (0x609D70), and keeps their bounding box clipped to the map one cell in from each edge. A cell is drawn when one of its corners carries the mark of the layer (bit 4 on the surface, bit 2 underground); a vertex at or under the water level 0x99C8B8 gets no surface mark, so cells whose corners are all under water draw nothing [H]. The bits are read from the live cell array 0x8DC8A0 (one word a cell, no player in it: `test [idx*4+0x8DC8A0], 1 << bit`, the bit `4 + (d & 1) + 2·(d >> 2)`, `8 + …` underground, at 0x614965 and 0x60F187). Its writers are the simulation's: the terrain bake 0x6AEC60, a building's footprint 0x547570, laser fences 0x42CBA0 (the edges between posts), bridges 0x4BE560 and 0x4C0710, so the bits include buildings, walls and fences, not units. None of the three renderers reads the explored mask 0x767F70 or the vision: the arrows take the brightness of the terrain's vertices under them (field +0xC of the vertex records at [0xA2040C]), which 0x60A630 darkens by the 4 × 4-cell blocks around a vertex still unexplored for the local player (0x767F70, cleared by the vision at 0x40EF82). So the original draws arrows on unexplored ground, nearly black, and on explored ground out of sight at full brightness, from the live grid: buildings put up or torn down under the fog show;
  - the port: Alt+G held (rebindable; its name is the install's `translateShortcutShowEdgeGrid`, with the port's own German „Befahrbares Gelände zeigen“ as the fallback), as in the original; the minimap switch „Wege“ at the minimap's bottom left (the top row holds „Tunnel“ and, beside it, the tunnel orders' buttons) keeps it on (port addition; its label follows a change of the UI language). It draws ground units' steps on the whole layer in view, in chunks of 32 × 32 cells (`EdgeGridOverlay.ChunkCells`, the terrain's height blocks), and the renderer leaves out the chunks off screen; the original draws the patch its camera shows. Each arrow is a step the simulation allows (`SimWorld.CanStepTo`: the target passable, the step not closed by the terrain or a bridge, buildings' open corners on diagonals; underground no corner cutting), read from one 16-bit value a cell (`EdgeGridMasks.Seen`: known, open to a ground unit, a bridge deck, closed by terrain alone, the corners a diagonal may pass while the cell is occupied, and the four steps closed; issue [#108](https://github.com/N2Devil/blue-heat-port-earth2150/issues/108)). It reads the world and changes nothing. `Graph.Web` is not ported;
  - fog of war (a port decision; the original reads the live grid, see above): with the fog on (`FogOfWar.Enabled`, the player the fog shows) the grid shows the player's copy of the layer (`EdgeGridMemory`), so it gives away nothing built, torn down or dug under the fog. Every cell the player has in sight takes what it shows now; a cell out of sight keeps what it showed when the player last saw it; a cell never seen is unknown and draws nothing, no step goes into it and no diagonal passes beside it. A step is read again only while every cell it depends on is in sight (both ends, for a diagonal the two cells beside it too), so ground levelled or a bridge laid just out of sight does not show in a cell in sight; a step never seen whole is not drawn. The building previews' copy (`SiteKnowledge`) takes a ground step over once both its ends are in sight (a diagonal does not wait for the two cells beside it; a cell explored for the first time, seen or not, takes all its steps as they are then, one to a neighbour out of sight included) and works out a deck's steps from the decks it remembers. The copy is followed every frame from the HUD (`EdgeGridOverlay.Remember`), whether the grid is shown or not and whether the fog is on or not, for the player the fog shows, on both layers; it reads the cells in sight again when the vision changes (the simulation rebuilds it about five times a second, `SimWorld.VisionInterval`, and at once after some events: reveals, a change of alliances, the night clock), when the layer's grid changes (a building put up in sight shows at once), and, with laser links on the map, when what the screen shows of the units changes (`SimulationView.ShownVersion`: radar detection changes it between two rebuilds of the vision; the layer in view does not). A change out of sight changes nothing in the copy, so nothing on screen tells of it. One exception to what a cell in sight shows: the cells of an active LC laser beam whose tower that draws it (`LaserLink.TowerA`, whose model carries the beams) is not on the player's screen, neither in sight nor remembered (`SimulationView.IsShownOnItsLayer`, given to the overlay as `UnitShown`: `IsShown` without the layer in view, which hides every unit of the other layer, so with the tunnels in view the surface towers still count as shown and a remembered surface beam cell stays closed; a building seen before stays drawn, and its model draws a beam as it is whenever a cell under it is in sight, the only cells the copy reads; the partner the beam is aimed at, `TowerB`, must be shown as well, because the tower's model (`LaserTowerModel`) draws a beam only while the tower's own view is placed at its tower and the partner's is placed and shown to the player watched (in sight or remembered), and aims its beams again at every check (the rest of its rule under fog: "LC laser-fence beams" in [rendering.md](rendering.md)); without it `EdgeGridMasks.MarkHiddenBeams` falls back to `SimWorld.IsVisibleTo` of `TowerA`): the beam is occupied but belongs to neither tower's footprint, so sight of the cell does not show it, and the cell counts as it would without the hidden beams over it: it is open when its terrain is not blocked and its occupancy (`NavGrid.OccupancyCount`) less the number of hidden beams there (`MarkHiddenBeams` counts them per cell, one byte, saturating at 255) is zero, so a building, a wall or a beam in view on the same cell still closes it and a hidden beam alone does not; the open corners marked on an occupied cell are taken as the simulation has them (`NavGrid.OpenCorners`), hidden beams or not: a building that goes away takes its marks with it (issue #115), so a cell only a beam blocks has none. Where every cell of a step is known from the live grid (and without fog) the arrow from a cell a ground unit can stand on is exactly `SimWorld.CanStepTo` (a cell no ground unit can stand on draws nothing). The copy is not saved: after a load it starts from what the player sees then, as the presentation's remembered buildings do (`UnitView.Seen`); it is not followed while the view is held (`SimulationView.Hold`, the load's fast-forward steps the world in slices of however many ticks a frame has time for: `GameHud.UpdateEdgeGrid` drops the copy, `EdgeGridMemory.Forget`, and the first frame after the load starts it from the restored tick), and it starts over for another `SimWorld` too; in the two-world campaign a world's copy is followed only while its HUD runs. With the fog off the grid shows the live grid; with the fog on and no valid player to show it draws nothing;
  - cost: following the copy reads the vision's visible mask of the whole layer (one test a cell) and works out the cells in sight again, at most at every change of its inputs above, without allocating. The masks are worked out again, while the grid is shown, where the copy changed (`EdgeGridMemory.TakeChanged`, a rectangle, one cell more on each side), for the whole layer when the layer or the player changes (a switch of the layer with U or a change of the player builds every chunk of the layer again: tens of milliseconds, once), and, without fog, for the whole layer when its grid changes. A chunk's mesh (one `ArrayMesh` a chunk, made when the chunk first has arrows) is built only when its masks came out different or the ground's heights changed in its block (`TerrainGrid.BlockHeightsRevision`, set by `TerrainGrid.MarkHeightsChanged(x0, y0, x1, y1)` where `TerrainRenderer.SetHeights`, `SetDeck` and the HUD's fallback write heights, one cell more on each side, and for every block by the edge's seam; builders and sites level ground without touching the grid; underground, on the flat tunnel floor, it is not read). On a bridge deck cell (as the grid knows it: the copy's deck with the fog on) all four corners take the height of the cell's centre (the piece's model draws the deck; the terrain's sampler carries its height for the piece's own cell only); on every other cell each corner's height is the sampler's (`TerrainRenderer.SampleHeight` without the fog; with it `SampleGround`, for cells in sight and remembered alike) height just inside the corner, alone: the ground as the terrain draws it, the outskirts' seam at the map's edge included (it lowers dry banks below the level's own vertices, so the level's `TerrainGrid.HeightAt` is not read). It is asked from just inside because at a vertex the sampler takes the deck of the cell to its south-east, which would twist the quads next to a bridge up off the ground. Each quad is split along the diagonal the terrain's mesh splits its cell by, asked of the terrain itself (`TerrainRenderer.SplitsNorthwestSoutheast`, the rule its mesh uses on the same vertex heights: `TerrainGrid.Diagonals` where the level stores them, else the flatter diagonal, so a tie between the two cannot tip the other way for the arrows; without a terrain renderer the stored diagonal or the flatter one by the quad's corner heights; a flat deck or tunnel floor either way), so the arrows' centre does not sink under the ground on a cell split the other way. With the fog on the ground's heights are not part of the player's copy: the arrows lie on the terrain as drawn, whose mesh follows the live heights everywhere (`HudWorks.RedrawGround` hands every ground change to `TerrainRenderer.SetHeights` whatever the fog), so a change of the ground shows nothing the terrain does not show already; a remembered cell takes its corners from `TerrainRenderer.SampleGround` (the sampler without decks). A bridge deck is the exception, because the presentation lays it for every finished piece whatever the fog (`TerrainRenderer.SetDeck`, `BridgePieceModel`), so the copy keeps each deck cell's height as the player last saw it (`EdgeGridMemory.DeckHeights`, read with `TerrainRenderer.DeckAt` for the cells in sight, again when `TerrainGrid.HeightsRevision` changes: a deck is laid a frame after the grid marks the cell) and a remembered deck cell is drawn flat at the higher of that height and the live ground at its centre; a deck built, lowered or pulled down out of sight moves no arrow (the overlay keeps the deck each cell was drawn with, so a chunk is built again when only the deck changed);
  - known limits of the copy: a laser-fence beam is drawn whole, so one switched on or off while only a part of it (a post or a cell) is in sight changes on screen over its whole length, while its cells out of sight keep in the copy what the player last saw; between posts and cells all out of sight the beam stays as last seen, like the copy (#120). In the replay's "view as player", each player remembers the towers they saw (`UnitView.SeenBy`, see the fog of war in [rendering.md](rendering.md)), but a tower's model keeps one set of beams for all of them, so after switching the watched player the beams between towers that player remembers stay as last shown to the previous one until the new one sees them. A cell in sight under a beam between posts never seen, read while the fog is switched off, keeps the beam in the copy until it is in sight again. The other way round, the ghost of a destroyed post keeps its beam when a cell under it was in sight only while that ghost was not shown (no fog, another player watched), though the copy has the cell open;
  - not confirmed [H]: which chassis the original's bits stand for (the port shows ground units); the original's underground shading of the arrows was not read;
  - the look (a port decision, 2026-12-10): the same lines at the same places as the original's, but drawn by the port's own shader (`game/shaders/edge_grid.gdshader`) instead of `Arrows.tex`. The original's lines are two texels of 64 wide, grass green and about a quarter opaque (mean alpha 61 of 255 [measured]): on green ground they hardly show, and from far above the mipmaps lose them, leaving only the dots at the cells' centres. The port's lines are cyan with a dark rim, never thinner on screen than about 1.2 pixels (the rim not counted; scaled with the resolution and the interface, `UnitOverlayScale`) at any distance and slant; where a cell is less than 20 pixels wide they grow fainter, and at the farthest zoom, where they run together, they leave an even, light tint on the passable ground. Checked on grass, ice, volcanic ground, desert and in the tunnels, from near to the farthest zoom. Which blending the original draws the texture with was not read [H]. Each mask has one material (`EdgeGridOverlay.FrameMaterial`); the shader reads no texture, so a texture switch does not concern the grid;
  - the arrays handed to Godot come from a pool of one array of each size, in steps of 64 quads, shared by all chunks (Godot copies them into the surface), their unused tail padded with degenerate triangles, so a build allocates no managed array once each size has been made; Godot still clears a chunk's surfaces and copies the arrays into new ones whenever that chunk is built;
  - tests: 23 in `tests/Earth2150.Controls.Tests/EdgeGridTests.cs` (the key against Designer and Escort, the held key's modifier rule (`KeyBindingMap.ModsMatch`, shared with `Matches`, with another action on Alt+Shift+G), the masks on open ground, at a closed cell and at a building's open corner; the player's copy: an arrow only where the start, the target and, for a diagonal, both side cells are known, nothing from or into a cell never seen, everything known equal to the live grid; a remembered cell showing what it showed when seen, not what it is now (a building put up or torn down since); a diagonal between buildings with and without their open corners, or with a side never seen; every arrow equal to `SimWorld.CanStepTo` on a random grid with open corners, from the live grid and from a full copy; a bridge deck cell seen (open, marked as a deck) and never seen (none, none into it); a beam cell seen with its beam hidden, a building with open corners under a hidden beam (the diagonal past its corner, and none once the building is gone), a hidden beam's own share taken off a cell's occupancy (alone: open; over a wall, building or another beam in view: closed; two hidden beams: open), a real fence's hidden beams; `EdgeGridMemory` on a real world: the cells in sight copied, a building put up out of sight changing nothing, one put up in sight taken at once with only its cell reported changed, cells that left sight kept as last seen, another player starting over; a deck in sight copied with its height (also when the grid marks it a frame before the deck is laid), a deck lowered, built or pulled down out of sight changing nothing in the copy, and the copy starting over for another world or when forgotten; the beams read again when what the screen shows changes, not before; and `EdgeGridMasks.MarkHiddenBeams` on real fences: a fence's beam cells marked for a player who sees none of its posts, none for the owner or an ally or on the other layer, and only the links whose TowerA is out of sight when a watcher sees some posts; with the presentation's answer given, a tower out of sight but remembered on screen hides no beam and a tower not on screen hides its beams whatever sight says, and a link whose TowerA is shown but whose TowerB is not is hidden too); QA `--qa=edgegrid` (held and released keys, G alone, the switch; the world is paused and the HUD's own per-frame path left to bring the grid up to date, with the player's copy asserted on the vision's current version; with the fog on, the copy equal to what every cell in sight shows now and nothing known on unexplored ground; the quads over the whole layer against `EdgeGridMasks` from the copy (the live grid without fog) and, wherever all cells of a step are in sight and none lies under a beam the player does not see, against the simulation's steps: on the surface with the fog as launched, after a unit of the player walked 24 cells away and back (the masks of the cells in sight at the far end are recorded there; those that left sight with their neighbours must be unchanged, and some must have), underground with the fog on and then lifted (a tunnel cell must exist and quads must be drawn then), where the player's surface structures must still be shown on their layer (`IsShownOnItsLayer`) while not on screen (`IsShown`); a precondition not met is printed as `QA NOTE edgegrid:`, not counted as a pass; every chunk mesh read back (`ArrayMesh.SurfaceGetArrays`): every quad that is not padding on a cell of its chunk, in the surface of its mask's frame, with a north quad's or a turned quad's corners and texture coordinates, its four heights compared with the vertices of the terrain's own chunk mesh as drawn (`TerrainRenderer.ChunkMeshOf`, the `Chunk_x_y` surface read back, within 0.01 plus the lift; a deck cell's flat height, the tunnel floor), its triangles split as that chunk's index order splits the cell (the check fails when no `TerrainRenderer` is found), and as many quads of each frame as the masks ask for; no state change, no allocation while unchanged (following the copy included), no mesh and no change of the copy's byte for a real change of the grid out of sight (after the walk: an open cell the copy knows, out of sight, occupied and freed again; a `QA NOTE` without the fog, a failure without such a cell); screenshots `edgegrid_surface`, `edgegrid_remembered`, `edgegrid_underground`).

## End-of-game statistics

What the original showed, read from Earth2150.exe (`dumpbin /disasm`; addresses below) and `language.lan`; tags as in
[Two-world campaign](campaign.md#two-world-campaign): **[V]** read from the code, **[H]** consistent evidence, **[M]** inferred,
**[port]** the port's own decision.

- **When [V].** When a game ends, the game copies every player's statistics record into a list (0x46A1C0, called at the
  end of a network game 0x571544 and of a game 0x655D17) and shows the statistics window (built by 0x51B3C0, five pages
  0x51A6F6-0x51A80E). A player is listed only while its statistics flag is set (player+0x130, the script's
  `EnableStatistics`; set by default; 113 calls in the campaign scripts turn it off for neutral, allied and helper
  players). Every faction has a statistics track, `*stat.mp2` [H: file names].
- **Layout [V].** Five tabs (the switch at 0x51B457; labels `translateStatisticsTab*`): Zusammenfassung, Credits,
  Einheiten, Einheiten zerstört, Gebäude zerstört. The rows are the statistics, the columns the listed players (the
  value reader 0x51F140 takes a player and a value id); per row the window sums the players and finds the maximum
  (0x51E5EC), the maximum sizing the column widths. Tables only: the `Graph.*` strings are render console variables.
  With at most four players the rows get two more style flags (0x51B687; what they look like was not read). The rows by
  tab, with the record field each reads:
  - Zusammenfassung: Rohstoffe (value 0: +0x04 plus +0x38), Gebäude (+0x3C), Einheiten (+0x54), Forschungen (+0x50),
    Punkte gesamt (+0x110).
  - Credits: Credits ausgegeben (+0x10), and indented under it Gebäudekosten (+0x14, +0x1C, +0x24, +0x28), Kosten für
    Einheiten (+0x18, +0x2C), Forschungskosten (+0x20), Kosten für Munition (+0x30), Credits gesendet (+0x34) and Credits
    zur Basis (+0x38). `translateStatisticsMoneyTotal` (+0x00, all income) is looked up but never shown.
  - Einheiten: Gebaute Einheiten (+0x54), Zerstörte Einheiten (+0x118), Verlorene Einheiten (+0x60), then the heading
    Erfahrungsstufe with one row per level "0" to "8" (+0xEC, nine counters: every unit lost at its level, 0x4CB988, and
    at the end every unit still alive, 0x4C93C4).
  - Einheiten zerstört and Gebäude zerstört: one row per listed player (its name), each cell how many of that player's
    units (+0xAC, one counter per slot) or buildings (+0x6C) the column's player destroyed, own ones included, then
    Insgesamt zerstört (+0x118 / +0x114).
- **The counters [V].** A record of 83 dwords at player+0x134 (copied by 0x46B270, completed at the end by 0x4C93A0:
  the destroyed totals, the experience levels, the score, name, colour and money). Credits: `AddMoney(amount, category)`
  0x4C9090 adds to the money, the category and +0x00; `SpendMoney` 0x4C9110 takes the money and adds to the category and
  to +0x10; the refund 0x4C90D0 books both back (cancelled production, research, a payment queue 0x4727xx).
  Categories met: 1 refined, 6 and 11 units (factories), 5, 7, 9, 10 buildings, 8 research, 12 ammunition (supply), 13
  given, 14 sent to base (the space port's "5000 ein/aus", in steps of 5000, 0x424603; the transport base's resource
  transporter takes a load, 0x423BC0). Objects: 0x4CB670 (an object added: built
  +0x54; received through ChangePlayer +0x58 or +0x5C), 0x4CB810 (removed: lost +0x60 and its experience level; given
  away +0x64 or +0x68), research done +0x50 (0x4CDA4D), buildings +0x3C (0x419DB8; four building classes count in
  +0x44 instead, 0x419D99).
- **Score [V]** (0x4C9540): 2 per unit built, 4 per building, 10 per research topic, 2 per unit and 5 per building of
  another player destroyed, 1 per unit received (+0x58), minus 3 per own unit or building the player destroyed itself;
  and when the player destroyed more units and buildings of others than it built, 4 more for every one beyond that.
  "Another player" is any other slot, allies included. In short:
  `2·Ub + 4·Bb + 10·R + 2·Ue + 5·Be + Rx − 3·(Uo + Bo) + 4·max(0, Ue + Be − Ub − Bb)`.
- **In the port** (`src/Earth2150.Simulation/Economy/PlayerStatistics.cs`, `SimWorld.Statistics.cs`): the simulation
  counts per player, once per step just before destroyed entities are removed, from the step's events: units from
  factories (`UnitProduced`), finished buildings (`ConstructionCompleted`; walls, bridge pieces and fence posts are left
  out [M]: the original counts four building classes apart), sites paid when placed (`ConstructionStarted`: buildings and
  every piece of a wall, bridge or fence), research done, refined credits (`CreditsEarned`), credits shipped to the base
  (`ResourcesShipped`), ammunition bought (`UnitResupplied`) and selling (a refund of building costs [port]). Factory and
  research payments and their refunds are booked where they happen (`CountSpending`, as the original's categories; the
  economy's self-destruct refund too). Losses go to the owner and kills, by the victim's owner, to the player whose shot
  hit last; a shooter already removed is remembered (the owners of the last 512 removed entities), so a shot in flight
  still counts. Units handed over by a script (`ScriptTransferUnit`, the original's ChangePlayer) count as received [M].
  Experience: every unit lost counts at its level, every unit still standing when the statistics window opens
  (`SimWorld.CountSurvivorExperience`, once per world). Credits given to an ally count as in the original (2026-10-22, [Diplomacy](diplomacy.md#diplomacy)):
  „Credits gesendet“ (+0x34) and spent (+0x10) for the giver, income category 2 (+0x08, `MoneyReceived`, not shown) for
  the receiver; a vehicle given counts as given away (+0x68) and received as a gift (+0x5C), not as the score's
  „received“ (+0x58) [V: 0x4A7E20 with the gift flag]. The counters are carried in world snapshots
  (`WorldSnapshot.Statistics`, `RemovedOwners`) and stay out of the state hash (nothing in the game reads them); save
  games replay their inputs and count again. `MissionStatistics` (the debriefing, the campaign's history) reads them
  from the mission's start.
- **The window** (`game/src/UI/StatisticsScreen.cs`): 2.5 s after the victory or defeat banner of a skirmish or network
  game (`GameOverOverlay`) and from the campaign debriefing („Statistik …“, which also shows the mission's score). The
  original's tabs and rows with its labels (`MenuText.T`; the narrow columns' „Gebäude- kosten“ is joined again), one
  column per listed player with its colour and name (script name, network name, skirmish setup), the local player's
  column tinted and the highest value of a row highlighted [port], the game time, the score formula as the score row's
  tooltip. Tab and Shift+Tab switch tabs, Esc closes. It pauses a single-player game (not a network game), plays the
  statistics music (`MusicPlayer.RequestMood(MusicMood.Statistics)`, released with `ReleaseMood` when it closes) and offers
  „Hauptmenü“, „Weiterspielen“ (the game goes on, the banner gone) and „Neustart“; over the debriefing only „Zurück“.
- **Tests:** 10 in `StatisticsTests` (the score formula, factory units and their refund, research, sites, buildings and
  selling, kills and losses by owner, a shot landing after its shooter is gone, refined credits, the players listed and
  `EnableStatistics(0)`, snapshots through JSON with the state hash unchanged by the counters, the same game twice) and
  `MissionStatisticsTests` (counting from the mission's start); QA `victory`, `defeat`, `statistics` and `debrief-stats`.
  Results on 2026-10-22: QA `victory` and `defeat` 10 of 10 each, `statistics` 10 of 10 (Summer Bay, four computer
  players for 9 game minutes: 31-37 units, 6-13 buildings and 32 000-45 000 credits spent each, scores 124-342),
  `debrief-stats` 10 of 10 on `!111` and on `!211` (there only the player is listed: the script turns the enemy's
  statistics on once its base is found, as in the original); smoke 109 of 109; `--replay-selftest=600` passes (63
  checkpoints, replay watched to the end); two separate PerfBench processes (Summer Bay, four computer players,
  12 minutes) printed the same 13 state hashes.

## Research window and interface tabs

The research window with the whole tree, research from anywhere, and the panel tabs of the original's interface
(2026-10-22; read from Earth2150.exe 2.9 as reference only; V = seen in the code, H = from the ReadMe and the editor
manual's tips).

**The original:**

- **The research queue [V].** One queue per player of 44-byte entries (topic, state, what it paid in each world, time
  left, its number), the topic researched and the research centres per world in the player object:
  - queueing a topic (0x46E880) first queues every prerequisite neither researched nor queued, depth first in the order
    of its prerequisite list, then the topic: one click queues the whole chain;
  - the topic researched is the first entry that is neither paused nor waiting for a prerequisite (the search in
    0x46F0F0's callers), so a waiting topic never blocks an independent one behind it;
  - cancelling (0x46EA90) gives back what the entry paid in each world and cancels every queued topic that lists it as a
    prerequisite, all the way down (0x46EE30);
  - pausing (0x46EC50): waiting → paused, researching → paused (the next one starts), paused → waiting (first again if it
    is queued first); the entry keeps its time left and what it paid, and the topic researched next starts its payment
    over (the first part at once). The numbers shown (`interface.ShowResearchNumbers`)
    count the entries not paused;
  - research centres (0x46EF20 with the table at 0x7455A4: 1.0, 1.0, 0.85, 0.7): a topic takes its full time with one
    centre, 85 % with two and 70 % with three or more. Queueing a topic sets its time and its time left in ticks at the
    centres' speed (0x46E880, 0x46F0D0); when a centre comes or goes, every queued topic's times are multiplied by the
    new factor over the old in floats and truncated, so what is done stays done but a little is lost each time. A
    topic is done when its time left goes below zero, a tick after it reaches zero. The tips: "Bis zu drei Zentren
    beschleunigen die Forschung" [H]. A centre counts from when it is connected to a power network (0x41FBB0 through
    0x41D6A0 and 0x46E2F0) until it is cut off (0x41D460, 0x46E680);
  - the price is paid in parts (0x46F0F0, 0x46F200, 0x46F5C0): when a topic starts, the first part is due at once and
    the part is set: the rest of the price at most 20 ticks before the end, otherwise the rest over the time left in
    20-tick steps, which the original rounds oddly (a part that is not a multiple of the centres becomes the part over
    the centres plus the centres). After that a part is due every 21st tick (a countdown from 20), and a change in the
    centres makes one due at once, with a part of the rest over the 20-tick steps plus one. When less than 19 ticks are
    left after a part, the whole rest is paid with it. Each world with centres pays its share, what is due × its
    centres / all centres, at least 1 credit ("werden die benötigten Credits von Hauptbasis und Einsatzgebiet geteilt",
    tips [H]); a world short of credits pays what it has, and what is still due is shared again, up to ten rounds while
    any world paid its whole share; the order of the worlds flips with every payment. A payment that falls short keeps
    what it got and holds the research until the next one; a topic whose time is up but not its price waits for it.
- **The windows [V names, H use].** F2 (`translateShortcutResearch` "Forschungsfenster öffnen", DIK 0x3C in row
  0x7423C0 of the key table at 0x7422A8) opens the research screen
  (`translateResearchesDialogTitle` "Forschungszentrum", tabs Chassis,
  Waffen, Munition, Spezialausrüstung) from anywhere; its button top right, or F2 again, shows the tree
  (`translateResearchTreeDialogTitle`, "ResearchTree" even in the German install) with "Gesamtkosten: %d" and
  "Gesamtzeit: %dmin %02d" ("%dmin", "%ds"). The ReadMe: left click queues technologies, right click cancels one. The
  topic tips: "Linksklick: FORSCHEN", "Linksklick: PAUSE / Rechtsklick: ABBRUCH", "Linksklick: FORTFAHREN / Rechtsklick:
  ABBRUCH"; the statuses "Status: warte", "Status: Pause", "Status: Forschung". Settings (registered at 0x4D3000, defaults
  read from the data): `interface.ShowResearchTreeDialogFirst` 0, `OldResearchNextDialogButton` 0,
  `ShowResearchTreeToolTips` 1, `ShowResearchNumbers` 1, `ShowResearchToolTips` 1.
- **The interface tabs [V keys and names, H the buildings list].** Five tabs: "Selektiert" (`translateTabUnits*`),
  "Bauen" (`translateTabBuild*`: the build and production menus with their groups), "Gebäude" (`translateTabBuildings*`),
  "Platoons" and "Einheiten" (`translateTabSelection*`), on Alt+Z, Alt+B, Alt+X, Alt+C, Alt+V, and Num 7 for the next tab
  (the key table: DIK 0x2C, 0x30, 0x2D, 0x2E, 0x2F with Alt, 0x47). The unit list's categories are
  `translateSelectionListItem*` (Baufahrzeuge, Erntefahrzeuge, Transportfahrzeuge, Reparatureinheiten,
  Versorgungstransporter, Minenleger, Radarsysteme, Screamer, Shadower, Schild- and HP-Generatoren, Raketenwerfer). The
  tips on the "Gebäude-Register": a left click on a factory lets it produce while the camera stays over a battle, a
  right click jumps to the building. Settings: `interface.SwitchToSelectionTabOnDblClick` 1 (0x47B440),
  `UseRightListClickToSwitchNextTab` 1.

**In the port:**

- **Simulation** (`src/Earth2150.Simulation/SimWorld.Research.cs`, `Economy/Research.cs`): the queue rules above, through
  commands as always: `ResearchCommand(Player, Id, Chain)` (with `Chain` the missing prerequisites first; refused as a
  whole when a gated, forbidden or unknown topic is in the chain), `CancelResearchCommand(Player, Id)` (the topic and its
  dependants, refunded), `PauseResearchCommand(Player, Id, Paused)`. Logs from before replay as before (no chain, the
  last topic). `ResearchState.Current` is the topic researched; every queued topic keeps its progress. Helpers for the
  HUD: `ResearchChain`, `ResearchChainTotals` (prices with the price divider; times with the time divider and the
  centres' share), `ResearchDependants`, `ResearchCentres`, `ResearchCentresEverywhere`, `ResearchTimePercent` and
  `PreviewResearch` (the research as commands still waiting for the next tick will leave it). The queue holds up to 100
  topics (the original has no limit; the port had 10).
- **Payment in parts** (issue #12, `SimWorld.ResearchPayment.cs`, `SharedResearch.cs`): the rules above, with the
  original's integer arithmetic. Every queued topic has its entry (`ResearchEntry`: price, time left, whole time, what
  each of the four world slots paid); the player's state holds the payment (countdown, part, held for credits, the
  worlds' order, the centres per world). The rescaling reproduces the original's float rounding with integers, as the
  FPU computes it in the single precision Direct3D sets [port: under the Glide renderer, which keeps double precision,
  the original differs by a tick in rare cases, e.g. 100 ticks at three centres are 70 here and 69 there]; a test checks
  it against floats for every time up to 200,000 ticks. Cancelling gives each world back what it paid (a world that is
  gone gets nothing). A centre counts while it is finished, alive and powered [port: the original counts it while it is
  connected to a power network, whether or not the network has enough power]. [port] The centres are compared once per
  research tick, so a centre lost and another gained within the same tick (in either world) count only as the net
  change; the original rescales and makes a payment due at each registration and removal. [port] A world in debt (a
  script can set negative credits) pays nothing; the original would book the debt as a payment. [port] A world pays no
  more than is still due (with three or more paying worlds the shares rounded up to a credit could add up to more than
  the payment; a campaign has two, where they never do). [port] A queued topic a
  script grants (or the other world completed) leaves the queue at the next research tick and its payments go back, as
  with a cancel; the search for the topic researched skips topics already researched. Single worlds (skirmish, network games)
  pay from their own world; a campaign's worlds share one research (see [the shared
  player](campaign.md)). Computer players keep back the next payment of the topic they research (never more than they
  have). [port] The centres are counted on each world's first tick, after the commands of that tick: a topic queued on
  the very first tick of a level is timed at no centres and rescaled from there (the original registers them when the
  level loads), e.g. 69 instead of 70 ticks at three centres for a 100-tick topic. The research window, tray
  and panel show the progress as time done over the whole time and "Warte auf Credits" with what is still owed while a
  payment falls short. Snapshots (`WorldSnapshot` version 6) carry every entry and the payment; an older snapshot's
  topic begun is taken as paid in full by the world captured. [port] The original's message when a world cannot pay its
  share (0x4CB420, codes 4 and 5) is not given yet.
- **The research window** (`game/src/UI/ResearchTreeDialog.cs`, `ResearchTreeLayout.cs`, `GameHud.Panels.cs`): the
  faction's topics (with the shared ammunition topics) on the original's four tabs, each tab a left-to-right tree: a
  topic sits right of its first prerequisite in the tab, a line of upgrades along one row, branches below; a dashed stub
  marks a prerequisite on another tab. Every topic shows its portrait, name, price and time (with the centres there are),
  its state in colour (researched, researching with its progress, queued with its number, paused ‖, available, with
  prerequisites "+n", locked), the legend under the tree. The panel beside shows the topic under the mouse (or clicked):
  the original's "Kosten"/"Zeit" and status texts, its prerequisites, and, when it lacks some, the chain a click queues
  with the original's "Gesamtkosten" and "Gesamtzeit"; under it the queue (a click shows the topic, ✕ or a right click
  cancels). Details too long for a low window scroll, and stay while the pointer is on them. The chain under the mouse
  lights up in the tree. Clicks as in the original: left on a topic queues it with
  its chain, on a queued one pauses it, on a paused one resumes it; right cancels it with what builds on it. The window
  opens with Strg+F2 from anywhere (the original's F2 repairs here, as its F5/F6 save and reload; F2 itself stays with
  repair) and with the "Forschungsbaum" tile first in a research centre's tray; the key, ✕ or Esc close it. The
  research tray, the selection panel's queue and its status follow the same rules (chain on a click, pause, a right
  click cancels that topic; the queue's first tile is the topic researched; the time left with the centres' share).
  "Pause im Forschungsfenster" also holds the game while the window is open; clicks then show at once (the preview)
  and run when the game goes on. Not taken over: the original's two windows (the tray is the research screen, the
  window the tree) and its five research settings (tooltips and numbers are always on).
- **The interface tabs** (`game/src/UI/HudRoster.cs`): a strip of glyph tabs in the bottom left corner ([#226](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/226)),
  left of the selection panel (Selektiert, Bauen, Gebäude, Einheiten, Züge; the names and keys in their tooltips) and their lists in the selection panel's
  place, a little taller. "Gebäude": every own building (no walls, bridges or add-ons) on the build menu's groups
  (Produktion, Wirtschaft, Verteidigung, Andere, with counts), with health, construction, production and research
  progress; a left click selects it without moving the camera, so a factory produces from the list through the tray (its
  keys work), a right click takes the camera there. "Einheiten": combat units by type, then the original's civil
  categories (builders, harvesters, container transporters, repair units, supply transporters, minelayers, radars,
  screamers, shadowers; the regenerators and "Raketenwerfer" stay with their types); a click selects the whole group, a
  right click goes to its next unit, round and round. "Bauen": the builders and the sites under
  construction; a click selects a builder and opens its build menu. Shift+click adds or takes away, a double click
  switches to "Selektiert" (the original's default), and a selection made in the world (a click, a box, a group key)
  shows "Selektiert" again. The fifth tab, "Züge" (`translateTabPlatoons*`, Alt+C), lists the platoons (see "Platoons in the interface" above).
- **Keys** (rebindable, Optionen › Bedienung › Tastenbelegung): research window Strg+F2 (Bauen); Alt+Z, Alt+B, Alt+X, Alt+V and
  Num 7 (Ansicht), the original's own keys.
- **Tests:** `ResearchTests` (14 tests, 17 cases: chain resolution, the chain command, totals with dividers and centres,
  cancel with dependants and refunds, pause keeping progress, the centres' 100/85/70 % and the rescaling, the preview,
  snapshot and codec round trips), `ResearchPanelTests` in the controls tests (3: the keys against the original's table
  without clashes, the tree layout, loops). The replay self-test's scripted player now queues chains, pauses, resumes
  and cancels research. Debug: `--hud-demo=research-tree` and `--hud-demo=panels-buildings|panels-units|panels-build`.
  Payment in parts (issue #12): `ResearchPaymentTests` (the rescaling against single-precision floats for every
  change of centres and every time up to 200,000 ticks, and one centre at a time; the parts every 21 ticks; the
  original's rounding of the part and the rest paid before the end; waiting for credits, debts, the ten rounds; centres
  lost and back; cancels, also re-queued and after the mission ended; a campaign's two worlds paying by their centres,
  a world short of credits or without centres, shared permissions; two worlds deterministic, also from a restored
  base; version 5 and 6 snapshots, also one whose current topic a script had granted; three worlds' shares; a
  mission that runs its own research again when its base could not be started; the state hash) and three `CampaignWorldTests` (a continued base keeps the research
  permissions an earlier mission gave, also from an older snapshot; permissions set by either world's script, on the
  mission script's first tick and later, are seen in both).
- **Checks (2026-11-12, issue #12):** smoke 109 of 109; `--replay-selftest=600` on Summer Bay passes, and in the LC
  campaign (`!311` beside the base, 61 of 142 inputs in the base) the save loads with all 59 checkpoints matched (the
  mission is lost at tick 10,600, and the self-test's replay then stops at the debriefing); QA `panels` 32 of 32 as
  player 0 (as player 1 the UCS research centre stays outside every power network, so its research never starts and
  the check that the first topic is researched fails; research counted only powered centres before too); QA
  `campaign` as LC: the base's topic goes on next to the mission and back in the base. The computer players' 72 games
  (`tools/balance`, 25 min) against main: hard–normal 12–0 / 7–5 (main 12–0 / 6–6), normal–easy 12–0 / 12–0 (the
  same), expert–hard 12–0 / 9–3 (main 12–0 / 10–2) on Summer Bay / `_Skirmish14` (with the computer players keeping
  back the next payment as they do now).
- **Checks (2026-10-22):** QA `panels` (see QA) 32 of 32 on Summer Bay as player 1 (UCS) and as player 0; smoke 109 of
  109; `--replay-selftest=600` with Hard computer players passes (14 chains, 11 pauses or resumes and 2 cancels among
  its 174 inputs; load 60 of 60 checkpoints, replay 63). Screenshots of the window for ED, UCS and LC at 1080p, ED at
  720p and LC at 1440p, and of the three lists, looked at for overlaps and legibility.

## Building placement

What the player sees while placing a building in the original, and how the port shows it
([#44](https://github.com/N2Devil/blue-heat-port-earth2150/issues/44); see "In the port" at the end).

- **The plan on the ground.** The plan follows the cursor cell by cell and turns with the building. It is drawn as
  square symbols lying flat on the terrain, one per cell, following the slopes and lit like the ground. There are three
  kinds: the building's own cells, the cells where units leave, land or load, and an arrow for the way the building
  faces.
- **The building's cells.** Every cell of the footprint shows the same symbol, the verdict for the whole site; a single
  blocked cell is not singled out:
  - a red factory symbol on a red grid: the building cannot stand here;
  - a green factory symbol on a green grid: it can;
  - a yellow lightning bolt in a red frame: it can stand here, but no power network of the player is in reach;
  - a yellow battery: it can stand here and a network is in reach, but none of them has the power to spare.

  Add-ons and buildings that need no power show green wherever they can stand. A power plant shows the lightning bolt
  when the player already has a network and the plant reaches none of them; as the player's first plant it is green.
  Plants and transmitters reach a network by the connection range, the other buildings by the power range. A battery
  only needs a network in reach and never shows the battery; a transmitter that needs power, like any other building,
  needs a network with room for it, and a tunnel entrance with room for twice its need, as it stands on both levels.
- **Exit, landing and loading cells.** A green round pad marks them, whatever the verdict. They are:
  - the exit, the cell in front of the door where new or arriving units come out: bases, factories, shipyards, the
    teleport, tunnel entrances and the LC base;
  - the landing pad of a landing zone;
  - the loading points of the buildings that take or hand over ore containers: two on the ED mine, refinery and
    transport base, one on the UCS refinery and transport base. The LC resource buildings (LCBMR, LCBSR) have none, as
    no vehicle loads there.

  Other buildings get no pad. Not marked yet: the supply centres' LN pad (slot 48 on `EDBAB`, `UCSBAB`, `LCBAB`),
  where the original's supply transporters load and aircraft reload (issue #6). A tunnel entrance's plan is shown underground as well.
- **The facing arrow.** Every building gets a green triangle pointing north, east, south or west, the way it faces. It
  lies one cell in front of the footprint's front row, the cells furthest in the facing direction: in front of the left
  cell (as seen from the building) when that row has one or two cells, in front of the second cell from the left when
  it has three or four. When that cell carries a pad (an exit, a landing pad or a loading point), the arrow moves one
  cell further out.
- **Where the cells are.** For the native heading east, with x to the east, y to the south and (0, 0) the building's
  own cell (shapes and turning as in [MSH.md](../formats/MSH.md#shapes)):

  | Buildings | Shape | Exit, landing or loading | Arrow |
  | --- | --- | --- | --- |
  | ED base and factory (EDBBA, EDBFA) | `##` / `##` | exit (2, 1) | (2, 0) |
  | UCS factory (UCSBFA) | `##.` / `###` | exit (2, 0), in the notch | (3, 1) |
  | UCS base and teleport (UCSBBA, UCSBTE) | `##` / `##` / `##` | exit (2, 1) | (3, 1), moved out by the exit |
  | LC base (LCBBF) | 3×3 | exit (3, 1) | (4, 1), moved out |
  | shipyards (EDBWB, UCSBWB) | `##.` / `###` | exit (3, 1), on the water | (4, 1), moved out |
  | tunnel entrances (EDBEN1, UCSBEN1) | `#` / `#`, `#` | exit (1, 0) | (2, 0), moved out |
  | landing zones (`*LZ`) | `#` | landing (1, 0) | (2, 0), moved out |
  | ED mine, refinery and transport base (EDBMI, EDBRE, EDBTC) | `###` / `##.` | loading (2, 1) in the notch and (2, −1) on the north side | (3, 0) |
  | UCS refinery and transport base (UCSBRF, UCSBTB) | `##` / `##` | loading (2, 1) | (2, 0) |

- **These cells must be free.** The exit of a base, factory, teleport, tunnel entrance or LC base, the landing pad and
  the loading points must lie on ground that vehicles can drive on, with no building on it; otherwise the whole plan
  turns red. A unit standing there does not count. The shipyard's exit lies on the water: there only a building
  refuses the site. A tunnel entrance's exit is checked underground as well: with a tunnel below it, no building may
  stand there underground; without one, it may not lie over hard rock. These cells stay free afterwards too: no other
  building may be placed on the exit, landing pad or loading point of a building that stands or is being built there
  (on the surface, and below for a tunnel entrance).
- **A tunnel entrance's own cells.** Its lift goes down through every cell of its footprint, so each of them is checked
  underground as well: none may lie over hard rock without a tunnel, have a unit or a building below, or be the exit of
  a building below.
- **Shipyards.** While a shipyard is being placed, every cell on the screen where one would fit at the current heading
  is marked as well, with the placeable symbols (green, lightning or battery): the player sees the stretches of coast
  where it can stand. An interface setting turns this off; it is on by default.
- **Planned buildings.** A building in a unit's order list that is not started yet shows the same
  plan on the ground: the verdict on its cells, its pads and its arrow. Earth2150.exe gathers the orders of units into
  a list of 48-byte entries (0x53EA40; a unit's orders are read into 108-byte items at 0x540AC0) and paints an item of
  kind 0, a building, with the placement's own painter (0x5432C0 → 0x53CA20, which 0x53B390 also calls for the
  building under the cursor) [V]. That list is filled while the interface's order display is on: the shortcut
  `translateShortcutCommandSelection` (F10, command 0x93, handler case 147 → 0x53E6F0) switches it, adding the orders of
  the units selected, and `translateShortcutExtendedCommandSelection` (F11, 0x94 → 0x53E7D0) switches its wider form,
  with more units and buildings, on and off [V: rows 0x742424 and 0x742438 of the key table at 0x7422A8, and the command
  switch at 0x483E22; H: what F11 adds]. Both are on at first (set in the constructor, 0x5381F0) [V], and the display's
  state is kept in saves (0x538790).
- **Under the fog of war** (read from Earth2150.exe's code, not tried in the running game). On land the player has never
  explored a plan is always refused; on explored land it is judged by what stands there now, in sight or not:
  - the plan under the cursor (0x539A20) first asks the mask of unexplored land (0x767F70: a bit per player for every
    4 × 4 cells of a level, cleared by the vision at 0x40ED90) at the building's own cell only. Set: refused, without the
    site check. Otherwise the site check decides (0x428630, shipyards 0x4292D0, add-ons 0x41E4C0). It reads the live cells
    (0x8DC8A0, units included), takes no player and asks for no sight [V]; a footprint reaching into unexplored land from an
    explored cell is judged live as well [V];
  - lines (0x53BAD0, 0x53BD80), areas (0x53C430) and bridges (0x53C190, 0x53D270): every cell in an unexplored block is
    painted as refused, every other one by the live cells; plans in order lists as the plan under the cursor (0x5401A0,
    0x53F480) [V]. The shipyard's spots are not tested at all (0x5439C0) [V];
  - the minelayers' field and line (commands 37–40, `MineTerrainClose/Medium/Far/Line`) take the same area and line plans
    (the command's mode, 0x48C900: an area through 0x5394D0, a line through 0x539290), which 0x5396C0 sets for these
    commands to judge every cell for the movement of the minelayers selected, with their own symbols (27 free, 28
    refused). Every cell of a field is painted, not only those the 50 % or 25 % walk takes; a cell in an unexplored block
    is refused, every other one judged by the live cells (0x53C430, 0x53BAD0 → 0x53BD80): its ground and what stands on
    it, units and buildings out of sight included. Mines are not read (they are marked in another grid, 0x8080A0), so a
    mined cell shows like any other, the player's own mine or an enemy's. „Mine legen“ (`UserPoint0`, command 82) gets
    the point plan without a cell check (0x5396C0 gives it no verdict): refused on unexplored land only (0x539A20, mode 0)
    [V]. Port (decisions): the 50 % preview shows only the cells its walk takes; the cells are judged for the first minelayer selected only;
    „Mine legen“ refuses a point known to be blocked;
  - a refused plan takes no click (0x53AE20); the orders never read the mask (0x43C4C0, 0x43CBB0, 0x471870, 0x555A50) [V].
- **Not confirmed:** whether the building's model is shown at the cursor too. This section describes the ground marks
  only.
- **In the port** (2026-10-29, [#44](https://github.com/N2Devil/blue-heat-port-earth2150/issues/44)):
  - the plan is drawn by the terrain shader with the symbols from the player's installation (`World/PlacementMarks.cs`,
    `shaders/placement_marks.gdshaderinc`), so it follows the ground and is lit like it; over the water the water
    shaders draw it on the surface, as the port's water is deep enough to hide the bed's marks (a shipyard's exit pad,
    its arrow, the spots on the coast); `UI/HudWorld.cs`
    (`PlacementGhost`) builds it. The translucent model of the building stays, tinted by the verdict (whether the
    original showed it is not confirmed, see above), and so does the mine's catchment (a port addition). Port: a cell
    that keeps the building off the site is tinted red as well (a
    footprint cell on ground it cannot take, with works, a unit or a building on it, a finished tunnel entrance or a
    teleporter's pad included, another building's exit, landing pad or loading point, for a tunnel entrance what lies
    below; an exit, landing or loading cell that fails). A site refused for another reason (a factory's exit lane, a
    pocket it would close, a shipyard's shore) turns the plan red without a tinted cell;
  - the cells come from the models (`RulesAdapter`: the exit of bases, factories, shipyards, the teleport and tunnel
    entrances, the landing zones' pad, the loading points of the buildings that take or hand over containers);
    `SimWorld.ServiceCells`, `FacingArrow` and `PlacementPower` (`SimWorld.Placement.cs`) give the pads, the arrow and
    the power symbol;
  - the rule on those cells, the shipyard's exit and the tunnel entrance's exit underground included, is part of
    `SimWorld.SiteProblem` (`ServiceCellBlocked`), so computer players keep to it too; a factory's door must in
    addition open onto open ground, not into a pocket (the port's rule, see [simulation](simulation.md)). Without a
    site's anchor (the HUD's `FindFreeSite` scan) the cells are not checked. The other buildings' cells
    (`TakenServiceCells`) and a tunnel entrance's own cells below (`EntranceBelowProblem`) are part of it as well, with or
    without the anchor;
  - the shipyard's spots (`UI/ShipyardSpots.cs`, option „Werftplätze anzeigen“ in Spielablauf, on): a spot is marked
    where a shipyard fits at the heading the player has turned it to, as in the original (until 2026-12-23 at any
    heading, as the ghost turned shipyards and factories by itself; now only the player turns a building; whether the
    original's own plan, 0x539A20, ever turns by itself was not traced [H: it does not; its shipyard spots are bound to
    the heading, for factories there is no evidence]). Every cell in view near the shore is checked, a few per frame,
    and again every two seconds, when the view moves and when the shipyard is turned; spots that leave the view are
    taken off;
  - planned buildings (2026-11-30, `UI/PlannedBuildings.cs`, a third layer of `World/PlacementMarks.cs` between the
    plan under the cursor and the shipyard's spots): the building a builder heads for, whose site goes up only when it
    gets there (`Unit.PlannedBuild`, see [simulation](simulation.md), "Building sites"), and every building in the order
    lists (given with Shift) of the player's builders that no builder has started yet get the placement's plan (`PlacementMarks.AddPlan`, shared with `PlacementGhost`); a
    building several builders were given once shows once, and one another builder has placed already shows as its
    construction site, or needs no plan once finished (`SimWorld.BuildingFor`). The lists are read every tick, the verdicts every 10 ticks (units,
    buildings and power change); the plan goes when its site starts, when the order is dropped (a new order without
    Shift, stop) or when the builder is lost. Port: the original shows them through its order display (F10/F11, above),
    whose default is unknown; the port shows the planned buildings of all the player's builders, always, and only on
    the surface (not while the tunnels are shown). Not shown: the other orders of that display (moves, repairs and
    the like). LC's buildings waiting in the player's delivery queue show the same way, add-ons (solar cells) included,
    their verdict by the building rules and an add-on's power through its master (a screenshot of the original's LC
    interface shows solar cells on order around their plant [H: the code that draws them was not traced]); a building on its
    way down keeps its place marked until it touches down, with no site check (its place was taken at the launch) [port:
    whether the original marks it was not traced]; laser fence
    posts are left out. QA scenarios `planned`, `lcstart` and `economy` (as LC);
  - under the fog of war (2026-12-10, [#159](https://github.com/N2Devil/blue-heat-port-earth2150/issues/159), a port decision: the original judges explored land by the live cells, see above, which
    tells of what was built there out of sight): while the fog is on, the plan under the cursor with its tinted cells, the
    lines and areas (walls, laser fence, bridge, trench, levelling), the planned buildings and the shipyard's spots are judged
    by what the player has seen (`SiteKnowledge`, followed by `GameHud.KnownSites.cs` after every tick the view steps, also while
    its campaign world is not shown, where the screen remembers per tick as well; in the shown game the screen remembers per
    frame, so in a frame that runs several ticks the copy can know a building the screen never drew). The rules are the
    simulation's own, which read either the map or that copy (`SimWorld.SiteKnowledge.cs`):
    - land never explored tells nothing, cell by cell: a footprint cell is refused with „Gelände noch unerforscht“; a cell beside
      the site (an exit, landing pad or loading point, the open ground round a door and the pockets a building would cut off, the
      water at a dock) counts as occupied ground without water, so the site is refused with the ordinary reason (exit blocked,
      needs open water) whatever the map has there, and an exit in the mist is no better than a wall. This keeps the mist from
      telling anything, not from differing with the order: where the open ground round a door, a pocket the building would cut off
      or a levelled area reaches into the mist, the preview can be stricter or looser than the order (a unit or exit seen in the
      mist part of a pocket, or the mist as the pocket's only mouth, is not counted; the height a levelled area takes leaves the
      unexplored cells out; the water check still applies to a corner shared with the mist). Narrowed in review rather than
      closed check by check (2026-12-19). The cell opens once
      it is explored, in sight or not (a revealed map), and takes the ground as any cell not yet seen does (below); underground, only the surface's exploration counts, as the hard rock
      under an explored entrance is level data and shows no digging;
    - a cell in sight counts as it is, but an active laser beam over it only when both its posts are known; out of sight its ground, bridge deck, trench and laser beam count as last seen; a trench that is only ordered counts when the order is the player's own. A cell explored but never seen by the copy (explored before it began, or by a revealed map) takes from the map only what the terrain gives, its cost following the live heights: no bridge deck or trench put there, and underground a tunnel dug since the level began is rock (`SimWorld.CopyUnseenGround`, the one place); they count once the cell is seen. A bridge piece the level itself carries is terrain;
    - a building, wall or bridge piece, with its exit, landing pad and loading points, counts once the player has seen it, whole,
      and stays until its place is seen without it or another building in its place is seen (a rebuilt or handed-over one, by
      sight or radar), as the screen keeps it (switching to watch another player starts the copy
      afresh from what that player has in sight and has explored); a wall's preview joins the walls known this way;
    - an add-on counts for touching its master only once the player has seen it, as last seen, and of the LC add-ons
      below the transporters only the player's own: a master taken over keeps its old owner's queue and add-ons, which tell the site check nothing; the room for another add-on
      (the button, the end of a placement) is the master's live count, as for the order and in the original;
    - a unit counts only while the player sees it, so a hidden one no longer gives itself away either;
    - the ground's heights are read live, as the terrain is drawn; whether a vertex is cliff rock, which the levelling and trench previews test, is not (work on the ground paints a vertex, which the screen does not draw): it is as last seen with a cell at it in sight, and for ground explored but never seen by the copy as the map has it then (`SiteKnowledge.TakeVertices`); the copy judges the previews' verdicts only, not their geometry:
      a preview model stands at the terrain's height and the cell under the cursor is picked on the terrain as the presentation
      draws it, and the presentation lays every finished bridge deck whatever the fog, so the model's height and the picked cell
      can follow a bridge finished out of sight ([#176](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/176), with the tunnel preview);
    - the copy is not saved: after a load it starts from what the player sees then, over the ground as the terrain gives it (the
      cells out of sight with no bridge deck, trench or tunnel built or dug since the level began), as the remembered buildings on screen do;
    - the minelayers' preview („Mine legen“, „Minenfeld“, „Minenlinie“; `GameHud.MinePreview`, [#171](https://github.com/N2Devil/blue-heat-port-earth2150/issues/171))
      shows the cells the first minelayer would mine by the same copy (`SimWorld.PlanMines` and `IsGoodMinePoint` take it): a cell never
      explored takes no mine (below the surface the underground's own exploration counts, unlike the sites above; a click there that leaves no
      cell is refused with „Gelände noch unerforscht“), a building counts as last seen, a unit only while seen. A cell with a mine is marked
      as one the minelayer will skip only when the player sees that mine (their own, their allies', an enemy's a minelayer uncovered), as
      the screen shows mines (`World/MinePresenter.cs`), with the fog off too, as the screen keeps the enemy's mines from the player then as
      well (the original marks no mine at all, see above). With no cell left the preview draws the cursor cell red, as every works tool
      (walls, bridges, levelling, trenches) does for a refused plan (`UI/HudWorks.cs`). A mine order the preview leaves without a cell is
      not given; one it shows is planned by the map: a cell under a unit out of sight is skipped, a cell in the mist is mined. Known limits:
      a click the preview accepts but the map refuses entirely (every cell under units out of sight, or under a building put up out of
      sight) still reaches the order (by design: the QA scenario `mines` clicks the cell of an enemy tank out of sight with „Mine legen“ and
      requires the order without the refusal toast that would give the tank away); a refused line or field stops the mine laying under way
      (`SimWorld.Mines.cs`, `StopLayingMines`); and the other way round, after a load, a switch of the watched player or a re-created world
      the copy starts afresh, so the player's own tunnels and bridge decks out of sight count as rock and as the ground or water below the
      deck (`SimWorld.CopyUnseenGround`, the deck rule above): the preview and the click refuse mines there until the cells are seen again,
      while the screen still draws them (before #171 the click judged by the map).

    Orders are not judged by it: the simulation decides them by the map alone, the same on every peer. So a plan shown as fine can
    be refused once it is ordered: ED and UCS sites are checked when the order is given ("Bauplatz blockiert" at once), an LC site
    when its transporter sets out, and a wall leaves out the cells it cannot take. The other way round, a wall, trench or area
    that is only partly refused can be ordered, and the order covers every cell of it that is free on the map: also one in the
    mist or under a remembered wall that is gone, which the preview left out and did not count in the price. With the fog off („Aus“, „Nur Minikarte“) the
    map as it is counts; looking at it so teaches the copy nothing, as the screen too remembers only the buildings the
    player saw itself ([#136](https://github.com/N2Devil/blue-heat-port-earth2150/issues/136)). Cost: one look at the buildings a tick, and the cells in sight copied when the vision, the grid or the
    beams change, allocating nothing unless the copy starts over or a building is new. Tests: `SiteKnowledgeTests` (with everything in sight,
    on flat ground, every site's verdict and which cells of a wall, bridge, levelling and trench plan are valid, as by the map); `MineTests.The_preview_under_the_fog_judges_by_what_the_player_knows`, `MineTests.The_preview_below_the_surface_refuses_land_never_explored_there`, `MineTests.A_tunnel_dug_out_of_sight_before_the_copy_began_is_rock_to_the_mine_preview_until_seen`; QA scenarios `fog` and `mines`;
  - not shown yet: a tunnel entrance's plan underground (the port places no buildings while the tunnels are shown);
    still open in [#44](https://github.com/N2Devil/blue-heat-port-earth2150/issues/44).
