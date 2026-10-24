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

    // Auswahl & Befehle
    public const string GroupPrefix = "group_";
    public const string Halt = "halt";
    public const string Stop = "cmd_stop";
    public const string Attack = "cmd_attack";
    public const string Harvest = "cmd_harvest";
    public const string Rally = "cmd_rally";
    // Repair and supply (see Simulation SimWorld.Support); all letters are taken, so they start on F-keys.
    public const string Repair = "cmd_repair";
    public const string AutoRepair = "cmd_auto_repair";
    public const string SupplyRequest = "cmd_supply_request";
    public const string FetchSupply = "cmd_fetch_supply";

    // Züge (issue #10). The keys are the original's (docs/formats/ECO.md, "Platoons in the engine").
    public const string PlatoonCreate = "platoon_create";
    public const string PlatoonFormation = "platoon_formation";
    public const string PlatoonAdd = "platoon_add";
    public const string PlatoonRemove = "platoon_remove";
    public const string PlatoonDispose = "platoon_dispose";
    public const string PlatoonRotateLeft = "platoon_rotate_left";
    public const string PlatoonRotateRight = "platoon_rotate_right";
    /// <summary>Opens and closes the platoons tab of the tray.</summary>
    public const string PlatoonsTab = "platoons_tab";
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

    // Ansicht
    public const string ToggleLayer = "toggle_layer";
    public const string JumpToAlert = "jump_to_alert";
    /// <summary>Opens and closes the message history ("Nachrichten und Meldungen", UI.HudMessageLog); the original had no such key.</summary>
    public const string MessageHistory = "message_history";
    public const string Help = "toggle_help";
    /// <summary>Campaign missions: switch between the home base and the mission area (the original's Q).</summary>
    public const string SwitchWorld = "switch_world";

    // System
    public const string QuickSave = "quick_save";
    public const string QuickLoad = "quick_load";
    public const string ReplayPause = "replay_pause";
    public const string ReplayFaster = "replay_faster";
    public const string ReplaySlower = "replay_slower";

    public const int GroupCount = 9;
    public const int TrayCount = 10;
    /// <summary>Platoons that have a key of their own (Alt+1..Alt+0): the first ten.</summary>
    public const int PlatoonKeyCount = 10;

    /// <summary>Control group action (1..9).</summary>
    public static string Group(int number) => GroupPrefix + number;

    /// <summary>Select platoon action (1..10; the tenth is on the 0 key).</summary>
    public static string SelectPlatoon(int number) => SelectPlatoonPrefix + number;

    /// <summary>Tray tile action (0-based index, left to right, top to bottom).</summary>
    public static string Tray(int index) => TrayPrefix + (index + 1);

    /// <summary>
    /// Default tray keys: the letters left over by the camera, commands and groups (U is the tunnel view). P and K are the
    /// original's keys for forming a platoon and keeping its formation, so the fifth and seventh tile are on F10 and F11.
    /// </summary>
    private static readonly Key[] TrayDefaults = [Key.T, Key.Y, Key.I, Key.O, Key.F10, Key.J, Key.F11, Key.L, Key.N, Key.M];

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
        };

        for (var i = 1; i <= GroupCount; i++)
        {
            list.Add(new KeyActionDef(Group(i), UiText.N("Gruppe {0}"), cmd, KeyScope.Global, K(Key.Key0 + i), Flags: KeyActionFlags.NoModifiers, NameArg: i,
                Hint: UiText.N("Taste: Gruppe wählen (zweimal: Kamera dorthin). Strg+Taste: speichern. Shift+Taste: hinzufügen.")));
        }

        for (var i = 1; i <= PlatoonKeyCount; i++)
        {
            list.Add(new KeyActionDef(SelectPlatoon(i), UiText.N("Zug {0} auswählen"), platoon, KeyScope.Global, K(i == 10 ? Key.Key0 : Key.Key0 + i, KeyMods.Alt),
                NameArg: i, Lan: $"translateShortcutSelectPlatoon{i}",
                Hint: UiText.N("Alt+Taste: Zug wählen (zweimal: Kamera dorthin). Shift+Alt+Taste: hinzufügen. Gezählt wird in der Reihenfolge der Züge im Reiter.")));
        }

        list.AddRange(
        [
            new(Halt, UiText.N("Anhalten"), cmd, KeyScope.Commands, K(Key.H), Hint: UiText.N("Alle ausgewählten Einheiten halten an.")),
            new(Stop, UiText.N("Stop"), cmd, KeyScope.Commands, K(Key.Z), Hint: UiText.N("Alle laufenden Aktionen abbrechen."), Lan: "translateShortcutStop"),
            new(Attack, UiText.N("Angreifen / Angriffsbewegung"), cmd, KeyScope.Commands, K(Key.X)),
            new(Harvest, UiText.N("Ernten"), cmd, KeyScope.Commands, K(Key.C), Lan: "translateCommandHarvest"),
            new(Rally, UiText.N("Zielort setzen"), cmd, KeyScope.Commands, K(Key.V), Hint: UiText.N("Fabriken: Zielort für neue Einheiten."), Lan: "translateShortcutSetAssemblyPoint"),
            new(Repair, UiText.N("Reparieren"), cmd, KeyScope.Commands, K(Key.F2), Hint: UiText.N("Reparatureinheiten: Ziel anklicken (auch: Rechtsklick auf eine beschädigte eigene Einheit oder ein Gebäude).")),
            new(AutoRepair, UiText.N("Auto-Reparatur ein/aus"), cmd, KeyScope.Commands, K(Key.F3)),
            new(SupplyRequest, UiText.N("Munition anfordern"), cmd, KeyScope.Commands, K(Key.F4), Hint: UiText.N("Versorgungstransporter bringen den ausgewählten Einheiten zuerst Munition."),
                Lan: "translateShortcutSupplyRequest"),
            new(FetchSupply, UiText.N("Nachladen"), cmd, KeyScope.Commands, K(Key.F6), Hint: UiText.N("Zum Versorgungsdepot fahren (fliegen) und Munition laden."), Lan: "translateCommandGetSupply"),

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
            new(PlatoonsTab, UiText.N("Reiter „Züge“"), platoon, KeyScope.Commands, K(Key.C, KeyMods.Alt), Lan: "translateShortcutSelectPlatoonsTab"),

            new(Build, UiText.N("Baumenü"), build, KeyScope.Commands, K(Key.B)),
            new(Wall, UiText.N("Mauer / Laserzaun"), build, KeyScope.Commands, K(Key.Comma)),
            new(Bridge, UiText.N("Brücke (nochmal: schmal/breit)"), build, KeyScope.Commands, K(Key.Period)),
            new(Terraform, UiText.N("Einebnen (nochmal: Graben)"), build, KeyScope.Commands, K(Key.Semicolon)),
            new(PlaceRotate, UiText.N("Gebäude drehen"), build, KeyScope.Placement, K(Key.R), Hint: UiText.N("Shift+Taste dreht zurück. Die Kamerataste auf derselben Taste ruht beim Platzieren."),
                Lan: "translateShortcutRotateBuilding"),
            new(Designer, UiText.N("Konstruktionszentrum"), build, KeyScope.Commands, K(Key.G), Lan: "translateConstructorDialogTitle"),
            new(TrayNextTab, UiText.N("Nächster Reiter"), build, KeyScope.Commands, K(Key.Tab), Hint: UiText.N("Shift+Taste: voriger Reiter."), Lan: "translateShortcutNextBuilderTab"),
        ]);
        for (var i = 0; i < TrayCount; i++)
            list.Add(new KeyActionDef(Tray(i), UiText.N("Bauleiste: Feld {0}"), build, KeyScope.Commands, K(TrayDefaults[i]), Hint: UiText.N("Shift+Taste: fünf auf einmal."), NameArg: i + 1));

        list.AddRange(
        [
            new(ToggleLayer, UiText.N("Tunnelansicht umschalten"), view, KeyScope.Global, K(Key.U), Lan: "translateShortcutToggleTunnels"),
            new(JumpToAlert, UiText.N("Zur letzten Meldung springen"), view, KeyScope.Global, K(Key.Space), Lan: "translateShortcutShowLastTalkEvent"),
            // Every letter is taken (camera, commands, tray): F7, the free key in the F1-F9 row of the game's keys.
            new(MessageHistory, UiText.N("Nachrichten und Meldungen"), view, KeyScope.Global, K(Key.F7),
                Hint: UiText.N("Die letzten Nachrichten und Meldungen, die neueste oben. Ein Klick auf einen Eintrag mit Ort führt die Kamera dorthin.")),
            new(Help, UiText.N("Hilfe ein/aus"), view, KeyScope.Global, K(Key.F1)),
            // The original used Q, which turns the camera here: the key left of 1 (^ on German, ` on US keyboards) instead.
            new(SwitchWorld, UiText.N("Hauptbasis / Einsatzgebiet wechseln"), view, KeyScope.Global, K(Key.Quoteleft), K(Key.F8),
                Hint: UiText.N("Kampagne: zwischen Hauptbasis und Einsatzgebiet wechseln. Im Original war es Q; wer das möchte, legt hier Q fest (Q dreht sonst die Kamera nach links: „Tauschen“ legt die Drehung auf die alte Taste)."),
                Lan: "translateShortcutNextWorld"),

            new(QuickSave, UiText.N("Schnellspeichern"), sys, KeyScope.Global, K(Key.F5)),
            new(QuickLoad, UiText.N("Schnellladen"), sys, KeyScope.Global, K(Key.F9)),
            new(ReplayPause, UiText.N("Wiederholung: Pause / Weiter"), sys, KeyScope.Replay, K(Key.P)),
            // + and - on a German keyboard, = and - on a US one (Num +/- zoom the camera).
            new(ReplayFaster, UiText.N("Wiederholung: schneller"), sys, KeyScope.Replay, K(Key.Bracketright), K(Key.Equal)),
            new(ReplaySlower, UiText.N("Wiederholung: langsamer"), sys, KeyScope.Replay, K(Key.Slash), K(Key.Minus)),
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
