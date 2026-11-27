# Polish UI texts: glossary and decisions

The port's own texts in Polish: `game/i18n/pl.po` (msgid: the German source text, msgstr: Polish; mechanism, tests and
the German/English rules in [STYLE.md](../STYLE.md)). The German text is the source; the English table (`en.po`) was
the second reference, and where the two differ the German wins. Texts of the original game (language.lan, briefings,
unit names) come from the install and are not in this file: with a Polish install the game's own Polish terms sit next
to these, with another install they stay in that language (lan terms such as „Optionen“, „Karte“ or „Project MARS“
then show up in German next to the Polish texts).

## Form of address

- **Buttons and menu actions: imperative, 2nd person singular**, as Polish software and game UIs do (Windows, Polish
  game localisations): „Zapisz grę”, „Wczytaj”, „Rozpocznij misję”, „Zmień klawisze…”, „Anuluj”, „Zamknij”.
- **Hints and tooltips: imperative too**, where the German uses the infinitive: „Kliknij pole, potem naciśnij
  klawisz”, „LPM: umieść”, „Wpisz nazwę.”, „Wskaż folder, w którym znajduje się plik Earth2150.exe.” A Polish
  infinitive instruction („Kliknąć pole…”) reads like an official notice, not like a game.
- **Sentences that speak to the player: 2nd person singular** („Czy chcesz opuścić grę?”, „W tym czasie możesz grać
  dalej.”, „Doprowadź bohatera na lądowisko”). The German "Sie" has no usable Polish counterpart in a UI (Pan/Pani is
  never used there); pronouns are lower case („twoje”, not „Twoje”). The player's own row in the lobby: „(ty)”.
- **Messages and statuses avoid grammatical gender**: impersonal forms for toasts and results („Utracono jednostkę:
  {0}”, „Ukończono: {0}”, „Nie można wczytać zapisu.”, „Zapisano projekt: {0}”), the 3rd person present for unit
  activities („Jedzie do rafinerii”, „Atakuje”, „Naprawia: {0}”), nouns where an adjective would need a gender („W
  gotowości” for „Bereit”, „Paraliż” for „Gelähmt”, „Brak uszkodzeń” for „Nicht beschädigt”), and „Gracz {0} opuścił
  grę” (the noun „gracz” carries the agreement, not the player's name).
- **Command tiles and key-binding rows are nouns** („Atak”, „Wydobycie”, „Budowa”, „Naprawa”, „Przeładowanie”,
  „Zbiórka”, „Obrót w lewo”, „Przybliżenie”, „Szybki zapis”): they name actions in a list, and several msgids are shared
  between a tile, a key-binding row and a status line („Przeładowanie 24 s”).

## Typography

- **Quotation marks** „…” (U+201E, U+201D) for option, button, file and folder names inside a sentence: „Wył.” i
  „Tylko minimapa” nie działają w grze sieciowej. Never straight quotes, never the German closing “.
- **Ellipsis** "…" (U+2026) attached to the word, no space: „Zmień klawisze…”, „Naciśnij klawisz…”, „Trwa
  konwersja…”, „Łączenie z {0}…”.
- **Lower case after a colon** (Polish rule), also before a whole clause: „Twarda skała: tu nie można kopać”, „Wył.:
  oryginalne tekstury.”, „Powtórz misję albo przyjmij porażkę: kampania toczy się wtedy dalej…”.
- **Percent without a space**: „100%”, „W budowie – {0:0}%”, „Pancerz: %d%%” (the common Polish usage).
- **Numbers written in the text**: a no-break space U+00A0 as the thousands separator („16 384 ticki”); four digits
  without one („5000 kredytów”). Numbers filled in by the code follow `UiText.Culture` for Polish („20 000”, „1,5”).
- **Dates** in the save list: `dd.MM.yyyy HH:mm` („21.10.2026 14:30”), as the German.
- **„&” in section names becomes „i”**: „Sterowanie i interfejs”, „Świat i pogoda”, „Muzyka i filmy”, „Reflektory i
  światła”. Menu paths keep „›”: „Opcje › Muzyka i filmy”.
- **Case**: sentence case for labels, buttons and tooltips; headings the German writes in capitals stay in capitals
  with diacritics („ROZDZIAŁ 2”, „MISJA NIEUDANA”, „BAZA GŁÓWNA WROGA”).
- Separators as in German: en dash with spaces for an aside, the middle dot with spaces in status lines, „×” for sizes
  and counts. Full stops as in German: tooltips and descriptions are sentences with a full stop; toasts, buttons and
  status lines have none.
- **Abbreviations** with a full stop: „wł.” / „wył.” (on/off values), „zas.” (zasięg, the German „RW”), „Obr.”
  (obrażenia), „Prędk.” (prędkość), „Autonapr.” (tile), „maks.”, „ok.”, „np.”, „Temp.”.
- Command-line metasyntax: ORDNER → FOLDER, PFAD → ŚCIEŻKA („--media-cache=FOLDER”, „--ffmpeg=ŚCIEŻKA”).

## Plural

`Plural-Forms: nplurals=3; plural=(n==1 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);`:
`msgstr[0]` for 1, `msgstr[1]` for 2–4, 22–24, 32–34 … (not 12–14), `msgstr[2]` for 0, 5–21, 25–31 … („1 misja”,
„22 misje”, „30 misji”). All 39 plural entries have three forms.

- **„{0} von {1} Dateien“ texts**: the code passes the total as the count; Polish says „z” + genitive, so the forms are
  „z 1 pliku” / „z {1} plików” / „z {1} plików” (genitive plural after the preposition for every total above 1).
- **„{0}/{1} Missionen erfüllt“ lines** keep a label form in all three forms („Wykonane misje: {0}/{1}”): the count is
  the total, but an adjective would describe the missions done. Same for „Abgeschlossen / Gescheitert · {0}/{1}”.
- **Masculine-personal nouns** take the genitive with 2–4 as well: „2 graczy”, „3 ludzi” („dwóch graczy”).
- **Texts with a number but no plural entry** avoid agreement with a label form: „Zaznaczono: {0}” („{0}
  ausgewählt“), „Zbadano: {0} / {1}”, „Jednostki: %d/%d”, „ticki: {0}”, „Pozostałe dni: <%0>”.

## Glossary

| Concept | German | Polish | Note |
|---|---|---|---|
| settings page | Optionen | Opcje | |
| option sections | Spiel, Spielablauf, Grafik, Audio, Bedienung (tabs); Lautstärke, Welt & Wetter, Musik & Videos (headings) | Gra, Rozgrywka, Grafika, Dźwięk, Sterowanie; Głośność, Świat i pogoda, Muzyka i filmy | „i” instead of „&” |
| key bindings | Tastenbelegung; Tasten ändern … | Przypisanie klawiszy; Zmień klawisze… | |
| user interface | Oberfläche; Interface (volume row) | interfejs; Rozmiar / Język interfejsu; Interfejs | |
| network play / a network game | Multiplayer / Netzwerkspiel | Gra wieloosobowa / gra sieciowa | |
| host / guest / lobby / chat | Host / Gast / Lobby / Chat | host / gość / lobby / czat | |
| single game against the computer | Skirmish; Einzelspieler | Potyczka; Gra jednoosobowa | „Bitwa” is the menu backdrop's battle (Gefecht) |
| campaign | Kampagne; Projekt EXODUS, Project MARS, Projekt KATHARSIS | Kampania; Projekt EXODUS, Projekt MARS, Projekt KATHARSIS | |
| platoon | Zug (Züge); Linie, Quadrat; Normal, Defensiv; Verfolgen, Halten | pluton (plutony); linia, kwadrat; normalny, obronny; ściganie, utrzymanie | nie „grupa” (Ctrl+1…0); check with a Polish install |
| faction | Rasse; ED, UCS, LC, Eurasian Dynasty … | Frakcja; names kept in English | as in German |
| home base | Hauptbasis | baza główna | the enemy's: baza główna wroga |
| mission area | Einsatzgebiet | obszar misji | |
| the two worlds | Welt; wechseln | świat; przełączać / przejść | „oba światy działają dalej” |
| briefing / goals | Einsatzbesprechung / Ziele, Missionsziel | Odprawa / Cele, cel misji | |
| accomplished / failed / available / locked | erfüllt / gescheitert / verfügbar / gesperrt | wykonana / nieudana / dostępna / zablokowana | feminine: misja; a failed campaign: przegrana |
| save, load | Spiel speichern, Spiel laden, Spielstand | Zapisz grę, Wczytaj grę, zapis (gry) | |
| quick save | Schnellspeicherung; Schnellspeichern, Schnellladen | szybki zapis; Szybki zapis, Szybkie wczytanie | |
| replay / recording | Wiederholung, Wiederholungen; Aufzeichnung | powtórka, Powtórki; nagranie | retry is „Powtórz misję” |
| restart / retry / start over | Neustart; Mission wiederholen; Neu beginnen | Restart; Powtórz misję; Zacznij od nowa | „Rozpocząć misję od nowa?” |
| resume / continue | Fortsetzen / Weiter | Kontynuuj / Dalej | |
| free play | Freies Spiel | Wolna gra | |
| credits film / ending video | Credits / Schlussvideo | Twórcy / film końcowy | |
| conversion | umwandeln, Umwandlung | konwertować, konwersja | „Trwa konwersja…”, „Przekonwertowano …” |
| upscaling | Texturen hochskalieren; waifu2x (empfohlen) | Skalowanie tekstur; waifu2x (zalecany) | program names (waifu2x, Real-ESRGAN, RealSR) stay as they are |
| original data / media cache | Originaldaten / Medien-Cache | oryginalne dane / pamięć podręczna multimediów | |
| computer player | Computer, Computergegner; Leicht, Mittel, Schwer, Expert | komputer, przeciwnik komputerowy; Łatwy, Średni, Trudny, Ekspert | masculine (poziom trudności) |
| human / start position / slot | Mensch / Startposition / Platz | Człowiek / pozycja startowa / miejsce (button „Zajmij”) | open slot: „Otwarte” |
| player / player name | Spieler / Spielername | gracz / Nazwa gracza | |
| team | Team, Teamnummer | drużyna, numer drużyny | |
| unit designer | Konstruktionszentrum (window), Konstruktion (tile) | Centrum konstrukcyjne, Konstrukcja | |
| a design | Entwurf; Eigene Entwürfe, Eigener Entwurf | projekt; Własne projekty, Własny projekt | |
| chassis / slot / part | Chassis / Platz / Teil | podwozie / miejsce / część | |
| equipment | Ausrüstung, Weitere Ausrüstung, Spezialausrüstung | Wyposażenie, Dodatkowe wyposażenie, Wyposażenie specjalne | |
| turret / mount | Turm (designer) / Aufsatz | wieżyczka / nadbudowa | laser fence: wieża |
| weapons | Waffen | Uzbrojenie | |
| build | Bauen, Baumenü, Bauzeit, Bauplatz | Budowa, Menu budowy, Czas budowy, miejsce budowy | |
| builder vehicle | Baufahrzeug, Baueinheit | pojazd budowlany | |
| factory / refinery / mine / ore | Fabrik / Raffinerie / Mine / Erz, Erzfeld, Erz-Container | fabryka / rafineria / kopalnia / ruda, złoże rudy, kontener rudy | |
| shipyard / dock / ship | Werft / Dock / Schiff | stocznia / dok / okręt | |
| space port / landing zone / transporter / transport base | Raumhafen / Landezone / Transporter / Transportbasis | port kosmiczny / lądowisko / transporter / baza transportowa | |
| credits (money) | Credits, CR | kredyty, CR | „Wpłać 5000” / „Wypłać 5000” |
| rally point | Zielort | punkt zbiórki; tile „Zbiórka” | |
| stop / halt | Stop / Anhalten | Stop / Zatrzymanie | |
| orders, commands | Befehle | rozkazy | |
| attack / attack move | Angreifen / Angriffsbewegung | Atak / ruch z atakiem | |
| harvest | Ernten, Ernte | wydobycie, wydobywać | |
| repair | Reparatur, reparieren; Auto-Reparatur | naprawa, naprawiać; Autonaprawa (tile „Autonapr.”) | |
| supply | Versorgungstransporter, Versorgungsdepot, Munition, Nachladen, anfordern | transporter zaopatrzenia, skład zaopatrzenia, amunicja, Przeładowanie, zamówić | |
| wall / laser fence / bridge / flatten / trench | Mauer / Laserzaun / Brücke / Land einebnen / Graben | Mur / płot laserowy / most (wąski, szeroki) / Niwelacja / rów | |
| tunnel / tunnel view / surface view | Tunnel / Tunnelansicht / Oberflächenansicht | tunel, Tunele / widok tuneli / widok powierzchni | |
| power | Energie, Energieschild, Netz | energia, tarcza energetyczna (designer: Tarcza), sieć | |
| stats | Werte; Schaden, Reichweite (RW), Panzerung, Geschwindigkeit (Geschw.), Feuerrate | Parametry; obrażenia (Obr.), zasięg (zas.), pancerz, prędkość (Prędk.), szybkostrzelność | |
| hit points | HP | HP | the lan's term; „PŻ” is not used |
| paralyzed | Gelähmt | Paraliż | noun, no gender |
| research | Forschung, erforschen, Thema, Voraussetzung | badania, badanie, zbadać, temat, wymaganie | |
| advisor messages | Basismeldungen | Komunikaty bazy | |
| message history (HUD panel, F7) | Nachrichten und Meldungen | Wiadomości i komunikaty | |
| fog of war / fog | Nebel des Krieges / Nebel | mgła wojny / mgła | |
| weather / day-night cycle | Wetter / Tag-und-Nacht-Wechsel | pogoda / cykl dnia i nocy | |
| tab of a panel | Reiter | zakładka | |
| research window | Forschungsbaum; Kette; Warteschlange, eingereiht, angehalten; Gesamtkosten, Gesamtzeit | Drzewo badań; łańcuch; kolejka, w kolejce, wstrzymane; Koszt całkowity, Czas całkowity | counts after a colon or in brackets avoid case agreement: „Brakujące wymagania: {0}” |
| interface tabs and lists | Selektiert, Bauen, Gebäude, Einheiten; …-Register | Wybrane, Budowa, Budynki, Jednostki; Zakładka … | |
| mouse pointer | Mauszeiger | kursor (myszy) | |
| on / off (values) | An / Aus | Wł. / Wył. | descriptions: „Wył.: …” |
| computer, machine | PC | komputer | „na tym komputerze” |
| game version | Spielversion | wersja gry | |
| AI (Real-ESRGAN) | KI | SI | |

### Mouse and keys

„LPM” (lewy przycisk myszy), „PPM” (prawy), „ŚPM” (środkowy), „dwuklik”, „klik”, „Shift+klik”, „kółko myszy”,
„przeciąganie”: the usual short forms of Polish game hints („LPM: umieść · PPM: anuluj”). Key names as Polish
keyboards print them (they are US-layout keyboards): Ctrl, Enter, Num Enter, Backspace, Ins, Del, Home, End, PgUp,
PgDn, Caps Lock, Scroll Lock, Spacja, Menu, Num . (the keypad's decimal key). „Shift”, „Esc”, „Tab”, „Alt” and „Pause”
are printed by the code without translation. Texts that name a key literally say „Ctrl”, never „Strg”.

## Length

- HUD command tiles are 70 px wide; captions shrink to 75 % and are then cut with "…". The port's own tile caption
  „Auto-Rep.” is „Autonapr.”; the longest fallbacks are „Przeładowanie” (13) and „Szeroki most” (12), the length of the
  German „Land einebnen” / „Breite Brücke”. Rally point: „Zbiórka”; flatten: „Niwelacja”.
- Tray sub-captions: „Nowy projekt”, „Własny projekt”. Media prompt heading: „Pierwszy start”.
- Option row labels (300 px): „Przewijanie przy krawędzi”, „Rozdzielczość renderowania”, „Krajobraz poza krawędzią
  mapy” — all shorter than the German „Umgebung jenseits des Kartenrands”.
- Checked at 1920×1080 with `--ui-lang=pl` (German install) on the options, main menu, key-binding and campaign pages:
  diacritics render, nothing is cut or overflows; the plural forms show as „30 misji”, „22 misje”, „2 strony”,
  „2 próby”, „24 minuty”.

## Open doubts

- **Terms of the Polish edition of Earth 2150** could not be checked (no Polish install). Not verified: „Potyczka”
  (Skirmish), „Gra wieloosobowa”, „Frakcja” for „Rasse”, „Centrum konstrukcyjne” / „Konstrukcja”, „Odprawa”, „Baza
  główna”, „Obszar misji”, „Lądowisko”, „Port kosmiczny”, „Skład zaopatrzenia”, „Twórcy”, „Komunikaty bazy”, the faction
  names (kept in English like the German) and „Projekt MARS” (the German lan says „Project MARS”). These are fallbacks
  only where the lan has an id; with a Polish install the lan terms win there, and the port's own texts should then be
  aligned with them.
- **„Hier gibt es keine Landezone: erst eine bauen („Landezone“).“** quotes the landing zone's building name from the
  game data; „Lądowisko” must match the Polish lan's name. Likewise „Wpłać 5000” in „Nichts an Bord: … („5000 ein“)”
  must match the transporter button (`translateCommandGetMoneyToTransporter`).
- **The original transporter's buttons** (option „Transport zwischen den Welten“): „Rozładuj”, „Wezwij transporter”,
  „Aktywne” / „Nieaktywne” (neuter for the „lądowisko” they stand on) and the quoted „Do misji” / „Do bazy” are
  fallbacks of the lan's `translateCommandUnloadTransporter`, `…CallTransporterDescription`,
  `…TransportCenterActive/Inactive` and `…MoveToMission/Base`; with a Polish install the lan's names show on the
  buttons, and the tooltips that quote them should then be aligned.
- **„Mittel”** is one msgid for the campaign difficulty and the quality fallbacks: masculine „Średni” (poziom
  trudności), so „Niski / Średni / Wysoki” are masculine too, although „Jakość cieni / tekstur” is feminine. Seen only
  when the lan lacks `translateGameMenuTechLevel*`.
- **Gendered option values** follow their row: „Oryginalny” / „Normalny (systemowy)” (kursor), „Oryginalna (mgła)” /
  „Nowoczesna (przyciemnienie)” (mgła wojny).
- **„Countdown: <%0> Tage“** is a lan-style fallback filled by `LanguageFile.FormatPlaceholders`, not a plural entry:
  „Odliczanie: <%0> dni” reads „1 dni” on the last day.
- **„Spieler”** is one msgid for the default player name and the players section: „Gracz” (singular). **„Weiter”** is
  the media prompt's Continue and the replay bar's play button: „Dalej”. **„Fortsetzen”** (pause menu, campaign):
  „Kontynuuj”.
- **„{0} Mensch”**: „2 ludzi” / „5 ludzi” (strict form „dwóch ludzi”); „2 ludzie” would be the colloquial
  alternative.
- **„ŚPM”** is less familiar than „LPM” / „PPM”; if players stumble, „środkowy przycisk” is the long form (the key
  bindings' mouse rows have room for it).
- **Percent**: „100%” without a space is the common Polish usage; the ISO style „100 %” would also be correct.
