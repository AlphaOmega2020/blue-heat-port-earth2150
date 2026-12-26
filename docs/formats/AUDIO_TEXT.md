# Audio, localisation text and interface data

Status of the sound, text, interface, music and video data of *Earth 2150: Escape from the Blue Planet* (GOG release, German). Every claim below was checked against the install with the readers in `src/Earth2150.Formats/{Audio,Text,Interface}`. Godot behaviour was tested with Godot 4.7.1 mono, headless.

Confidence levels: **high** means the structure is fully decoded and every file round-trips through the parser. **medium** means the layout is certain but the meaning of a field is inferred. **low** means a hypothesis.

## Overview

| Data | Location | Format | Reader | Coverage |
|---|---|---|---|---|
| Sound events | `Sounds.wd` → `Sounds\*.wpk` (Update002.wd replaces all 283) | binary WPK | `Audio.SoundPack`, `Audio.SoundLibrary` | 566/566 copies parse |
| Loop overrides | `Sounds\waveloop.inf` (Sounds.wd, Update002–007) | text | `Audio.WaveLoopTable` | 7/7 |
| Waves | `Wave22kH.wd` → `Wave22kH\**\*.wav` | RIFF PCM 16-bit mono 22050 Hz | `Audio.WaveFile` | 1797/1797 (39.5 min) |
| String table | `Language.wd` → `Language\language.lan` | binary LAN | `Text.LanguageFile` | 3309 entries |
| Cutscene subtitles | `Language\subtitles.txt` | text | `Text.SubtitleFile` | 51 cutscenes, 221 cues |
| Credits | `Language\Credits.txt` | text | `Text.CreditsFile` | 41 groups |
| Interface skins | `Interface.wd` → `Interface\*.int` | text, 3 lines | `Interface.InterfaceDefinition` | 7/7 |
| Dialog skins | `Interface\dialogs*.dat` | binary | `Interface.DialogSkin` (header only) | 7/7 headers |
| Music | `Music\*.mp2` (loose files) | MPEG-1 Layer II | `Audio.MediaCatalog` (inventory only) | 30 tracks |
| Video | `Video\*.wd1` (loose files) | MPEG-1 PS or AVI (Cinepak / MS Video 1) | `Audio.MediaCatalog` (inventory only) | 58 clips |

All text is **Windows-1252**. The best evidence is the `„` (0x84) in `subtitles.txt`, a character Latin-1 does not have. `Text.GameEncoding` provides the code page without registering a global provider. Localised releases for other markets store their text in their Windows code page, 1250 (Polish/Czech) or 1251 (Russian): when no `Encoding` is passed, `LanguageFile`, `SubtitleFile` and `CreditsFile` detect it from the bytes (`GameEncoding.Detect`, see [Other-language installs](#other-language-installs)).

## WPK sound packs (high, except volume meaning: medium)

A WPK file is one named **sound event**: the file name minus `.wpk`, e.g. `SHT_HE`. It lists the event's random variants.

```
0x00  char[4]  "WPK\0"
0x04  int32    reserved, 0 in all 283 files
0x08  int32    count0   variants in group 0
0x0C  int32    count1   variants in group 1 (TALK_* only)
0x10  int32    count2   variants in group 2 (TALK_* only)
0x14  int32    tableSize  = fileLength - 0x18
0x18  entries[count0 + count1 + count2]:
        int32  volume       0..100
        char[] wavePath     NUL-terminated, cp1252, relative to Wave22kH\ (e.g. "EXPL\Ex_Bild4.wav")
```

Example: `EXP_BB.wpk` (90 bytes), "explosion, big building"

```
57 50 4B 00 | 00 00 00 00 | 03 00 00 00 | 00 00 00 00 | 00 00 00 00 | 42 00 00 00
64 00 00 00 "EXPL\Ex_Bild4.wav\0"
64 00 00 00 "EXPL\EX_Bild5.wav\0"
64 00 00 00 "EXPL\EX_Bild6.wav\0"
```

Observations:
- **Volume:** the value never varies within a pack. It is 100 for speech and messages, 10–30 for looped engine and work sounds (`SND_UCSUAB` 10, `SND_EDUHT` 15), and 0 for `BS_Vent`. That fits playback volume in percent better than a random weight. `SoundPackEntry.Gain` = volume/100. Histogram: 100×1946, 50×12, 20×11, 10×9, 30×5, 80×5, 60×4, 15×3, and one each of 0, 25, 40, 44 and 70.
- Group shapes across the 283 packs: `1/0/0`×153, `10/5/5`×45, `5/5/5`×45, `3/0/0`×9, `6/3/3`×9, `3/3/3`×9, `5/0/0`×4, `4/0/0`×4, `2/0/0`×3, `6/0/0`×1, `8/0/0`×1.
- Update002.wd's 283 packs are byte-identical to Sounds.wd's.
- Paths are case-inconsistent (`EXPL\Ex_Bild4.wav` vs `EX_Bild5.wav`). Resolve them case-insensitively. `GameFileSystem` already does.

### Event naming

| Prefix | Meaning | Examples |
|---|---|---|
| `BS_*` | building animations (open/close/vent/build) | `BS_Copula_Open` → `Buildings\BS_Copula_Open.WAV`. A UCS scaffold's names are the other way round from its motion: `SND_COPULA` plays `BS_Copula_Open` as the dome starts to close over the site and `BS_Copula_Close` as it opens over the building, `BS_Build` in a loop between them |
| `EXP_<w>_<s>` | impact/explosion by weapon class `<w>` and surface `<s>`: **G**round, **U**nit (Polish *poj*azd = vehicle), **W**ater (*wodny*). Weapon codes: PS/PM/PB plasma small/medium/big (`pl_`), IS/IM ion (`j_` = *jon*), FS/FM/FB conventional small/medium/big, AT atomic, AR artillery, BB/BS big/small building, CH (`ryk*`) | `EXP_FS_U` → 8 variants `Ex_sm1..4`, `Ex_sm1..4_poj` |
| `SHT_*` | weapon firing sounds | `SHT_HE` → `SHT\pr_d_1..3.wav` |
| `MISSILE_*` | missile flight | `MISSILE_HR` → `MISSILES\balistic.wav` |
| `SND_*` | looping unit engine and work sounds, weather | `SND_EDUHT` (ED heavy tank), `SND_UMIWork` (miner), `SND_THUNDER` (5 variants) |
| `EDM1..24`, `LCM1..24`, `UCM1..24` | faction advisor messages | `EDM1` → `MESSAGE\ED\EDM1.WAV` |
| `TALK_<f>U<c>_<event>` | unit voice responses, see below | `TALK_EDUA_ATTACK` |

### TALK voice packs (structure high, semantics medium)

`<f>` is the voice set: ED, LC, UC(S), MM. `<c>` is the unit class: A aircraft, C civil, S ship, T tank, X heavy tank; LC also has F (the "Fang" hero units). Which unit uses which set is defined in the rules, see [Voice tables in the rules](#voice-tables-in-the-rules-high). The events are SELECTED, MOVING, ATTACK, COMMAND, ENEMY and HELP. Wave names are `<f>U<c><cat><n><g>.wav`, where:
- `<cat>` is the event category: 1 SELECTED, 2 MOVING, 3 ATTACK, 4 COMMAND, 5 ENEMY, 6 HELP. Category **7** waves exist (9–22 per voice set) but no pack references them. The rules' TalkPack has a seventh field, `FreeWay`, which is empty in all 18 TalkPacks, and there is no `TALK_*_FREEWAY` pack. Category 7 is therefore most likely an unused "make way" line (medium).
- `<n>` is the line number: 0–9 for group 1 of SELECTED/MOVING/ATTACK, 1–5 otherwise.
- `<g>` is the group digit 1/2/3, and it matches the WPK group. Groups 2 and 3 repeat the first lines of group 1 (the shipped ones are lines 1 and 2), **spoken louder each time**, with the same length. For example, EDUT111/112/113 last 0.66/0.68/0.68 s at an RMS of −14.7/−12.9/−12.6 dB, and EDUX111/112/113 last 0.81/0.81/0.91 s at −20.6/−15.8/−12.7 dB. Category 7 shows the same pattern. So the groups are intensities (calm, tense, shouting) of one speaker, not different speakers (medium). The engine's selection rule is unknown; the remake picks by the speaker's health.

**617 of the 2000 pack references point to waves that do not ship, and all 617 are in TALK packs.** Most belong to groups 2 and 3. For example, `TALK_EDUA_ATTACK` has 10/5/5 entries, of which 10/2/2 exist. Nine packs have no playable wave at all: every `TALK_LCUF_*` (the LC "F" voice was never recorded) and the ATTACK packs of the C classes (`EDUC`, `LCUC`, `UCUC`). C is evidently the civilian class (builders, harvesters), which never attacks. The engine must silently skip missing waves. `SoundLibrary.Pick()` therefore picks only from existing waves and falls back to all groups when the requested group is empty.

Waves not referenced by any pack: the 16 `Wave22kH\interface\*.wav` UI sounds (referenced from the dialog skins), `special\rain.wav`, `special\wind.wav`, `special\teleportIn.wav` (`EXP_TELEPORT_IN` points at `teleportOut.wav`), plus 407 TALK lines. The unreferenced TALK lines include category 7, the `LCUT…b..g` alternates and `UCUA10x_old`.

## Voice tables in the rules (high)

The rules file (`Parameters\EARTH2150.par`) ties both kinds of speech to game objects. The field names below are EarthTool.PAR's (taken from The Moon Project, which shares the layout).

**Unit voices.** Every unit (EarthTool `EquipableEntity`) has a `TalkPackId` that names a TalkPack entity. The TalkPack lists one WPK pack per event: `Selected, Move, Attack, Command, Enemy, Help, FreeWay`. For example, `TALK_ED_TANK` names `TALK_EDUT_SELECTED` … `TALK_EDUT_HELP`, and `FreeWay` is empty. The civil sets have an empty `Attack`. Buildings and transporters have no TalkPack.

| TalkPack | Packs | Units (chassis) |
|---|---|---|
| `TALK_ED_TANK` | `EDUT` | EDUST1–3, EDUMW1–3, EDUMT1–3, EDUOH1, EDUSPY1, EDUFAKE1–3, mine layers EDUMI1–2 |
| `TALK_ED_HEAVY_TANK` | `EDUX` | EDUHT1–3, EDUBT1–2, EDUHW1–2 |
| `TALK_ED_SHIP` | `EDUS` | EDUSS1–3, EDUBS1–2 |
| `TALK_ED_AIRCRAFT` | `EDUA` | EDUA11–42 |
| `TALK_ED_CIVIL` | `EDUC` | builder EDUBU1, supply EDUAS1 |
| `TALK_UC_TANK` | `UCUT` | UCSUSL1–3, UCSUML1–3, UCSUCS, mine layers UCSUMI1–2 |
| `TALK_UC_HEAVY_TANK` | `UCUX` | UCSUHL1–3, UCSU4L1–3, UCSUBL1–2, and LC's LCUUFO |
| `TALK_UC_SHIP` | `UCUS` | UCSUSS1–2, UCSUBS1–3, UCSUSM1–2 |
| `TALK_UC_AIRCRAFT` | `UCUA` | UCSUA11–32 |
| `TALK_UC_CIVIL` | `UCUC` | builder UCSUBU1, harvesters UCSUOH1–3 and UCSUAH1–3, supply UCSUAS1 |
| `TALK_LC_TANK` | `LCUT` | LCULU1–3, LCUMO1–3 |
| `TALK_LC_HEAVY_TANK` | `LCUX` | LCUCR1–3, LCUCU1–3, LCUHT1 |
| `TALK_LC_AIRCRAFT` | `LCUA` | LCUOB1, LCUME1–3, LCUBO1–2 |
| `TALK_LC_FANG` | `LCUF` (no waves) | LCUFG, LCUHERO, PROTOTYPE |
| `TALK_LC_CIVIL` | `LCUC` | supply LCUAS1 |
| `TALK_MM_CIVIL` / `_TANK` / `_HEAVY_TANK` | `MMUC` / `MMUT` / `MMUX` | ED mission units EDUMM11 (Truck); EDUMM21 (Truck) and EDUMM41 (Panzer); EDUMM31 (Schwerer Panzer) |
| none | | transporters EDUTO1/UCSUTO1/LCUTO1, EDUSS/UCSUSS/LCUSS, EDUTA1/UCSUTA1/LCUTA1, LCUBU, all buildings |

So LC has no ship set and LC builders (building transporters) are silent. The Fang units stay silent too, because `LCUF` was never recorded.

**Advisor messages.** `PLAYERTALK_ED`, `PLAYERTALK_UCS` and `PLAYERTALK_LC` (EarthTool `PlayerTalkPack`) each have 24 fields, and field *n* names `EDMn`, `UCMn` or `LCMn`. `PLAYERTALKPACKDELAYS` holds 23 integers, which read as the minimum repeat interval in seconds of messages 1–23 (60 for the attack and shortage warnings, 1–4 for reports). The unit is inferred (medium); message 24 has no value.

The meaning of each slot comes from the field names. It was cross-checked in three ways. The lengths follow the same pattern in all three factions: message 4 is the longest (3.4–4.0 s), and the "in base" variants 6 and 8 are longer than 5 and 7. German speech recognition on the waves (Windows SAPI de-DE, dictation and keyword grammars, used as spot checks only) also matches. The table shows ED's recognized words; UCM2 gave "Unter Feuer", LCM7 "Wir haben noch sehr wenig Energie" and UCM4 "…in unserer Hauptbasis gelandet". Confidence: **high** for the slot-to-event mapping.

| n | Field | Delay (s) | Recognized in EDMn | Remake trigger (`VoicePresenter`) |
|---|---|---|---|---|
| 1 | BaseUnderAttack | 60 | "Unsere Basis … angegriffen" | enemy fire hits an own building that has ≥ 3 other own buildings within 10 cells |
| 2 | BuildingUnderAttack | 60 | (UCS: "Unter Feuer") | the same for a building outside the base |
| 3 | SpacePortUnderAttack | 30 | "… angegriffen" | the same for a building of type SpaceStation |
| 4 | EnemyLandInBase | 60 | "… sind in unserer Hauptbasis gelandet" | not triggered (no air drops yet) |
| 5 | LowMaterials | 60 | "… Material …" | an order is rejected for lack of credits, or a factory waits 2 s for credits |
| 6 | LowMaterialsInBase | 60 | "… Basis" | not triggered |
| 7 | LowPower | 60 | (LC: "… sehr wenig Energie") | power needed exceeds power produced |
| 8 | LowPowerInBase | 60 | "… Basis" | not triggered |
| 9 | ResearchComplete | 1 | "… abgeschlossen" | `ResearchCompleted` |
| 10 | ProductionStarted | 2 | "… angelaufen" | a factory queue grows |
| 11 | ProductionCompleted | 2 | "… abgeschlossen" | `UnitProduced`, and `ConstructionCompleted` (no message of its own exists) |
| 12 | ProductionCanceled | 2 | "… abgebrochen" | a queue shrinks without a unit coming out |
| 13–15 | PlatoonLost / Created / Disbanded | 2 / 1 / 1 | 15: "… aufgelöst" | triggered by `PlatoonLost` / `PlatoonCreated` / `PlatoonDisbanded` of the local player (issue #10) |
| 16 | UnitLost | 4 | "… verloren" | own unit destroyed |
| 17 | TransporterArrived | 1 | "… angekommen" | not triggered |
| 18–19 | ArtifactLocated / Recovered | 2 / 2 | "… lokalisiert" / "… geborgen" | 18: the first time the player sees an artefact (not those a script gave a player, nor in the first 5 s of a game, nor again in a loaded save that kept it, see Voices below); 19: a unit of the player picks one up (a vehicle, or a building standing on its cell, not an aircraft; an ordinary artefact is taken as soon as it has an effect on the unit, a mission artefact only when the mission script's Artefact event takes it, and then of special type 1 or 2 it gives 20 or 21 instead, of any other type no line at all) |
| 20 | NewAreaLocationFound | 1 | "… neue(s) Gebiet …" | a unit of the player (a vehicle, or a building standing on its cell) takes a mission artefact of special type 1 (the mission script's Artefact event takes it) |
| 21 | EnemyMainBaseLocated | 1 | "Hauptbasis des Feindes lokalisiert" | the first enemy headquarters, base or factory seen, once per enemy; also a mission artefact of special type 2 taken by a unit of the player (as in 20) |
| 22–23 | NewSourceFieldLocated / SourceFieldExploited | 3 / 3 | "… lokalisiert" / "… ausgebeutet" | not triggered |
| 24 | BuildingLost | (none; 4 used) | "Gebäude verloren" | own building destroyed (walls and bridge pieces excluded) |

There is no message for victory or defeat.

## waveloop.inf (structure medium, meaning low)

Plain text, one `wavePath,number,number` per line. A leading `//` disables a line. Every shipped copy (Sounds.wd and Update002–007, identical 29 bytes) holds only

```
//units\s_dd.wav,1.280,0.674
```

That line is disabled, and `units\s_dd.wav` does not exist. In practice the table is empty, so looping is decided by code. The numbers are read as loop start and loop length in seconds (the second value is smaller than the first, so it cannot be an absolute end), but this is unverified. `WaveLoopTable` exposes `Entries` (active) and `DisabledEntries`.

## WAV files (high)

All 1797 waves are canonical RIFF/WAVE: PCM (tag 1), mono, 22050 Hz, 16-bit. The folders are Buildings 11, Expl 73, Message 72, Missiles 2, Sht 24, Special 14, TALK 1554, Units 20, Work 11 and interface 16. Extra chunks: `LIST` in 183 files, `cue ` in 20, `smpl` in 7. Only `Expl\Ex_d_w.wav` defines an actual sampler loop (frames 0–57128).

Godot: `AudioStreamWav.LoadFromBuffer()` accepts them but logs "Unicode parsing error" for files whose `LIST/INFO` text is not UTF-8. Build the stream from the decoded PCM instead:

```csharp
var wave = WaveFile.Parse(fs.Read(SoundLibrary.ResolveWavePath(entry)));
var stream = new AudioStreamWav
{
    Format = AudioStreamWav.FormatEnum.Format16Bits,
    MixRate = wave.SampleRate,
    Stereo = wave.Channels == 2,
    Data = wave.Pcm.ToArray(),
};
// looping engine sounds (SND_*): stream.LoopMode = AudioStreamWav.LoopModeEnum.Forward; LoopEnd = wave.SampleFrames
```

## language.lan (high)

```
0x00  char[4]  "LAN\0"
0x04  int32    version = 1
0x08  int32    count = 3309
then count × { int32 idLength, char[idLength] id (ASCII), int32 valueLength, char[valueLength] value (cp1252) }
```

There are no terminators, no hash table and no padding. The file ends exactly after the last pair. Ids are unique even case-insensitively, and `LanguageFile` looks them up with `OrdinalIgnoreCase`. When an id is missing, `Get(id)` returns the id itself, so gaps stay visible.

- **One language per install.** This copy is German only. Other releases ship a different `language.lan` in their own Language.wd. Some briefing headers stay English even in this German release, e.g. `translateBriefing341b` "From: War Pig 1 (Neo)…". None of the Update*.wd archives (IEO patch) carries a language file: the 3,309 ids are the release's own.
- **Forms of address.** The system and menu texts say "Sie" (`translateMenuEndMissionQuestion` „Wollen Sie das Spiel verlassen?“, `translateExitQuestion`, `translateEndMissionQuestion…`, the EarthNet errors, the ED tutorial). Characters in the narrative pick their own: the UCS processors and ED officers say "Sie", Neo, the LC women and the LC tutorial say "Du"; the two multiplayer chat lines (`translateAllianceMessage`, `translateNetMessagePauseLimitExeeded`) say "Du". The port follows the system texts: "Sie" (see [STYLE.md](../STYLE.md)).
- Briefing headers, 199 of them, are mail-style blocks: 116 × "From:/To:/Subject:" (UCS, ED), 82 × "Versenderin:/Empfängerin:/Themenkomplex:" (LC), one LC "Versenderin:/Empfängerin:" pair; the ED general staff's "von:/an:" lines follow a title and blank lines. `Mission.BriefingHeader` finds the block by its layout (leading "Word:  value" lines), so other releases' labels work too.
- Characters above 0x7F: ä ö ü Ä Ö Ü ß ° ³ ´ §. Line breaks are LF only (no CR).
- Markup in values:
  - `&` marks the accelerator key (`&Beenden`); see `StripAccelerator` and `GetAccelerator`.
  - printf tokens: `%d`×105, `%s`×66, `%02d`, `%dmin`, `%08x`.
  - Positional placeholders `<%0>`..`<%4>` (`<%0>` is the player name in briefings); see `FormatPlaceholders`.
- Oddities: one entry has an empty id and an empty value; the id `transtaleBattleNetWhisper` is misspelled; four other values are empty.
- The 130 distinct `translate*` ids carried as WD entry translation ids (interface names, tile sets, …) all resolve.
- Id families (count): Briefing 150, Goal 105, Failed 90, Accomplished 86, Mission 77, BriefingShort 76, CS 48, PA_TREE 42, PA_STONE 40, NEXTRASH 33, Script 19, Key*/Shortcut* hotkey names, unit and building names (`translateEDUA11`), MainMenu*, GameMenu*, Command*, …

Examples:

| id | value |
|---|---|
| `translateMission111` | Ural |
| `translateMission112` | Antarktis |
| `translateMission113` | Stanford Lab |
| `translateWinterTileSet` | Winter |
| `translateDessertTileSet` (sic) | Wüste |
| `translateEDUA11` | MI 106 Kozak |
| `translateInterfaceED` | ED-Interface |
| `translateMainMenuExit` | &Beenden |
| `translateBuildingPowerPlantNetworkLong` | Netzwerk: %d/%d |
| `translateGoal353a` | Neo eskortieren |
| `translateBriefing362a` | `\nVersenderin:  Sombra Hookier - Defense Managerin Lunar Corp.\nEmpfängerin:  <%0> "THE FANG"\n…` |

## subtitles.txt (structure high, timing medium)

```
//UCS cutscenes
cutscene CS101
{
    PosY 0
    text 0.15,"Heute früh wurde im Kosmodrom der erste Raumtransporter … gestartet."
    text 0.35," "
}
```

- There are 51 cutscene blocks: CS101–117, CS201–217 and CS301–317. CS113, CS213, CS306 and CS313 have subtitles but no video; `CSKilled` has a video but no subtitles.
- `text t,"…"`: `t` is the **fraction of the clip duration**. Every clip starts at 0.10–0.20 and ends at 0.65–0.83, whether it lasts 24 s or 46 s. A blank string clears the subtitle.
- `PosY` is 0 (34 clips) or 1 (17 clips). It is probably the top/bottom position.
- Quoted text can contain a bare `"` (it closes a German „…" quote), so the parser takes the text up to the *last* quote on the line.

## Other-language installs

GOG and Steam also sell the English, French, Polish and other editions; only the German one was available here. What the port does so that every edition works (checked against the German data; the other editions are untested):

- **Ids, not words.** Nothing in the code compares against text from the game data. Former cases, all replaced:
  - the briefing dialog's title and the message log's subject line matched "From:" and "Subject"/"Betreff"/"Temat": now `Mission.BriefingHeader` (layout, above);
  - weapon names were shortened by replacing German adjectives ("Schwerer " → "Schw. "): now only on a German install (`GameAssets.LanguageCode == "de"`), other languages keep the full name and the tiles cut it with "…";
  - HUD lines stitched German grammar around data words („Kein “ + `translateEDBAB`): now whole sentences in the port's own text;
  - the QA driver found menu entries by their German labels, most of them from language.lan ("Zurück", "Spiel starten", "Ja"; now also "Optionen"): it now looks them up with `MenuText.T` like the menu does.
- **Fallbacks.** `MenuText.T(id, fallback)` returns the port's own text when an install lacks an id (or has an empty value). Every fixed id in the game goes through it; `GameAssets.Translate` (the id itself when missing) is left for ids built at run time (entity, research and level names, which fall back to the id, e.g. "EDUA11" or "Skirmish8"). Mission goals whose id is missing show as „Missionsziel“ (their state still shows), missing messages are skipped, missing home-base goals and briefings of the campaign page drop out, and an install without language.lan at all gets an empty table (`LanguageFile.Empty`).
- **Test** (`tests/Earth2150.Mission.Tests/LanguageTests.cs`): scans `game/src` and `src` for every `"translate…"` literal, adds the ids built from patterns (`translateCampaign{ED,UCS,LC}`, `translatePlayerName…`, `translateConstructorSuffixes…`, `translateAIName{Easy,Medium,Hard}{ED,UCS,LC}{1-4}`) and checks each against the install's language.lan: 162 ids, all present in the German file (199 on 2026-10-21, after more of the port's labels were pointed at the original's terms). It found one bug: `translateCampaignTutorialLC` does not exist (the German file has only "Tutorial ED" and "TUTORIAL" for UCS), so the LC tutorial showed the fallback; the campaign page now uses the menu's own `translateGameMenuTutorial` for all three. A second test fails when a fixed id is passed to `.Translate(` in the game instead of `MenuText.T`.
- **Encoding.** `GameEncoding.Detect` picks 1251 when most letters are above 0x7F (Cyrillic), 1250 when at least ten letters unique to Central European languages sit inside words (ł ą ż ź ť ř ě ő; in 1252 these bytes are ³ ¹ ¿ Ÿ ø ì õ or unused), else 1252. The German language.lan has none of them inside words; the test decodes Polish, Czech, Russian, German, French and English samples correctly. (GOG installs also name their language in `goggame-1207661853.info`, "language": "German", but Steam installs do not, so the bytes decide.) `LanguageFile.GuessLanguage()` names the language from common short words (de for this install; the lists were extended for Polish, Russian and French on 2026-10-21, and `LanguageTests` checks Polish cp1250, Russian cp1251, Czech, French, English and German samples). The install's language for the port (`GameAssets.LanguageCode`) is GOG's info file first (`GameInstall.GogLanguage`), then this guess; it picks the automatic UI language and German-only cosmetics, never game logic.
- **Fonts.** The game ships no font files. Menus and HUD use a `SystemFont` (`MenuStyle`, `HudStyle`): Bahnschrift, else Segoe UI, DejaVu Sans, Arial, with system fallback on. Coverage checked with fontTools:

  | Font | German | Polish ł ś ż ą ę ć ń ó | French œ é à ç ê | Czech č ř š ž ě ů | Hungarian ő ű | Cyrillic | ▶ ↺ ⇄ ✓ |
  |---|---|---|---|---|---|---|---|
  | Bahnschrift | yes | yes | yes | yes | yes | yes | no (fallback) |
  | Segoe UI | yes | yes | yes | yes | yes | yes | no (fallback) |
  | DejaVu Sans | yes | yes | yes | yes | yes | yes | yes |
  | Arial | yes | yes | yes | yes | yes | yes | no (fallback) |

  The symbols come from Segoe UI Symbol through Godot's system fallback; unthemed controls (mission panel, game-over banner) use Godot's default Open Sans, which covers Latin Extended and Cyrillic. No theme fallback font is needed.
- **Install detection** (`GameInstall`, `tools/installer/BlueHeatPort.iss`): GOG sells every language edition under the same game id (1207661853) and folder name ("Earth 2150"; "Earth 2150 - Escape from the Blue Planet" is checked too), the executable is `Earth2150.exe` and the archives are the same files, so nothing in the detection is language-specific. Program Files is taken from Windows (`SpecialFolder.ProgramFilesX86`, `{commonpf32}`), not assumed on C:; its folder name is the same in every Windows language (Explorer only shows it translated). The installer's German texts now say "Sie" like the German Inno Setup messages.
- **`--lang-test=upper`** (debug, `RunFlags`): every language.lan value is upper-cased when it is parsed (`LanguageFile.TestTransform`; printf tokens and `<%N>` stay intact), so hidden captures show at a glance which texts come from the game data. On the main pages this shows: menu entries Skirmish, Multiplayer, Spiel laden, Optionen, Beenden, Credits, Zurück, Spiel starten, the campaign names, campaign mission names and briefings (skirmish map names are the LND files' own and stay as they are), AI commander names, the options rows Lautstärke, Musik, Soundeffekte, Sprachausgabe, Interface, Basismeldungen, Scrollgeschwindigkeit and the levels Niedrig/Mittel/Hoch, the HUD's command names, tab titles, entity and research names, the designer's labels and the debriefing's statistics; everything else is the port's own German.
- **The port's own texts** follow Optionen › Spiel › „Sprache der Oberfläche“ (Automatisch, Deutsch, English, Français, Polski, Русский; `Core.UiText`, tables `game/i18n/<code>.po`; see [ROADMAP.md](../ROADMAP.md), "UI languages", and [STYLE.md](../STYLE.md#languages)). The default „Automatisch“ follows the install: GOG's info file, else language.lan's words, else the system's language; a language the port has no table for becomes English. So each of GOG's five editions starts with menus in its own language next to the install's own texts. Numbers follow the UI language (`UiText.Number`, `UiText.F`, `UiText.P`: German „20.000“ and „1,5“, English "20,000" and "1.5", French, Polish and Russian „20 000“ and „1,5“). Bahnschrift has no U+202F (narrow no-break space, French's preferred thousands separator), so the port uses U+00A0, which every UI font has. `--ui-lang=de|en|fr|pl|ru|auto` forces the UI language for a run.
- **Open:** other UI languages (Czech, Italian, Spanish, Hungarian editions exist outside GOG): see "Adding a language" in [STYLE.md](../STYLE.md#adding-a-language).

## Credits.txt (high)

`group TITLE` followed by `{ one line per name }`. Empty groups (`- INTRO -`) act as headings, and `-` lines are spacers. There are 41 groups and 128 lines.

## Interface skins (.int high, .dat header high, .dat body low)

`Interface\*.int` holds three lines naming the dialog skin, the cursor sheet and the compass texture. The WD entry's translation id is the option-menu label.

| File | Label (lan) | Dialogs | Cursors | Compass |
|---|---|---|---|---|
| Interface.int | (id `Interface`) | dialogs.dat | CursorsED.tex | compassLC.tex |
| InterfaceED / LC / UCS | ED/LC/UCS-Interface | dialogsED/LC/UCS.dat | Cursors{ED,LC,UCS} | compass{ED,LC,UCSb} |
| Interface{ED,LC,UCS}solid | …-Interface solid | dialogs{EDs,LCs,UCSs}.dat | same | compass{ED,LC,UCS} |

`Interface\dialogs*.dat` files are compressed WD entries with resource type `0x01004649` (bytes `49 46 00 01`, "IF" v1?). They are 29–34 KB each. Decoded header:

```
u16 refWidth=640, u16 refHeight=480, f32 scaleX=1.0, f32 scaleY=1.0
textures: (u8 len, chars)* u8 0     dial64ed, dial32ed[, dialT32eds]   → Interface\*.tex
sounds:   (u8 len, chars)* u8 0     moveInED, moveOutED, ButtonMM, CheckMM → Wave22kH\interface\*.wav
fonts:    { u8 len, face, i16 height, i16 weight, u8 style(0), i8 shadowDx, i8 shadowDy,
            u32 colour, u32 shadowColour }*  u8 0xFF
```

- Fonts are always Arial, at 10/12/14/16 px and GDI weight 400 or 700, with 3–6 fonts per skin.
- Colours read as 0xAARRGGBB: white text with a black shadow at (1,1), translucent faction tints in the solid variants (UCS `#80269CCD`, LC `#90CCC0B8`), and green `#D000FF00` in the generic skin.
- **Body (not decoded):** it starts with a nearly identical block in all files: 7 bytes (zero, except `00 50` in dialogsED/LC), then `u8 0x0F`, `u32 0xFFFFFFFF`, `u32 0`, `u16 12`, `u16 3`, `u32 10`, and an 11-step easing table 0,19,36,51,64,75,84,91,96,99,100 (u32 each), presumably the slide-in animation. After that come per-control records: u16 ids (e.g. 0x0246, 0x0247), then 9-slice frames given as u16 pixel rectangles into the dialog textures, separated by `FFFF`.
- The files contain no strings or menu layout. Menus are built by the executable and take their captions from language.lan. For the remake, these skins are only a style reference (fonts, colours, frame textures). A Godot `Theme` built from the `.tex` frames and these fonts reproduces the look.

Other `Interface\*.tex` files are compass*, Cursors*, DefBanner, dial*/DIALT*, legend1–8, logo{ED,LC,UCS}[64] and SIDECOLS (decoded by the existing `TexFile`).

## In-game clock and screen info ("Bildschirminfos")

What the original HUD showed about time, read from `Earth2150.exe` (string cross-references and the code around them, decoded by hand), `language.lan` and the scripts (`eco_disasm.py --pseudo`). Tags: **[V]** read from the code, data or scripts; **[H]** consistent evidence; **[M]** inferred. Addresses are virtual addresses in the GOG 2.9 executable.

- **The option** "Bildschirminfos" (`translateOptionAdditionalInfo`) chose `Keine`, `Uhr` or `Temperatur`. Clock and temperature share one text line: setting one clears the other (setters at 0x4911F0 and 0x4912C0). The clock flag (0x7456FC) is 1 in the data section, so **the clock was on by default** [V].
- **Format:** `translateClockTimeAM` "%02d:%02d AM" and `translateClockTimePM` "%02d:%02d PM", also in the German install. The formatter (0x48F220) prints hours 0–11 as they are with AM (midnight is "00:mm AM"), 12 as "12:mm PM" and 13–23 as 1–11 PM [V].
- **Source and steps** (0x47EAAC): the world tick counter (0x767A50, +1 per game tick) masked to its low 14 bits gives the time of day, minutes = t × 1440 / 16383, hour = minutes / 60. The line is redrawn only when the hour or the tens of minutes change, and the minutes are floored to 10, so it reads "09:20 AM", then "09:30 AM" [V]. **One day is 16,384 ticks**, 819 s or about 13 min 39 s at the normal 20 ticks per second, and one hour about 34 s [V for the ticks, H for the seconds].
- **Start time:** a new game sets the counter to 0x1800 = 6,144 ticks = **09:00** (four places); one path sets 0x2000 = 12:00, its purpose not identified [V for the values, M for the noon path].
- **`SetTime(dayTick)`** (script native at 0x572A10, which calls 0x469930) sets the time of day to dayTick × 64 ticks, so the unit is 1/256 of a day; an earlier time moves to the next day. `SetTime(100)` in CampaignED and the tutorials is 09:22. The editor's "Tageszeit: Morgen/Mittag/Abend/Nacht" shortcuts call it with 65, 128, 193 and 0 (06:05, 12:00, 18:05, 00:00) [V].
- **The panel:** one three-line text panel (control ids 0x2110–0x2112, created at 0x652020). Line 1 shows the clock or the temperature ("Temp: %d C", `translateTemperatureFormat`); line 2 the wind ("Wind: %d m/s" plus `translateWindDirection*` N, NO, O, SO, S, SW, W, NW) while there is wind; line 3 "PAUSE" (`translatePauseMode`) [V for the lines, H for "while there is wind"]. The layout code places it relative to the minimap or the selection panel and the bottom interface bar, depending on the interface layout flags; the exact screen position was not decoded [M].
- **No mission timer:** nothing shows the elapsed game time in the HUD. The only time formats besides the clock are the save list's (`translateSaveLoadMinSecFormat` "%02d:%02d", `translateSaveLoadHourMinSecFormat`) and research and build times [H].
- **Campaign countdown:** each home base script runs `SetConsoleText("translateCampaign{ED,LC,UCS}RemainingTime", (3000000 - GetMissionTime()) / 16383)` every 600 ticks: "Verbleibende Tage: 183" at the start for ED and LC, and "Countdown: 183 Tage" for UCS. The 3,000,000 ticks are the 20 progress reports of 150,000 ticks; ED and UCS lose the campaign at the next one (3,150,000 ticks), LC never does (see [LC campaign](../roadmap/campaign-lc.md#end-of-the-campaign)). In the original the base world ran for the whole campaign, so its mission time was the campaign time [V].
- **Mission countdowns** count days the same way, at 16,383 ticks a day and `× 24 / 16383` for the hours:
  - UCS 112: "Evakuierung in <%0> T <%1> STD" (2 days = 32,766 ticks);
  - ED 262: "Zeit bis Abschuß: … T … Std" (48,000 ticks);
  - LC 334: "Angriff der ED in: … T … STD" (an hourly timer of 16383 / 24 ticks);
  - LC 354: "Verbleibende Zeit: <%0>".

  All four are console lines [V].
- **No clock graphics:** neither `Interface.wd` nor `InterfaceEx.wd` holds a clock face, digit strip or day/night indicator. They contain compasses, cursors, dialog frames, legends, logos and menu backgrounds, so the clock was plain text in the dialog font [V].
- **Day/night:** the lighting variables `Graph.Ambient0..5`, `Graph.Diffuse0..5` and `Graph.Fog.*0..5` have six keys over the same 16,384-tick day: step = ((tick + 43) mod 16384) × 516 / 16384 truncated to a whole step (the sum is masked before it is scaled), a key every 86 steps, after key 5 comes key 0 again (0x5CFF70), so key *k* falls about 4 minutes before 4 × *k* o'clock: key 3, the brightest, at noon, key 4 at 16:00, key 5 (the warm dusk) at 20:00 [V]. Their values: [ECO.md](ECO.md#weather-time-and-season-natives) (`Ambient`, `Diffuse`) and, for `Fog.*`, the `keys` table of `EnvironmentController.GroundFog` in the port's code ([rendering.md](../roadmap/rendering.md) "ground fog" describes the curve) [V].

The remake (`game/src/UI/HudClock.cs`) shows this in the top bar after the credits, the power and the buttons for pause and game speed:
- **Clock:** the original's text and steps, from the language file, so other-language installs bring their own format. It reads the remake's day/night cycle (`EnvironmentController.Hour`), with a small dial: hands at the time, the face amber by day and blue by night. With the cycle off, the fixed hour is shown dimmed.
- **Game time** since the start of the level.
- **Countdown:** in campaign missions started from the campaign page, the home base's line with the same formula, counting the campaign time as the missions played before plus this one.

The remake's day lasts as long as the option Tageslänge says in a single-player game (default since 2026-12-02: the original's 13 min 39 s; before, 24 min; a network game takes the host's length from its setup) and a new game starts at the original's 09:00 (a fresh campaign base at 12:00, before its script's `SetTime`; a carried base keeps its clock). Mission-script `SetTime(n)` sets the clock to n / 256 of a day.

## Music (`Music\`, loose files)

There are 30 tracks, all **MPEG-1 Audio Layer II, 44.1 kHz stereo, 160 kbit/s**. The extensions are `.MP2`/`.mp2` in mixed case. `MediaCatalog.ScanMusic` classifies them by name:

| Faction | Menu | Ambient | Day | Night | War | Statistics |
|---|---|---|---|---|---|---|
| none | `Main` | | | | | |
| ED / LC / UCS | `MAIN<f>` | `<f>AMB` | `<f>DAY_1,_2` | `<f>night_1,_2` | `<f>WAR_1.._3` | `<f>stat` |

The day and night tracks run 138–165 s, war 56–72 s and the others 76–105 s.

**Godot cannot play them.** In 4.7.1, `AudioStreamMP3` reports "Failed to decode mp3 file" on the MP2 data and returns length 0. Its bundled minimp3 is evidently built for Layer III only. The same audio re-encoded to MP3 or Ogg Vorbis loads fine.

## Video (`Video\*.wd1`, loose files)

The `.wd1` extension hides two ordinary containers (detect them with `MediaCatalog.Detect`):

| Clips | Container | Video | Audio |
|---|---|---|---|
| 52: CS1xx/2xx/3xx, CSKilled, credits, VideoED/LC/UCS | MPEG-1 program stream, sector padded | mpeg1video 256×192, 30 fps, ~634 kbit/s | MP2 44.1 kHz stereo 112 kbit/s |
| intro1 (7.9 s, 15 fps), intro3 (101 s), OutroED, OutroLost, OutroUCS | AVI | Cinepak 640×300, 24 fps | PCM s16le 44.1 kHz stereo |
| OutroLC | AVI | **Microsoft Video 1** 640×300, 24 fps | PCM s16le 44.1 kHz stereo |

Godot plays only Ogg Theora (`VideoStreamTheora`), so none of these play natively.

## Godot playback plan

1. **Sound effects and voices (no conversion):** read the waves from Wave22kH.wd at runtime through `SoundLibrary`/`WaveFile` and build `AudioStreamWav` streams from the PCM (snippet above). Cache them per wave path. Use `AudioStreamPlayer3D` for world events (EXP/SHT/SND/TALK) and a 2D player for messages (EDM/LCM/UCM) and UI sounds. Apply `SoundPackEntry.Gain` as linear volume. `SND_*` engine and work sounds need forward looping set in code, since waveloop.inf is empty.
2. **Music and video: a one-time transcode into the user data dir.** It is verified end to end: ffmpeg 8.1.1 (installed via winget on this machine) turned CS101.wd1 into Theora+Vorbis `.ogv`, and Godot 4.7.1 played it (`VideoStreamPlayer`: length 35.24 s, 256×192 texture). `Main.mp2` → `.ogg` loads as `AudioStreamOggVorbis` (76.15 s).
   ```
   ffmpeg -i Video\CS101.wd1   -c:v libtheora -q:v 7 -g 1 -pix_fmt yuv420p -c:a libvorbis -q:a 4  user://media_cache/video/CS101.ogv
   ffmpeg -i Music\EDDAY_1.MP2 -vn -c:a libvorbis -q:a 5                                        user://media_cache/music/EDDAY_1.ogg
   ```
   **`-g 1` (keyframes only) is required with current ffmpeg builds.** The libtheora encoder in ffmpeg 8.1.1 writes corrupt inter frames, even for the synthetic `testsrc2` pattern. ffmpeg's own decoder reports "error in unpack_block_qpis" and "Coefficient index overflow", and Godot shows the damage as stale or colored 16×16 blocks. `-speed_level` and bitrate modes only reduce the damage. All-intra streams decode cleanly in both. They cost about 2× the size: CS101 is 7.1 MB (source 3.4 MB), intro3 is 54 MB (source 139 MB), and the whole set is roughly 400 MB.
   Measured conversion speed, from a test before `-g 1`: CS102 (32 s) took 2.2 s, OutroLC (31 s) took 7.8 s, and EDDAY_1 (157 s) took 2.6 s. The whole set takes a few minutes. Run the conversion as a background job on request (e.g. a "prepare media" button). Never write into the install dir.
3. **No-ffmpeg fallback:** the game must still run without ffmpeg, minus music and videos. Show a hint and skip cutscenes.
4. **Longer term (removes the external tool):** decode in managed code.
   - MP2 audio: NLayer (MIT, a managed MPEG 1/2 Layer I–III decoder) or a ~600-line Layer II decoder, feeding `AudioStreamGenerator` or a cached PCM `AudioStreamWav`.
   - MPEG-1 video: port pl_mpeg (MIT, a single-file MPEG-1 PS video + MP2 decoder).
   - Cinepak and MS Video 1 are small codecs and are only needed for the 6 intro/outro AVIs.
5. **Subtitles:** draw a `Label` over the `VideoStreamPlayer` and show `SubtitleFile.Find(name).TextAt(player.StreamPosition / player.GetStreamLength())`. Place it top or bottom according to `PosY`.

## Open questions

- WPK volume vs. weight: is the per-entry int definitely volume? A runtime test against the original engine would settle it.
- TALK groups 1/2/3 are louder takes of the same lines. What makes the engine pick one (damage, stress, repeated clicks)? Is category 7 really the unused `FreeWay` line?
- `PLAYERTALKPACKDELAYS`: are the values seconds, and what does message 24 use?
- waveloop.inf: confirm what the two numbers mean, and how looping sounds (SND_*) are actually looped by the engine.
- Subtitle `PosY` 0/1 placement and whether `t` really is a fraction of the clip (it fits every clip, but the original renderer was not observed).
- `.dat` body: full widget record layout. Only needed if the original menus should be reproduced pixel-exactly.
- EDM/LCM/UCM 1–24: which slots the original engine actually fires, and when. The meaning of each slot is settled (see the voice tables), but transporters and resource fields have no trigger in the remake yet.

## Godot integration (`game/src/Audio/`, namespace `Earth2150.Audio`)

| Type | Role |
|---|---|
| `AudioBuses` | Creates the bus layout in code (Master > Music, Effects, Voice, Ui) and provides linear volume get/set. |
| `AudioService : Node` | Singleton (`AudioService.Instance`) that plays WPK sound events. It lazily loads `SoundLibrary` and `LanguageFile` through `GameAssets.RequireFiles()` and caches `AudioStreamWav`s built from `WaveFile.Pcm`, which avoids the LoadFromBuffer warnings. |
| `MusicPlayer : Node` | Plays the converted soundtrack by faction and `MusicMood`, with crossfades. It stays silent and logs once while nothing is converted. |
| `MediaConverter : Node` | Runs the ffmpeg conversion described above, only when `StartConversion()` is called. |
| `MediaCache` | Resolves cache paths (`user://media_cache/{music,video}`, or `--media-cache=DIR`) and keeps the source catalog of `Music\` and `Video\`. |
| `CutscenePlayer : Control` | Full-screen `.ogv` playback with subtitles and Esc/click skip. |
| `VoiceCatalog` | Resolves the voice tables from the rules: `VoiceOf(typeId)` gives the unit's `UnitVoice` (pack per `UnitVoiceEvent`), `AdvisorPack(faction, AdvisorEvent)` gives the EDM/UCM/LCM pack, and `AdvisorDelaySeconds(e)` gives the repeat interval. |
| `VoicePresenter : Node` | Unit responses and advisor messages for the local player. Main.SetupGameplay creates it. |

**Sound API**
- `PlayAt(pack, position, group = -1)`: positional sound from a pool of 32 `AudioStreamPlayer3D`. It allows at most 4 copies of one event; a further request restarts the oldest copy.
- `PlayUi(packOrInterfaceSound)`: accepts a pack name or an `interface\*.wav` name such as `ButtonED` or `moveInLC`.
- `PlayVoice(pack)`: never overlaps. It allows at most 2 queued lines and drops a repeat of the event that is playing or queued.
- `AttachLoop(node, "SND_…", at: position)`: attaches a looping engine or work sound to a node, at its origin or at a world position.
- Other members: `StopVoices`, `CurrentVoice` and `QueuedVoices` (the voice line playing and the number waiting), `StopAll`, `Translate`, the `Master/Music/Effects/Voice/UiVolume` properties, and `GetStream(wavePath, loop)`.
- Picks use `System.Random` (presentation only) and only choose waves that exist.

**Voices** (`VoicePresenter`; everything goes through `PlayVoice`, so the Voice bus volume applies)
- One unit speaks for a group. The presenter picks the most common voice set that has a line for the event (combat sets before civil ones), and that set's unit with the lowest id. Every unit of a set has the same speaker. The variant group follows the speaker's health: above 60 % group 1, above 30 % group 2, below that group 3.
- SELECTED plays when own mobile units are added to the selection or the same selection is picked again. Box selection reports once, on release, and removals stay silent. There is at least 0.6 s between two SELECTED lines.
- MOVING, ATTACK and COMMAND answer the orders raised by `SelectionController.OrderIssued`, which covers both right-click orders and the HUD's (`SelectionController.IssueOrder`). Move gives MOVING, attack and attack-move give ATTACK, and stop, harvest and building orders give COMMAND. Orders are throttled to 0.25 s.
- ENEMY plays when an enemy unit enters the local player's sight (`SimWorld.IsVisibleTo`), or comes back after 60 s out of sight. The nearest own unit that sees it reports it, at most every 20 s.
- HELP plays when a hit takes a unit below 35 % health, or the unit loses 30 % within 5 s. A unit asks again after 30 s at the earliest, and any unit after 8 s.
- A new unit line cuts an older unit line. Acknowledgements (SELECTED, orders) are dropped while an advisor line plays or waits. Reports (ENEMY, HELP) and advisor lines queue (`PlayVoice` keeps at most 2 waiting).
- Advisor messages follow the triggers and repeat intervals in the table above. For a lasting shortage (power, a factory waiting for credits), the message comes at the onset and then every 3 × its interval. Attacks on the base, on a lone building and on the space port are three messages, each with its own attack and interval (60, 60 and 30 s). A new attack is announced even on the screen, but only if the interval of its message is already over when it begins. An ongoing one (hits with the same message less than 15 s apart) is announced again after the interval, and only while the player does not see the building (off screen, or the other layer is shown); this condition is the port's own. The first 5 s of a game count as its starting state. Units, buildings and power are not reported then. A save keeps what the player had seen, in a campaign mission of both worlds: after loading, main bases and artefacts are not reported again, and for enemy units the 60 s out of sight go on. For a save from before this was kept, one that replays differently in this build (its ids may no longer be the same units and artefacts), or one loaded as another player (`--player`), what is in sight in the world shown when it is loaded counts as seen. Both are the port's rules; what the original does has not been read.
- German HUD lines (`GameHud.Toast`) appear where the HUD shows none of its own: "Unsere Basis wird angegriffen!", "Gebäude wird angegriffen: X", "Raumhafen wird angegriffen!", "Einheit fertig: X", "Einheit verloren: X", "Gebäude verloren: X", "Energie knapp: a / b", "Zu wenig Credits: X wartet" and "Feindliche Hauptbasis entdeckt". The original has no strings for these.
- Platoon events (`PlatoonCreated`, `PlatoonDisbanded`, `PlatoonLost`, issue #10) are announced for the local player only, with the advisor lines 13-15 of the table above, and a German HUD line "Zug gebildet / aufgelöst / verloren: Zug N" (the original has no strings for these). When a whole platoon is lost, the "Einheit verloren" line for its last member is dropped. The computer players' platoons stay silent.
- Missions: briefings and message boxes from the mission script hold the advisor for 8 s (`HoldAdvisor(seconds)`, which future scripted speech can also call). The HUD lines still show. When the local player wins or loses, the voices stop.
- Space goes through the places of the last three alerts (attack, loss, sighting, an artefact or a located base), with the stepping of the original's `translateShortcutShowLastTalkEvent` (`game/src/Audio/AlertPlaces.cs`). Read in `Earth2150.exe`:
  - every advisor or unit line with a place puts it into a ring of three that belongs to the player (0x473420); a place equal to the newest one is skipped;
  - a place is forgotten 30 seconds of running play after its alert: 0x473420 sets the counter to 30 times the game rate of that moment (0x740F20, 5 to 50 ticks per real second), and 0x46DF20 runs it down each tick; the counter is set once, so a later change of the game rate changes the real time left, as in the original. A pause stops it. The port counts the same ticks at the rate of the alert (`GameClock.TicksPerRealSecond`; a replay counts at the default rate whatever its own playback speed, and so does a network game: the port has no speed change there, where the original changed the speed for everyone). The rate may change between two alerts, so the newest place can be forgotten before an older one; Space then does nothing (0x485C70 returns at once when the newest slot is empty);
  - the first press shows the newest place, each further press the one before it, round after three and past empty slots (0x485C70). The presses start again at the newest place when it differs from the one they started at (a new alert elsewhere); moving the camera does not;
  - the camera changes to the place's world and to its layer, surface or tunnels;
  - the original keeps the ring in its save games (load 0x46BFA0, save 0x46C6E0). The port does not: a loaded game starts with no places. The port's ring belongs to the running level, not to the player: it also starts empty with every new level (base to mission and back);
  - the stepping is the original's, but the lines that have a place differ in part. In the original these lines (numbers of the table above) have one: 1-3 (0x40D880), 4 and 17 (0x557AC0), 7 and 8 with the building's place (0x410840), 11 with the factory's place (0x425750), 13 (0x4C25A0), 16 and 24 (0x40D6E0), 18 and 19 (0x416A70, 0x416710), 22 and 23 (0x410890, 0x423730); 20 and 21 have none. In the port 7 and 11 have none, 20 and 21 have one, and of the rest 4, 8, 17, 22 and 23 are not triggered;
  - when such a line is due differs too. In the original an attack on a building (1-3) repeats by the line's interval alone, whether the player sees the building or not (0x40D880, 0x4CB510, 0x54FAB0); in the port an attack the player keeps watching is not announced again, so its place is forgotten after 30 seconds. The original calls for help (the HELP line, number 5 counted from 0) at any hit on a unit, limited by the line's interval (0x40D880, 0x54FA70); the port only at heavy damage (see HELP above). The original's intervals are seconds of running play (ticks divided by the game rate 0x740F20), the port's are seconds at the default rate, so at another game speed the port's lines repeat at another pace. Which of 1 and 2 a building gets differs as well: in the original the building's type decides (0x42EA00: base, factory, water base and the base for resource transporters get 1), in the port its neighbours (see the table);
  - in a campaign game the world not shown is reported by `CampaignWorlds`, not `VoicePresenter`: only attacks on and losses of own units and buildings have a place there, at most one per world every 400 ticks. The original stores the place of every due advisor line that has one (list above), whichever world is shown (0x4CB510 passes the line to the record of the world shown). Its unit lines (sightings, calls for help) have a place only in the world shown, as in the port: 0x410720 and 0x4C2310 return before 0x4CB3D0 when the interface does not show that world (0x4C8260 reads the link that 0x47D650 sets). So an attack on a unit of the world not shown has a place only in the port.
- Static toggles for the options page: `VoicePresenter.UnitVoicesEnabled` and `VoicePresenter.AdvisorEnabled`.
- Debug: `--voice-log` prints every decision as a `VOICE` line. `--voice-demo` (use it with `--ai=off`) plays a scripted minute and then quits. It selects and orders units, produces, researches, brings enemies into sight and into the base, destroys the power plants, runs out of credits and holds the advisor. Verified on Summer Bay for all three factions (`--player=0` ED, `1` UCS, default `3` LC), and on mission !111 for the hold.

**Listener model** (1 world unit = 1 terrain cell; the camera zooms 3–320):
- When `ListenerFocus` is set to the camera rig, an `AudioListener3D` sits on the view ray, at most 20 units from the focus. The screen centre is therefore audible at every zoom, and panning follows the screen.
- Attenuation is inverse-distance, with `UnitSize` 10 (full volume within 10 units, −6 dB at 20) and `MaxDistance` 120.
- Beyond a camera distance of 40, both values grow with zoom (×1..×5). Zooming out also adds up to −6 dB, and sounds farther than the max distance are culled before playing.

**Media cache**
- `--no-save` blocks writes to user://. For tests, pass `--media-cache=DIR` (allowed even with `--no-save`) or set `MediaCache.Directory`.
- ffmpeg is looked up via `--ffmpeg=PATH`, `EARTH2150_FFMPEG`, `PATH`, winget (`%LOCALAPPDATA%\Microsoft\WinGet\Links` and `Packages\*FFmpeg*`), scoop, chocolatey and `C:\ffmpeg\bin`.
- Conversion runs up to 4 ffmpeg processes at a time, without windows and at below-normal priority. Output goes to `*.part` and is renamed on success, and files newer than their source are skipped.
- Events (`ProgressChanged`, `FileFinished`, `Completed`) arrive on the main thread.

**Cutscenes**
- `CutscenePlayer.Play("CS101")` letterboxes the clip using its texture aspect ratio (4:3 CS clips, 2.13:1 AVIs).
- Which clip plays when (campaign intros, chapter videos, mission videos, outros, research news) is listed in [ECO.md](ECO.md#videos). The campaign flow plays them with `game/src/Campaign/CutsceneSequence.cs` and skips clips that are not converted.
- It shows `SubtitleFile` cues at `StreamPosition / length` and emits `Finished(bool skipped)`. If the clip is not converted it emits this immediately, so the caller can carry on.
- Input is ignored under `--capture`. The player runs while the tree is paused.

**Verified** in a scratch copy of the project (Godot 4.7.1, `--no-save --media-cache=<scratch>`):
- Sound calls behave as specified: culling, the same-event limit, voice queue and dedupe, and UI interface waves all work.
- `--no-save` refuses the user:// cache.
- Main, CS101 and intro1 converted (2–3 s each) and are skipped on a second run.
- MusicPlayer played Main.ogg.
- CS101 played with the first subtitle at 5.34 s (= 0.15 × 35.24 s). Hidden movie-writer frames of CS101 (4:3, subtitle) and intro1 (letterboxed) are clean.
- The 6 "ObjectDB instances leaked" warnings appear only when quitting while audio still plays. Godot frees playbacks on the audio thread; stopping audio a few frames before quitting removes them.
