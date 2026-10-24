using Earth2150.Controls;
using Earth2150.Core;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Command card left of the minimap: a 3×3 grid of context commands with hotkeys. Slots keep fixed positions so muscle
/// memory works (Stop Z, Angreifen X, Ernten C / Bauen B, Zielort V / Abbrechen Esc at their default physical keys;
/// rebindable, corner letters show the current binding); unavailable commands stay as faint placeholders. A slot can
/// hold alternatives for different unit kinds: slot 2 Ernten / Reparieren / Nachladen (transporters) / Munition
/// anfordern, slot 5 Einebnen / Auto-Reparatur / Nachladen; the first available one is shown.
/// </summary>
public partial class HudCommandCard : PanelContainer
{
    private readonly HudTile[] _slots = new HudTile[9];
    private Label _title = null!;

    public GameHud Hud { get; set; } = null!;

    /// <summary><paramref name="Hotkey"/>: a Controls.KeyActions id, or null for the fixed Esc.</summary>
    private sealed record CommandDef(int Slot, string Glyph, string Caption, string? Hotkey, string Description, Func<HudSelection, bool> Available, Action Run, Func<GameHud, bool>? Active = null);

    private CommandDef[] _commands = [];
    /// <summary>The command each slot currently shows (alternatives share a slot).</summary>
    private readonly CommandDef?[] _shown = new CommandDef?[9];
    private CommandDef[][] _bySlot = [];

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(9));

        // Original command names from language.lan; the port's own text where an install lacks the id.
        static string T(string id, string fallback) => Menu.MenuText.T(id, fallback, raw: true);
        _commands =
        [
            new(0, "stop", T("translateCommandStop", "Stop"), KeyActions.Stop, T("translateCommandStopDescription", "Alle laufenden Aktionen abbrechen"), s => s.Mobile.Count > 0, () => Hud.Stop()),
            new(1, "attack", T("translateCommandAttack", "Angreifen"), KeyActions.Attack, UiText.L("Ziel anklicken: angreifen. Boden: dorthin fahren (Einheiten greifen unterwegs an)."),
                s => s.Armed.Count > 0, () => Hud.BeginAttack(), h => h.Mode == HudMode.Attack),
            new(2, "harvest", T("translateCommandHarvest", "Ernten"), KeyActions.Harvest, UiText.L("Automatisches Ernten fortsetzen (Erz abbauen und zur Raffinerie bringen)."),
                s => s.Harvesters.Count > 0, () => Hud.Harvest()),
            new(3, "build", T("translateTabBuildLong", "Bauen"), KeyActions.Build, UiText.L("Baumenü öffnen: Gebäude auswählen und platzieren."),
                s => s.Constructors.Count > 0, () => Hud.ToggleBuildMenu(), h => h.BuildMenuRequested || h.Mode == HudMode.Place),
            new(4, "rally", T("translateCommandSetDestination", "Zielort"), KeyActions.Rally, UiText.L("Zielort für neue Einheiten setzen (auch: Rechtsklick auf den Boden)."),
                s => s.Factories.Count > 0, () => Hud.BeginRally(), h => h.Mode == HudMode.Rally),
            new(6, "wall", T("translateCommandWall", "Mauer"), KeyActions.Wall,
                UiText.L("Mauer bauen: Anfang und Ende anklicken (oder ziehen); gerade oder diagonal. LC: Laserzaun aus Türmen mit Laserstrahlen."),
                s => GameHud.WallBlueprintFor(s) != null, () => Hud.BeginWall(),
                h => h.LineKind is Simulation.Units.WorksKind.Wall or Simulation.Units.WorksKind.LaserWall),
            new(7, "bridge", T("translateCommandBridge2", "Breite Brücke"), KeyActions.Bridge,
                UiText.L("Brücke bauen: Ufer anklicken, dann das gegenüberliegende Ufer. Nochmal drücken: schmale / breite Brücke."),
                s => GameHud.BridgeFor(s) != null, () => Hud.BeginBridge(), h => h.LineKind == Simulation.Units.WorksKind.Bridge),
            new(5, "terraform", T("translateCommandFlatten", "Land einebnen"), KeyActions.Terraform,
                UiText.L("Land einebnen: Rechteck aufziehen, die Baufahrzeuge ebnen Feld für Feld ein (steiles Gelände wird befahrbar und bebaubar). Nochmal drücken: Graben ausheben (Linie; Fahrzeuge kommen nicht hinüber)."),
                s => Hud.CanTerraform(s), () => Hud.BeginTerraform(), h => h.LineKind is Simulation.Units.WorksKind.Flatten or Simulation.Units.WorksKind.Trench),
            // Repair and supply (GameHud.Support.cs); later alternatives of a slot give way to earlier available ones.
            new(2, "repair", T("translateCommandRepair", "Reparatur"), KeyActions.Repair,
                UiText.L("Reparieren: beschädigte eigene Einheit oder Gebäude anklicken (auch: Rechtsklick darauf). Reparaturen kosten nichts."),
                s => s.Repairers.Count > 0, () => Hud.BeginRepair(), h => h.Mode == HudMode.Repair),
            new(2, "reload", T("translateCommandGetSupply", "Nachladen"), KeyActions.FetchSupply,
                UiText.L("Nachladen: zum nächsten Versorgungsdepot fahren (fliegen) und Munition für die Versorgung laden."),
                s => s.Suppliers.Count > 0, () => Hud.FetchSupply()),
            new(2, "ammo", T("translateCommandSendSupplyRequest", "Munition"), KeyActions.SupplyRequest,
                UiText.L("Munition anfordern: Versorgungstransporter beliefern diese Einheiten zuerst. Einheiten fordern auch selbst Munition an, wenn eine Waffe nur noch halb voll ist."),
                s => s.AmmoUnits.Count > 0, () => Hud.RequestSupply()),
            new(5, "autorepair", UiText.L("Auto-Rep."), KeyActions.AutoRepair,
                UiText.L("Automatische Reparatur ein/aus: Reparatureinheiten reparieren beschädigte Einheiten und Gebäude in der Nähe von selbst."),
                s => s.Repairers.Count > 0, () => Hud.ToggleAutoRepair(), h => h.Current.Repairers.Any(r => r.AutoRepair)),
            new(5, "reload", T("translateCommandGetSupply", "Nachladen"), KeyActions.FetchSupply,
                UiText.L("Nachladen: zum nächsten Versorgungsdepot fahren (fliegen) und Munition laden. Flugzeuge ohne Munition fliegen von selbst zurück."),
                s => s.AmmoUnits.Count > 0, () => Hud.FetchSupply()),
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
    }

    /// <summary>Puts a command on its slot's tile (glyph, caption, current key, tooltip).</summary>
    private void Show(int slot, CommandDef? def)
    {
        if (def == null || _shown[slot] == def)
            return;
        _shown[slot] = def;
        var tile = _slots[slot];
        tile.Glyph = def.Glyph;
        tile.Caption = def.Caption;
        // Current binding (the HUD is rebuilt when bindings change); unbound commands show no letter.
        var label = def.Hotkey == null ? HudStyle.KeyLabel(Key.Escape) : InputBindings.Label(def.Hotkey);
        tile.Hotkey = label;
        tile.TooltipFactory = () => HudTooltip.Build(def.Caption, def.Description, [], label.Length > 0 ? UiText.F("Taste: {0}", label) : UiText.L("Keine Taste belegt"));
    }

    public void Refresh(HudSelection selection)
    {
        Visible = selection.Units.Count > 0;
        if (!Visible)
            return;
        for (var slot = 0; slot < _slots.Length; slot++)
        {
            var defs = _bySlot[slot];
            if (defs.Length == 0)
                continue;
            var def = defs.FirstOrDefault(c => c.Available(selection));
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
    private readonly List<(PanelContainer Panel, double Age)> _items = [];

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
        while (_items.Count > 4)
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
