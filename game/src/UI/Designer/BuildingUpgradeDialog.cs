using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI.Designer;

/// <summary>
/// The original's "Zentrum für Gebäude-Upgrades" (translateConstructorBuildingsDialogTitle: the Konstruktionszentrum
/// dialog in its building mode, Earth2150.exe 0x4FB2E2), in the unit designer's style and with its cards: a weapon for
/// each hard point ("Ausrüstung n": the researched parts that fit it, one card per upgrade line, and "Leer") and the
/// shield generator ("Schildgenerator": none, small, medium, big up to the building's MaxShieldUpgrade, locked until
/// researched), the building's live preview and values, and what the change costs. "Update" sends the original's
/// commands: a weapon change per changed hard point (0x11B, Simulation ChangeWeaponCommand: the new part's price, half
/// for a better one of the same line, built under a copula) and the shield (0x11C, SetBuildingShieldCommand: the price
/// difference, working at once). Esc or "Abbrechen" closes it; the game goes on meanwhile (the original's option to
/// pause in this window is not offered).
/// </summary>
public partial class BuildingUpgradeDialog : PanelContainer
{
    public GameHud Hud { get; set; } = null!;

    private int _buildingId;
    /// <summary>Main part chosen per hard point ("" = empty); null: unchanged.</summary>
    private readonly Dictionary<int, string> _weapons = [];
    /// <summary>Shield generator level chosen (-1 none); null: unchanged.</summary>
    private int? _shield;
    private string _researchKey = "";

    private Label _title = null!;
    private VBoxContainer _slots = null!;
    private DesignPreview _preview = null!;
    private GridContainer _stats = null!;
    private Label _cost = null!;
    private Label _warning = null!;
    private Button _apply = null!;

    private DesignRules Rules => DesignStore.Rules;

    /// <summary>The building being upgraded (null once it is gone).</summary>
    public Unit? Building => Hud?.World?.Find(_buildingId) is { IsAlive: true } b && b.Owner == Hud.Player ? b : null;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(14));
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(10));
        AddChild(box);

        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _title = HudStyle.Label("", 20, HudStyle.Text, HudStyle.Bold);
        _title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_title);
        var close = new Button { Text = "×", FocusMode = FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(30, 30), TooltipText = UiText.L("Schließen (Esc)") };
        close.Pressed += () => Hud.CloseBuildingDialog();
        header.AddChild(close);
        box.AddChild(header);

        var body = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", HudStyle.Px(14));
        box.AddChild(body);

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = HudStyle.Px(480, 420), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _slots = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _slots.AddThemeConstantOverride("separation", HudStyle.Px(6));
        scroll.AddChild(_slots);
        body.AddChild(scroll);
        body.AddChild(new VSeparator { Modulate = new Color(1, 1, 1, 0.25f) });

        var column = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(HudStyle.Px(300), 0) };
        column.AddThemeConstantOverride("separation", HudStyle.Px(6));
        body.AddChild(column);
        var frame = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(0, HudStyle.Px(200)) };
        var frameStyle = HudStyle.Inset(0);
        frameStyle.BgColor = new Color(0.05f, 0.062f, 0.075f, 0.95f);
        frame.AddThemeStyleboxOverride("panel", frameStyle);
        _preview = new DesignPreview { Name = "Preview" };
        frame.AddChild(_preview);
        column.AddChild(frame);
        column.AddChild(SectionLabel(UiText.L("Werte")));
        _stats = new GridContainer { Columns = 2, MouseFilter = MouseFilterEnum.Ignore };
        _stats.AddThemeConstantOverride("h_separation", HudStyle.Px(14));
        _stats.AddThemeConstantOverride("v_separation", HudStyle.Px(1));
        column.AddChild(_stats);
        _warning = HudStyle.Label("", 13, HudStyle.Warn, HudStyle.Medium);
        _warning.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _warning.CustomMinimumSize = new Vector2(HudStyle.Px(280), 0);
        column.AddChild(_warning);
        column.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        _cost = HudStyle.Label("", 16, HudStyle.Credits, HudStyle.Bold);
        column.AddChild(_cost);

        var buttons = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        buttons.AddThemeConstantOverride("separation", HudStyle.Px(6));
        var cancel = new Button { Text = Menu.MenuText.T("translateDialogButtonCancel", "Abbrechen"), FocusMode = FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(110, 34) };
        cancel.Pressed += () => Hud.CloseBuildingDialog();
        buttons.AddChild(cancel);
        _apply = new Button
        {
            Text = Menu.MenuText.T("translateConstructorUpdate", "Update"), FocusMode = FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(0, 34),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _apply.AddThemeFontOverride("font", HudStyle.Bold);
        _apply.Pressed += Apply;
        buttons.AddChild(_apply);
        column.AddChild(buttons);
    }

    /// <summary>Opens the window for a building with nothing chosen yet.</summary>
    public void Open(Unit building)
    {
        _buildingId = building.Id;
        _weapons.Clear();
        _shield = null;
        Refresh();
    }

    public override void _Process(double delta)
    {
        if (!Visible || Hud?.World == null)
            return;
        if (Building == null)
        {
            Hud.CloseBuildingDialog();
            return;
        }

        var key = $"{Hud.World.Player(Hud.Player).Research.Completed.Count}/{Building.TypeId}/{Building.ShieldGenerator?.Id}/{Building.IsRefitting}";
        if (key != _researchKey)
            Refresh();
        else
            UpdateResult();
    }

    // ------------------------------------------------------------------ choices

    private bool Available(ParEntity entity) => Hud.World.MeetsRequirements(Hud.Player, entity.RequiredResearch);

    /// <summary>The main part a hard point ends with now (a change under way counts as done).</summary>
    private static string Fitted(Unit building, int slot) =>
        BlueprintParts.Parse(building.RefitBlueprint ?? building.TypeId).At(slot).FirstOrDefault() ?? "";

    /// <summary>The parts that fit a hard point: the building's faction's (or neutral) weapons and equipment with a price.</summary>
    private IEnumerable<ParEntity> PartsFor(Unit building, uint hardPoint) =>
        GameAssets.Rules.Entities.Where(e => (e.Faction == HudCatalog.FactionOf(building.TypeId) || e.Faction == ParFaction.Neutral) && e.PlugType is { } plug &&
                                             SimWorld.Fits(plug, hardPoint) && (e.Cost ?? 0) > 0 && e.Kind != ParEntityKind.UpgradeCopula);

    /// <summary>"Update" (QA).</summary>
    public Button ApplyButton => _apply;

    /// <summary>How many choices a hard point offers (lines plus "Leer"; QA).</summary>
    public int ChoiceCount(int slot)
    {
        if (Building is not { } building || slot >= Hud.World.HardPointsOf(building).Count)
            return 0;
        return Rules.LineHeads(PartsFor(building, Hud.World.HardPointsOf(building)[slot])).Count + 1;
    }

    /// <summary>Chooses a main part for a hard point ("" empties it; QA and the cards).</summary>
    public void ChooseWeapon(int slot, string part)
    {
        if (Building is not { } building)
            return;
        if (Fitted(building, slot) == part)
            _weapons.Remove(slot);
        else
            _weapons[slot] = part;
        Refresh();
    }

    /// <summary>Chooses the shield generator level (-1 none; QA and the cards).</summary>
    public void ChooseShield(int level)
    {
        if (Building is not { } building)
            return;
        if ((building.ShieldGenerator?.Level ?? -1) == level)
            _shield = null;
        else
            _shield = level;
        Refresh();
    }

    /// <summary>What the chosen changes cost now: weapon changes (half for the same line) and the shield's price difference.</summary>
    public int PendingCost()
    {
        if (Building is not { } building)
            return 0;
        var cost = 0;
        foreach (var (slot, part) in _weapons)
        {
            if (part.Length > 0)
                cost += Hud.World.WeaponChangeCost(building, slot, Mount(building, slot, part));
        }

        if (_shield is { } level && building.Stats.ShieldOptions.FirstOrDefault(s => s.Level == level) is { } shield)
            cost += shield.Cost - (building.ShieldGenerator?.Cost ?? 0);
        return cost;
    }

    /// <summary>The new mount of a hard point: the main part, keeping a sub-part the old main part carried when the line stays.</summary>
    private static List<string> Mount(Unit building, int slot, string part)
    {
        var mount = BlueprintParts.Parse(building.RefitBlueprint ?? building.TypeId).At(slot).ToList();
        if (mount.Count > 1 && RulesAdapter.PartOf(mount[0])?.Line.Contains(part) == true)
            return [part, .. mount.Skip(1)];
        return [part];
    }

    /// <summary>Sends the chosen changes ("Update") and closes the window.</summary>
    public void Apply()
    {
        if (Building is not { } building)
            return;
        var player = Hud.Player;
        foreach (var (slot, part) in _weapons.OrderBy(e => e.Key))
            Hud.Selection.IssueOrder(new ChangeWeaponCommand(player, building.Id, slot, part.Length == 0 ? "" : string.Join("@", Mount(building, slot, part))));
        if (_shield is { } level)
            Hud.Selection.IssueOrder(new SetBuildingShieldCommand(player, building.Id, level));
        if (_weapons.Count + (_shield != null ? 1 : 0) > 0)
            Hud.Toast(UiText.F("Gebäude-Upgrade: {0}", HudCatalog.DisplayName(building.TypeId)), HudStyle.Good);
        _weapons.Clear();
        _shield = null;
        Hud.CloseBuildingDialog();
    }

    // ------------------------------------------------------------------ building the window

    private void Refresh()
    {
        if (Building is not { } building)
            return;
        _researchKey = $"{Hud.World.Player(Hud.Player).Research.Completed.Count}/{building.TypeId}/{building.ShieldGenerator?.Id}/{building.IsRefitting}";
        _title.Text = $"{Menu.MenuText.T("translateConstructorBuildingsDialogTitle", "Zentrum für Gebäude-Upgrades")}  ·  {HudCatalog.DisplayName(building.TypeId)}";
        foreach (var child in _slots.GetChildren())
        {
            _slots.RemoveChild(child);
            child.QueueFree();
        }

        var hardPoints = Hud.World.HardPointsOf(building);
        for (var slot = 0; slot < hardPoints.Count; slot++)
        {
            if (hardPoints[slot] == 0)
                continue;
            var index = slot;
            var fitted = Fitted(building, slot);
            var chosen = _weapons.TryGetValue(slot, out var c) ? c : fitted;
            _slots.AddChild(SlotHeader(Menu.MenuText.T("translateConstructorEmptySlot", "Ausrüstung %d", raw: true).Replace("%d", (slot + 1).ToString()),
                fitted.Length > 0 ? UiText.F("jetzt: {0}", HudCatalog.ShortName(HudCatalog.Name(fitted))) : UiText.L("jetzt leer")));
            var grid = CardGrid();
            foreach (var line in Rules.LineHeads(PartsFor(building, hardPoints[slot])))
            {
                var members = Rules.Line(line);
                var inLine = members.FirstOrDefault(m => m.Name == chosen);
                var part = inLine ?? Rules.Best(line, Available);
                var cost = part.Name == fitted ? 0 : Hud.World.WeaponChangeCost(building, slot, [part.Name]);
                var card = new DesignerCard
                {
                    Portrait = Hud.Portraits.Get(part.Name, Hud.Player),
                    Title = HudCatalog.ShortName(HudCatalog.Name(part.Name)),
                    Detail = part.Name == fitted ? UiText.L("eingebaut") : UiText.F("Bauzeit {0}", HudStyle.Duration(part.BuildTime ?? 0)),
                    Cost = cost,
                    Locked = !Available(part),
                    Upgrade = inLine != null && members.LastOrDefault(Available) is { } best && members.ToList().IndexOf(best) > members.ToList().IndexOf(inLine),
                    ButtonPressed = inLine != null,
                    CustomMinimumSize = HudStyle.Px(228, 48),
                };
                card.Pressed += () =>
                {
                    var target = inLine != null && members.LastOrDefault(Available) is { } newest ? newest : part;
                    if (Available(target))
                        ChooseWeapon(index, target.Name);
                    else
                    {
                        Hud.Toast(UiText.L("Noch nicht erforscht"), HudStyle.Warn);
                        Refresh();
                    }

                    Hud.PlayClick();
                };
                grid.AddChild(card);
            }

            var empty = new DesignerCard
            {
                Title = UiText.L("Leer"), Detail = UiText.L("Waffe ausbauen"), ButtonPressed = chosen.Length == 0, CustomMinimumSize = HudStyle.Px(228, 48),
            };
            empty.Pressed += () =>
            {
                ChooseWeapon(index, "");
                Hud.PlayClick();
            };
            grid.AddChild(empty);
            _slots.AddChild(grid);
        }

        var options = building.Stats.ShieldOptions;
        if (options.Count > 0)
        {
            var current = building.ShieldGenerator?.Level ?? -1;
            var chosen = _shield ?? current;
            _slots.AddChild(SlotHeader(Menu.MenuText.T("translateConstructorRadioShield", "Schildgenerator"), UiText.L("wirkt sofort, voll geladen")));
            var grid = CardGrid();
            var none = new DesignerCard
            {
                Title = UiText.L("Kein Schild"), Detail = current >= 0 ? UiText.L("ausbauen: kein Geld zurück") : UiText.L("eingebaut"), ButtonPressed = chosen < 0,
                CustomMinimumSize = HudStyle.Px(228, 48),
            };
            none.Pressed += () =>
            {
                ChooseShield(-1);
                Hud.PlayClick();
            };
            grid.AddChild(none);
            foreach (var option in options)
            {
                var researched = Hud.World.MeetsRequirements(Hud.Player, option.RequiredResearch);
                var difference = option.Cost - (building.ShieldGenerator?.Cost ?? 0);
                var card = new DesignerCard
                {
                    Portrait = Hud.Portraits.Get(option.Id, Hud.Player),
                    Title = HudCatalog.ShortName(HudCatalog.Name(option.Id)),
                    Detail = UiText.F("{0} Schildpunkte · {1:0.#}/s", HudStyle.Number(option.Max), SimWorld.TicksPerSecond / (float)Math.Max(option.RegenTicks, 1)),
                    Cost = option.Level == current ? 0 : Math.Max(difference, 0),
                    Locked = !researched,
                    ButtonPressed = option.Level == chosen,
                    CustomMinimumSize = HudStyle.Px(228, 48),
                };
                var level = option.Level;
                card.Pressed += () =>
                {
                    if (researched)
                        ChooseShield(level);
                    else
                    {
                        Hud.Toast(UiText.L("Noch nicht erforscht"), HudStyle.Warn);
                        Refresh();
                    }

                    Hud.PlayClick();
                };
                grid.AddChild(card);
            }

            _slots.AddChild(grid);
        }

        UpdateResult();
    }

    /// <summary>The preview, the values and the price of the chosen changes.</summary>
    private void UpdateResult()
    {
        if (Building is not { } building)
            return;
        var parts = BlueprintParts.Parse(building.RefitBlueprint ?? building.TypeId);
        foreach (var (slot, part) in _weapons)
            parts.Set(slot, part.Length == 0 ? [] : Mount(building, slot, part));
        var blueprint = parts.ToString();
        _preview.Display(blueprint, Hud.Player, HudCatalog.FactionOf(building.TypeId));
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var shield = _shield is { } level ? stats.ShieldOptions.FirstOrDefault(s => s.Level == level) : building.ShieldGenerator;

        foreach (var child in _stats.GetChildren())
        {
            _stats.RemoveChild(child);
            child.QueueFree();
        }

        void Stat(string key, string value)
        {
            _stats.AddChild(HudStyle.Label(key, 13, HudStyle.TextDim));
            _stats.AddChild(HudStyle.Label(value, 13, HudStyle.Text, HudStyle.Medium));
        }

        static string Lan(string id, string fallback) => Menu.MenuText.T(id, fallback, raw: true).Split(':')[0].Trim();
        Stat(Lan("translateConstructorHP", "HP"), $"{HudStyle.Number(building.Hp)} / {HudStyle.Number(building.MaxHp)}");
        Stat(Lan("translateConstructorArmour", "Panzerung"), $"{stats.Armor} %");
        Stat(Lan("translateConstructorShield", "Schild"), shield != null ? HudStyle.Number(shield.Max) : "–");
        if (stats.Weapons.Count > 0)
        {
            Stat(Lan("translateConstructorDamage", "Schaden"), WeaponRating.Total(Hud.World, Hud.Player, stats.Weapons).ToString());
            Stat(Lan("translateConstructorRange", "Reichweite"), $"{stats.Weapons.Max(w => w.Range.ToFloat()):0}");
        }

        var time = 0;
        foreach (var (slot, part) in _weapons)
        {
            if (part.Length > 0 && RulesAdapter.PartOf(part) is { } info && part != Fitted(building, slot))
                time = Math.Max(time, info.BuildTicks);
        }

        if (time > 0)
            Stat(UiText.L("Bauzeit"), HudStyle.Duration(time));

        var cost = PendingCost();
        var changes = _weapons.Count + (_shield != null ? 1 : 0);
        var money = Hud.World.Player(Hud.Player).Money;
        _cost.Text = changes == 0 ? "" : cost >= 0
            ? Menu.MenuText.T("translateConstructorCost", "Kosten: %d", raw: true).Replace("%d", HudStyle.Number(cost))
            : UiText.F("Gutschrift: {0} CR", HudStyle.Number(-cost));
        _warning.Text = building.IsRefitting ? UiText.L("Unter einer Kuppel wird gerade umgebaut; weitere Positionen kommen hinzu.")
            : cost > money ? UiText.L("Nicht genug Credits") : "";
        _warning.AddThemeColorOverride("font_color", cost > money ? HudStyle.Bad : HudStyle.Warn);
        _apply.Disabled = changes == 0 || cost > money;
    }

    private static Control SlotHeader(string title, string note)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", HudStyle.Px(8));
        row.AddChild(SectionLabel(title));
        row.AddChild(HudStyle.Label(note, 12, HudStyle.TextFaint));
        return row;
    }

    private static Label SectionLabel(string text)
    {
        var label = HudStyle.Label(text, 12, HudStyle.TextDim, HudStyle.Medium);
        label.Uppercase = true;
        return label;
    }

    private static GridContainer CardGrid()
    {
        var grid = new GridContainer { Columns = 2, MouseFilter = MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", HudStyle.Px(5));
        grid.AddThemeConstantOverride("v_separation", HudStyle.Px(5));
        return grid;
    }
}
