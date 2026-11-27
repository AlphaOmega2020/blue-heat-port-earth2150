# French UI texts: glossary and decisions

The port's own texts in French: `game/i18n/fr.po` (msgid: the German source text, msgstr: French; mechanism, tests and
the German/English rules in [STYLE.md](../STYLE.md)). The German text is the source; the English table (`en.po`) was
the second reference, and where the two differ the German wins. Texts of the original game (language.lan, briefings,
unit names) come from the install and are not in this file: with a French install the game's own French terms sit
next to these, with another install they stay in that language.

## Form of address

- Sentences that speak to the player use **"vous"** and "votre/vos", like the German "Sie": « Voulez-vous quitter la
  partie ? », « Vous pouvez fermer cette fenêtre et continuer à jouer », « Rejouez la mission ou acceptez la défaite ».
  Polite requests: « Veuillez … » (« Veuillez choisir le dossier qui contient Earth2150.exe. »).
- Short instructions in hints, tooltips and buttons use the **infinitive**, as the German does: « Cliquer sur un champ,
  puis appuyer sur une touche », « Clic gauche : placer », « Lancer la mission ».
- The player's own things: « vos unités », « Vos modèles » (custom designs), « Votre modèle ». The player's row in the
  lobby: « (vous) ». Never "tu".

## Typography

- **No-break space U+00A0** before « : ; ! ? % », inside « … » and as the thousands separator in numbers written in the
  text (« 16 384 ticks »). Not the narrow U+202F: the menus' and HUD's font (Bahnschrift) lacks it (see
  `UiText.Culture`). Numbers filled in by the code follow `UiText.Culture` for French (« 20 000 », « 1,5 »).
- Exceptions without a space: `%d%%` (the armor chip replaces the literal `%d%%`, « Blindage : %d%% »), host:port
  « {0}:{1} », « C:\… », the product title « Earth 2150: Escape from the Blue Planet », the date format
  `dd/MM/yyyy HH:mm`, the original's `%d - %02d`.
- **Guillemets** « … » for option, button, file and folder names inside a sentence: « Désactivé » et « Minicarte
  seule » ne s’appliquent pas en partie réseau. Never straight quotes.
- **Ellipsis** "…" (U+2026) attached to the word: « Modifier les touches… », « Conversion en cours… ».
- **Apostrophe**: the typographic ’ (U+2019).
- **Case**: sentence case for labels, buttons and tooltips; headings the German writes in capitals stay in capitals,
  with accents (« MISSION ÉCHOUÉE », « CHAPITRE 2 »). Lower case after a colon (French rule), except where a new line
  or sentence begins.
- Separators as in German: en dash with spaces for an aside, the middle dot with spaces in status lines, « › » for menu
  paths (« Options › Jeu › Musique et vidéos »), « × » for sizes and counts.
- Durations written in the text the French way: « 13 min 39 s », « temps de mission {2} h {3:00} » (German „1:20 h“).
  Megabytes: « Mo ».
- Full stops as in German: tooltips and descriptions are sentences with a full stop; toasts, buttons and status lines
  have none.

## Plural

`Plural-Forms: nplurals=2; plural=(n > 1);`: `msgstr[0]` is used for 0 and 1, `msgstr[1]` for 2 and more. In
« {0} sur {1} fichiers » texts the code passes the total as the count, so the noun follows the total (« 3 sur 5
fichiers », « 0 sur 1 fichier »). Texts with a count but no plural entry avoid agreement: « Sélection : {0} » for
„{0} ausgewählt“.

## Glossary

| Concept | German | French | Note |
|---|---|---|---|
| settings page | Optionen | Options | |
| option sections | Spiel, Spielablauf, Grafik, Audio, Bedienung (tabs); Lautstärke, Welt & Wetter, Musik & Videos (headings) | Jeu, Déroulement du jeu, Graphismes, Son, Commandes; Volume, Monde et météo, Musique et vidéos | "et" instead of "&" |
| key bindings | Tastenbelegung; Tasten ändern … | Raccourcis clavier; Modifier les touches… | |
| user interface | Oberfläche | interface; Taille / Langue de l’interface | |
| network play / a network game | Multiplayer / Netzwerkspiel | Multijoueur / partie réseau | |
| local network | LAN | réseau local | |
| host / guest | Host / Gast | hôte / invité | lobby: salon |
| chat | Chat | Discussion | |
| single game against the computer | Skirmish; Einzelspieler | Escarmouche; Solo | |
| campaign | Kampagne; Projekt EXODUS, Project MARS, Projekt KATHARSIS | Campagne; Projet EXODUS, Projet MARS, Projet KATHARSIS | |
| platoon | Zug (Züge); Linie, Quadrat; Normal, Defensiv; Verfolgen, Halten | Peloton (pelotons); ligne, carré; normal, défensif; poursuivre, tenir | not « groupe » (Ctrl+1…0); the original French terms could not be checked |
| factions | Rasse; ED, UCS, LC, Eurasian Dynasty … | Faction; names kept in English | as in German |
| home base | Hauptbasis | base principale | enemy's: base principale ennemie |
| mission area | Einsatzgebiet | zone de mission | |
| the two worlds | Welt; wechseln | monde; basculer | « les deux mondes continuent de tourner » |
| briefing / goals | Einsatzbesprechung / Ziele, Missionsziel | Briefing / Objectifs, objectif de mission | |
| accomplished / failed / locked | erfüllt / gescheitert / gesperrt | accomplie / échouée / verrouillée | feminine: la mission |
| save, load | Spiel speichern, Spiel laden, Spielstand | Sauvegarder la partie, Charger une partie, sauvegarde | game saves: « sauvegarder »; designs: « enregistrer » |
| quick save | Schnellspeicherung; Schnellspeichern, Schnellladen | sauvegarde rapide; Sauvegarde rapide, Chargement rapide | |
| replay / recording | Wiederholung, Wiederholungen; Aufzeichnung | replay, Replays; enregistrement | |
| restart / retry / start over | Neustart; Mission wiederholen; Neu beginnen | Recommencer; Rejouer la mission; Tout recommencer | |
| resume / continue | Fortsetzen / Weiter | Reprendre / Continuer | |
| free play | Freies Spiel | Partie libre | |
| credits film / ending video | Credits / Schlussvideo | Crédits / vidéo de fin | |
| conversion | umwandeln, Umwandlung | convertir, conversion | « Conversion en cours… » |
| original data | Originaldaten | données originales | |
| computer player | Computer, Computergegner; Leicht, Mittel, Schwer, Expert | ordinateur, adversaire contrôlé par l’ordinateur; Facile, Moyen, Difficile, Expert | |
| human player / start position / slot | Mensch / Startposition / Platz | Humain / position de départ / place (button « Prendre ») | |
| player name | Spielername | Nom du joueur | |
| unit designer | Konstruktionszentrum (window), Konstruktion (tile) | Centre de conception, Conception | |
| a design | Entwurf; Eigene Entwürfe, Eigener Entwurf | modèle; Vos modèles, Votre modèle | |
| chassis / slot / part | Chassis / Platz / Teil | châssis / emplacement / pièce | |
| equipment | Ausrüstung, Weitere Ausrüstung, Spezialausrüstung | Équipement, Équipement supplémentaire, Équipement spécial | |
| turret | Turm (designer) | tourelle | laser fence: tour |
| build | Bauen, Baumenü, Bauzeit | Construire, Menu de construction, Temps de construction | |
| builder vehicle | Baufahrzeug, Baueinheit | constructeur | |
| factory / refinery / mine / ore | Fabrik / Raffinerie / Mine / Erz, Erzfeld | usine / raffinerie / mine / minerai, gisement | |
| shipyard / dock | Werft / Dock | chantier naval / dock | |
| space port / landing zone / transporter / transport base | Raumhafen / Landezone / Transporter / Transportbasis | spatioport / zone d’atterrissage / transporteur / base de transport | |
| rally point | Zielort | point de ralliement; tile « Ralliement » | |
| stop / halt | Stop / Anhalten | Stop / Halte | |
| orders, commands | Befehle | ordres | |
| attack / attack move | Angreifen / Angriffsbewegung | Attaquer / déplacement offensif | |
| harvest | Ernten, Ernte | Récolter, récolte | |
| repair | Reparatur, reparieren; Auto-Reparatur | réparation, réparer; réparation auto (tile « Rép. auto ») | |
| supply | Versorgungstransporter, Versorgungsdepot, Munition, Nachladen | ravitailleur, dépôt de ravitaillement, munitions, Recharger | |
| wall / laser fence / bridge / flatten / trench | Mauer / Laserzaun / Brücke / Land einebnen / Graben | Mur / barrière laser / Pont (étroit, large) / Aplanir / Tranchée | |
| power | Energie, Energieschild | énergie, bouclier énergétique (designer: Bouclier) | |
| stats | Werte; Schaden, Reichweite (RW), Panzerung, Geschwindigkeit (Geschw.), Feuerrate | Caractéristiques; dégâts, portée, blindage, vitesse (Vit.), cadence de tir | « RW » is written out as « portée » |
| hit points / credits | HP / CR, Credits | PV / CR, crédits | |
| paralyzed | Gelähmt | Paralysé | |
| advisor messages | Basismeldungen | Messages de la base | |
| message history (HUD panel, F7) | Nachrichten und Meldungen | Messages et alertes | |
| tunnel view / surface view | Tunnelansicht / Oberflächenansicht | vue des tunnels / vue de surface | |
| fog of war / fog | Nebel des Krieges / Nebel | brouillard de guerre / brouillard | |
| weather / day-night cycle | Wetter / Tag-und-Nacht-Wechsel | météo / cycle jour/nuit | |
| tab of a panel | Reiter | onglet | |
| research window | Forschungsbaum; Thema, Voraussetzung, Kette; Warteschlange, eingereiht, angehalten; Gesamtkosten, Gesamtzeit | Arbre de recherche; sujet, prérequis, chaîne; file d’attente, en file d’attente, en pause; Coût total, Temps total | „Status: …“ → « Statut : … » |
| interface tabs and lists | Selektiert, Bauen, Gebäude, Einheiten; …-Register | Sélection, Construction, Bâtiments, Unités; Onglet … | |
| mouse pointer | Mauszeiger | curseur | |
| on / off (values) | An / Aus | Activé / Désactivé | descriptions: « Désactivé : … » |
| computer, machine | PC | PC | |
| game version | Spielversion | version du jeu | |

### Mouse and keys

« clic gauche », « clic droit », « double-clic », « bouton du milieu », « molette », « Shift+clic », « faire glisser ».
Key names as `InputBindings` prints them in French: Ctrl, Entrée, Num Entrée, Retour arr., Inser, Suppr, Origine,
Fin, Pg préc, Pg suiv, Verr. maj, Arrêt défil, Espace, Menu, Num . (the AZERTY keypad key). « Shift », « Esc », « Tab »,
« Alt » and « Pause » are printed by the code without translation, so the French texts say « Shift » and « Esc » too
(not « Maj », « Échap »).

## Length

- HUD command tiles are 70 px wide; captions shrink to 75 % and are then cut with "…". French captions stay at or
  below the German length: « Aplanir » (Land einebnen), « Rép. auto » (Auto-Rep.), « Ralliement » (Zielort),
  « Construire », « Munitions », « Recharger », « Pont large ».
- Tray tile sub-captions: « Nouveau modèle », « Votre modèle ».
- Option row labels (300 px): « Paysage au-delà de la carte » for „Umgebung jenseits des Kartenrands“, « Textures HD »
  for „Texturen hochskalieren“ (choices Désactivé, « waifu2x (recommandé) », Real-ESRGAN, RealSR; program names are not
  translated).
- Checked in the options, campaign and key-binding pages (`--ui-lang=fr`): nothing cut or overflowing.

## Open doubts

- **Terms of the French edition of Earth 2150** could not be checked (no French install). Not verified: « Escarmouche »
  (Skirmish), « PV » (HP), « Briefing », « Centre de conception » (Konstruktionszentrum), « Messages de la base »
  (Basismeldungen), the project names « Projet … » and the faction names, which stay in English like the German. These
  are fallbacks only where the lan has an id; with a French install the lan terms win there, and the port's own texts
  should then be aligned with them.
- **„Hier gibt es keine Landezone: erst eine bauen („Landezone“).“** quotes the landing zone's building name from the
  game data; the French text says « Zone d’atterrissage », which must match the French lan's name.
- **The original transporter's buttons** (option „Transport zwischen den Welten“): « Décharger », « Appeler le
  transporteur », « Active » / « Inactive » (feminine for the « zone d’atterrissage » they stand on) and the quoted
  « Vers la mission » / « Vers la base » are fallbacks of the lan's `translateCommandUnloadTransporter`,
  `…CallTransporterDescription`, `…TransportCenterActive/Inactive` and `…MoveToMission/Base`; with a French install
  the lan's names show on the buttons, and the tooltips that quote them should then be aligned.
- **Faction** for „Rasse“: the German uses the original's word; French « race » would sound wrong for ED, UCS and LC.
- **„Spieler“** is one msgid for the players section header and the default player name: « Joueur » (singular).
- **„{0}: {1} verloren“** (unit or building lost in the other world): « {0} : perte de {1} », to avoid agreeing with a
  unit name of unknown gender. **„{0} ausgewählt“**: « Sélection : {0} » (no plural entry for it).
- **„Mittel“, „Hoch“, „Niedrig“** are shared by the difficulty and the quality options: masculine « Moyen », « Élevé »,
  « Faible », although « qualité » is feminine.
- **Keyboard layouts**: bindings are physical keys, so on AZERTY the default W A S D shows as Z Q S D; the scroll hint says
  « Z Q S D (W A S D en QWERTY) ». The world-switch description keeps the original's « Q », which an AZERTY keyboard
  shows as « A » at that position.
- **Replay**: the anglicism « replay » (common among French players) rather than « rediffusion ».
