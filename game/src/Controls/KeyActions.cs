using Earth2150.Core;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Every rebindable gameplay hotkey: ids (the <c>[keys]</c> settings keys), German names and defaults. Keys are
/// physical positions on a US layout, so the German keyboard's Y (physical Z) is Stop and Ö (physical ;) terrain.
/// Engine-free like <see cref="KeyBindingMap"/>; <see cref="InputBindings"/> holds the live map.
/// Fixed and not listed: Esc (menu, cancel), the mouse (left select, right order, wheel zoom, middle drag orbit,
/// Shift+middle drag pans), Ctrl/Shift on the group keys (store/add), Shift with tray keys (five) and placement (more).
/// </summary>
public static class KeyActions
{
    // Kamera
    public const string CameraForward = "camera_forward";
    public const string CameraBack = "camera_back";
    public const string CameraLeft = "camera_left";
    public const string CameraRight = "camera_right";
    public const string CameraRotateLeft = "camera_rotate_left";
    public const string CameraRotateRight = "camera_rotate_right";
    public const string CameraTiltUp = "camera_tilt_up";
    public const string CameraTiltDown = "camera_tilt_down";
    public const string CameraZoomIn = "camera_zoom_in";
    public const string CameraZoomOut = "camera_zoom_out";
    public const string CameraReset = "camera_reset";
    public const string CameraFast = "camera_fast";
    /// <summary>The original's follow camera ("Automatische Verfolgungskamera ein/aus", F there; F tilts the camera here).</summary>
    public const string CameraFollow = "camera_follow";
    /// <summary>The camera to the selection ("Ausgewählte Einheit zeigen", the original's Num 0).</summary>
    public const string CameraToSelection = "camera_to_selection";

    // Auswahl & Befehle
    public const string GroupPrefix = "group_";
    // The original's "Alle sichtbaren … auswählen" (Komma, Punkt and Ö there, which build walls, bridges and terraform here).
    public const string SelectVisible = "select_visible";
    public const string SelectMilitaryVisible = "select_military_visible";
    public const string SelectGroundVisible = "select_ground_visible";
    public const string SelectAirVisible = "select_air_visible";
    public const string SelectCivilVisible = "select_civil_visible";
    public const string Stop = "cmd_stop";
    public const string Attack = "cmd_attack";
    public const string Harvest = "cmd_harvest";
    public const string Rally = "cmd_rally";
    // Repair and supply (see Simulation SimWorld.Support); all letters are taken, so they start on F-keys.
    public const string Repair = "cmd_repair";
    public const string AutoRepair = "cmd_auto_repair";
    public const string SupplyRequest = "cmd_supply_request";
    public const string FetchSupply = "cmd_fetch_supply";
    // "Landen" (Simulation SimWorld.Landing): no key in the original (its key table at 0x7422A8 has none, its L is
    // SetLights): Ctrl+D, for down.
    public const string Land = "cmd_land";
    // Repair units' take-over, upgrade and repaint, buildings' weapons (Simulation SimWorld.Refit): Shift on the F-keys.
    public const string Capture = "cmd_capture";
    public const string AutoCapture = "cmd_auto_capture";
    public const string RepairerUpgrade = "cmd_repairer_upgrade";
    public const string Repaint = "cmd_repaint";
    public const string ChangeWeapon = "cmd_change_weapon";
    public const string UpgradeAllWeapons = "cmd_upgrade_weapons";
    // Building commands the original binds (its key table at 0x7422A8, 20-byte rows; the rows are the evidence): the add-on (B,
    // translateShortcutUpgrade, row Upgrade 0x742B04: command 0xF9), the super weapon's shot (A, translateShortcutSuperAttack, row
    // SuperAttack 0x742AF0: 0xF8, not the units' attack 8, row Attack 0x742974), show destination (S, translateShortcutShowAssemblyPoint,
    // row ShowAssemblyPoint 0x742B40: interface 0x90, 0x485A20; setting it is row SetAssemblyPoint 0x742B2C) and the campaign's
    // transporter (T, translateShortcutCallTransporter, row CallTransporter 0x742B18). The units' keys that reach buildings: rows
    // SupplyRequest 0x7429C4 (F4), SetLights 0x7429EC (Alt+L here), and GiveMoneyToAlly 0x7423FC. A, S and T are camera and tray keys
    // here and B opens the build menu: Shift, Ctrl and Alt on the units' neighbouring keys instead (B, X, V) [port].
    public const string AddOn = "cmd_add_on";
    public const string SuperAttack = "cmd_super_attack";
    public const string ShowAssemblyPoint = "cmd_show_assembly_point";
    public const string CallTransporter = "cmd_call_transporter";
    // Minelayers (Simulation SimWorld.Mines): the original's M ("Mine legen") with Ctrl, as M is a tray key here; field
    // and line (no key in the original) on Ctrl+F and Ctrl+L.
    public const string LayMine = "cmd_lay_mine";
    public const string MineField = "cmd_mine_field";
    public const string MineLine = "cmd_mine_line";
    // Combat unit scripts (Simulation SimWorld.Behaviour): the original's keys where they are free (H, Caps Lock, Shift on
    // its Z and X), Ctrl on free letters for the rest; the state buttons have no key in the original either.
    public const string HoldPosition = "cmd_hold_position";
    public const string Patrol = "cmd_patrol";
    public const string Escort = "cmd_escort";
    public const string Retreat = "cmd_retreat";
    public const string MovementMode = "cmd_movement_mode";
    public const string FireMode = "cmd_fire_mode";
    public const string Targeting = "cmd_targeting";
    public const string RetreatMode = "cmd_retreat_mode";
    // "Licht" (SetLights): the original's L (row 0x7429EC of its key table) is a tray tile here, so Alt+L, as the tray's
    // moved tiles (Alt+P, Alt+K).
    public const string Lights = "cmd_lights";
    public const string ChangeScript = "cmd_change_script";
    public const string RecordOrders = "orders_record";
    public const string QuickRecord = "orders_quick_record";
    public const string ExecuteOrders = "orders_execute";
    public const string RepeatOrders = "orders_repeat";

    // Züge (issue #10). The keys are the original's (docs/formats/ECO.md, "Platoons in the engine").
    public const string PlatoonCreate = "platoon_create";
    public const string PlatoonFormation = "platoon_formation";
    public const string PlatoonAdd = "platoon_add";
    public const string PlatoonRemove = "platoon_remove";
    public const string PlatoonDispose = "platoon_dispose";
    public const string PlatoonRotateLeft = "platoon_rotate_left";
    public const string PlatoonRotateRight = "platoon_rotate_right";
    public const string SelectPlatoonPrefix = "platoon_select_";

    // Bauen
    public const string Build = "cmd_build";
    public const string Wall = "cmd_wall";
    public const string Bridge = "cmd_bridge";
    public const string Terraform = "cmd_terraform";
    public const string PlaceRotate = "place_rotate";
    public const string Designer = "designer";
    public const string TrayNextTab = "tray_next_tab";
    public const string TrayPrefix = "tray_";
    /// <summary>The research window from anywhere (UI.ResearchTreeDialog; the original's F2 "Forschungsfenster öffnen", which repairs here).</summary>
    public const string ResearchTree = "research_tree";

    // Ansicht
    public const string ToggleLayer = "toggle_layer";
    public const string JumpToAlert = "jump_to_alert";
    /// <summary>Opens and closes the message history ("Nachrichten und Meldungen", UI.HudMessageLog); the original had no such key.</summary>
    public const string MessageHistory = "message_history";
    public const string Help = "toggle_help";
    /// <summary>Campaign missions: switch between the home base and the mission area (the original's Q).</summary>
    public const string SwitchWorld = "switch_world";
    /// <summary>The alliance window ("Allianzen zeigen", UI.DiplomacyPanel; the original's F5, which saves quickly here).</summary>
    public const string Alliances = "alliances";
    /// <summary>Credits to an ally ("Verbündeten Credits geben"; the original's F6, "Nachladen" here).</summary>
    public const string GiveMoneyToAlly = "give_money_to_ally";
    /// <summary>The power networks' reach on the ground (the original's "Energiereichweite zeigen", F9 there).</summary>
    public const string PowerNetwork = "power_network";
    /// <summary>The ground units' steps on the terrain while the key is held (the original's edge grid, Alt+G; UI.EdgeGridOverlay).</summary>
    public const string EdgeGrid = "edge_grid";
    /// <summary>The interface tabs in the selection panel's place (UI.HudRoster): the original's Alt+Z, Alt+B, Alt+X, Alt+V and Num 7.</summary>
    public const string PanelSelected = "panel_selected";
    public const string PanelBuild = "panel_build";
    public const string PanelBuildings = "panel_buildings";
    public const string PanelUnits = "panel_units";
    public const string PanelPlatoons = "panel_platoons";
    public const string PanelNext = "panel_next";

    // System
    public const string QuickSave = "quick_save";
    public const string QuickLoad = "quick_load";
    public const string ReplayPause = "replay_pause";
    public const string ReplayFaster = "replay_faster";
    public const string ReplaySlower = "replay_slower";
    /// <summary>The original's pause in which orders can still be given (NumLock there too; World.GameClock).</summary>
    public const string Pause = "game_pause";
    /// <summary>Game speed in single player (the original's Num + / Num - / Num *, World.GameClock).</summary>
    public const string SpeedUp = "speed_up";
    public const string SpeedDown = "speed_down";
    public const string SpeedDefault = "speed_default";

    /// <summary>Control groups: 1..9 and 10 on the 0 key, as in the original.</summary>
    public const int GroupCount = 10;
    public const int TrayCount = 10;
    /// <summary>Platoons that have a key of their own (Alt+1..Alt+0): the first ten.</summary>
    public const int PlatoonKeyCount = 10;

    /// <summary>Control group action (1..10).</summary>
    public static string Group(int number) => GroupPrefix + number;

    /// <summary>Select platoon action (1..10; the tenth is on the 0 key).</summary>
    public static string SelectPlatoon(int number) => SelectPlatoonPrefix + number;
    /// <summary>Default key of a control group: 1..9, and 0 for group 10.</summary>
    private static Key GroupKey(int number) => number == 10 ? Key.Key0 : Key.Key0 + number;

    /// <summary>Tray tile action (0-based index, left to right, top to bottom).</summary>
    public static string Tray(int index) => TrayPrefix + (index + 1);

    /// <summary>
    /// Default tray keys: the letters left over by the camera, commands and groups (U is the tunnel view). P and K are the
    /// original's keys for CreatePlatoon and KeepFormation (which does nothing there; here K changes the layout), so the
    /// fifth and seventh tile are on Alt+P and Alt+K.
    /// </summary>
    private static readonly Key[] TrayDefaults = [Key.T, Key.Y, Key.I, Key.O, Key.P, Key.J, Key.K, Key.L, Key.N, Key.M];

    /// <summary>Tile 5 and 7 of the tray sit on Alt+P and Alt+K: P and K alone are the original's platoon keys, F10 and F11 select the visible units.</summary>
    private static KeyMods TrayMods(int index) => index is 4 or 6 ? KeyMods.Alt : KeyMods.None;

    private static KeyChord K(Key key, KeyMods mods = KeyMods.None) => new(key, mods);

    public static IReadOnlyList<KeyActionDef> All { get; } = Create();

    private static List<KeyActionDef> Create()
    {
        const KeyCategory cam = KeyCategory.Camera, cmd = KeyCategory.Commands, build = KeyCategory.Build, view = KeyCategory.View, sys = KeyCategory.System;
        const KeyCategory platoon = KeyCategory.Platoons;
        const KeyActionFlags held = KeyActionFlags.Held;
        var list = new List<KeyActionDef>
        {
            new(CameraForward, UiText.N("Vorwärts scrollen"), cam, KeyScope.Global, K(Key.W), K(Key.Up), held),
            new(CameraBack, UiText.N("Rückwärts scrollen"), cam, KeyScope.Global, K(Key.S), K(Key.Down), held),
            new(CameraLeft, UiText.N("Nach links scrollen"), cam, KeyScope.Global, K(Key.A), K(Key.Left), held),
            new(CameraRight, UiText.N("Nach rechts scrollen"), cam, KeyScope.Global, K(Key.D), K(Key.Right), held),
            new(CameraRotateLeft, UiText.N("Links drehen"), cam, KeyScope.Global, K(Key.Q), Flags: held),
            new(CameraRotateRight, UiText.N("Rechts drehen"), cam, KeyScope.Global, K(Key.E), Flags: held),
            new(CameraTiltUp, UiText.N("Flacher neigen"), cam, KeyScope.Global, K(Key.R), Flags: held, Hint: UiText.N("Beim Platzieren eines Gebäudes dreht dieselbe Taste das Gebäude.")),
            new(CameraTiltDown, UiText.N("Steiler neigen"), cam, KeyScope.Global, K(Key.F), Flags: held),
            new(CameraZoomIn, UiText.N("Heranzoomen"), cam, KeyScope.Global, K(Key.Pageup), K(Key.KpAdd), held, Lan: "translateShortcutCameraZoomIn"),
            new(CameraZoomOut, UiText.N("Herauszoomen"), cam, KeyScope.Global, K(Key.Pagedown), K(Key.KpSubtract), held, Lan: "translateShortcutCameraZoomOut"),
            new(CameraReset, UiText.N("Kamera zurücksetzen"), cam, KeyScope.Global, K(Key.Home), K(Key.Backspace), held),
            new(CameraFast, UiText.N("Schneller scrollen (halten)"), cam, KeyScope.Global, K(Key.Shift), Flags: held | KeyActionFlags.ModifierKey),
            // The original's F (here: tilt) and Num 0. End is free in the port's keys.
            new(CameraFollow, UiText.N("Verfolgungskamera ein/aus"), cam, KeyScope.Global, K(Key.End),
                Hint: UiText.N("Die Kamera folgt den ausgewählten Einheiten, bis die Taste noch einmal gedrückt oder die Kamera bewegt wird. Im Original lag sie auf F."),
                Lan: "translateShortcutFollow"),
            new(CameraToSelection, UiText.N("Kamera zur Auswahl"), cam, KeyScope.Global, K(Key.Kp0), Hint: UiText.N("Zeigt die ausgewählten Einheiten (wie im Original Num 0)."),
                Lan: "translateShortcutShowSelectedUnit"),
        };

        for (var i = 1; i <= GroupCount; i++)
        {
            list.Add(new KeyActionDef(Group(i), UiText.N("Gruppe {0}"), cmd, KeyScope.Global, K(GroupKey(i)), Flags: KeyActionFlags.NoModifiers, NameArg: i,
                Hint: UiText.N("Taste: Gruppe wählen (zweimal: Kamera dorthin). Strg+Taste: speichern. Shift+Taste: hinzufügen.")));
        }

        for (var i = 1; i <= PlatoonKeyCount; i++)
        {
            list.Add(new KeyActionDef(SelectPlatoon(i), UiText.N("Zug {0} auswählen"), platoon, KeyScope.Global, K(i == 10 ? Key.Key0 : Key.Key0 + i, KeyMods.Alt),
                NameArg: i, Lan: $"translateShortcutSelectPlatoon{i}",
                Hint: UiText.N("Alt+Taste: Zug wählen (zweimal: Kamera dorthin). Shift+Alt+Taste: hinzufügen. Gezählt wird in der Reihenfolge der Züge im Reiter.")));
        }
        // The original's keys where they are free here (- and Ä on a German keyboard), F10-F12 for its Komma, Punkt and Ö.
        list.AddRange(
        [
            new(SelectVisible, UiText.N("Sichtbare Einheiten wählen"), cmd, KeyScope.Commands, K(Key.F10),
                Hint: UiText.N("Eigene Einheiten auf dem Bildschirm, ohne Gebäude. Shift+Taste: zur Auswahl hinzufügen."), Lan: "translateShortcutSelectVisible"),
            new(SelectMilitaryVisible, UiText.N("Sichtbare Kampfeinheiten wählen"), cmd, KeyScope.Commands, K(Key.F11), Hint: UiText.N("Bewaffnete eigene Einheiten auf dem Bildschirm. Shift+Taste: hinzufügen."),
                Lan: "translateShortcutSelectMilitaryVisible"),
            new(SelectGroundVisible, UiText.N("Sichtbare Bodeneinheiten wählen"), cmd, KeyScope.Commands, K(Key.Slash), Hint: UiText.N("Eigene Fahrzeuge und Schiffe auf dem Bildschirm, ohne Flugeinheiten. Shift+Taste: hinzufügen."),
                Lan: "translateShortcutSelectGroundVisible"),
            new(SelectAirVisible, UiText.N("Sichtbare Flugeinheiten wählen"), cmd, KeyScope.Commands, K(Key.F12), Hint: UiText.N("Eigene Flugeinheiten auf dem Bildschirm. Shift+Taste: hinzufügen."),
                Lan: "translateShortcutSelectAirVisible"),
            new(SelectCivilVisible, UiText.N("Sichtbare Zivileinheiten wählen"), cmd, KeyScope.Commands, K(Key.Apostrophe),
                Hint: UiText.N("Unbewaffnete eigene Einheiten auf dem Bildschirm (Bauen, Ernten, Reparieren, Versorgen, Transport). Shift+Taste: hinzufügen."),
                Lan: "translateShortcutSelectCivilVisible"),
        ]);

        list.AddRange(
        [
            new(Stop, UiText.N("Stop"), cmd, KeyScope.Commands, K(Key.Z), Hint: UiText.N("Alle laufenden Aktionen abbrechen."), Lan: "translateShortcutStop"),
            new(Attack, UiText.N("Angreifen / Angriffsbewegung"), cmd, KeyScope.Commands, K(Key.X)),
            new(Harvest, UiText.N("Ernten"), cmd, KeyScope.Commands, K(Key.C), Lan: "translateCommandHarvest"),
            new(Rally, UiText.N("Zielort setzen"), cmd, KeyScope.Commands, K(Key.V),
                Hint: UiText.N("Fabriken: Zielort für neue Einheiten. Versorgungsdepots: wo ihre Transporter warten. Teleporter und Tunneleingänge: wohin Einheiten fahren, die dort herauskommen."),
                Lan: "translateShortcutSetAssemblyPoint"),
            new(ShowAssemblyPoint, UiText.N("Zielort zeigen"), cmd, KeyScope.Commands, K(Key.V, KeyMods.Shift),
                Hint: UiText.N("Die Kamera zum Zielort des ausgewählten Gebäudes. Im Original S."), Lan: "translateShortcutShowAssemblyPoint"),
            new(Repair, UiText.N("Reparieren"), cmd, KeyScope.Commands, K(Key.F2), Hint: UiText.N("Reparatureinheiten: Ziel anklicken (auch: der Befehlsklick auf eine beschädigte eigene Einheit oder ein Gebäude, je nach Maussteuerung links oder rechts).")),
            new(AutoRepair, UiText.N("Auto-Reparatur ein/aus"), cmd, KeyScope.Commands, K(Key.F3)),
            new(SupplyRequest, UiText.N("Munition anfordern"), cmd, KeyScope.Commands, K(Key.F4), Hint: UiText.N("Versorgungstransporter bringen den ausgewählten Einheiten zuerst Munition."),
                Lan: "translateShortcutSupplyRequest"),
            new(FetchSupply, UiText.N("Nachladen"), cmd, KeyScope.Commands, K(Key.F6), Hint: UiText.N("Zum Versorgungsdepot fahren (fliegen) und Munition laden."), Lan: "translateCommandGetSupply"),
            new(Capture, UiText.N("Übernehmen"), cmd, KeyScope.Commands, K(Key.F2, KeyMods.Shift),
                Hint: UiText.N("Reparatureinheiten: gelähmte feindliche Einheit oder Gebäude anklicken (auch: der Befehlsklick darauf, je nach Maussteuerung links oder rechts)."), Lan: "translateCommandCapture"),
            new(AutoCapture, UiText.N("Auto-Übernahme ein/aus"), cmd, KeyScope.Commands, K(Key.F3, KeyMods.Shift)),
            new(RepairerUpgrade, UiText.N("Einheit verbessern"), cmd, KeyScope.Commands, K(Key.F4, KeyMods.Shift),
                Hint: UiText.N("Reparatureinheiten UPG1: eigene Einheit oder Gebäude anklicken; sie bekommt die besten erforschten Teile."),
                Lan: "translateShortcutRepairerUpgrade"),
            // Not the lan's translateCommandRepaint: the German install calls the repaint command "Capture".
            new(Repaint, UiText.N("Umfärben"), cmd, KeyScope.Commands, K(Key.F6, KeyMods.Shift), Hint: UiText.N("Reparatureinheiten: eigene oder verbündete Einheit anklicken.")),
            new(ChangeWeapon, UiText.N("Gebäudebewaffnung ändern"), cmd, KeyScope.Commands, K(Key.F7, KeyMods.Shift), Lan: "translateShortcutChangeWeapon"),
            // The original binds no key to it: its translateShortcutUpgrade is the add-ons' row (AddOn).
            new(UpgradeAllWeapons, UiText.N("Gebäudewaffen verbessern"), cmd, KeyScope.Commands, K(Key.F4, KeyMods.Ctrl), Lan: "translateCommandUpgradeAllWeapons"),
            new(SuperAttack, UiText.N("Superwaffe abfeuern"), cmd, KeyScope.Commands, K(Key.X, KeyMods.Ctrl),
                Hint: UiText.N("Raketen- und Plasmakontrollzentren, Silos und Plasmakanonen: Zielpunkt anklicken. Im Original A."), Lan: "translateShortcutSuperAttack"),
            new(LayMine, UiText.N("Mine legen"), cmd, KeyScope.Commands, K(Key.M, KeyMods.Ctrl),
                Hint: UiText.N("Minenleger: Felder anklicken, auf denen sie Minen legen (Shift: weitere Felder). Im Original M."), Lan: "translateShortcutMine"),
            new(MineField, UiText.N("Minenfeld"), cmd, KeyScope.Commands, K(Key.F, KeyMods.Ctrl),
                Hint: UiText.N("Minenleger: Rechteck aufziehen. Nochmal drücken: jedes Feld, jedes zweite oder etwa jedes dritte.")),
            new(MineLine, UiText.N("Minenlinie"), cmd, KeyScope.Commands, K(Key.L, KeyMods.Ctrl), Hint: UiText.N("Minenleger: Anfang und Ende der Linie anklicken (oder ziehen)."),
                Lan: "translateCommandMineLine"),
            new(HoldPosition, UiText.N("Position halten"), cmd, KeyScope.Commands, K(Key.H),
                Hint: UiText.N("Die Einheiten halten an und bleiben stehen; sie feuern auf Feinde in Reichweite, verfolgen aber keine (Reaktion „Feste Position“)."),
                Lan: "translateShortcutHoldPosition"),
            new(Patrol, UiText.N("Patrouille"), cmd, KeyScope.Commands, K(Key.P, KeyMods.Ctrl), Hint: UiText.N("Zielpunkt anklicken: zwischen dem Standort und dem Ziel hin und her fahren."),
                Lan: "translateCommandPatrol"),
            new(Escort, UiText.N("Eskortieren"), cmd, KeyScope.Commands, K(Key.G, KeyMods.Ctrl), Hint: UiText.N("Eigene Einheit anklicken: neben ihr bleiben und Angreifer bekämpfen."),
                Lan: "translateShortcutEscort"),
            new(Retreat, UiText.N("Rückzug"), cmd, KeyScope.Commands, K(Key.H, KeyMods.Ctrl), Hint: UiText.N("Skript „Profi“: vom nächsten Feind wegfahren, bis keiner mehr in Sicht ist."),
                Lan: "translateCommandRetreat"),
            new(Land, UiText.N("Landen"), cmd, KeyScope.Commands, K(Key.D, KeyMods.Ctrl), Hint: UiText.N("Flugzeuge und Versorgungstransporter landen auf dem Feld unter ihnen."),
                Lan: "translateCommandLand"),
            // The state buttons had no keys in the original (Skript ändern: Alt+S, but S drives the camera here).
            new(MovementMode, UiText.N("Reaktion wechseln"), cmd, KeyScope.Commands, K(Key.B, KeyMods.Ctrl), Hint: UiText.N("Feind folgen, Gebiet halten (Profi) oder Feste Position.")),
            new(FireMode, UiText.N("Angriffsart wechseln"), cmd, KeyScope.Commands, K(Key.O, KeyMods.Ctrl), Hint: UiText.N("Skript „Profi“: Feuer frei, Verteidigung oder Feuerpause.")),
            new(Targeting, UiText.N("Zielsuche wechseln"), cmd, KeyScope.Commands, K(Key.T, KeyMods.Ctrl), Hint: UiText.N("Skript „Profi“: nächstes oder schwächstes Ziel.")),
            new(RetreatMode, UiText.N("Rückzugsmodus wechseln"), cmd, KeyScope.Commands, K(Key.U, KeyMods.Ctrl), Hint: UiText.N("Skript „Profi“: kein Rückzug, bei leerer Munition, bei 50 % oder 25 % Trefferpunkten.")),
            new(Lights, UiText.N("Licht wechseln"), cmd, KeyScope.Commands, K(Key.L, KeyMods.Alt),
                Hint: UiText.N("Licht der Fahrzeuge und Gebäude: automatisch, an oder aus. Nach den Regeln des Originals sind sie ohne Licht nachts nur aus halber Sichtweite zu sehen; Fahrzeuge fahren dann langsamer.")),
            new(ChangeScript, UiText.N("Skript ändern"), cmd, KeyScope.Commands, K(Key.K, KeyMods.Ctrl), Hint: UiText.N("Gefechtseinheit (Normal) oder (Profi). Im Original Alt+S; S fährt hier die Kamera."),
                Lan: "translateShortcutChangeUnitsScript"),
            new(RecordOrders, UiText.N("Befehle aufzeichnen"), cmd, KeyScope.Commands, K(Key.C, KeyMods.Shift),
                Hint: UiText.N("Start und Ende der Aufnahme: Befehle an die ausgewählten Einheiten werden gespeichert statt ausgeführt. Im Original R."),
                Lan: "translateShortcutRecord"),
            new(QuickRecord, UiText.N("Schnellaufzeichnung (gedrückt halten)"), cmd, KeyScope.Commands, K(Key.Capslock),
                Hint: UiText.N("Gedrückt halten und Befehle geben; beim Loslassen werden sie ausgeführt."), Lan: "translateShortcutQuickRecord"),
            new(ExecuteOrders, UiText.N("Befehlsliste ausführen"), cmd, KeyScope.Commands, K(Key.X, KeyMods.Shift), Hint: UiText.N("Die aufgezeichneten Befehle ausführen. Im Original X."),
                Lan: "translateShortcutExecute"),
            new(RepeatOrders, UiText.N("Befehle wiederholen"), cmd, KeyScope.Commands, K(Key.Z, KeyMods.Shift),
                Hint: UiText.N("Wiederholen ein/aus: die Befehlsliste läuft immer wieder von vorn (z. B. Wegpunkte abfahren). Im Original Z (deutsch: Y)."),
                Lan: "translateShortcutRepeat"),

            // Platoons: the original's keys (its shortcut table). The names are the install's texts when it has them.
            new(PlatoonCreate, UiText.N("Zug bilden"), platoon, KeyScope.Commands, K(Key.P),
                Hint: UiText.N("Die ausgewählten Einheiten zu einem Zug zusammenfassen: Sie halten ihre Formation, folgen einem Anführer und führen Befehle gemeinsam aus."),
                Lan: "translateShortcutCreatePlatoon"),
            new(PlatoonFormation, UiText.N("Zugformation wechseln"), platoon, KeyScope.Commands, K(Key.K),
                Hint: UiText.N("Wechselt zwischen Linie und Quadrat."), Lan: "translateShortcutKeepFormation"),
            new(PlatoonAdd, UiText.N("Einheit zum Zug hinzufügen"), platoon, KeyScope.Commands, K(Key.Equal), Lan: "translateShortcutPlatoonAddUnit"),
            new(PlatoonRemove, UiText.N("Einheit aus dem Zug entfernen"), platoon, KeyScope.Commands, K(Key.Minus), Lan: "translateShortcutPlatoonRemoveUnit"),
            new(PlatoonDispose, UiText.N("Zug auflösen"), platoon, KeyScope.Commands, K(Key.Backslash, KeyMods.Shift), Lan: "translateShortcutPlatoonDispose"),
            new(PlatoonRotateLeft, UiText.N("Zug nach links drehen"), platoon, KeyScope.Commands, K(Key.Bracketleft), Lan: "translateShortcutPlatoonRotateLeft"),
            new(PlatoonRotateRight, UiText.N("Zug nach rechts drehen"), platoon, KeyScope.Commands, K(Key.Bracketright), Lan: "translateShortcutPlatoonRotateRight"),

            new(Build, UiText.N("Baumenü"), build, KeyScope.Commands, K(Key.B)),
            new(AddOn, UiText.N("Anbau hinzufügen"), build, KeyScope.Commands, K(Key.B, KeyMods.Shift),
                Hint: UiText.N("Kraftwerke, Raketen- und Plasmakontrollzentren: den Anbau platzieren, den das Gebäude anbietet. Im Original B."), Lan: "translateShortcutUpgrade"),
            new(Wall, UiText.N("Mauer / Laserzaun"), build, KeyScope.Commands, K(Key.Comma)),
            new(Bridge, UiText.N("Brücke (nochmal: schmal/breit)"), build, KeyScope.Commands, K(Key.Period)),
            new(Terraform, UiText.N("Einebnen (nochmal: Graben)"), build, KeyScope.Commands, K(Key.Semicolon)),
            new(PlaceRotate, UiText.N("Gebäude drehen"), build, KeyScope.Placement, K(Key.R), Hint: UiText.N("Shift+Taste dreht zurück. Die Kamerataste auf derselben Taste ruht beim Platzieren."),
                Lan: "translateShortcutRotateBuilding"),
            new(Designer, UiText.N("Konstruktionszentrum"), build, KeyScope.Commands, K(Key.G), Lan: "translateConstructorDialogTitle"),
            new(TrayNextTab, UiText.N("Nächster Reiter"), build, KeyScope.Commands, K(Key.Tab), Hint: UiText.N("Shift+Taste: voriger Reiter."), Lan: "translateShortcutNextBuilderTab"),
            // The original's F2 repairs here (as its F5 and F6 save and reload): Ctrl on the same key.
            new(ResearchTree, UiText.N("Forschungsfenster öffnen"), build, KeyScope.Commands, K(Key.F2, KeyMods.Ctrl),
                Hint: UiText.N("Der Forschungsbaum, von überall: Linksklick reiht ein Thema mit allen fehlenden Voraussetzungen ein, Rechtsklick bricht ab. Im Original F2."),
                Lan: "translateShortcutResearch"),
        ]);
        for (var i = 0; i < TrayCount; i++)
            list.Add(new KeyActionDef(Tray(i), UiText.N("Bauleiste: Feld {0}"), build, KeyScope.Commands, K(TrayDefaults[i], TrayMods(i)), Hint: UiText.N("Shift+Taste: fünf auf einmal."), NameArg: i + 1));

        list.AddRange(
        [
            new(ToggleLayer, UiText.N("Tunnelansicht umschalten"), view, KeyScope.Global, K(Key.U), Lan: "translateShortcutToggleTunnels"),
            new(JumpToAlert, UiText.N("Zur letzten Meldung springen"), view, KeyScope.Global, K(Key.Space), Lan: "translateShortcutShowLastTalkEvent",
                Hint: UiText.N("Jeder weitere Druck führt eine Meldung weiter zurück, durch die Orte der letzten drei. Bleibt die Spielgeschwindigkeit gleich, ist ein Ort nach 30 Sekunden vergessen, Pausen nicht mitgezählt.")),
            // Every letter is taken (camera, commands, tray): F7, the free key in the F1-F9 row of the game's keys.
            new(MessageHistory, UiText.N("Nachrichten und Meldungen"), view, KeyScope.Global, K(Key.F7),
                Hint: UiText.N("Die letzten Nachrichten und Meldungen, die neueste oben. Ein Klick auf einen Eintrag mit Ort führt die Kamera dorthin.")),
            new(Help, UiText.N("Hilfe ein/aus"), view, KeyScope.Global, K(Key.F1)),
            // The original used Q, which turns the camera here: the key left of 1 (^ on German, ` on US keyboards) instead.
            new(SwitchWorld, UiText.N("Hauptbasis / Einsatzgebiet wechseln"), view, KeyScope.Global, K(Key.Quoteleft), K(Key.F8),
                Hint: UiText.N("Kampagne: zwischen Hauptbasis und Einsatzgebiet wechseln. Im Original war es Q; wer das möchte, legt hier Q fest (Q dreht sonst die Kamera nach links: „Tauschen“ legt die Drehung auf die alte Taste)."),
                Lan: "translateShortcutNextWorld"),
            new(CallTransporter, UiText.N("Transporter rufen"), view, KeyScope.Global, K(Key.T, KeyMods.Alt),
                Hint: UiText.N("Kampagne: dasselbe wie „Transporter rufen“ auf der Weltenleiste. Im Original T."), Lan: "translateShortcutCallTransporter"),
            // The original's F5 and F6 (quick save and "Nachladen" here): Ctrl on the same keys.
            new(Alliances, UiText.N("Allianzen"), view, KeyScope.Global, K(Key.F5, KeyMods.Ctrl),
                Hint: UiText.N("Die Mitspieler mit ihrem Status: Allianz anbieten, neutral oder Feind; Angebote annehmen oder ablehnen; Verbündeten Credits oder Einheiten senden. Im Original F5."),
                Lan: "translateShortcutAlliances"),
            new(GiveMoneyToAlly, UiText.N("Credits an Verbündete"), view, KeyScope.Global, K(Key.F6, KeyMods.Ctrl),
                Hint: UiText.N("Öffnet die Allianzen beim Betrag für den ersten Verbündeten. Im Original F6."), Lan: "translateShortcutGiveMoneyToAlly"),
            // The original's F9 (quick load here): Ctrl on the same key.
            new(PowerNetwork, UiText.N("Energiereichweite zeigen"), view, KeyScope.Global, K(Key.F9, KeyMods.Ctrl),
                Hint: UiText.N("Zeigt, wie weit Kraftwerke und Energietransmitter Gebäude mit Strom versorgen. Im Original F9."), Lan: "translateShortcutPowerNetwork"),
            // The original's Alt+G: its edge grid shows while key and modifier are held (Earth2150.exe 0x483C70); polled, not dispatched.
            new(EdgeGrid, UiText.N("Befahrbares Gelände zeigen"), view, KeyScope.Global, K(Key.G, KeyMods.Alt),
                Hint: UiText.N("Solange die Taste gehalten wird, zeigen Linien auf jedem Feld, wohin Bodeneinheiten von dort fahren können. Der Schalter „Wege“ an der Minikarte lässt sie an."),
                Lan: "translateShortcutShowEdgeGrid"),
            // The original's interface tabs on its own keys (Alt with Z, B, X, V; Num 7 changes the tab).
            new(PanelSelected, UiText.N("Selektiert-Register"), view, KeyScope.Commands, K(Key.Z, KeyMods.Alt), Hint: UiText.N("Die ausgewählten Einheiten und Gebäude."),
                Lan: "translateShortcutSelectSelectedTab"),
            new(PanelBuild, UiText.N("Bau-Register"), view, KeyScope.Commands, K(Key.B, KeyMods.Alt),
                Hint: UiText.N("Baufahrzeuge und was sie bauen: eines wählen, das Baumenü öffnet sich – die Kamera bleibt, wo sie ist."), Lan: "translateShortcutSelectBuildTab"),
            new(PanelBuildings, UiText.N("Gebäude-Register"), view, KeyScope.Commands, K(Key.X, KeyMods.Alt),
                Hint: UiText.N("Alle eigenen Gebäude. Linksklick wählt eines, ohne die Kamera zu bewegen (so produziert eine Fabrik von hier aus); Rechtsklick springt hin."),
                Lan: "translateShortcutSelectBuildingsTab"),
            new(PanelUnits, UiText.N("Einheiten-Register"), view, KeyScope.Commands, K(Key.V, KeyMods.Alt),
                Hint: UiText.N("Alle eigenen Einheiten nach Typ und Aufgabe. Linksklick wählt die Gruppe, Rechtsklick springt zur nächsten Einheit der Gruppe."),
                Lan: "translateShortcutSelectUnitsTab"),
            new(PanelPlatoons, UiText.N("Reiter „Züge“"), view, KeyScope.Commands, K(Key.C, KeyMods.Alt),
                Hint: UiText.N("Alle eigenen Züge in der Reihenfolge der Zugtasten. Linksklick wählt einen Zug, Rechtsklick springt zu seinem Anführer."),
                Lan: "translateShortcutSelectPlatoonsTab"),
            new(PanelNext, UiText.N("Interface-Register wechseln"), view, KeyScope.Commands, K(Key.Kp7), Hint: UiText.N("Shift+Taste: voriger Reiter."),
                Lan: "translateShortcutNextPanelTab"),

            new(QuickSave, UiText.N("Schnellspeichern"), sys, KeyScope.Global, K(Key.F5)),
            new(QuickLoad, UiText.N("Schnellladen"), sys, KeyScope.Global, K(Key.F9)),
            new(ReplayPause, UiText.N("Wiederholung: Pause / Weiter"), sys, KeyScope.Replay, K(Key.P)),
            // + and - on a German keyboard, = and - on a US one (Num +/- zoom the camera).
            new(ReplayFaster, UiText.N("Wiederholung: schneller"), sys, KeyScope.Replay, K(Key.Bracketright), K(Key.Equal)),
            new(ReplaySlower, UiText.N("Wiederholung: langsamer"), sys, KeyScope.Replay, K(Key.Slash), K(Key.Minus)),
            // The original's NumLock and Num * (its Num + and Num - zoom the camera here: Einfg and Entf instead).
            new(Pause, UiText.N("Pause"), sys, KeyScope.Commands, K(Key.Numlock), K(Key.Pause),
                Hint: UiText.N("Hält das Spiel an; Befehle, Bauaufträge und Forschung lassen sich weiter geben und laufen beim Fortsetzen an. Nicht im Netzwerkspiel."),
                Lan: "translateShortcutPause"),
            new(SpeedUp, UiText.N("Spiel schneller"), sys, KeyScope.Commands, K(Key.Insert), Hint: UiText.N("In Schritten von 25 % bis 250 %. Nicht im Netzwerkspiel."),
                Lan: "translateShortcutIncreaseSpeed"),
            new(SpeedDown, UiText.N("Spiel langsamer"), sys, KeyScope.Commands, K(Key.Delete), Hint: UiText.N("In Schritten von 25 % bis hinunter auf 25 %. Nicht im Netzwerkspiel."),
                Lan: "translateShortcutDecreaseSpeed"),
            new(SpeedDefault, UiText.N("Normale Spielgeschwindigkeit"), sys, KeyScope.Commands, K(Key.KpMultiply), Hint: UiText.N("Zurück auf 100 %."),
                Lan: "translateShortcutDefaultSpeed"),
        ]);
        return list;
    }

    /// <summary>Page group titles (UI language).</summary>
    public static string CategoryTitle(KeyCategory category) => category switch
    {
        KeyCategory.Camera => UiText.L("Kamera"),
        KeyCategory.Commands => UiText.L("Auswahl & Befehle"),
        KeyCategory.Platoons => KeyActionDef.Original("translateTabPlatoonsLong", "Züge"),
        KeyCategory.Build => KeyActionDef.Original("translateTabBuildLong", "Bauen"),
        KeyCategory.View => KeyActionDef.Original("translateInterfaceBarView", "Ansicht"),
        _ => UiText.L("System"),
    };
}
