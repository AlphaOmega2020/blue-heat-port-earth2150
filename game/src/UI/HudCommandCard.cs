using Earth2150.Controls;
using Earth2150.Core;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Command card left of the minimap: a 3×3 grid of context commands with hotkeys. Slots keep fixed positions so muscle
/// memory works (Stop Z, Angreifen X, Ernten C / Bauen B, Zielort V / Abbrechen Esc at their default physical keys;
/// rebindable, corner letters show the current binding); unavailable commands stay as faint placeholders. A slot can
/// hold alternatives for different unit kinds: slot 2 Ernten / Reparieren / Nachladen (transporters) / Munition
/// anfordern, slot 5 Einebnen / Auto-Reparatur / Nachladen; the first available one is shown (the buildings' Angreifen and
/// Munition fall back to slot 5, see the list).
/// </summary>
public partial class HudCommandCard : PanelContainer
{
    private readonly HudTile[] _slots = new HudTile[9];
    private Label _title = null!;

    public GameHud Hud { get; set; } = null!;

    /// <summary><paramref name="Hotkey"/>: a Controls.KeyActions id, null for the fixed Esc, or <see cref="NoKey"/>. <paramref name="Short"/>: the tile's caption where the name is too long for it; the tooltip keeps the name.</summary>
    private sealed record CommandDef(int Slot, string Glyph, string Caption, string? Hotkey, string Description, Func<HudSelection, bool> Available, Action Run, Func<GameHud, bool>? Active = null, string? Short = null);

    /// <summary>A command without a key (the original binds none to self-destruction, the production loop or the power switch).</summary>
    private const string NoKey = "";

    private CommandDef[] _commands = [];
    /// <summary>The command each slot currently shows (alternatives share a slot).</summary>
    private readonly CommandDef?[] _shown = new CommandDef?[9];
    /// <summary>The first available command of each slot in this pass of <see cref="Refresh"/> (null: none; unlike <see cref="_shown"/>, never stale).</summary>
    private readonly CommandDef?[] _available = new CommandDef?[9];
    private CommandDef[][] _bySlot = [];

    /// <summary>
    /// Whether the slot, evaluated earlier in this pass (slots go in ascending order), shows a command of another key: the fallback
    /// entries of the buildings' "Angreifen" and "Munition" show when it does. The units' own entry of the same key serves buildings too.
    /// </summary>
    private bool ShownByOtherCommand(int slot, string hotkey) => _available[slot] is { } held && held.Hotkey != hotkey;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(9));

        // Original command names from language.lan; the port's own text where an install lacks the id.
        static string T(string id, string fallback) => Menu.MenuText.T(id, fallback, raw: true);
        // The order click of the mouse scheme in force (the HUD is rebuilt when "Maussteuerung" changes): the hints name it.
        var originalClick = SelectionController.OriginalMouse;
        // The buildings' "Angreifen" and "Munition": on slots 1 and 2, and again on slot 5 where those are taken (see the list).
        var buildingAttack = new CommandDef(1, "attack", T("translateCommandAttack", "Angreifen"), KeyActions.Attack,
            T("translateCommandAttackDescription", "Objekt oder Punkt angreifen") + ": " +
            UiText.L("Feindliche Einheit oder Gebäude anklicken: Die bewaffneten Gebäude feuern darauf, solange es in Reichweite ist, bis es zerstört ist."),
            GameHud.HasArmedBuilding, () => Hud.BeginAttack(), h => h.Mode == HudMode.Attack);
        var buildingAmmo = new CommandDef(2, "ammo", T("translateCommandSendSupplyRequest", "Munition"), KeyActions.SupplyRequest,
            UiText.L("Munition anfordern: Das Gebäude bittet sein Versorgungsdepot um Munition, es schickt einen Transporter."),
            GameHud.HasAmmoBuilding, () => Hud.RequestSupply());
        _commands =
        [
            new(0, "stop", T("translateCommandStop", "Stop"), KeyActions.Stop, T("translateCommandStopDescription", "Alle laufenden Aktionen abbrechen"), s => s.Mobile.Count > 0, () => Hud.Stop()),
            new(1, "attack", T("translateCommandAttack", "Angreifen"), KeyActions.Attack, UiText.L("Ziel anklicken: angreifen. Boden: dorthin fahren (Einheiten greifen unterwegs an)."),
                s => s.Armed.Count > 0, () => Hud.BeginAttack(), h => h.Mode == HudMode.Attack),
            new(2, "harvest", T("translateCommandHarvest", "Ernten"), KeyActions.Harvest, UiText.L("Automatisches Ernten fortsetzen (Erz abbauen und zur Raffinerie bringen)."),
                s => s.Harvesters.Count > 0, () => Hud.Harvest()),
            new(3, "build", T("translateTabBuildLong", "Bauen"), KeyActions.Build, UiText.L("Baumenü öffnen: Gebäude auswählen und platzieren."),
                s => s.Constructors.Count > 0 || Hud.LcBuildPanel, () => Hud.ToggleBuildMenu(), h => h.BuildMenuRequested || h.Mode == HudMode.Place),
            new(4, "rally", T("translateCommandSetDestination", "Zielort"), KeyActions.Rally,
                originalClick ? UiText.L("Zielort für neue Einheiten setzen (auch: Linksklick auf den Boden).") : UiText.L("Zielort für neue Einheiten setzen (auch: Rechtsklick auf den Boden)."),
                s => s.Factories.Count > 0, () => Hud.BeginRally(), h => h.Mode == HudMode.Rally),
            new(4, "rally", T("translateCommandSetSuppliersLandingZone", "Zielort"), KeyActions.Rally,
                originalClick ? UiText.L("Zielort der Versorgungstransporter setzen: Dort warten sie auf Munitionsanfragen (auch: Linksklick auf den Boden).")
                    : UiText.L("Zielort der Versorgungstransporter setzen: Dort warten sie auf Munitionsanfragen (auch: Rechtsklick auf den Boden)."),
                s => s.SupplyCentres.Count > 0, () => Hud.BeginRally(), h => h.Mode == HudMode.Rally),
            new(6, "wall", T("translateCommandWall", "Mauer"), KeyActions.Wall,
                UiText.L("Mauer bauen: Anfang und Ende anklicken (oder ziehen); gerade oder diagonal. LC: Laserzaun aus Türmen mit Laserstrahlen."),
                s => Hud.WallBlueprintFor(s) != null, () => Hud.BeginWall(),
                h => h.LineKind is Simulation.Units.WorksKind.Wall or Simulation.Units.WorksKind.LaserWall),
            new(7, "bridge", T("translateCommandBridge2", "Breite Brücke"), KeyActions.Bridge,
                UiText.L("Brücke bauen: Ufer anklicken, dann das gegenüberliegende Ufer. Nochmal drücken: schmale / breite Brücke."),
                s => GameHud.BridgeFor(s) != null, () => Hud.BeginBridge(), h => h.LineKind == Simulation.Units.WorksKind.Bridge),
            new(5, "terraform", T("translateCommandFlatten", "Land einebnen"), KeyActions.Terraform,
                UiText.L("Land einebnen: Rechteck aufziehen, die Baufahrzeuge ebnen Feld für Feld ein (steiles Gelände wird befahrbar und bebaubar). Nochmal drücken: Graben ausheben (Linie; Fahrzeuge kommen nicht hinüber)."),
                s => Hud.CanTerraform(s), () => Hud.BeginTerraform(), h => h.LineKind is Simulation.Units.WorksKind.Flatten or Simulation.Units.WorksKind.Trench),
            // Repair and supply (GameHud.Support.cs); later alternatives of a slot give way to earlier available ones.
            new(2, "repair", T("translateCommandRepair", "Reparatur"), KeyActions.Repair,
                originalClick ? UiText.L("Reparieren: beschädigte eigene Einheit oder Gebäude anklicken (auch: Linksklick darauf). Reparaturen kosten nichts.")
                    : UiText.L("Reparieren: beschädigte eigene Einheit oder Gebäude anklicken (auch: Rechtsklick darauf). Reparaturen kosten nichts."),
                s => s.Repairers.Count > 0, () => Hud.BeginRepair(), h => h.Mode == HudMode.Repair),
            new(2, "reload", T("translateCommandGetSupply", "Nachladen"), KeyActions.FetchSupply,
                UiText.L("Nachladen: zum Versorgungsdepot fliegen und Munition für die wartenden Anfragen laden; bezahlt wird beim Laden."),
                s => s.Suppliers.Count > 0, () => Hud.FetchSupply()),
            new(2, "ammo", T("translateCommandSendSupplyRequest", "Munition"), KeyActions.SupplyRequest,
                UiText.L("Munition anfordern: Die Einheiten bitten ihr Versorgungsdepot um Munition, es schickt einen Transporter. Einheiten fordern auch selbst Munition an, wenn eine Waffe nur noch halb voll ist."),
                s => s.AmmoUnits.Count > 0, () => Hud.RequestSupply()),
            new(5, "autorepair", UiText.L("Auto-Rep."), KeyActions.AutoRepair,
                UiText.L("Automatische Reparatur ein/aus: Reparatureinheiten reparieren beschädigte Einheiten und Gebäude in der Nähe von selbst."),
                s => s.Repairers.Count > 0, () => Hud.ToggleAutoRepair(), h => h.Current.Repairers.Any(r => r.AutoRepair)),
            new(5, "reload", T("translateCommandGetSupply", "Nachladen"), KeyActions.FetchSupply,
                UiText.L("Nachladen: Flugzeuge fliegen zum Versorgungsdepot und laden über seinem Landeplatz nach, andere Einheiten fordern Munition an. Flugzeuge ohne Munition fliegen von selbst zurück."),
                s => s.AmmoUnits.Count > 0, () => Hud.FetchSupply()),
            // Routes (GameHud.Routes.cs): the original's mining and processing places; it has no keys for them.
            new(4, "harvest", T("translateCommandSetMine", "Abbauort"), NoKey,
                originalClick
                    ? UiText.L("Abbauort festlegen: eine Mine anklicken, aus der die Transporter Container holen, oder Erz, das die Erntefahrzeuge abbauen (auch: Linksklick darauf). Danach behalten sie ihre Mine und Raffinerie, ein Erntefahrzeug erntet nur noch nahe seinem Punkt oder seiner Raffinerie.")
                    : UiText.L("Abbauort festlegen: eine Mine anklicken, aus der die Transporter Container holen, oder Erz, das die Erntefahrzeuge abbauen (auch: Rechtsklick darauf). Danach behalten sie ihre Mine und Raffinerie, ein Erntefahrzeug erntet nur noch nahe seinem Punkt oder seiner Raffinerie."),
                s => s.Harvesters.Count > 0, () => Hud.BeginRouteSource(), h => h.Mode == HudMode.RouteSource),
            new(5, "rally", T("translateCommandSetRefinery", "Entladeort"), NoKey,
                originalClick
                    ? UiText.L("Entladeort festlegen: die Raffinerie oder Transportbasis anklicken, bei der die Transporter und Erntefahrzeuge entladen (auch: Linksklick darauf).")
                    : UiText.L("Entladeort festlegen: die Raffinerie oder Transportbasis anklicken, bei der die Transporter und Erntefahrzeuge entladen (auch: Rechtsklick darauf)."),
                s => s.Harvesters.Count > 0, () => Hud.BeginRouteDestination(), h => h.Mode == HudMode.RouteDestination),
            new(5, "ammo", UiText.L("Reaktion"), NoKey, // the original shows the setting itself (GameHud.SupplyReactionText)
                UiText.L("Reaktion auf Munitionsanfragen: wie lange das Depot wartet, bevor es einen Transporter zu Einheiten mit leerer Waffe schickt – schnell, mittel oder langsam, bei weiter entfernten länger. Anfragen, die die Einheiten selbst stellen, betrifft das nicht; füllen die Anfragen einen Transporter, startet er sofort."),
                s => s.SupplyCentres.Count > 0, () => Hud.CycleSupplyReaction()),
            // Take-over, upgrade, repaint (GameHud.Refit.cs) on the slots armed units, builders and factories use.
            new(1, "attack", T("translateCommandCapture", "Übernahme"), KeyActions.Capture,
                T("translateCommandSetColorDescription", "Ausgeschaltete feindliche Einheit übernehmen") + ": " +
                (originalClick
                    ? UiText.L("Gelähmte feindliche Einheit oder Gebäude anklicken (auch: Linksklick darauf). Die Reparatureinheit übernimmt es nach kurzer Zeit; es kostet nichts.")
                    : UiText.L("Gelähmte feindliche Einheit oder Gebäude anklicken (auch: Rechtsklick darauf). Die Reparatureinheit übernimmt es nach kurzer Zeit; es kostet nichts.")),
                s => GameHud.Capturers(s).Any(), () => Hud.BeginCapture(), h => h.Mode == HudMode.Capture),
            new(3, "build", T("translateCommandUpgrade", "Upgrade"), KeyActions.RepairerUpgrade,
                T("translateCommandUpgradeDescription", "Einheit upgraden") + ": " +
                UiText.L("Eigene Einheit oder Gebäude anklicken: Chassis, Schild und Waffen werden durch die besten erforschten ersetzt (Waffen zum halben Preis, Schild zum Aufpreis, Chassis kostenlos)."),
                s => GameHud.Upgraders(s).Any(), () => Hud.BeginUpgrade(), h => h.Mode == HudMode.Upgrade),
            new(4, "repair", UiText.L("Umfärben"), KeyActions.Repaint,
                UiText.L("Eigene oder verbündete Einheit anklicken: Sie bekommt die gewählte Farbe."),
                s => GameHud.Repainters(s).Any(), () => Hud.BeginRepaint(), h => h.Mode == HudMode.Repaint),
            new(6, "autorepair", UiText.L("Auto-Übern."), KeyActions.AutoCapture,
                T("translateCommandStateCaptureModeDescription", "Übernahmemodus ändern. Außer Gefecht gesetzte feindl. Einheiten und Gebäude können übernommen werden") + ". " +
                UiText.L("Ein: Reparatureinheiten übernehmen gelähmte Feinde in Sichtweite von selbst, wenn nichts zu reparieren ist."),
                s => GameHud.Capturers(s).Any(), () => Hud.ToggleAutoCapture(), h => GameHud.Capturers(h.Current).Any(r => r.AutoCapture)),
            new(7, "rally", T("translateCommandSetColor", "Rasse best."), NoKey,
                UiText.L("Einstellungen der Reparatureinheiten: welche Teile ein Upgrade ersetzt (Waffen, Chassis, Schild) und die Farbe zum Umfärben."),
                s => GameHud.Upgraders(s).Any() || GameHud.Repainters(s).Any(), () => Hud.OpenRepairerOptions()),
            // Buildings' weapons (GameHud.Refit.cs).
            new(3, "attack", T("translateCommandChangeWeapon", "Waffenwechsel"), KeyActions.ChangeWeapon,
                T("translateShortcutChangeWeapon", "Gebäudebewaffnung ändern") + ": " +
                UiText.L("Öffnet das Zentrum für Gebäude-Upgrades: für jede Waffenposition eine erforschte Waffe wählen (ihr Preis, eine bessere derselben Reihe den halben; sie wird unter einer Kuppel gebaut, die Position ist so lange unbewaffnet) und den Schildgenerator (der Preisunterschied; wirkt sofort)."),
                s => Hud.BuildingUpgradable(s).Any(), () => Hud.OpenBuildingDialog(), h => h.BuildingDialogOpen),
            new(6, "build", T("translateCommandUpgradeAllWeapons", "Waffenupgrade"), KeyActions.UpgradeAllWeapons,
                T("translateCommandUpgradeAllWeaponsDescription", "Waffen verbessern") + ": " +
                UiText.L("Jede Waffe des Gebäudes wird durch die beste erforschte ihrer Reihe ersetzt, jeweils zum halben Preis."),
                s => Hud.WeaponUpgradable(s).Any(), () => Hud.UpgradeAllWeapons()),
            // Headquarters' automation and power (GameHud.Power.cs); the original has no keys for them.
            new(1, "research", T("translateCommandHeadquatersAIResearches", "Forschung"), NoKey,
                T("translateCommandHeadquatersAIResearchesDescription", "Automatische Forschung") + ": " +
                UiText.L("Das Hauptquartier wählt die Forschung selbst, solange es Strom hat. Jedes Hauptquartier führt einen Auftrag, jeden Auftrag nur eines."),
                s => Hud.OffersHeadquartersMode(s, Simulation.Units.HeadquartersMode.Research), () => Hud.SetHeadquartersMode(Simulation.Units.HeadquartersMode.Research)),
            new(2, "build", T("translateCommandHeadquatersAIConstructions", "Konstruktion"), NoKey,
                T("translateCommandHeadquatersAIConstructionsDescription", "Automatische Einheitenkonstruktion") + ": " +
                UiText.L("Das Hauptquartier entwirft Einheiten aus den besten erforschten Teilen; sie erscheinen in den Bauleisten der Fabriken (Reiter „Auto“)."),
                s => Hud.OffersHeadquartersMode(s, Simulation.Units.HeadquartersMode.Construction), () => Hud.SetHeadquartersMode(Simulation.Units.HeadquartersMode.Construction)),
            new(4, "attack", T("translateCommandHeadquatersAICannonsAuto", "Autoupgrade"), NoKey,
                T("translateCommandHeadquatersAICannonsAutoDescription", "Auto-Upgrade Gebäude/Waffen") + ": " +
                UiText.L("Alle 10 Sekunden bekommen Gebäude mit einer besseren erforschten Waffe ihrer Reihe das Waffenupgrade (halber Preis), solange die Credits reichen."),
                s => Hud.OffersHeadquartersMode(s, Simulation.Units.HeadquartersMode.CannonsAuto), () => Hud.SetHeadquartersMode(Simulation.Units.HeadquartersMode.CannonsAuto)),
            new(5, "hold", T("translateCommandHeadquatersAIDefence", "Verteidigung"), NoKey,
                T("translateCommandHeadquatersAIDefenceDescription", "Automatische Basisverteidigung durch Platoons") + ": " +
                UiText.L("Untätige eigene Kampfeinheiten nahe der Basis greifen Feinde an, die in die Basis eindringen, und kehren danach zurück."),
                s => Hud.OffersHeadquartersMode(s, Simulation.Units.HeadquartersMode.Defence), () => Hud.SetHeadquartersMode(Simulation.Units.HeadquartersMode.Defence)),
            new(7, "stop", T("translateCommandHeadquatersAIStop", "Stop"), NoKey,
                T("translateCommandHeadquatersAIStopDescription", "Beenden der automatischen Einstellungen"),
                s => GameHud.Headquarters(s) is { HeadquartersMode: not Simulation.Units.HeadquartersMode.None }, () => Hud.SetHeadquartersMode(Simulation.Units.HeadquartersMode.None)),
            new(7, "solar", T("translateCommandPowerOff", "*Strom aus").TrimStart('*', ' '), NoKey,
                T("translateCommandPowerOffDescription", "Stromversorgung aus") + " / " + T("translateCommandPowerOnDescription", "Stromversorgung an") + ": " +
                UiText.L("Ausgeschaltete Gebäude verlassen ihr Energienetz und arbeiten nicht; ihr Strom geht an andere Gebäude im Netz."),
                s => GameHud.PowerSwitchable(s).Any(), () => Hud.TogglePower(), h => GameHud.PowerSwitchable(h.Current).Any(b => b.PowerOff)),
            // Building commands (GameHud.Economy.cs) on the slots units use: buildings have no stop or harvest. The original binds
            // no key to self-destruction or the production loop; its add-on key is B (translateShortcutUpgrade, row Upgrade 0x742B04 of
            // the key table at 0x7422A8: Shift+B here).
            new(0, "destruct", T("translateCommandAutodestruction", "Zerstörung"), NoKey,
                T("translateCommandAutodestructionDescription", "Selbstzerstörung") + ": " +
                UiText.L("Das Gebäude zerstört sich nach 10 Sekunden; noch einmal klicken bricht ab. Eine Baustelle wird so aufgegeben, die Credits für den noch nicht gebauten Teil kommen zurück."),
                s => GameHud.SelfDestructible(s).Any(), () => Hud.ToggleSelfDestruct(), h => GameHud.SelfDestructible(h.Current).Any(b => b.SelfDestructTicks > 0)),
            new(1, "loop", T("translateCommandProductionContinuous", "Wiederholen"), NoKey,
                T("translateCommandProductionContinuousDescription", "Produktionsschleife") + ": " +
                UiText.L("Die Fabrik baut ihre Warteschlange immer wieder: Jede fertige Einheit wird hinten wieder eingereiht."),
                s => s.Factories.Count > 0, () => Hud.ToggleProductionLoop(), h => h.Current.Factories.Count > 0 && h.Current.Factories.All(f => f.ProductionLoop)),
            new(2, "solar", T("translateCommandAddSolarBattery", "Solarzelle"), KeyActions.AddOn,
                T("translateCommandAddSolarBatteryDescription", "Solarzelle hinzufügen") + ": " +
                UiText.L("Neben dem Kraftwerk oder einer seiner Solarzellen platzieren (höchstens 10). Nur angeschlossene Solarzellen liefern Strom."),
                s => Hud.AddOnMaster(s, "SolarBattery") != null, () => Hud.BeginAddOn("SolarBattery"), h => h.Ghost.AddOnMaster != null && h.Mode == HudMode.Place),
            new(2, "reactor", T("translateCommandAddGenerator", "Atomreaktor"), KeyActions.AddOn,
                T("translateCommandAddGeneratorDescription", "Neuen Atomreaktor hinzufügen") + ": " +
                UiText.L("Neben dem Kraftwerk oder einem seiner Reaktoren platzieren (höchstens 4); jeder Reaktor liefert zusätzlichen Strom."),
                s => Hud.AddOnMaster(s, "Generator") != null, () => Hud.BeginAddOn("Generator"), h => h.Ghost.AddOnMaster != null && h.Mode == HudMode.Place),
            // Teleporters (GameHud.Teleport.cs): the original's "Ziel festlegen" and "Ziel zeigen" (only with a destination); the
            // original binds no key to them.
            new(4, "rally", T("translateCommandSetTeleportDestination", "Ziel festlegen"), NoKey,
                T("translateCommandSetTeleportDestinationDescription", "Zielteleporter festlegen") + ": " +
                (originalClick
                    ? UiText.L("Einen eigenen oder verbündeten Teleporter anklicken (auch: Linksklick darauf). Fahrzeuge, die auf die Plattform fahren, kommen dort heraus; für den Rückweg braucht der andere Teleporter sein eigenes Ziel.")
                    : UiText.L("Einen eigenen oder verbündeten Teleporter anklicken (auch: Rechtsklick darauf). Fahrzeuge, die auf die Plattform fahren, kommen dort heraus; für den Rückweg braucht der andere Teleporter sein eigenes Ziel.")),
                s => GameHud.Teleporters(s).Any(), () => Hud.BeginTeleportDestination(), h => h.Mode == HudMode.Teleport),
            new(5, "escort", T("translateCommandShowTeleportDestination", "Ziel zeigen"), NoKey,
                T("translateCommandShowTeleportDestinationDescription", "Zielteleporter zeigen"),
                s => Hud.ConnectedTeleporters(s).Any(), () => Hud.ShowTeleportDestination()),
            // The mass-destruction line (GameHud.SuperWeapons.cs): add-ons (the original's B, row Upgrade 0x742B04), the shot (its A,
            // row SuperAttack 0x742AF0: Ctrl+X here, command 0xF8), the weather control's orders (no keys).
            new(2, "silo", T("translateCommandAddSilos", "Silo hinzu"), KeyActions.AddOn,
                T("translateCommandAddSilosDescription", "Silo hinzufügen") + ": " +
                UiText.L("Neben dem Raketenkontrollzentrum oder einem seiner Silos platzieren (höchstens 4). Ein Versorgungstransporter bringt jedem Silo seine Rakete (5.000 CR, Forschung „ballistische Atomrakete“)."),
                s => Hud.AddOnMaster(s, "Silos") != null, () => Hud.BeginAddOn("Silos"), h => h.Ghost.AddOnMaster != null && h.Mode == HudMode.Place),
            new(2, "plasma", T("translateCommandAddPlasmaCannon", "Kanone hinzu"), KeyActions.AddOn,
                T("translateCommandAddPlasmaCannonDescription", "Plasmakanone hinzufügen") + ": " +
                UiText.L("Neben dem Plasmakontrollzentrum oder einer seiner Kanonen platzieren (höchstens 4). Jede Kanone lädt sich nach dem Bau und nach jedem Schuss 200 Sekunden lang auf."),
                s => Hud.AddOnMaster(s, "PlasmaCannon") != null, () => Hud.BeginAddOn("PlasmaCannon"), h => h.Ghost.AddOnMaster != null && h.Mode == HudMode.Place),
            new(1, "attack", T("translateCommandAttack", "Angreifen"), KeyActions.SuperAttack,
                T("translateCommandAttackDescription", "Objekt oder Punkt angreifen") + ": " +
                UiText.L("Zielpunkt anklicken, überall auf der Karte. Das Kontrollzentrum gibt den Schuss an seinen nächsten Anbau weiter (Silo oder Kanone), der feuert, sobald er bereit ist. Trifft alle Einheiten im Umkreis, auch eigene."),
                s => Hud.SuperShooters(s).Any(), () => Hud.BeginSuperFire(), h => h.Mode == HudMode.SuperFire),
            // The buildings' share of the units' commands (GameHud.BuildingCommands.cs): armed towers attack a unit (the original's
            // command 8, row Attack 0x742974), buildings ask for ammunition (0x1A, row SupplyRequest 0x7429C4), the destination of
            // teleporters (slot 1: 4 and 5 hold their own target) and tunnel entrances (0xFB, row SetAssemblyPoint 0x742B2C), "Zielort
            // zeigen" (its S, row ShowAssemblyPoint 0x742B40). A slot shows its first available entry, so a building's own commands (a
            // factory's, headquarters', teleporter's, control centre's, add-ons, "Zielort zeigen") take slot 1 or 2 from "Angreifen" and "Munition": these then show on slot 5 (their second
            // entries, last of the slot, so that they displace none). Where slot 5 is taken too (a headquarters' mode, the supply
            // centre's "Reaktion", a connected teleporter's "Ziel zeigen", a factory with both commands shows attack only) there is
            // no tile and only the key X / F4 works [port].
            new(1, "rally", T("translateCommandSetDestination", "Zielort"), KeyActions.Rally,
                originalClick ? UiText.L("Zielort für Einheiten setzen, die aus dem Teleporter oder Tunneleingang kommen (auch: Linksklick auf den Boden).")
                    : UiText.L("Zielort für Einheiten setzen, die aus dem Teleporter oder Tunneleingang kommen (auch: Rechtsklick auf den Boden)."),
                s => GameHud.HasRole(s, Simulation.Units.StructureRole.Teleporter), () => Hud.BeginRally(), h => h.Mode == HudMode.Rally),
            new(4, "rally", T("translateCommandSetDestination", "Zielort"), KeyActions.Rally,
                originalClick ? UiText.L("Zielort für Einheiten setzen, die aus dem Teleporter oder Tunneleingang kommen (auch: Linksklick auf den Boden).")
                    : UiText.L("Zielort für Einheiten setzen, die aus dem Teleporter oder Tunneleingang kommen (auch: Rechtsklick auf den Boden)."),
                s => GameHud.HasRole(s, Simulation.Units.StructureRole.TunnelEntrance), () => Hud.BeginRally(), h => h.Mode == HudMode.Rally),
            // "Zeigen" only where the command goes to a supply centre's place; else "Zielort zeigen" (the first building's point).
            new(2, "escort", T("translateCommandShowSuppliersLandingZone", "Zeigen"), KeyActions.ShowAssemblyPoint,
                T("translateCommandShowSuppliersLandingZoneDescription", "Zielort der Versorgungstransporter zeigen"),
                GameHud.ShowsSupplyCentre, () => Hud.ShowAssemblyPoint()),
            new(2, "escort", T("translateShortcutShowAssemblyPoint", "Zielort zeigen"), KeyActions.ShowAssemblyPoint,
                UiText.L("Die Kamera zum Zielort des Gebäudes, sobald einer gesetzt ist."),
                GameHud.HasDestination, () => Hud.ShowAssemblyPoint(), Short: T("translateCommandShowSuppliersLandingZone", "Zeigen")),
            new(5, "ammo", T("translateShortcutGiveMoneyToAlly", "Credits an Verbündete"), KeyActions.GiveMoneyToAlly,
                UiText.L("Öffnet die Allianzen beim Betrag für den ersten Verbündeten."),
                GameHud.HasRefinery, () => DiplomacyPanel.Current?.OpenGiveMoney(), Short: UiText.L("CR senden")),
            new(1, "rain", T("translateCommandRain", "Regen"), NoKey,
                T("translateCommandRainDescription", "Regen") + ": " +
                UiText.L("Ab halber Ladung. Regenwolken über dem Ziel (Umkreis 30 Felder, 2 Minuten): Solarzellen darunter liefern bis zu 60 % weniger Strom."),
                s => Hud.OffersWeather(s, Simulation.WeatherOrder.Rain), () => Hud.BeginWeather(Simulation.WeatherOrder.Rain), h => h.Mode == HudMode.Weather),
            new(1, "snow", T("translateCommandSnow", "Schnee"), NoKey,
                T("translateCommandSnowDescription", "Schnee") + ": " +
                UiText.L("Ab halber Ladung. Schneewolken über dem Ziel (Umkreis 30 Felder, 2 Minuten): Einheiten im dichten Schnee sehen eine Sichtstufe weniger, Solarzellen liefern weniger Strom."),
                s => Hud.OffersWeather(s, Simulation.WeatherOrder.Snow), () => Hud.BeginWeather(Simulation.WeatherOrder.Snow), h => h.Mode == HudMode.Weather),
            new(2, "storm", T("translateCommandRainStorm", "Gewitter"), NoKey,
                T("translateCommandRainStormDescription", "Gewitter auslösen") + ": " +
                UiText.L("Volle Ladung. Ein Gewitter über dem Ziel (Umkreis 30 Felder, anderthalb Minuten): Blitze schlagen auf Anhöhen ein und treffen, was dort steht (meist 800 Schaden), auch eigene Einheiten."),
                s => Hud.OffersWeather(s, Simulation.WeatherOrder.RainStorm), () => Hud.BeginWeather(Simulation.WeatherOrder.RainStorm), h => h.Mode == HudMode.Weather),
            new(2, "meteor", T("translateCommandMeteorRain", "Meteoriten"), NoKey,
                T("translateCommandMeteorRainDescription", "Meteoritenschauer starten") + ": " +
                UiText.L("Volle Ladung. Ein Meteoritenschauer über dem Ziel (Umkreis 30 Felder, anderthalb Minuten): jeder Meteorit trifft alles im Umkreis von 2 bis 4 Feldern (meist 800 Schaden), auch eigene Einheiten."),
                s => Hud.OffersWeather(s, Simulation.WeatherOrder.MeteorRain), () => Hud.BeginWeather(Simulation.WeatherOrder.MeteorRain), h => h.Mode == HudMode.Weather),
            // After the weather orders, which have no key: a tower selected with a weather control centre must not hide them.
            buildingAttack,
            buildingAmmo,
            new(4, "wind", T("translateCommandWind", "Wind"), NoKey,
                T("translateCommandWindDescription", "Wind") + ": " +
                UiText.L("Ab halber Ladung. Wind in Richtung des angeklickten Punkts (anderthalb Minuten): er treibt die Wolken vor sich her."),
                s => Hud.OffersWeather(s, Simulation.WeatherOrder.Wind), () => Hud.BeginWeather(Simulation.WeatherOrder.Wind), h => h.Mode == HudMode.Weather),
            new(5, "clearsky", T("translateCommandClearSky", "Klarer Himmel"), NoKey,
                T("translateCommandClearSkyDescription", "Klarer Himmel") + ": " +
                UiText.L("Volle Ladung. Löst die Regen- oder Schneewolke am angeklickten Ort auf (auch ein Gewitter)."),
                s => Hud.OffersWeather(s, Simulation.WeatherOrder.ClearSky), () => Hud.BeginWeather(Simulation.WeatherOrder.ClearSky), h => h.Mode == HudMode.Weather),
            // The buildings' "Angreifen" and "Munition" on slot 5 where slot 1 or 2 shows another command (after every slot-5 entry above).
            buildingAttack with { Slot = 5, Available = s => GameHud.HasArmedBuilding(s) && ShownByOtherCommand(1, KeyActions.Attack) },
            buildingAmmo with { Slot = 5, Available = s => GameHud.HasAmmoBuilding(s) && ShownByOtherCommand(2, KeyActions.SupplyRequest) },
            // Minelayers (GameHud.Mines.cs), ahead of the combat orders on the same slots.
            new(3, "mine", T("translateCommandAddPoint", "Mine legen"), KeyActions.LayMine,
                T("translateCommandAddPointDescription", "Mine legen") + ": " +
                UiText.L("Felder anklicken: die Minenleger fahren hin und legen je eine Mine (Shift: weitere Felder)."),
                s => s.Minelayers.Count > 0, () => Hud.BeginMines(Simulation.Units.MinePattern.Point),
                h => h.Mode == HudMode.Mines && h.MinePattern == Simulation.Units.MinePattern.Point),
            new(4, "minefield", UiText.L("Minenfeld"), KeyActions.MineField,
                T("translateCommandMineClose", "Minenlegen 100%") + " / " + T("translateCommandMineMedium", "Minenlegen 50%") + " / " +
                T("translateCommandMineFar", "Minenlegen 25%") + ": " +
                UiText.L("Rechteck aufziehen. Nochmal drücken wechselt zwischen jedem Feld, jedem zweiten (Schachbrett) und etwa jedem dritten Feld (zufällig)."),
                s => s.Minelayers.Count > 0, () => Hud.BeginMineField(),
                h => h.Mode == HudMode.Mines && h.MinePattern is Simulation.Units.MinePattern.Close or Simulation.Units.MinePattern.Medium or Simulation.Units.MinePattern.Far),
            new(6, "mineline", T("translateCommandMineLine", "Minenlinie"), KeyActions.MineLine,
                T("translateCommandMineLineDescription", "Minenlegen in jedem Feld der ausgewählten Gegend") + ": " +
                UiText.L("Anfang und Ende anklicken (oder ziehen): eine Mine auf jedem Feld der Linie."),
                s => s.Minelayers.Count > 0, () => Hud.BeginMines(Simulation.Units.MinePattern.Line),
                h => h.Mode == HudMode.Mines && h.MinePattern == Simulation.Units.MinePattern.Line),
            // The combat unit scripts' orders (GameHud.Orders.cs) on the slots builders and factories use.
            new(3, "patrol", T("translateCommandPatrol", "Patrouille"), KeyActions.Patrol,
                T("translateCommandPatrolDescription", "Zwischen zwei Punkten patrouillieren") + ": " +
                UiText.L("Zielpunkt anklicken. Die Einheiten fahren zwischen ihrem Standort und dem Ziel hin und her und bekämpfen, was sie treffen."),
                s => GameHud.GroundArmed(s).Any(), () => Hud.BeginPatrol(), h => h.Mode == HudMode.Patrol),
            new(4, "escort", T("translateCommandEscort", "Eskorte"), KeyActions.Escort,
                T("translateCommandEscortDescription", "Einheit begleiten") + ": " +
                UiText.L("Eigene Einheit anklicken. Die Einheiten bleiben neben ihr (höchstens 2 Felder) und bekämpfen, was sie unterwegs treffen."),
                s => GameHud.GroundArmed(s).Any(), () => Hud.BeginEscort(), h => h.Mode == HudMode.Escort),
            new(6, "hold", T("translateCommandHoldPosition", "Feste Position"), KeyActions.HoldPosition,
                T("translateCommandHoldPositionDescription", "Position halten") + ": " +
                UiText.L("Anhalten und stehen bleiben: Feinde in Reichweite werden beschossen, aber nicht verfolgt."),
                s => s.Armed.Any(Simulation.SimWorld.HasCombatScript), () => Hud.HoldPosition(), h => h.HoldingPosition(h.Current)),
            new(7, "retreat", T("translateCommandRetreat", "Rückzug"), KeyActions.Retreat,
                T("translateCommandRetreatDescription", "Sofort zurück") + ": " +
                UiText.L("Skript „Profi“: vom nächsten Feind in Sicht wegfahren, bis keiner mehr zu sehen ist."),
                s => Hud.RetreatUnits(s).Any(), () => Hud.Retreat()),
            new(7, "land", T("translateCommandLand", "Landen"), KeyActions.Land,
                T("translateCommandLandDescription", "Sofort hier landen!") + " " + // no colon after the exclamation mark
                UiText.L("Flugzeuge und Versorgungstransporter landen auf dem Feld unter ihnen (nicht auf Wasser oder Gebäuden). Am Boden können Bodenwaffen sie treffen; jeder Fahrbefehl lässt sie wieder starten, Versorgungstransporter auch der Ruf ihres Versorgungsdepots."),
                s => GameHud.HasLanders(s), () => Hud.Land()),
            new(8, "cancel", T("translateDialogButtonCancel", "Abbrechen"), null, UiText.L("Aktuellen Modus abbrechen / Menü schließen."),
                _ => Hud.Mode != HudMode.None || Hud.BuildMenuRequested, () =>
                {
                    if (Hud.Mode != HudMode.None)
                        Hud.CancelMode();
                    else
                        Hud.BuildMenuRequested = false;
                }),
        ];

        _bySlot = Enumerable.Range(0, _slots.Length).Select(i => _commands.Where(c => c.Slot == i).ToArray()).ToArray();
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(6));
        AddChild(box);
        _title = HudStyle.Label(Menu.MenuText.T("translateOptionsCommands", "Befehle"), 12, HudStyle.TextDim, HudStyle.Medium);
        _title.Uppercase = true;
        box.AddChild(_title);

        var grid = new GridContainer { Columns = 3, MouseFilter = MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", HudStyle.Px(6));
        grid.AddThemeConstantOverride("v_separation", HudStyle.Px(6));
        box.AddChild(grid);
        for (var i = 0; i < _slots.Length; i++)
        {
            var tile = new HudTile { CustomMinimumSize = HudStyle.Px(70, 70), Disabled = true };
            var slot = i;
            tile.Activated += _ => _shown[slot]?.Run();
            grid.AddChild(tile);
            _slots[i] = tile;
            Show(i, _commands.FirstOrDefault(c => c.Slot == i));
        }

        BuildPlatoonBlock(box);
        // The combat units' state buttons and the order list (HudStanceStrip).
        _stances = new HudStanceStrip { Hud = Hud };
        box.AddChild(_stances);
    }

    private HudStanceStrip _stances = null!;

    /// <summary>Puts a command on its slot's tile (glyph, caption, current key, tooltip).</summary>
    private void Show(int slot, CommandDef? def)
    {
        if (def == null || _shown[slot] == def)
            return;
        _shown[slot] = def;
        var tile = _slots[slot];
        tile.Glyph = def.Glyph;
        tile.Caption = def.Short ?? def.Caption;
        // Current binding (the HUD is rebuilt when bindings change); unbound commands show no letter.
        var label = def.Hotkey == null ? HudStyle.KeyLabel(Key.Escape) : def.Hotkey == NoKey ? "" : InputBindings.Label(def.Hotkey);
        tile.Hotkey = label;
        tile.TooltipFactory = () => HudTooltip.Build(def.Caption, def.Description, [], label.Length > 0 ? UiText.F("Taste: {0}", label) : UiText.L("Keine Taste belegt"));
    }

    public void Refresh(HudSelection selection)
    {
        Visible = selection.Units.Count > 0;
        if (!Visible)
            return;
        _stances.Refresh(selection);
        for (var slot = 0; slot < _slots.Length; slot++)
        {
            var defs = _bySlot[slot];
            if (defs.Length == 0)
                continue;
            var def = defs.FirstOrDefault(c => c.Available(selection));
            _available[slot] = def;
            var available = def != null;
            def ??= _shown[slot] ?? defs[0];
            Show(slot, def);
            var tile = _slots[slot];
            tile.Disabled = !available;
            tile.Modulate = available ? Colors.White : new Color(1, 1, 1, 0.35f);
            tile.Highlight = available && def.Active?.Invoke(Hud) == true;
        }

        foreach (var (tile, index) in _slots.Select((t, i) => (t, i)))
        {
            if (_commands.All(c => c.Slot != index))
                tile.Modulate = new Color(1, 1, 1, 0.25f);
        }

        RefreshPlatoonBlock(selection);
    }
}

/// <summary>Short notices under the resource bar ("Nicht genug Credits", "Forschung abgeschlossen: ..."), fading out.</summary>
public partial class HudToasts : VBoxContainer
{
    private const double Lifetime = 3.2;
    private const int MaxItems = 4;
    private readonly List<(PanelContainer Panel, double Age)> _items = [];

    /// <summary>The height of <see cref="MaxItems"/> toasts one above the other at the HUD's scale, in pixels (the box gives each whole pixels): windows near them begin below.</summary>
    public static float FullHeight => MaxItems * Mathf.Ceil(HudStyle.Medium.GetHeight(HudStyle.Px(16)) + 2 * HudStyle.Pxf(5)) + (MaxItems - 1) * HudStyle.Px(4);

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AddThemeConstantOverride("separation", HudStyle.Px(4));
        Alignment = AlignmentMode.Begin;
    }

    public void Show(string text, Color color)
    {
        // A repeat of the newest message refreshes it instead of stacking.
        if (_items.Count > 0 && _items[^1].Panel.GetChild<Label>(0).Text == text)
        {
            _items[^1] = (_items[^1].Panel, 0);
            return;
        }

        var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        var style = HudStyle.Box(new Color(0.02f, 0.025f, 0.03f, 0.88f), color with { A = 0.75f }, 1, 4, 0);
        style.BorderWidthLeft = HudStyle.Px(3);
        style.ContentMarginLeft = style.ContentMarginRight = HudStyle.Pxf(14);
        style.ContentMarginTop = style.ContentMarginBottom = HudStyle.Pxf(5);
        panel.AddThemeStyleboxOverride("panel", style);
        var label = HudStyle.Label(text, 16, color.Lightened(0.25f), HudStyle.Medium);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        panel.AddChild(label);
        AddChild(panel);
        _items.Add((panel, 0));
        while (_items.Count > MaxItems)
        {
            _items[0].Panel.QueueFree();
            _items.RemoveAt(0);
        }
    }

    public override void _Process(double delta)
    {
        for (var i = _items.Count - 1; i >= 0; i--)
        {
            var (panel, age) = _items[i];
            age += delta;
            _items[i] = (panel, age);
            panel.Modulate = new Color(1, 1, 1, age < 0.15 ? (float)(age / 0.15) : age > Lifetime - 0.6 ? (float)Math.Max(0, (Lifetime - age) / 0.6) : 1);
            if (age < Lifetime)
                continue;
            panel.QueueFree();
            _items.RemoveAt(i);
        }
    }
}
