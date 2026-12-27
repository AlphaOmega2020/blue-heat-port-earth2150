using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation.Navigation;
using Earth2150.World;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.UI.Designer;

/// <summary>What the designer is editing. Owned by the HUD so it survives HUD rebuilds (resolution changes).</summary>
public sealed class DesignerState
{
    public ParFaction Faction = ParFaction.ED;
    public DesignGroup Tab = DesignGroup.Land;
    /// <summary>Chassis entity name ("" = pick a default on open).</summary>
    public string Chassis = "";
    /// <summary>Mounts per slot; a null entry ends the design (later slots stay empty).</summary>
    public List<DesignMount?> Mounts = [];
    public string Name = "";
    /// <summary>The name follows the parts until the player types one.</summary>
    public bool AutoName = true;
}

/// <summary>
/// The Konstruktionszentrum (original EFTBP unit designer): pick a chassis, then a part for each slot ("Ausrüstung n")
/// and for a part's sub-slot ("Weitere Ausrüstung n"), see the assembled unit turn in a live preview with its price,
/// build time and combat values, name it and add it to the faction's production list. Choices come from
/// <see cref="DesignRules"/>; each upgrade line shows its newest researched member, and locked lines are greyed with
/// the missing research. Saved designs (<see cref="DesignStore"/>) are listed on the left: click loads, × deletes
/// (second click confirms). Opened from a factory's production tray or with G; Esc or G closes it.
/// </summary>
public partial class UnitDesigner : PanelContainer
{
    public GameHud Hud { get; set; } = null!;
    public DesignerState State { get; set; } = new();

    private DesignRules Rules => DesignStore.Rules;
    private ParDatabase Par => Rules.Rules;

    private HBoxContainer _tabBar = null!;
    private Label _subtitle = null!;
    private HFlowContainer _chassisGrid = null!;
    private VBoxContainer _savedList = null!;
    private Label _savedTitle = null!;
    private VBoxContainer _slots = null!;
    private DesignPreview _preview = null!;
    private Control _previewFrame = null!;
    private ScrollContainer _resultScroll = null!;
    private VBoxContainer _resultValues = null!;
    private LineEdit _nameEdit = null!;
    private GridContainer _stats = null!;
    private VBoxContainer _weapons = null!;
    private Label _warning = null!;
    private Button _saveButton = null!;
    private string _researchKey = "";
    private string? _confirmDelete;

    // ------------------------------------------------------------------ setup

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(14));

        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(10));
        AddChild(box);
        box.AddChild(BuildHeader());

        var body = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", HudStyle.Px(14));
        box.AddChild(body);
        body.AddChild(BuildChassisColumn());
        body.AddChild(new VSeparator { Modulate = new Color(1, 1, 1, 0.25f) });
        body.AddChild(BuildPartsColumn());
        body.AddChild(new VSeparator { Modulate = new Color(1, 1, 1, 0.25f) });
        body.AddChild(BuildResultColumn());

        DesignStore.Changed += OnStoreChanged;
        VisibilityChanged += OnVisibilityChanged;
    }

    public override void _ExitTree()
    {
        DesignStore.Changed -= OnStoreChanged;
        RestoreCameraKeys();
    }

    private Control BuildHeader()
    {
        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", HudStyle.Px(10));
        header.AddChild(HudStyle.Label(Menu.MenuText.T("translateConstructorDialogTitle", "Konstruktionszentrum"), 20, HudStyle.Text, HudStyle.Bold));
        _subtitle = HudStyle.Label("", 13, HudStyle.TextDim);
        _subtitle.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _subtitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _subtitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(_subtitle);
        _tabBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _tabBar.AddThemeConstantOverride("separation", HudStyle.Px(3));
        header.AddChild(_tabBar);

        var close = new Button
        {
            Text = "✕",
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = HudStyle.Px(30, 26),
            TooltipText = Controls.InputBindings.Label(Controls.KeyActions.Designer) is { Length: > 0 } designerKey ? UiText.F("Schließen ({0} / Esc)", designerKey) : UiText.L("Schließen (Esc)"),
        };
        close.Pressed += () => Hud.CloseDesigner();
        header.AddChild(close);
        return header;
    }

    private Control BuildChassisColumn()
    {
        var column = Column(210, 316); // two tiles in a row at least, three at the full size
        column.AddChild(SectionLabel(Menu.MenuText.T("translateConstructorRadioChassis", "Chassis")));
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 2,
            CustomMinimumSize = new Vector2(0, HudStyle.Px(112)),
            MouseFilter = MouseFilterEnum.Pass,
        };
        column.AddChild(scroll);
        _chassisGrid = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _chassisGrid.AddThemeConstantOverride("h_separation", HudStyle.Px(5));
        _chassisGrid.AddThemeConstantOverride("v_separation", HudStyle.Px(5));
        scroll.AddChild(_chassisGrid);

        _savedTitle = SectionLabel(UiText.L("Eigene Entwürfe"));
        column.AddChild(_savedTitle);
        var savedScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, HudStyle.Px(64)),
            MouseFilter = MouseFilterEnum.Pass,
        };
        column.AddChild(savedScroll);
        _savedList = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _savedList.AddThemeConstantOverride("separation", HudStyle.Px(3));
        savedScroll.AddChild(_savedList);
        return column;
    }

    private Control BuildPartsColumn()
    {
        var column = Column(238, 470); // one card in a row at least, two at the full size
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass,
        };
        column.AddChild(scroll);
        _slots = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _slots.AddThemeConstantOverride("separation", HudStyle.Px(6));
        scroll.AddChild(_slots);
        return column;
    }

    private Control BuildResultColumn()
    {
        var column = Column(300, 330);
        var frame = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(0, HudStyle.Px(PreviewMinHeight)), SizeFlagsVertical = SizeFlags.ExpandFill };
        _previewFrame = frame;
        var frameStyle = HudStyle.Inset(0);
        frameStyle.BgColor = new Color(0.05f, 0.062f, 0.075f, 0.95f);
        frame.AddThemeStyleboxOverride("panel", frameStyle);
        _preview = new DesignPreview { Name = "Preview" };
        frame.AddChild(_preview);
        column.AddChild(frame);

        var nameRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        nameRow.AddThemeConstantOverride("separation", HudStyle.Px(4));
        _nameEdit = new LineEdit
        {
            PlaceholderText = Menu.MenuText.T("translateConstructorName", "Name"),
            MaxLength = 32,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, HudStyle.Px(30)),
            CaretBlink = true,
        };
        _nameEdit.AddThemeFontOverride("font", HudStyle.Medium);
        _nameEdit.AddThemeFontSizeOverride("font_size", HudStyle.Px(15));
        _nameEdit.AddThemeStyleboxOverride("normal", HudStyle.Inset(6));
        _nameEdit.AddThemeStyleboxOverride("focus", HudStyle.Box(HudStyle.InsetBg, HudStyle.Accent, 1, 3, 6));
        _nameEdit.TextChanged += text =>
        {
            State.Name = text;
            State.AutoName = false;
            UpdateResult();
        };
        _nameEdit.TextSubmitted += _ => _nameEdit.ReleaseFocus();
        _nameEdit.FocusEntered += SuspendCameraKeys;
        _nameEdit.FocusExited += RestoreCameraKeys;
        nameRow.AddChild(_nameEdit);
        var auto = new Button { Text = "↻", FocusMode = FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(30, 30), TooltipText = UiText.L("Namen automatisch vergeben") };
        auto.Pressed += () =>
        {
            State.AutoName = true;
            UpdateResult();
            Hud.PlayClick();
        };
        nameRow.AddChild(auto);
        column.AddChild(nameRow);

        // The values and weapons scroll where the window is low; the name, the warning and the buttons never do.
        _resultScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, HudStyle.Px(64)),
            MouseFilter = MouseFilterEnum.Pass,
        };
        column.AddChild(_resultScroll);
        _resultValues = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _resultValues.AddThemeConstantOverride("separation", HudStyle.Px(6));
        _resultScroll.AddChild(_resultValues);
        _resultValues.AddChild(SectionLabel(UiText.L("Werte")));
        _stats = new GridContainer { Columns = 2, MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _stats.AddThemeConstantOverride("h_separation", HudStyle.Px(14));
        _stats.AddThemeConstantOverride("v_separation", HudStyle.Px(1));
        _resultValues.AddChild(_stats);
        _resultValues.AddChild(SectionLabel(Menu.MenuText.T("translateTabWeapon", "Waffen")));
        _weapons = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _weapons.AddThemeConstantOverride("separation", HudStyle.Px(2));
        _resultValues.AddChild(_weapons);

        _warning = HudStyle.Label("", 13, HudStyle.Bad, HudStyle.Medium);
        _warning.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _warning.CustomMinimumSize = new Vector2(HudStyle.Px(280), 0);
        column.AddChild(_warning);

        var buttons = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        buttons.AddThemeConstantOverride("separation", HudStyle.Px(6));
        var reset = new Button
        {
            Text = Menu.MenuText.T("translateConstructorNew", "Neu"),
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = HudStyle.Px(80, 34),
            TooltipText = UiText.L("Neuen Entwurf beginnen"),
        };
        reset.Pressed += () =>
        {
            State.Chassis = "";
            State.Mounts = [];
            State.AutoName = true;
            Refresh();
            Hud.PlayClick();
        };
        buttons.AddChild(reset);
        _saveButton = new Button { FocusMode = FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(0, 34), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _saveButton.AddThemeFontOverride("font", HudStyle.Bold);
        _saveButton.Pressed += Save;
        buttons.AddChild(_saveButton);
        column.AddChild(buttons);
        return column;
    }

    /// <summary>The preview's height in HUD units: what the values leave it, within these.</summary>
    private const float PreviewMinHeight = 95, PreviewMaxHeight = 232;

    /// <summary>
    /// The values get the height they need and the preview the rest, at most <see cref="PreviewMaxHeight"/>. By stretch
    /// ratios: the window's smallest size stays what it is.
    /// </summary>
    private void SharePreviewHeight()
    {
        var both = _previewFrame.Size.Y + _resultScroll.Size.Y;
        if (both <= 0)
            return;
        var preview = Mathf.Clamp(both - _resultValues.GetCombinedMinimumSize().Y, HudStyle.Pxf(PreviewMinHeight), HudStyle.Pxf(PreviewMaxHeight));
        var values = Mathf.Max(both - preview, 1);
        if (_previewFrame.SizeFlagsStretchRatio == preview && _resultScroll.SizeFlagsStretchRatio == values)
            return;
        _previewFrame.SizeFlagsStretchRatio = preview;
        _resultScroll.SizeFlagsStretchRatio = values;
    }

    /// <summary>A column at least <paramref name="width"/> units wide; the columns share the window's width as their <paramref name="full"/> widths.</summary>
    private static VBoxContainer Column(float width, float full)
    {
        var column = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(HudStyle.Px(width), 0), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = full,
        };
        column.AddThemeConstantOverride("separation", HudStyle.Px(6));
        return column;
    }

    private static Label SectionLabel(string text)
    {
        var label = HudStyle.Label(text, 12, HudStyle.TextDim, HudStyle.Medium);
        label.Uppercase = true;
        return label;
    }

    // ------------------------------------------------------------------ opening and refreshing

    /// <summary>
    /// Starts a design for a faction. The current design stays when the faction is unchanged and it suits the factory:
    /// a shipyard (<see cref="DesignGroup.Water"/>) always shows ships, a land factory never does.
    /// </summary>
    public void Open(ParFaction faction, DesignGroup tab)
    {
        var suits = (State.Tab == DesignGroup.Water) == (tab == DesignGroup.Water);
        if (State.Faction != faction || State.Chassis.Length == 0 || !suits)
        {
            State.Faction = faction;
            State.Tab = tab;
            State.Chassis = "";
        }

        Refresh();
    }

    /// <summary>Loads a blueprint into the designer (saved design or debug preset).</summary>
    public void Load(string blueprint, string? name = null)
    {
        var design = DesignBlueprint.Parse(blueprint);
        if (Par.Find(design.Chassis) is not { } chassis)
            return;
        State.Faction = chassis.Faction;
        State.Chassis = chassis.Name;
        State.Tab = TabOf(chassis);
        State.Mounts = design.Mounts.Select(m => (DesignMount?)m).ToList();
        State.Name = name ?? "";
        State.AutoName = name == null;
        Refresh();
    }

    public override void _Process(double delta)
    {
        if (!Visible || Hud?.World == null)
            return;
        SharePreviewHeight();
        // Research finished while the window is open: unlock tiles and upgrade lines.
        var key = $"{Hud.World.Player(Hud.Player).Research.Completed.Count}";
        if (key != _researchKey)
            Refresh();
    }

    /// <summary>Esc closes the designer before anything else (also while typing a name).</summary>
    public override void _Input(InputEvent @event)
    {
        if (!Visible || RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape })
            return;
        Hud.CloseDesigner();
        GetViewport().SetInputAsHandled();
    }

    private void OnVisibilityChanged()
    {
        if (!Visible)
        {
            _nameEdit.ReleaseFocus();
            RestoreCameraKeys();
        }
    }

    private void OnStoreChanged()
    {
        if (Visible)
            Refresh();
    }

    /// <summary>Rebuilds everything from <see cref="State"/> (fixing it up first: chassis default, legal mounts, name).</summary>
    public void Refresh()
    {
        if (Hud?.World == null)
            return;
        _researchKey = $"{Hud.World.Player(Hud.Player).Research.Completed.Count}";
        Normalize();
        BuildTabs();
        BuildChassisGrid();
        BuildSlots();
        BuildSavedList();
        UpdateResult();
    }

    // ------------------------------------------------------------------ state rules

    private bool Available(ParEntity entity) => Hud.World.MeetsRequirements(Hud.Player, entity.RequiredResearch);

    private ParEntity Best(ParEntity entity) => Rules.Best(entity, Available);

    private IEnumerable<string> Missing(ParEntity entity) => HudCatalog.MissingResearch(Hud.World, Hud.Player, entity.RequiredResearch);

    private static DesignGroup TabOf(ParEntity chassis) => RulesAdapter.ForBlueprint(chassis.Name).Movement switch
    {
        MovementClass.Air => DesignGroup.Air,
        MovementClass.Naval => DesignGroup.Water,
        _ => DesignGroup.Land,
    };

    /// <summary>Upgrade lines of the faction's chassis in a tab (first member of each line).</summary>
    private IReadOnlyList<ParEntity> ChassisLines(DesignGroup tab) =>
        Rules.LineHeads(Rules.Chassis(State.Faction)).Where(c => TabOf(c) == tab).ToList();

    private ParEntity? CurrentChassis => Par.Find(State.Chassis) is { } c && Rules.IsDesignable(c) && c.Faction == State.Faction ? c : null;

    private ParEntity? Part(int slot) => slot < State.Mounts.Count && State.Mounts[slot] is { } m ? Par.Find(m.Part) : null;

    private ParEntity? Sub(int slot) => slot < State.Mounts.Count && State.Mounts[slot]?.Sub is { } s ? Par.Find(s) : null;

    /// <summary>Picks a default chassis if needed and drops parts that do not fit, so the state is always a legal design.</summary>
    private void Normalize()
    {
        if (CurrentChassis is not { } chassis)
        {
            var lines = ChassisLines(State.Tab);
            if (lines.Count == 0)
            {
                State.Tab = DesignGroup.Land;
                lines = ChassisLines(State.Tab);
            }

            if (lines.Count == 0)
                return;
            SelectChassis(lines.Select(Best).FirstOrDefault(Available) ?? lines[0]);
            chassis = CurrentChassis!;
        }

        // Keep mounts in slot order while they fit; the first empty or unfitting slot ends the design.
        var mounts = new List<DesignMount?>();
        for (var slot = 0; slot < DesignRules.SlotsOf(chassis).Count; slot++)
        {
            var part = Part(slot) is { } p && Rules.PartsFor(chassis, slot).Contains(p) ? p : slot == 0 ? DefaultPart(Rules.PartsFor(chassis, 0)) : null;
            if (part == null)
                break;
            var sub = Sub(slot) is { } s && Rules.SubPartsFor(part).Contains(s) ? s : null;
            mounts.Add(new DesignMount(part.Name, sub?.Name));
        }

        State.Mounts = mounts;
        State.Tab = TabOf(chassis);
        if (State.AutoName || string.IsNullOrWhiteSpace(State.Name))
        {
            State.Name = AutoName(Blueprint);
            State.AutoName = true;
        }
    }

    /// <summary>
    /// Switches the chassis and fills every slot: the old part where it still fits, else the main part again (twin
    /// slots of Ural or Crusher), else the first researched weapon of that slot.
    /// </summary>
    private void SelectChassis(ParEntity chassis)
    {
        var old = State.Mounts;
        var mounts = new List<DesignMount?>();
        for (var slot = 0; slot < DesignRules.SlotsOf(chassis).Count; slot++)
        {
            var parts = Rules.PartsFor(chassis, slot);
            var previous = slot < old.Count && old[slot] is { } m ? Par.Find(m.Part) : null;
            var main = mounts.Count > 0 && mounts[0] is { } first ? Par.Find(first.Part) : null;
            var part = previous != null && parts.Contains(previous) ? previous
                : main != null && parts.Contains(main) ? main
                : DefaultPart(parts);
            if (part == null)
                break;
            var sub = slot < old.Count && old[slot]?.Sub is { } s && Par.Find(s) is { } subPart && Rules.SubPartsFor(part).Contains(subPart) ? s : null;
            mounts.Add(new DesignMount(part.Name, sub));
        }

        State.Chassis = chassis.Name;
        State.Mounts = mounts;
    }

    private ParEntity? DefaultPart(IReadOnlyList<ParEntity> parts)
    {
        var lines = Rules.LineHeads(parts).Select(Best).ToList();
        // Prefer a researched weapon, then any researched part, then the first (locked) one.
        return lines.FirstOrDefault(p => Available(p) && p.Category == ParCategory.Weapon) ?? lines.FirstOrDefault(Available) ?? lines.FirstOrDefault();
    }

    /// <summary>The design shown, and the button that saves it (QA).</summary>
    public string DesignShown => Blueprint;
    public Button SaveButton => _saveButton;

    private string Blueprint => new DesignBlueprint(State.Chassis, State.Mounts.TakeWhile(m => m != null).Select(m => m!).ToList()).ToString();

    private string AutoName(string blueprint) => SuggestName(State.Faction, blueprint);

    /// <summary>"Kaukasus Schw. Lasergeschütz": chassis family plus the main part, made unique within the faction.</summary>
    public static string SuggestName(ParFaction faction, string blueprint)
    {
        var design = DesignBlueprint.Parse(blueprint);
        var name = FamilyName(HudCatalog.Name(design.Chassis)).Family;
        if (design.Mounts.Count > 0)
            name += " " + PartLabel(design.Mounts[0].Part);
        return DesignStore.UniqueName(faction, name, blueprint);
    }

    /// <summary>Splits a chassis name into its family ("Kaukasus") and model designation ("HT 600", "III").</summary>
    private static (string Family, string Model) FamilyName(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        static bool IsModel(string w) => w.All(char.IsDigit) || w is "I" or "II" or "III" or "IV" or "V" or "VI" || (w.Length <= 3 && w.All(char.IsUpper));
        var family = words.Where(w => !IsModel(w)).ToList();
        return family.Count == 0 ? (name, "") : (string.Join(' ', family), string.Join(' ', words.Where(IsModel)));
    }

    /// <summary>Short part name without the upgrade level ("Schw. Lasergeschütz").</summary>
    private static string PartLabel(string part)
    {
        var name = HudCatalog.ShortName(HudCatalog.Name(part));
        foreach (var suffix in new[] { " +1", " +2", " +3" })
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                return name[..^suffix.Length];
        }

        return name;
    }

    // ------------------------------------------------------------------ tabs and chassis

    private void BuildTabs()
    {
        Clear(_tabBar);
        _subtitle.Text = UiText.F("{0} · eigene Einheiten entwerfen", Menu.MenuStyle.FactionShort(State.Faction));
        foreach (var tab in new[] { DesignGroup.Land, DesignGroup.Air, DesignGroup.Water })
        {
            if (ChassisLines(tab).Count == 0)
                continue;
            var selected = tab == State.Tab;
            var button = new Button
            {
                Text = HudCatalog.GroupTitle(tab),
                FocusMode = FocusModeEnum.None,
                ToggleMode = true,
                ButtonPressed = selected,
                CustomMinimumSize = HudStyle.Px(64, 26),
            };
            button.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
            if (selected)
                button.AddThemeColorOverride("font_pressed_color", HudStyle.Accent.Lightened(0.4f));
            button.Pressed += () =>
            {
                if (State.Tab != tab)
                {
                    State.Tab = tab;
                    State.Chassis = "";
                    State.AutoName = true;
                }

                Refresh();
                Hud.PlayClick();
            };
            _tabBar.AddChild(button);
        }
    }

    private void BuildChassisGrid()
    {
        Clear(_chassisGrid);
        var current = CurrentChassis;
        var tileSize = HudStyle.Px(98, 104);
        foreach (var line in ChassisLines(State.Tab))
        {
            // The current line shows the chassis actually in the design (a loaded design may use an older level);
            // clicking any line picks its newest researched level.
            var pick = Best(line);
            var shown = current != null && current.GroupIndex == line.GroupIndex ? current : pick;
            var (family, model) = FamilyName(HudCatalog.Name(shown.Name));
            var tile = new HudTile
            {
                Portrait = Hud.Portraits.Get(shown.Name, Hud.Player),
                Caption = family,
                SubCaption = model,
                Cost = shown.Cost,
                Fallback = family,
                Locked = !Available(shown),
                Highlight = shown == current,
                CustomMinimumSize = tileSize,
                TooltipFactory = () => ChassisTooltip(shown),
            };
            tile.Activated += _ =>
            {
                SelectChassis(pick);
                Refresh();
                Hud.PlayClick();
            };
            _chassisGrid.AddChild(tile);
        }
    }

    private Control ChassisTooltip(ParEntity chassis)
    {
        var stats = RulesAdapter.ForBlueprint(chassis.Name);
        var shield = Hud.World.BestShield(Hud.Player, stats);
        var lines = new List<(string, string, Color?)>
        {
            (Lan("translateConstructorCost", "Kosten"), shield == null ? $"{HudStyle.Number(stats.Cost)} CR"
                : UiText.F("{0} CR (Schild +{1})", HudStyle.Number(Hud.World.ProductionCost(Hud.Player, stats)), HudStyle.Number(shield.Cost)), HudStyle.Credits),
            (Lan("translateConstructorTimeSec", "Zeit"), HudStyle.Duration(stats.BuildTicks), null),
            (Lan("translateConstructorHP", "HP"), HudStyle.Number(stats.MaxHp), null),
            (Lan("translateConstructorArmour", "Panzerung"), UiText.F("{0} %", stats.Armor), null),
            (Lan("translateConstructorSpeed", "Geschw."), UiText.F("{0:0.#}", stats.Speed.ToFloat()), null),
        };
        if (stats.ShieldOptions.Count > 0)
            lines.Add((Lan("translateConstructorShield", "Schild"), ShieldText(stats, shield), shield != null ? HudSelectionPanel.ShieldColor : HudStyle.TextDim));
        if (stats.Sapper != null)
            lines.Add((Menu.MenuText.T("translateEDMINE", "Mine"), UiText.F("{0} × {1} Schaden", stats.Sapper.MaxMines, stats.Sapper.Mine.Damage), HudStyle.Accent));
        var slots = DesignRules.SlotsOf(chassis);
        for (var i = 0; i < slots.Count; i++)
            lines.Add((SlotTitle(i), SlotKind(slots[i]), null));
        var line = Rules.Line(chassis);
        var next = line.SkipWhile(e => e != chassis).Skip(1).FirstOrDefault();
        if (next != null)
            lines.Add((UiText.L("Nächste Stufe"), HudCatalog.Name(next.Name), HudStyle.TextDim));
        var missing = Missing(chassis).ToList();
        return HudTooltip.Build(HudCatalog.Name(chassis.Name), MovementText(stats.Movement), lines, UiText.L("Linksklick: Chassis wählen"),
            missing.Count > 0 ? UiText.F("Benötigt Forschung: {0}", string.Join(", ", missing)) : null);
    }

    /// <summary>
    /// The shield a design gets when produced now ("600 · Schildgenerator 200 PSU"), or what research would allow
    /// ("– (bis Schildgenerator 600 PSU)").
    /// </summary>
    private static string ShieldText(Simulation.Units.UnitStats stats, Simulation.Units.ShieldStats? shield)
    {
        if (shield != null)
            return $"{HudStyle.Number(shield.Max)} · {HudCatalog.Name(shield.Id)}";
        return stats.ShieldOptions.Count == 0 ? "–" : UiText.F("– (erforschbar bis {0})", HudCatalog.Name(stats.ShieldOptions[^1].Id));
    }

    private static string MovementText(MovementClass movement) => movement switch
    {
        MovementClass.Air => UiText.L("Luftfahrzeug"),
        MovementClass.Naval => UiText.L("Schiff"),
        MovementClass.Hover => UiText.L("Amphibisch (Land und Wasser)"),
        _ => UiText.L("Bodenfahrzeug"),
    };

    // ------------------------------------------------------------------ slots and parts

    private static string SlotTitle(int slot) => Menu.MenuText.T("translateConstructorEmptySlot", "Ausrüstung %d", raw: true).Replace("%d", (slot + 1).ToString());

    private static string SubSlotTitle(int slot) => Menu.MenuText.T("translateConstructorEmptySubSlot", "Weitere Ausrüstung %d", raw: true).Replace("%d", (slot + 1).ToString());

    /// <summary>German description of a slot mask by its connector bits (see docs/formats/PAR.md, Connectors).</summary>
    private static string SlotKind(uint mask)
    {
        var kinds = new List<string>();
        if ((mask & 0x80) != 0)
            kinds.Add(UiText.L("leichter Turm"));
        if ((mask & 0x800) != 0)
            kinds.Add(UiText.L("Turm"));
        if ((mask & 0x102) != 0)
            kinds.Add(UiText.L("schwerer Turm"));
        if ((mask & 0x40) != 0)
            kinds.Add(UiText.L("Schiffsgeschütz"));
        if ((mask & 0x4) != 0)
            kinds.Add(UiText.L("leichte Luftwaffe"));
        if ((mask & 0x8) != 0)
            kinds.Add(UiText.L("schwere Luftwaffe"));
        if ((mask & 0x400) != 0)
            kinds.Add(UiText.L("Container"));
        if ((mask & 0x200) != 0)
            kinds.Add(Menu.MenuText.T("translateTabSpecial", "Spezialausrüstung"));
        return kinds.Count == 0 ? $"0x{mask:X}" : string.Join(" / ", kinds);
    }

    private void BuildSlots()
    {
        Clear(_slots);
        if (CurrentChassis is not { } chassis)
            return;
        var slots = DesignRules.SlotsOf(chassis);
        for (var slot = 0; slot < slots.Count; slot++)
        {
            var index = slot;
            var filled = slot < State.Mounts.Count && State.Mounts[slot] != null;
            var reachable = slot == 0 || (slot - 1 < State.Mounts.Count && State.Mounts[slot - 1] != null);
            _slots.AddChild(SlotHeader(SlotTitle(slot), SlotKind(slots[slot]), reachable ? null : UiText.F("erst {0} belegen", SlotTitle(slot - 1))));
            if (!reachable)
                continue;

            var grid = CardGrid();
            var current = Part(slot);
            foreach (var line in Rules.LineHeads(Rules.PartsFor(chassis, slot)))
                grid.AddChild(LineCard(line, current, part => SetPart(index, part)));

            if (slot > 0)
                grid.AddChild(EmptyCard(!filled, () => SetPart(index, null), slot + 1 < slots.Count ? UiText.L("Leert auch die folgenden Plätze") : null));
            _slots.AddChild(grid);

            if (current != null && Rules.SubPartsFor(current) is { Count: > 0 } subs)
            {
                _slots.AddChild(SlotHeader(SubSlotTitle(slot), UiText.F("auf {0}", PartLabel(current.Name)), null, sub: true));
                var subGrid = CardGrid();
                var currentSub = Sub(slot);
                foreach (var line in Rules.LineHeads(subs))
                    subGrid.AddChild(LineCard(line, currentSub, part => SetSub(index, part)));

                subGrid.AddChild(EmptyCard(currentSub == null, () => SetSub(index, null), null));
                _slots.AddChild(subGrid);
            }
        }
    }

    private static Control SlotHeader(string title, string kind, string? note, bool sub = false)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", HudStyle.Px(8));
        if (sub)
            row.AddChild(HudStyle.Label("↳", 13, HudStyle.Accent, HudStyle.Bold));
        row.AddChild(SectionLabel(title));
        row.AddChild(Wrapped(HudStyle.Label(kind, 12, HudStyle.TextFaint)));
        if (note != null)
            row.AddChild(Wrapped(HudStyle.Label(note, 12, HudStyle.Warn)));
        return row;
    }

    /// <summary>A label that takes the width there is and breaks its text there, so that a long text does not widen its column.</summary>
    private static Label Wrapped(Label label)
    {
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return label;
    }

    private static HFlowContainer CardGrid()
    {
        var grid = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", HudStyle.Px(5));
        grid.AddThemeConstantOverride("v_separation", HudStyle.Px(5));
        return grid;
    }

    /// <summary>
    /// Card for one upgrade line: the mounted member if this line is in use (clicking it upgrades to the newest
    /// researched member, marked with an arrow), otherwise the newest researched member.
    /// </summary>
    private DesignerCard LineCard(ParEntity line, ParEntity? mounted, Action<ParEntity> select)
    {
        var selected = mounted != null && mounted.GroupIndex == line.GroupIndex && mounted.Kind == line.Kind;
        var best = Best(line);
        var part = selected ? mounted! : best;
        var members = Rules.Line(line).ToList();
        var upgrade = selected && Available(best) && members.IndexOf(best) > members.IndexOf(mounted!);
        var card = new DesignerCard
        {
            Portrait = Hud.Portraits.Get(part.Name, Hud.Player),
            Title = HudCatalog.ShortName(HudCatalog.Name(part.Name)),
            Detail = PartSummary(part),
            Cost = part.Cost ?? 0,
            Locked = !Available(part),
            Upgrade = upgrade,
            ButtonPressed = selected,
            CustomMinimumSize = HudStyle.Px(228, 48),
            TooltipFactory = () => PartTooltip(part, upgrade ? best : null),
        };
        card.Pressed += () =>
        {
            select(best);
            Hud.PlayClick();
        };
        return card;
    }

    private DesignerCard EmptyCard(bool selected, Action select, string? hint)
    {
        var card = new DesignerCard
        {
            Title = UiText.L("Leer"),
            Detail = hint ?? UiText.L("Platz frei lassen"),
            ButtonPressed = selected,
            CustomMinimumSize = HudStyle.Px(228, 48),
        };
        card.Pressed += () =>
        {
            select();
            Hud.PlayClick();
        };
        return card;
    }

    /// <summary>One line under a part's name: damage, range and air capability of weapons; the role of equipment.</summary>
    private string PartSummary(ParEntity part) =>
        WeaponFacts(part) is { } w ? UiText.F("{0} Schaden · RW {1}{2}", w.Damage, w.Range, (w.Air ? UiText.L(" · Luft") : "")) : EquipmentRole(part);

    /// <summary>
    /// A weapon's values as the simulation uses them (RulesAdapter), its damage rated like the original's designer: per
    /// second with all barrels and the player's best ammunition (WeaponRating).
    /// </summary>
    private (int Damage, int Range, bool Air, bool Energy, bool Area)? WeaponFacts(ParEntity part)
    {
        if (part.Model is not Weapon weapon || RulesAdapter.WeaponOf(part.Name) is not { } stats)
            return null;
        return (WeaponRating.Damage(Hud.World, Hud.Player, stats), Math.Max(weapon.RangeOfFire, 1), stats.CanTargetAir, stats.Energy,
            stats.AreaRadius > Simulation.Math.Fix.Zero);
    }

    /// <summary>Cells per block of the look-around reach (Simulation SimWorld.AuraBlockCells).</summary>
    private const int SensorCells = Simulation.SimWorld.AuraBlockCells;

    private static string EquipmentRole(ParEntity part) => part.Model switch
    {
        Repairer => UiText.L("Reparatur"),
        ContainerTransporter => UiText.L("Container-Transport"),
        OmnidirectionalEquipment o when o.BannerAddExperienceLevel > 0 => UiText.F("Banner: +{0} Erfahrungsstufen in der Nähe", o.BannerAddExperienceLevel),
        OmnidirectionalEquipment o when o.RegenerationHPMultiple > 0 => UiText.L("Regeneration"),
        OmnidirectionalEquipment o when o.ShieldReloadAdd > 0 => UiText.L("Schild-Akku"),
        // Shadow generators, screamers, radars and detectors (Simulation SimWorld.Stealth): reach in cells (blocks of 4).
        OmnidirectionalEquipment o when Simulation.Units.SensorStats.Of((int)o.LookRoundTypeMask, o.LookRoundRange) is { } sensor =>
            sensor.ShadowRange > 0 ? UiText.F("Tarnung · RW {0}", sensor.ShadowRange * SensorCells)
            : sensor.JamRange > 0 ? UiText.F("Störsender · RW {0}", sensor.JamRange * SensorCells)
            : UiText.F("Ortung · RW {0}", sensor.DetectRange * SensorCells),
        _ => UiText.L("Ausrüstung"),
    };

    private Control PartTooltip(ParEntity part, ParEntity? upgrade)
    {
        var lines = new List<(string, string, Color?)>
        {
            (Lan("translateConstructorCost", "Kosten"), $"{HudStyle.Number(part.Cost ?? 0)} CR", HudStyle.Credits),
            (Lan("translateConstructorTimeSec", "Zeit"), HudStyle.Duration(part.BuildTime ?? 0), null),
        };
        if (WeaponFacts(part) is { } w && part.Model is Weapon weapon)
        {
            lines.Add((Lan("translateConstructorDamage", "Schaden"), $"{w.Damage}{(w.Area ? UiText.L(" (Fläche)") : "")}", null));
            lines.Add((Lan("translateConstructorRange", "Reichweite"), w.Range.ToString(), null));
            lines.Add((Lan("translateConstructorToAir", "Luft"), YesNo(w.Air), null));
            lines.Add((UiText.L("Schadensart"), w.Energy ? UiText.L("Energie (ignoriert Panzerung)") : UiText.L("Physisch"), null));
            if (weapon.NeedExternal != 0 && weapon.MaxAmmo > 0)
                lines.Add((Lan("translateConstructorAmmo", "Munition"), weapon.MaxAmmo.ToString(), null));
        }

        // Stealth equipment (Simulation SimWorld.Stealth): what each role does, reach in blocks of 4 × 4 cells.
        if (part.Model is OmnidirectionalEquipment look && Simulation.Units.SensorStats.Of((int)look.LookRoundTypeMask, look.LookRoundRange) is { } roles)
        {
            if (roles.ShadowRange > 0)
                lines.Add((UiText.L("Tarnung"), UiText.F("verbirgt eigene und verbündete Fahrzeuge in etwa {0} Feldern vor dem Feind (Gebäude nicht)", roles.ShadowRange * SensorCells), HudStyle.Accent));
            if (roles.JamRange > 0)
                lines.Add((UiText.L("Störsender"), UiText.F("feindliche Fahrzeuge in etwa {0} Feldern nehmen keine Befehle an", roles.JamRange * SensorCells), HudStyle.Accent));
            if (roles.DetectRange > 0)
                lines.Add((UiText.L("Ortung"), UiText.F("zeigt feindliche Einheiten in etwa {0} Feldern, auch getarnte", roles.DetectRange * SensorCells), HudStyle.Accent));
        }

        // Banners (Simulation SimWorld.Experience): levels for own and allied units nearby, reach in blocks of 4 × 4 cells.
        if (part.Model is OmnidirectionalEquipment { BannerAddExperienceLevel: > 0 } banner)
        {
            lines.Add((UiText.L("Erfahrung"), UiText.F("+{0} Stufen (Schaden, Feuerrate, Reichweite)", banner.BannerAddExperienceLevel), HudStyle.Accent));
            lines.Add((UiText.L("Wirkt auf"), UiText.F("eigene und verbündete Einheiten in etwa {0} Feldern", Math.Max(banner.LookRoundRange, 1) * 4), null));
        }

        if ((part.SubSlotType ?? 0) != 0)
            lines.Add((UiText.L("Aufsatz"), UiText.L("trägt weitere Ausrüstung"), HudStyle.Accent));
        var line = Rules.Line(part);
        var next = line.SkipWhile(e => e != part).Skip(1).FirstOrDefault();
        if (next != null)
            lines.Add((UiText.L("Nächste Stufe"), HudCatalog.Name(next.Name), HudStyle.TextDim));
        var missing = Missing(part).ToList();
        return HudTooltip.Build(HudCatalog.Name(part.Name), part.Model is Weapon ? null : EquipmentRole(part), lines,
            upgrade != null ? UiText.F("Linksklick: auf {0} aufrüsten", HudCatalog.Name(upgrade.Name)) : UiText.L("Linksklick: einbauen"),
            missing.Count > 0 ? UiText.F("Benötigt Forschung: {0}", string.Join(", ", missing)) : null);
    }

    private void SetPart(int slot, ParEntity? part, bool refresh = true)
    {
        while (State.Mounts.Count <= slot)
            State.Mounts.Add(null);
        if (part == null)
        {
            State.Mounts.RemoveRange(slot, State.Mounts.Count - slot);
        }
        else
        {
            var sub = Sub(slot) is { } s && Rules.SubPartsFor(part).Contains(s) ? s.Name : null;
            State.Mounts[slot] = new DesignMount(part.Name, sub);
        }

        if (refresh)
            Refresh();
    }

    private void SetSub(int slot, ParEntity? sub, bool refresh = true)
    {
        if (slot < State.Mounts.Count && State.Mounts[slot] is { } mount)
            State.Mounts[slot] = mount with { Sub = sub?.Name };
        if (refresh)
            Refresh();
    }

    /// <summary>
    /// Debug ("--hud-demo=designer-check"): drives the designer's own state rules through every chassis line, part line
    /// and sub-part line of all factions (ignoring research) and checks that each result is a legal design and assembles
    /// with one turret per mount and every sub-part on its weapon. Returns a report; the first line is the summary.
    /// </summary>
    public string SelfTest()
    {
        var saved = State;
        var failures = new List<string>();
        var checks = 0;
        var designs = new HashSet<string>();
        void Verify()
        {
            Normalize();
            var blueprint = Blueprint;
            checks++;
            if (!designs.Add(blueprint))
                return;
            var issues = Rules.Check(blueprint);
            if (issues.Count > 0)
                failures.Add($"{blueprint}: {string.Join(", ", issues)}");
            var model = Rendering.UnitComposer.Compose(blueprint);
            if (model == null)
            {
                failures.Add($"{blueprint}: no model");
                return;
            }

            var design = DesignBlueprint.Parse(blueprint);
            var turrets = model.GetChildren().Where(c => c.IsInGroup(Rendering.UnitComposer.TurretGroup)).ToList();
            if (turrets.Count != design.Mounts.Count)
                failures.Add($"{blueprint}: {turrets.Count} turrets for {design.Mounts.Count} mounts");
            foreach (var (mount, turret) in design.Mounts.Zip(turrets))
            {
                if (mount.Sub != null && turret.FindChild(mount.Sub, recursive: true, owned: false) == null)
                    failures.Add($"{blueprint}: sub-part {mount.Sub} not attached");
            }

            model.Free();
        }

        foreach (var faction in new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC })
        {
            State = new DesignerState { Faction = faction };
            foreach (var tab in new[] { DesignGroup.Land, DesignGroup.Air, DesignGroup.Water })
            {
                foreach (var line in ChassisLines(tab))
                {
                    foreach (var chassis in Rules.Line(line).Where(Rules.IsDesignable))
                    {
                        State.Mounts = [];
                        SelectChassis(chassis);
                        Verify();
                        for (var slot = 0; slot < DesignRules.SlotsOf(chassis).Count; slot++)
                        {
                            foreach (var part in Rules.PartsFor(chassis, slot))
                            {
                                SelectChassis(chassis);
                                SetPart(slot, part, refresh: false);
                                Verify();
                                foreach (var sub in Rules.SubPartsFor(part))
                                {
                                    SetSub(slot, sub, refresh: false);
                                    Verify();
                                }
                            }

                            if (slot > 0)
                            {
                                SetPart(slot, null, refresh: false);
                                Verify();
                            }
                        }
                    }
                }
            }
        }

        State = saved;
        return $"designer self-test: {checks} steps, {designs.Count} distinct designs, {failures.Count} failures" +
               string.Concat(failures.Take(40).Select(f => System.Environment.NewLine + "  " + f));
    }

    // ------------------------------------------------------------------ result: preview, stats, save

    /// <summary>The label of an original "Name: %d" text ("Kosten: %d" → "Kosten"); <paramref name="fallback"/> when the install lacks it.</summary>
    private static string Lan(string id, string fallback)
    {
        var text = Menu.MenuText.T(id, fallback, raw: true);
        var colon = text.IndexOf(':');
        return (colon > 0 ? text[..colon] : text).Replace("->", "").Trim();
    }

    /// <summary>Why a blueprint is not a legal design, for the warning line.</summary>
    private static string ProblemText(DesignProblem problem) => problem switch
    {
        DesignProblem.UnknownChassis => UiText.L("unbekanntes Chassis"),
        DesignProblem.NotDesignable => UiText.L("Chassis ohne Waffenplätze"),
        DesignProblem.EmptyMainSlot => UiText.L("erster Platz leer"),
        DesignProblem.TooManyMounts => UiText.L("zu viele Teile"),
        DesignProblem.UnknownPart => UiText.L("unbekanntes Teil"),
        DesignProblem.NotAPart => UiText.L("kein einbaubares Teil"),
        DesignProblem.WrongFaction => UiText.L("Teil einer anderen Rasse"),
        DesignProblem.DoesNotFit => UiText.L("Teil passt nicht auf diesen Platz"),
        DesignProblem.NoSubSlot => UiText.L("kein Platz für weitere Ausrüstung"),
        DesignProblem.SubDoesNotFit => UiText.L("weitere Ausrüstung passt nicht"),
        _ => UiText.L("nie verfügbar (Forschung gesperrt)"),
    };

    private static string YesNo(bool yes) =>
        yes ? Menu.MenuText.T("translateConstructorShootToAirYes", "Ja") : Menu.MenuText.T("translateConstructorShootToAirNo", "Nein");

    private void UpdateResult()
    {
        if (CurrentChassis is not { } chassis)
            return;
        var blueprint = Blueprint;
        if (State.AutoName)
            State.Name = AutoName(blueprint);
        if (_nameEdit.Text != State.Name)
        {
            var caret = _nameEdit.CaretColumn;
            _nameEdit.Text = State.Name;
            _nameEdit.CaretColumn = Math.Min(caret, State.Name.Length);
        }

        _preview.Display(blueprint, Hud.Player, State.Faction);

        var stats = RulesAdapter.ForBlueprint(blueprint);
        var money = Hud.World.Player(Hud.Player).Money;
        // Production fits the best shield generator the chassis allows and the player has researched, and charges it.
        var shield = Hud.World.BestShield(Hud.Player, stats);
        var price = Hud.World.ProductionCost(Hud.Player, stats);
        Clear(_stats);
        AddStat(Lan("translateConstructorCost", "Kosten"), shield == null ? $"{HudStyle.Number(price)} CR" : UiText.F("{0} CR (Schild +{1})", HudStyle.Number(price), HudStyle.Number(shield.Cost)),
            money < price ? HudStyle.Bad : HudStyle.Credits);
        AddStat(Lan("translateConstructorTimeSec", "Zeit"), HudStyle.Duration(stats.BuildTicks));
        AddStat(Lan("translateConstructorHP", "HP"), HudStyle.Number(stats.MaxHp));
        AddStat(Lan("translateConstructorArmour", "Panzerung"), UiText.F("{0} %", stats.Armor));
        AddStat(Lan("translateConstructorSpeed", "Geschw."), UiText.F("{0:0.#}", stats.Speed.ToFloat()));
        AddStat(Lan("translateConstructorShield", "Schild"), ShieldText(stats, shield), shield != null ? HudSelectionPanel.ShieldColor : HudStyle.TextDim);
        // The original's designer adds up every weapon's damage per second (see WeaponRating).
        if (stats.Weapons.Count > 0)
            AddStat(Lan("translateConstructorDamage", "Schaden"), WeaponRating.Total(Hud.World, Hud.Player, stats.Weapons).ToString());
        if (stats.Harvest != null)
            AddStat(UiText.L("Container"), stats.Harvest.Capacity.ToString());
        if (stats.Sapper != null)
            AddStat(Menu.MenuText.T("translateEDMINE", "Mine"), UiText.F("{0} × {1} Schaden", stats.Sapper.MaxMines, stats.Sapper.Mine.Damage));
        if (stats.Banner != null)
            AddStat(UiText.L("Erfahrung"), UiText.F("Banner +{0} Stufen", stats.Banner.Levels), HudStyle.Accent);
        AddStat(UiText.L("Produktion"), HudCatalog.GroupTitle(HudCatalog.GroupOf(blueprint)), HudStyle.TextDim);

        Clear(_weapons);
        foreach (var w in stats.Weapons.GroupBy(w => w.Id))
        {
            var first = w.First();
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", HudStyle.Px(6));
            var name = HudStyle.Label((w.Count() > 1 ? $"{w.Count()}× " : "") + HudCatalog.ShortName(HudCatalog.Name(w.Key)), 13, HudStyle.Text, HudStyle.Medium);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            row.AddChild(name);
            row.AddChild(HudStyle.Label(UiText.F("{0} · RW {1:0} · {2} {3}", WeaponRating.Damage(Hud.World, Hud.Player, first), first.Range.ToFloat(), Lan("translateConstructorToAir", "Luft"), YesNo(first.CanTargetAir)), 12.5f,
                first.CanTargetAir ? HudStyle.Power : HudStyle.TextDim));
            _weapons.AddChild(row);
        }

        foreach (var part in HudCatalog.PartsOf(blueprint).Distinct().Select(Par.Find).OfType<ParEntity>().Where(p => p.Model is not Weapon))
            _weapons.AddChild(Wrapped(HudStyle.Label($"{HudCatalog.Name(part.Name)} · {EquipmentRole(part)}", 13, HudStyle.TextDim)));

        // Warnings and the save button.
        var issues = Rules.Check(blueprint);
        var missing = HudCatalog.MissingResearch(Hud.World, Hud.Player, stats.RequiredResearch).ToList();
        var saved = DesignStore.Find(blueprint) is { } existing && existing.Faction == State.Faction ? existing : null;
        _warning.Text = issues.Count > 0 ? UiText.F("Ungültiger Entwurf: {0}", string.Join(", ", issues.Select(i => ProblemText(i.Problem)).Distinct()))
            : missing.Count > 0 ? UiText.F("Benötigt Forschung: {0}", string.Join(", ", missing))
            : string.IsNullOrWhiteSpace(State.Name) ? UiText.L("Bitte einen Namen eingeben.")
            : "";
        var renamed = saved != null && saved.Name != State.Name.Trim();
        _saveButton.Text = saved == null ? Menu.MenuText.T("translateConstructorAddToList", "Zur Liste hinzufügen")
            : renamed ? UiText.L("Umbenennen") : UiText.L("In der Liste ✓");
        _saveButton.Disabled = issues.Count > 0 || missing.Count > 0 || string.IsNullOrWhiteSpace(State.Name) || (saved != null && !renamed);
        _saveButton.TooltipText = saved == null ? UiText.L("Entwurf speichern; er erscheint sofort in der Produktionsliste.") : "";
        _savedTitle.Text = UiText.F("Eigene Entwürfe ({0})", DesignStore.For(State.Faction).Count);
    }

    private void AddStat(string key, string value, Color? color = null)
    {
        _stats.AddChild(HudStyle.Label(key, 13, HudStyle.TextDim));
        _stats.AddChild(Wrapped(HudStyle.Label(value, 13, color ?? HudStyle.Text, HudStyle.Medium)));
    }

    private void Save()
    {
        var blueprint = Blueprint;
        if (!Rules.IsLegal(blueprint) || !Hud.World.MeetsRequirements(Hud.Player, RulesAdapter.ForBlueprint(blueprint).RequiredResearch))
            return;
        var name = DesignStore.UniqueName(State.Faction, State.Name.Trim(), blueprint);
        var design = DesignStore.Save(State.Faction, name, blueprint);
        State.Name = design.Name;
        State.AutoName = false;
        Hud.Toast(UiText.F("Entwurf gespeichert: {0} ({1})", design.Name, HudCatalog.GroupTitle(HudCatalog.GroupOf(blueprint))), HudStyle.Good);
        Hud.PlayClick();
        Refresh();
    }

    // ------------------------------------------------------------------ saved designs

    private void BuildSavedList()
    {
        Clear(_savedList);
        var designs = DesignStore.For(State.Faction);
        if (designs.Count == 0)
        {
            var empty = Wrapped(HudStyle.Label(UiText.L("Noch keine eigenen Entwürfe."), 13, HudStyle.TextFaint));
            _savedList.AddChild(empty);
            return;
        }

        var current = Blueprint;
        foreach (var design in designs)
        {
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", HudStyle.Px(3));
            var stats = RulesAdapter.ForBlueprint(design.Blueprint);
            var load = new Button
            {
                Text = design.Name,
                FocusMode = FocusModeEnum.None,
                ToggleMode = true,
                ButtonPressed = design.Blueprint == current,
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = HudStyle.Px(0, 28),
                TooltipText = UiText.F("{0}\n{1} CR · {2}\nLinksklick: laden", HudCatalog.EquipmentLine(design.Blueprint), HudStyle.Number(Hud.World.ProductionCost(Hud.Player, stats)), HudCatalog.GroupTitle(HudCatalog.GroupOf(design.Blueprint))),
            };
            load.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
            load.Pressed += () =>
            {
                Load(design.Blueprint, design.Name);
                Hud.PlayClick();
            };
            row.AddChild(load);

            var confirming = _confirmDelete == design.Blueprint;
            var delete = new Button
            {
                Text = confirming ? UiText.L("Löschen?") : "✕",
                FocusMode = FocusModeEnum.None,
                CustomMinimumSize = HudStyle.Px(confirming ? 74 : 28, 28),
                TooltipText = confirming ? UiText.L("Nochmal klicken: endgültig löschen") : UiText.L("Entwurf löschen"),
            };
            delete.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
            if (confirming)
                delete.AddThemeColorOverride("font_color", HudStyle.Bad);
            delete.Pressed += () =>
            {
                if (_confirmDelete == design.Blueprint)
                {
                    _confirmDelete = null;
                    DesignStore.Delete(design);
                    Hud.Toast(UiText.F("Entwurf gelöscht: {0}", design.Name), HudStyle.Warn);
                }
                else
                {
                    _confirmDelete = design.Blueprint;
                    BuildSavedList();
                }

                Hud.PlayClick();
            };
            row.AddChild(delete);
            _savedList.AddChild(row);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static void Clear(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }

    /// <summary>The camera polls WASD/QE/RF directly; take those keys away while the name field has focus.</summary>
    private void SuspendCameraKeys() => Controls.InputBindings.Suspend(this, _ => true);

    private void RestoreCameraKeys() => Controls.InputBindings.Resume(this);
}

/// <summary>
/// Selectable part row in the designer: portrait, name, one summary line and the price; toggled when mounted, dimmed
/// with a lock when research is missing (still selectable to preview it).
/// </summary>
public partial class DesignerCard : Button
{
    public Texture2D? Portrait { get; set; }
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public int Cost { get; set; }
    public bool Locked { get; set; }
    /// <summary>A newer researched level of the mounted part exists (arrow next to the price).</summary>
    public bool Upgrade { get; set; }
    public Func<Control>? TooltipFactory { get; set; }

    // Toggle mode must be on before ButtonPressed is assigned (object initialisers run before _Ready).
    public DesignerCard() => ToggleMode = true;

    public override void _Ready()
    {
        FocusMode = FocusModeEnum.None;
        ClipContents = true;
        if (TooltipFactory != null)
            TooltipText = " ";
    }

    public override GodotObject? _MakeCustomTooltip(string forText) => TooltipFactory?.Invoke();

    public override void _Process(double delta) => QueueRedraw();

    public override void _Draw()
    {
        var size = Size;
        var pad = HudStyle.Pxf(5);
        var dim = Locked ? 0.55f : 1f;
        var x = pad;
        if (Portrait != null)
        {
            var side = size.Y - pad * 2;
            if (Portrait.GetWidth() > 1)
                DrawTextureRect(Portrait, new Rect2(pad, pad, side, side), false, Locked ? new Color(0.5f, 0.52f, 0.55f, 0.8f) : Colors.White);
            x += side + HudStyle.Pxf(6);
        }
        else
        {
            // Empty slot: a dashed frame instead of a portrait.
            var side = size.Y - pad * 2;
            var rect = new Rect2(pad + side * 0.15f, pad + side * 0.15f, side * 0.7f, side * 0.7f);
            DrawRect(rect, HudStyle.TextFaint with { A = 0.6f }, false, HudStyle.Pxf(1.5f));
            x += side + HudStyle.Pxf(6);
        }

        var font = HudStyle.Medium;
        var titleSize = HudStyle.Px(13.5f);
        var detailSize = HudStyle.Px(11.5f);
        var costText = Cost > 0 ? HudStyle.Number(Cost) : "";
        var costWidth = costText.Length > 0 ? font.GetStringSize(costText, HorizontalAlignment.Left, -1, HudStyle.Px(12)).X + HudStyle.Pxf(6) : 0;
        var textWidth = size.X - x - pad - costWidth;
        var titleColor = (ButtonPressed ? Colors.White : HudStyle.Text) with { A = dim };
        DrawString(font, new Vector2(x, pad + font.GetAscent(titleSize)), Fit(Title, font, titleSize, textWidth), HorizontalAlignment.Left, -1, titleSize, titleColor);
        DrawString(HudStyle.Regular, new Vector2(x, size.Y - pad - HudStyle.Pxf(2)), Fit(Detail, HudStyle.Regular, detailSize, size.X - x - pad - (Upgrade ? HudStyle.Pxf(12) : 0)),
            HorizontalAlignment.Left, -1, detailSize, HudStyle.TextDim with { A = dim });
        if (costText.Length > 0)
        {
            var costSize = HudStyle.Px(12);
            var width = font.GetStringSize(costText, HorizontalAlignment.Left, -1, costSize).X;
            DrawString(font, new Vector2(size.X - pad - width, pad + font.GetAscent(costSize)), costText, HorizontalAlignment.Left, -1, costSize,
                Locked ? HudStyle.TextDim : HudStyle.Credits);
        }

        if (Locked)
        {
            var s = HudStyle.Pxf(11);
            HudIcons.Draw(this, "lock", new Rect2(pad + HudStyle.Pxf(1), size.Y - pad - s, s, s), HudStyle.Warn);
        }

        if (Upgrade)
        {
            // Up arrow at the bottom right: click upgrades to the newest level.
            var s = HudStyle.Pxf(9);
            var c = new Vector2(size.X - pad - s * 0.6f, size.Y - pad - s * 0.7f);
            DrawColoredPolygon([c + new Vector2(0, -s * 0.6f), c + new Vector2(s * 0.6f, s * 0.35f), c + new Vector2(-s * 0.6f, s * 0.35f)], HudStyle.Good);
        }

        if (ButtonPressed)
            DrawRect(new Rect2(0, 0, HudStyle.Pxf(3), size.Y), HudStyle.Accent);
    }

    /// <summary>Trims text with an ellipsis to a pixel width.</summary>
    private static string Fit(string text, Font font, int size, float width)
    {
        if (font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X <= width)
            return text;
        while (text.Length > 2 && font.GetStringSize(text + "…", HorizontalAlignment.Left, -1, size).X > width)
            text = text[..^1];
        return text.TrimEnd() + "…";
    }
}
