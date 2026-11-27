# Russian UI texts: glossary and decisions

The port's own texts in Russian: `game/i18n/ru.po` (msgid: the German source text, msgstr: Russian; mechanism, tests and
the German/English rules in [STYLE.md](../STYLE.md)). The German text is the source; the English table (`en.po`) was
the second reference, and where the two differ the German wins. Texts of the original game (language.lan, briefings,
unit names) come from the install and are not in this file: with a German install the original's own terms
(„Optionen“, „Spiel laden“, „Rasse“, „Mittel“ …) stay German next to these, as with every other UI language.

The terms of the Russian edition of Earth 2150 could not be checked (no Russian language.lan at hand), so the table
below uses the usual Russian RTS terms. If a Russian install turns up, compare the terms marked "check" with its lan.

## Form of address and mood

- Sentences that speak to the player use **"вы"**, written in lower case as in UI text (not the letter-style "Вы"):
  «Вы хотите покинуть игру?», «тем временем вы можете играть дальше». The player's row in the lobby: «(вы)». The
  player's own things: «ваша фракция», «ваши единицы», «Свои модели» (custom designs). Never "ты".
- Requests and instructions in full sentences use the **polite imperative**: «Выберите папку, в которой находится
  Earth2150.exe.», «Введите имя.», «Нажмите клавишу…», «Укажите адрес хоста.» (German: infinitive „Bitte … eingeben“).
- **Buttons and key actions use the infinitive** (Russian UI convention): «Сохранить», «Начать миссию», «Изменить
  клавиши…», «Сбросить камеру». Established noun buttons stay nouns: «Отмена» (Cancel), «По умолчанию», «Назад».
- **Command card tiles and the original-style command names use nouns**, like Russian RTS games: «Атака», «Добыча»,
  «Ремонт», «Перезарядка», «Строительство», «Точка сбора», «Стоп».
- Short hints after a colon: infinitive or noun in lower case: «ЛКМ: разместить», «Esc: отмена», «Щелчок: перейти
  туда». Tooltips of buttons start with the infinitive, like the German («Отменить все текущие действия.»).
- Status lines: present tense or a noun, no full stop: «Движется», «Атакует», «Загрузка сохранения».
- Messages about another player avoid gendered past forms through "Игрок {0} …" («Игрок {0} покинул игру.»), and
  messages about a named unit use a colon or a dash («Потеря — {1}», «Везёт боеприпасы: {0}»), so no case or gender has
  to agree with a name from the game data.

## Typography

- **Quotes** «…» for option, button, file and folder names: «Выкл.» и «Только миникарта» не действуют в сетевой игре;
  папку «texture_cache». Never straight quotes, never „…“.
- **Ellipsis** "…" (U+2026) directly after the word, no space: «Изменить клавиши…», «Идёт преобразование…».
- **Dash**: the em dash "—" with spaces replaces the German en dash, both for asides («Строится — 45 %», «Компьютер —
  Средний») and for an empty value («— (ещё не исследовано)»). Middle dot «·», «›» for menu paths («Настройки › Музыка и
  видео») and «×» stay as in German.
- **Case**: sentence case. Headings the German writes in capitals stay in capitals («МИССИЯ ВЫПОЛНЕНА», «ГЛАВА 2»).
  **Lower case after a colon** (Russian rule), also before a whole sentence where the German has a capital («Целей
  миссии нет: главную базу противника можно покинуть в любой момент.»).
- **ё** is always written (ещё, всё, Лёгкий, развёрнутое, Идёт).
- Full stops as in German: tooltips and descriptions are sentences with a full stop; toasts, buttons and status lines
  have none.
- "&" in section names becomes «и» («Управление и интерфейс», «Мир и погода», «Музыка и видео»).

## Numbers and units

- Numbers filled in by the code follow `UiText.Culture` for Russian: «20 000» (no-break space U+00A0), «1,5».
  Numbers written in the text do the same («16 384 тика»); four-digit amounts stay unspaced («5000 кредитов»).
- Percent with a space, as in the Russian locale and the German texts: «100 %». The literal `%d%%` stays («Броня: %d%%»).
- Unit symbols without a dot: «с», «мин», «ч», «мс», «МБ», «°C» («Ожидание игрока {0}… ({1:0} с)», «1:20 ч»).
  Cut words keep their dot: «Макс.», «Скор.», «дальн.», «Доп.», «Темп.», «Вкл./Выкл.», «дн.», «игр.».
- Date in the save list: `dd.MM.yyyy HH:mm` (Russian order). The clock keeps the original's AM/PM.
- The original's formats stay: `%d - %02d` (landing zone countdown), `<%0>` placeholders.

## Plurals

Russian has three forms (`nplurals=3`): [0] 1, 21, 31 … (not 11); [1] 2–4, 22–24 …; [2] 0, 5–20, 25–30 ….
Every form contains the number, since [0] also serves 21, 101 ….

- Counted nouns get real forms: «{0} единица / единицы / единиц», «{0} миссия / миссии / миссий», «{0} человек /
  человека / человек», «{2} стартовая позиция / стартовые позиции / стартовых позиций», «остался {0} день / осталось
  {0} дня / осталось {0} дней». «видео» does not decline (same text in all three forms).
- "x of y" counts agree with the total, which is the count the code passes: «{0} из {1} файла» ([0]) / «файлов» ([1],
  [2]); likewise «изображения / изображений».
- "x/y" fractions use a label in all three forms, the usual Russian way: «миссии: 3/20», «Выполнено миссий: 3/20»,
  «единиц: 2/10».
- Counts without a plural entry in en.po use a neutral construction: «Выбрано: {0}», «Исследовано: {0} / {1}»,
  «тиков: {0}», «Готово: преобразовано — {0}, уже было — {1}», «(по {0} за рейс)», «Обратный отсчёт: <%0> дн.»,
  «{0:0.0} игр. мин/с» (a decimal: a noun form would be wrong for most values).

## Mouse and keys

«ЛКМ», «ПКМ», «СКМ» (left/right/middle mouse button, standard in Russian games), «колесо мыши», «щелчок», «двойной
щелчок», «Shift+щелчок», «перетаскивание СКМ». Key names as printed on Russian keyboards (Latin): «Ctrl», «Shift»,
«Alt», «Esc», «Enter», «Backspace», «Ins», «Del», «Home», «End», «PgUp», «PgDn», «Caps Lock», «Scroll Lock», «Num {0}»,
«Num .»; in Russian: «Пробел», «Меню».

## Glossary

| Concept | German | Russian | Note |
|---|---|---|---|
| settings page | Optionen | Настройки | not «Опции»; check |
| option sections | Spiel, Spielablauf, Grafik, Audio, Bedienung (tabs); Lautstärke, Welt & Wetter, Musik & Videos (headings) | Игра, Ход игры, Графика, Звук, Управление; Громкость, Мир и погода, Музыка и видео | |
| key bindings | Tastenbelegung; Tasten ändern … | Назначение клавиш; Изменить клавиши… | |
| user interface | Oberfläche; Größe/Sprache der Oberfläche | интерфейс; Размер интерфейса, Язык интерфейса | |
| network play / a network game | Multiplayer / Netzwerkspiel | Мультиплеер / сетевая игра | loanword like the German |
| single game against the computer | Skirmish; Einzelspieler | Схватка; Одиночная игра | check («Стычка»); „Gefecht“ (menu battle): «Бой» |
| campaign | Kampagne; Projekt EXODUS, Project MARS, Projekt KATHARSIS | Кампания; Проект EXODUS, Проект MARS, Проект KATHARSIS | code names stay Latin |
| platoon | Zug (Züge); Linie, Quadrat; Normal, Defensiv; Verfolgen, Halten | взвод (взводы); линия, квадрат; обычный, оборонительный; преследование, удержание | не «группа» (Ctrl+1…0); check |
| faction | Rasse | фракция | check |
| factions | UCS, ED, LC; full names | UCS, ED, LC; Объединённые Цивилизованные Штаты, Евразийская Династия, Лунная Корпорация; Нейтралы | abbreviations stay Latin (unit names use them); check |
| player's / enemy main base | Hauptbasis / Feindliche Hauptbasis | главная база / главная база противника | |
| mission area | Einsatzgebiet | зона миссии | |
| briefing / goals | Einsatzbesprechung / Ziele, Missionsziel | Брифинг / Цели, цель миссии | check («Инструктаж») |
| save, load | Spiel speichern, Spiel laden, Spielstand | Сохранить игру, Загрузить игру, сохранение | |
| quick save / load | Schnellspeicherung, Schnellspeichern / Schnellladen | Быстрое сохранение / Быстрая загрузка | |
| replay | Wiederholung, Wiederholungen | запись, Записи; «Просмотр записи» | «Повторить миссию» is the retry |
| restart / retry | Neustart; Mission neu starten? / Mission wiederholen | Перезапуск; Перезапустить миссию? / Повторить миссию | |
| credits film / money | Credits / Credits, CR | Титры / кредиты, CR | CR stays Latin (the code appends it) |
| intro / ending film | Intro / Schlussvideo | заставка / финальный ролик | |
| conversion | umwandeln, Umwandlung | преобразовать, преобразование | not «конвертировать»; also the texture upscalers |
| upscaling | Texturen hochskalieren; waifu2x (empfohlen) | Улучшение текстур; waifu2x (рекомендуется) | program names (waifu2x, Real-ESRGAN, RealSR) stay as they are |
| computer player; difficulty | Computer, Computergegner; Leicht, Mittel, Schwer, Expert | компьютер, компьютерный противник; Лёгкий, Средний, Сложный, Эксперт | |
| quality | Niedrig, Mittel, Hoch | Низкий, Средний, Высокий | masculine, shares „Mittel“ with the difficulty |
| on / off | An / Aus | Вкл. / Выкл. | |
| human player / start position | Mensch / Startposition, Platz | человек / стартовая позиция, место; lobby button «Занять» | |
| unit | Einheit | единица | not «юнит» |
| unit designer | Konstruktionszentrum (window, key action) / Konstruktion (tile) | Конструктор техники / Конструктор | |
| a design | Entwurf, Eigene Entwürfe, Eigener Entwurf | модель, Свои модели, Своя модель | «проект» is taken by the campaigns |
| equipment slot | Ausrüstung, Platz | оборудование, слот | |
| build | Bauen, Baumenü, Bauzeit | Строительство, Меню строительства, Время постройки | |
| builder vehicle | Baufahrzeug | строитель | |
| rally point | Zielort | точка сбора | |
| stop / halt | Stop / Anhalten | Стоп / Стоять | |
| harvest | Ernten, Erz, Mine, Raffinerie | Добыча, руда, шахта, перерабатывающий завод | status: «Едет на переработку» |
| repair | Reparatur, reparieren; Auto-Reparatur | ремонт, ремонтировать; Авторемонт | |
| supply | Versorgungstransporter, Versorgungsdepot, Munition, Nachladen | транспорт снабжения, склад снабжения, боеприпасы (a unit's stock: боезапас), перезарядка | |
| power | Energie, Energieschild | энергия, энергощит; «Мало энергии», «Нет энергии» | |
| works | Mauer, Laserzaun, Brücke, Land einebnen, Graben | стена, лазерная ограда, мост, выравнивание, ров | |
| factory, shipyard | Fabrik, Werft | завод, верфь | |
| two-world campaign | Raumhafen, Transporter, Landezone, Transportbasis | космопорт, транспорт, посадочная площадка, транспортная база | |
| orders | Befehle | приказы (to units); команды (recorded commands of a replay) | |
| team | Team | команда | |
| advisor messages | Basismeldungen | сообщения базы | |
| message history (HUD panel, F7) | Nachrichten und Meldungen | сообщения и оповещения | |
| tunnel view / fog of war | Tunnelansicht / Nebel des Krieges | вид туннелей / туман войны | |
| tab of a panel | Reiter | вкладка | |
| research window | Forschungsbaum; Thema, Voraussetzung, Kette; Warteschlange, eingereiht, angehalten; Gesamtkosten, Gesamtzeit | Дерево исследований; тема, требование, цепочка; очередь, в очереди, приостановлено; Общая стоимость, Общее время | counts after a colon or in brackets avoid case agreement («Недостающих требований: {0}») |
| interface tabs and lists | Selektiert, Bauen, Gebäude, Einheiten; …-Register | Выбранное, Строительство, Здания, Единицы; Вкладка «…» | |
| computer, machine | PC | ПК | keeps it apart from the computer player |
| program version | Spielversion | версия игры | |
| world map, chapter | Weltkarte, Kapitel | карта мира, глава | |
| range (short), damage | RW, Schaden | дальн., урон | |
| disabled by ion/electro hits | Gelähmt | Паралич | a noun avoids gender |
| hit points | HP | HP | as in the lan; «Полоски здоровья» for the bars |

## Open doubts

- **Russian edition**: none of the terms could be compared with the Russian release's language.lan (Схватка, Брифинг,
  Настройки, faction names, Конструктор). The German edition keeps the faction names in English; the Russian table
  translates them, because the long names only appear as fallbacks next to Russian text.
- **Shared msgids** force one form for several places: „Mittel“ (difficulty and quality) → masculine «Средний», hence
  «Уровень сложности: {0}» instead of «Сложность: {0}»; „Spieler“ (section heading and default player name) → «Игрок»;
  „Name“ (player and design) → «Имя»; „Bereit“ → «Готов» (masculine for factory, unit or depot alike).
- **Tight tiles**: „Bauen“ → «Строительство» (13 characters) is both the tray title and a command tile; „Land
  einebnen“ → «Выравнивание» drops "land"; „Auto-Rep.“ → «Авторемонт» is written out. Check on screen.
- „Original“ (mouse pointer, fog of war) → «Оригинальный», agreeing with «указатель» and «туман»; also for the
  transport option («Оригинальный (один транспорт у посадочной площадки)», agreeing with «транспорт»).
- **The original transporter's buttons** (option „Transport zwischen den Welten“): «Разгрузить», «Вызвать транспорт»,
  «Активна» / «Неактивна» (feminine for the «посадочная площадка» they stand on) and the quoted «К миссии» / «На
  базу» are fallbacks of the lan's `translateCommandUnloadTransporter`, `…CallTransporterDescription`,
  `…TransportCenterActive/Inactive` and `…MoveToMission/Base`; with a Russian install the lan's names show on the
  buttons, and the tooltips that quote them should then be aligned.
- The source has «16.384 Ticks» in the clock tooltip and «16.383 Ticks» in the evacuation tooltip; both are kept as in
  the German text.
