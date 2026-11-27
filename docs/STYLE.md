# German texts: style and glossary

How the port writes its own German: menus, options and tooltips, HUD, command card, designer, dialogs, hints, error
messages, the F1 help and the installer. Texts that come from the original (`language.lan`, subtitles, credits) are shown
as they are and are not edited. The other UI languages (Optionen › Spiel › „Sprache der Oberfläche“: English, Français, Polski,
Русский) translate the port's texts; how a language is chosen and how to add one: [Languages](#languages); the English
glossary is at the end ([English](#english)).

## Form of address

The original's system and menu texts address the player with **"Sie"** („Wollen Sie das Spiel verlassen?“,
`translateMenuEndMissionQuestion`; „Wollen Sie EARTH 2150 verlassen?“, `translateExitQuestion`; the EarthNet errors and
the ED tutorial). Only characters in the story (Neo, the LC women, the LC tutorial) say "Du". The port follows the system
texts:

- Sentences that speak to the player use "Sie", "Ihr", "Ihnen": „Bitte wählen Sie den Ordner, in dem Earth2150.exe liegt.“
- Short instructions in hints and tooltips use the infinitive, without an address: „Feld anklicken, dann Taste drücken“,
  „Bitte einen Namen eingeben.“
- Never "du". The player's own row in a list is marked „(Sie)“.
- The installer's German texts say "Sie" too, like Inno Setup's German messages.

## Terms of the original first

Where `language.lan` has a term, the port shows it through `MenuText.T(id, fallback)` instead of a copy in the code. The
fallback is the port's own short German label, used when another release's language.lan lacks the id. Long texts of the
original (briefings, tutorials) are never copied into the repository. Code never compares against text from the game data;
it uses ids (see [AUDIO_TEXT.md](formats/AUDIO_TEXT.md#other-language-installs)).

## Glossary

One term per concept. "lan" names the language.lan id the term comes from; "port" marks the port's own word.

| Concept | Term | Source | Not |
|---|---|---|---|
| settings page | Optionen | lan `translateMenuOptions` | Einstellungen |
| option sections | Spiel, Spielablauf, Grafik, Audio, Bedienung (tabs); Lautstärke, Welt & Wetter, Musik & Videos (headings) | lan (tabs Grafik, Audio, Bedienung; Lautstärke), port | |
| key bindings | Tastenbelegung | port | Tastatur, Hotkeys |
| user interface | Oberfläche; „Größe der Oberfläche“ | port | UI, Interface (except the original's volume row „Interface“) |
| network play (menu) | Multiplayer | lan `translateMainMenuMultiplayer` | Mehrspieler |
| a running network game | Netzwerkspiel | port | |
| single game against the computer | Skirmish | lan `translateMainMenuSkirmish` | Gefecht (that is the menu backdrop's battle) |
| campaign | Kampagne; Projekt EXODUS, Project MARS, Projekt KATHARSIS | lan `translateCampaignED/UCS/LC` | |
| faction (ED, UCS, LC) | Rasse | lan `translateAllianceRace` | Fraktion |
| player's home base | Hauptbasis | lan `translateLCBBF`, `translateInterfaceBarNextLand` | Heimatbasis, HQ (except the list code) |
| mission area | Einsatzgebiet | lan `translateChooseMission` | Missionsgebiet |
| briefing | Einsatzbesprechung | lan `translateDialogBriefings` | Briefing |
| goals | Ziele, Missionsziel | lan `translateDialogGoals` | |
| save, load | Spiel speichern, Spiel laden, Spielstand | lan `translateGameMenuLoadGame`, `translateMenuSave`, `translateMenuLoad` | Savegame |
| quick save | Schnellspeicherung; Schnellspeichern, Schnellladen | port | Quicksave |
| replay | Wiederholung, Wiederholungen | port | Replay |
| restart | Neustart; „Mission neu starten?“, „Spiel neu starten?“ | lan `translateMenuGameRestart` | |
| retry after a defeat | Mission wiederholen | lan `translateRestartMissionMessage` | |
| credits film | Credits | lan `translateMainMenuCredits` | Abspann |
| campaign ending film | Schlussvideo | port | Abspann, Outro |
| platoon | Zug (Züge); Formation: Linie, Quadrat; Typ: Normal, Defensiv; Modus: Verfolgen, Halten | lan `translateTabPlatoonsLong`, `translateCommandPlatoon*`, `translateCommandState*` | Gruppe (that is Strg+1…0), Trupp, Staffel |
| music/video conversion | umwandeln, Umwandlung | port | konvertieren, Konvertierung |
| computer player | Computer, Computergegner; Leicht, Mittel, Schwer, Expert | lan `translateAIPlayerEasy/Medium/Hard/Expert` | KI, Bot, Experte |
| human player | Mensch | port | |
| start position | Startposition; „Platz“ in the lobby | port | Slot |
| player name | Spielername | lan `translateEarthNetUserName` | |
| unit designer | Konstruktionszentrum (window), Konstruktion (tile) | lan `translateConstructorDialogTitle`, `translateCommandConstruction` | Designer |
| a design | Entwurf, Eigene Entwürfe | port | Design |
| build | Bauen, Baumenü | lan `translateTabBuildLong` | |
| builder vehicle | Baufahrzeug | lan `translateLCUBU` | Bautrupp |
| rally point | Zielort | lan `translateCommandSetDestination` | Sammelpunkt |
| stop all actions | Stop | lan `translateCommandStop` | Stopp |
| halt | Anhalten | port | |
| repair | Reparatur, reparieren; Auto-Reparatur | lan `translateCommandRepair`; port | (the lan shows „AutoReparatur“: data, left as it is) |
| supply | Versorgungstransporter, Versorgungsdepot, Munition, Nachladen | lan `translateSelectionListItemSupplyTransporters`, `translateEDBAB`, `translateTabAmmo`, `translateCommandGetSupply` | Nachschubdepot |
| energy | Energie, Energieschild | lan `translateInterfaceBarEnergy`, `translateOptionsSelectionPowerShield` | Strom, Schild (except the designer's „Schild“ label from the lan) |
| advisor messages | Basismeldungen | lan `translateOptionsBuildingsSpeech` | Berater-Meldungen |
| message history (HUD panel, F7) | Nachrichten und Meldungen | port | Verlauf, Log, Protokoll |
| tunnel view | Tunnelansicht | lan `translateShortcutToggleTunnels` | Tunnel-Ansicht |
| fog of war | Nebel des Krieges | port | |
| tab of a panel | Reiter | port | Tab |
| computer, machine | PC | port | Rechner |
| program version | Spielversion, Version | port | Build |
| hit points, credits | HP, CR, Credits | lan | |
| diplomacy | Allianz, Allianzen; Verbündeter, Verbündete; neutral; Feind; Angebot | lan `translateDialogAllianceRequest`, `translateShortcutAlliances`, `translateAllianceStatus*` | Bündnis |

## Writing rules

- **Ellipsis:** „…“ (U+2026), never three dots. After a whole word with a space where a label opens a dialog or waits
  („Tasten ändern …“, „Taste drücken …“, „Umwandlung läuft …“).
- **Quotation marks:** German „…“ (U+201E, U+201C) for option and button names inside a sentence („Aus“ und „Nur
  Minikarte“ gelten nicht im Netzwerkspiel.) and for file or folder names (In „C:\Spiele“ liegt kein Earth 2150).
  Never straight quotes.
- **Dashes and separators:** an en dash with spaces for an aside („Im Bau – 45 %“), the middle dot with spaces between
  items of a status line („Kapitel 2 · Einsatzzeit 1:20 h“), „›“ for menu paths („Optionen › Spiel › Musik & Videos“), „×“ for
  sizes and counts („160 × 160“, „5×“).
- **Numbers:** thousands with a dot through `HudStyle.Number` / `MenuText.Number` („20.000 CR“); a space before „%“
  („100 %“); durations as „1:05“ or „1:20 h“.
- **Capitals after a colon:** a complete sentence after a colon starts with a capital („Harter Fels: Hier kann nicht
  gegraben werden“); a short hint does not („Linksklick: platzieren“).
- **Full stops:** tooltips and descriptions are sentences with a full stop; toasts, buttons and status lines have none.
- **Buttons:** a verb in the infinitive („Speichern“, „Mission starten“) or the original's term.
- **Mouse and keys:** „Linksklick“, „Rechtsklick“, „Doppelklick“, „Mitteltaste“, „Mausrad“, „Shift+Klick“; key names
  as `InputBindings` prints them („Strg“, „Shift“, „Alt“, „Esc“, „Pos1“, „Entf“, „Bild↑“). A hint with a key always uses
  the current binding (`InputBindings.Label`), never a hard-coded letter.
- **Spelling:** current orthography („dass“, „muss“); compounds with a name are hyphenated throughout
  („Earth-2150-Ordner“); loanwords as the original uses them (Skirmish, Multiplayer, Credits, Host, Chat).
- **One literal per message:** whole sentences with placeholders (`UiText.F("Fertiggestellt: {0}", name)`), a count
  through `UiText.P` with singular and plural, the number in both („{0} Baufahrzeug“ / „{0} Baufahrzeuge“, see
  [Languages](#languages)), no German grammar built around words from the game data („Kein “ + name). Every
  player-facing literal goes through `UiText.L`, `UiText.F`, `UiText.P` or `UiText.N`; the German text is the key of
  every table, so changing a German text means changing its entry in each `game/i18n/<code>.po` too (the test lists
  what is missing or unused; `template.pot` follows by itself).
- **Errors shown to the player** are German; log lines (`GD.Print`, `--qa`, debug tools) stay English.

## Final pass of the late features (2026-10-21)

The texts of the features built last were checked against these rules when they were wrapped for the English UI:
the two-world campaign (`Campaign/WorldSwitchBar`, `CampaignWorlds` alerts, `TransporterPresenter`, the world switch in
`WorldMapOverlay`, `KeyActions.SwitchWorld`, `World/MissionBridge.cs`, the campaign page's home-base notes), the main-menu
battle („Gefecht im Hintergrund“, the footer's „Gefecht: …“), the map-edge barrier („Kartengrenze anzeigen“) and
Real-ESRGAN (`OptionsPage.Upscale.cs`, `TextureUpscaler`, `RealEsrgan`). Changed then: straight quotes to „…“
(„Tauschen“, „Landezone“, „texture_cache“, „media_cache“), a capital after a colon before a whole sentence („Download
abgebrochen: Die Datei …“, „… zur Landezone: Dort wird er …“, „Beide Welten laufen weiter.“), „Den Download gibt es
nur für Windows“, „Kampagnenmissionen“, the Real-ESRGAN status lines in the passive like the music's („Real-ESRGAN wird
heruntergeladen …“, „Texturen werden ausgewählt …“, „Umwandlung läuft … 120 von 900 Bildern“), and the campaign page's
two outdated notes (the base now runs alongside the missions). New German texts: the simulation's rejections without
one so far (factory exits, shipyards, landing zones, the space port's store, an empty transporter; `GameHud.RejectionText`).

## Languages

The port's own texts come in German (the source text), English, French, Polish and Russian, the five editions GOG
sells. Texts of the original always come from the install's language.lan.

- **Automatic choice.** Optionen › Spiel › „Sprache der Oberfläche“ starts on „Automatisch (wie das Originalspiel: Deutsch)“
  (`[interface] language = auto`; the name in brackets is the language it picks), which follows the install: GOG's
  info file in the game folder (`goggame-*.info`, "language": "German"), else the common words of language.lan
  (`LanguageFile.GuessLanguage`: Steam installs have no info file), else the system's language. A language the port
  has no table for becomes English. A language the player picks stays as picked (also an older saved "de" or "en").
  `--ui-lang=de|en|fr|pl|ru|auto` overrides both for a run. Language names are always written in their own language
  (Deutsch, English, Français, Polski, Русский).
- **Tables.** `game/i18n/<code>.po`, gettext style, keyed by the German text; `game/i18n/template.pot` lists every
  msgid and is rewritten by `dotnet test` when the code's texts change. A text a table lacks is shown in English, else
  in German; a missing table falls back to English, then German.
- **Counts.** `UiText.P("{0} Mission", "{0} Missionen", n, args…)` (without `args`, `n` is `{0}`). The table entry has
  `msgid_plural` and one `msgstr[i]` per plural form: German and English two (1 / the rest), French two (0 and 1 / the
  rest), Polish and Russian three (gettext's formulas, `UiText.PluralIndex`; Russian uses the first form for 21, 31 …
  too, so every form keeps the number's placeholder). Several counts in one message are separate `UiText.P` texts
  joined by a format („{0} und {1}“). A number that is not a count of things (a rate, „5000 CR“, a size) stays in `F`.
- **Numbers.** `UiText.Number`, `UiText.F` and `UiText.P` format in the UI language: German „20.000“ and „1,5“, English
  "20,000" and "1.5", French, Polish and Russian „20 000“ and „1,5“ with a no-break space (U+00A0: the menus' and HUD's
  Bahnschrift lacks the narrow U+202F that French prefers).
- **Terms of the original.** Where language.lan has the same thing in the same role, the port shows it through
  `MenuText.T(id, fallback)` (key bindings: `KeyActionDef.Lan`), so every install shows its official word; these follow
  the install, not the UI language, and with „Automatisch“ the two agree. Only exact matches of meaning: no entity or
  research name as a category, no "Players" heading as a player's default name, no "Name" of a design as a person's
  name (Russian tells them apart).
- **Tests** (`tests/Earth2150.Mission.Tests/UiTextTests.cs`) check every table in `game/i18n`: valid PO with the
  language's `Language` and `Plural-Forms` header, an entry for every wrapped text, no unused entry, the same
  placeholders, the language's number of plural forms.

### Adding a language

1. Copy `game/i18n/template.pot` to `game/i18n/<code>.po` and set the header: `Language: <code>` and the language's
   `Plural-Forms` (`UiText.PluralFormsHeader`; a language with other plural rules gets its formula there and in
   `UiText.PluralIndex` and `UiText.PluralCount`).
2. In `game/src/Core/UiText.cs`: add `(code, name in its own language)` to `UiText.Languages`, its number format to
   `UiText.CultureOf`, and its English and own name to `UiText.LanguageCodeOf` (GOG's info file names the language in
   English).
3. Translate; record glossary and decisions in `docs/i18n/<code>.md`. Check that the UI fonts cover the script
   ([AUDIO_TEXT.md](formats/AUDIO_TEXT.md#other-language-installs)).
4. Run `dotnet test` until `UiTextTests` passes for the table, and look at hidden captures with `--ui-lang=<code>`.
5. Installer (`tools/installer/BlueHeatPort.iss`): a `[Languages]` line with Inno Setup's `Languages\<Name>.isl`,
   `InfoBefore-<code>.txt` (UTF-8 with BOM) and the `<code>.` CustomMessages; compile it once with ISCC.

## English

The port's own texts in English: `game/i18n/en.po`, keyed by the German text (mechanism and tests in
[roadmap/interface.md](roadmap/interface.md), "UI languages", and [Languages](#languages)). Texts of the original keep coming from the install's language.lan, so with an
English install the game's own English terms sit next to these; where this glossary names an original term, it is the
English game's word as far as it could be inferred without an English install (marked "assumed").

### Glossary

| Concept | German | English | Note |
|---|---|---|---|
| settings page | Optionen | Options | original term (assumed) |
| option sections | Spiel, Spielablauf, Grafik, Audio, Bedienung (tabs); Lautstärke, Welt & Wetter, Musik & Videos (headings) | Game, Gameplay, Graphics, Sound, Controls; Volume, World & Weather, Music & Videos | |
| key bindings | Tastenbelegung; Tasten ändern … | Key bindings; Change keys… | |
| user interface | Oberfläche; Größe/Sprache der Oberfläche | interface; Interface size, Interface language | |
| network play / a network game | Multiplayer / Netzwerkspiel | Multiplayer / network game | |
| single game against the computer | Skirmish; Einzelspieler | Skirmish; Single player | |
| campaign | Kampagne; Projekt EXODUS, Project MARS, Projekt KATHARSIS | Campaign; Project EXODUS, Project MARS, Project KATHARSIS | |
| faction (ED, UCS, LC) | Rasse | faction | the common RTS term; the English language.lan may say "race" (not verified) |
| the player's base world | Hauptbasis | home base | the enemy's: "enemy main base" („Feindliche Hauptbasis“) |
| mission area | Einsatzgebiet | mission area | |
| briefing / goals | Einsatzbesprechung / Ziele, Missionsziel | Briefing / Objectives, mission objective | |
| save, load | Spiel speichern, Spiel laden, Spielstand | Save game, Load game, saved game | |
| quick save | Schnellspeicherung; Schnellspeichern, Schnellladen | quick save; Quick save, Quick load | |
| replay | Wiederholung, Wiederholungen | replay, Replays | |
| restart / retry | Neustart; „Mission neu starten?“ / Mission wiederholen | Restart; "Restart mission?" / Retry mission | |
| campaign ending film | Schlussvideo | ending video | |
| platoon (group of combat units that keeps a formation) | Zug (Züge; Reiter „Züge“) | platoon | lan `translateTabPlatoonsLong`, `translateCommandFormPlatoon`; not Gruppe (that is Strg+1…0) |
| music/video conversion | umwandeln, Umwandlung | convert, conversion; "Converting…" | also for the upscaled textures (waifu2x, Real-ESRGAN, RealSR) |
| computer player | Computer, Computergegner; Leicht, Mittel, Schwer, Expert | computer, computer player; Easy, Medium, Hard, Expert | |
| human player / start position | Mensch / Startposition, Platz | Human / start position, slot ("Take" on the lobby's button) | |
| unit designer | Konstruktionszentrum (window, key action), Konstruktion (tile) | Unit designer, Designer | assumed; a design: "design", Eigene Entwürfe: "Custom designs" |
| build | Bauen, Baumenü, Bauzeit | Build, Build menu, Build time | |
| builder vehicle | Baufahrzeug | builder | |
| rally point | Zielort | rally point | |
| stop / halt | Stop / Anhalten | Stop / Hold | |
| repair | Reparatur, reparieren; Auto-Reparatur | repair; Auto-repair | |
| supply | Versorgungstransporter, Versorgungsdepot, Munition, Nachladen | supply transporter, supply depot, ammunition ("ammo" in tight labels), Reload | |
| power | Energie (grid), Energieschild | power ("Low power", "No power"), energy shield; energy weapons: "energy" | |
| advisor messages | Basismeldungen | advisor messages | |
| message history (HUD panel, F7) | Nachrichten und Meldungen | Messages and alerts | |
| tunnel view / fog of war | Tunnelansicht / Nebel des Krieges | tunnel view / fog of war | |
| tab of a panel | Reiter | tab | |
| range (short) | RW | R | |
| disabled by ion/electro hits | Gelähmt | Paralyzed | |
| program version | Spielversion | game version | |
| hit points, credits | HP, CR, Credits | HP, CR, credits | |
| diplomacy | Allianz, Verbündeter, neutral, Feind, Angebot; „An Verbündete“ | alliance, ally, neutral, enemy, offer; "To allies" | |

### Writing rules

- **Spelling:** American English (color, armor, defense, center, paralyzed).
- **Case:** sentence case for labels, buttons, tooltips and statuses ("Edge scrolling", "Start mission"); where the German
  writes a heading in capitals (debriefing, campaign page), the English does too. Menu entries and primary buttons are
  upper-cased by the menu style anyway.
- **Address:** imperative for instructions ("Click a field, then press a key"); "you" where a sentence speaks to the
  player ("You can keep playing meanwhile"), "your" for the player's own units ("your own units").
- **Ellipsis:** „…“ (U+2026) right after the word, no space ("Change keys…", "Press a key…", "Converting…").
- **Quotation marks:** “…” (U+201C, U+201D) for option and button names and folder names (“Off”, “texture_cache”).
- **Separators:** as in German: an en dash with spaces, the middle dot with spaces, „›“ for menu paths
  ("Options › Game › Music & Videos"), „×“ for sizes and counts.
- **Numbers:** comma thousands and a decimal point through `UiText.Number` / `UiText.F` ("20,000 CR", "1.5"); no space
  before "%" ("100%"); durations as in German ("1:05", "1:20 h"); dates in the save list as "2026-10-21 14:30".
- **Colons:** lower case after a colon in hints and option explanations ("Off: the original textures.").
- **Full stops:** tooltips and descriptions are sentences with a full stop; toasts, buttons and status lines have none.
- **Mouse and keys:** "left-click", "right-click", "double-click", "middle button", "mouse wheel", "Shift+click"; key
  names as `InputBindings` prints them in English ("Ctrl", "Shift", "Alt", "Esc", "Home", "Del", "PgUp", "Space").
- **Placeholders:** keep every `{0}`, `{1:0.0}` of the German text; reorder them freely. The test checks them.
