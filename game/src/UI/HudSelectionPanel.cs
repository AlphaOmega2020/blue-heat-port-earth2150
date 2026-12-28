using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Bottom left panel, right of the panel tabs. One unit: portrait, name, equipment, health, state and weapons (factories: production queue,
/// research centres: research queue). Several units: a grid of type icons with counts; click narrows the selection to
/// that type, Shift+click removes it.
/// </summary>
public partial class HudSelectionPanel : PanelContainer
{
    private readonly List<Action> _updaters = [];
    private string _signature = "?";
    private Control _content = null!;

    public GameHud Hud { get; set; } = null!;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(12));
        _content = new Control { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_content);
    }

    public void Refresh(HudSelection selection)
    {
        Visible = selection.Units.Count > 0;
        if (!Visible)
        {
            _signature = "";
            _scrolledIds.Clear();
            return;
        }

        var signature = Signature(selection);
        if (signature != _signature)
        {
            _signature = signature;
            Rebuild(selection);
        }

        foreach (var update in _updaters)
            update();
        // The new scroll container knows its range only once it has been laid out, which it is while the panel shows (not while a
        // list takes its place): put the old position back then.
        if (_restoreFrames > 0 && Hud.ActivePanel == HudPanel.Selected && _scroll is { } scroll && IsInstanceValid(scroll))
        {
            scroll.ScrollVertical = _restoreScroll;
            if (scroll.ScrollVertical == _restoreScroll)
                _restoreFrames = 0;
            else
                _restoreFrames--;
        }
    }

    // What scrolls: the tiles of a selection of many types or platoons, the chips of one unit. It keeps its place across a
    // rebuild (the signature changes with every unit lost or counted) while no unit joined the selection and it is the same kind.
    private ScrollContainer? _scroll;
    private bool _scrolledSingle;
    private readonly HashSet<int> _scrolledIds = [];
    private int _restoreScroll, _restoreFrames;

    /// <summary>
    /// <paramref name="content"/> in a container that scrolls vertically, as the lists do (<see cref="HudRoster"/>), so that however
    /// many tiles or chips it wraps into, it does not make the panel higher: the panel keeps its place and its height.
    /// </summary>
    private Control Scrolling(Control content)
    {
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            MouseFilter = MouseFilterEnum.Pass,
            FocusMode = FocusModeEnum.None,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _scroll.GetVScrollBar().FocusMode = FocusModeEnum.None;
        _scroll.AddChild(content);
        return _scroll;
    }

    private string Signature(HudSelection s)
    {
        if (s.Units.Count == 1)
        {
            var u = s.Units[0];
            var view = Hud.ResearchView;
            var research = HudCatalog.IsResearchCenter(u) ? string.Join(",", view.Queue.Select(id => view.IsPaused(id) ? $"p{id}" : $"{id}")) + $"@{view.Current}" : "";
            // The blueprint too: a refit (SimWorld.Refit) changes weapons and rules of the same unit.
            // The owner's completed research too, for a unit with weapons: an ammunition research changes the range and damage shown (SimWorld.AmmoFor).
            // (A lookup that neither allocates nor creates the player's state, unlike SimWorld.Player.)
            var ammunition = u.Weapons.Count > 0 ? Hud.World.CompletedResearchCount(u.Owner) : 0;
            // The colour too: a repaint changes the portrait as it changes the model on the map.
            return $"1:{u.Id}:{u.TypeId}:{u.UnderConstruction}:{string.Join(",", u.ProductionQueue)}:{research}:{ammunition}:{u.ColorOwner}";
        }

        return "n:" + string.Join(";", s.Units.Where(u => u.PlatoonId == 0).GroupBy(u => u.TypeId).Select(g => $"{g.Key}={g.Count()}")) +
               "|P:" + string.Join(";", s.Platoons.Select(p => $"{p.Id}/{p.Members.Count}/{p.Banner}.{p.Number}"));
    }

    private void Rebuild(HudSelection selection)
    {
        var single = selection.Units.Count == 1;
        // The place the player left, not that of a container which is not restored yet (or hidden by a list: it has no range then).
        var kept = _scroll is { } old && IsInstanceValid(old) && single == _scrolledSingle && selection.Units.All(u => _scrolledIds.Contains(u.Id))
            ? _restoreFrames > 0 ? _restoreScroll : old.ScrollVertical
            : 0;
        _scrolledSingle = single;
        _scrolledIds.Clear();
        foreach (var unit in selection.Units)
            _scrolledIds.Add(unit.Id);
        _updaters.Clear();
        RemoveChild(_content);
        _content.QueueFree();
        _scroll = null;
        _content = single ? BuildSingle(selection.Units[0]) : BuildMulti(selection);
        AddChild(_content);
        (_restoreScroll, _restoreFrames) = (kept, kept > 0 && _scroll != null ? 4 : 0);
    }

    // ------------------------------------------------------------------ one unit

    private Control BuildSingle(Unit unit)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", HudStyle.Px(14));

        // Portrait in an inset frame.
        var frame = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = HudStyle.Px(148, 148) };
        var frameStyle = HudStyle.Inset(0);
        frameStyle.BgColor = new Color(0.06f, 0.075f, 0.09f, 0.95f);
        frame.AddThemeStyleboxOverride("panel", frameStyle);
        frame.AddChild(new TextureRect
        {
            Texture = Hud.Portraits.Get(unit.TypeId, unit.ColorOwner),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
        });
        frame.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        row.AddChild(frame);

        var info = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        info.AddThemeConstantOverride("separation", HudStyle.Px(4));
        row.AddChild(info);

        var title = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        title.AddChild(HudStyle.Label(HudCatalog.DisplayName(unit.TypeId), 21, HudStyle.Text, HudStyle.Bold));
        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        title.AddChild(spacer);
        var cost = unit.Stats.Cost + (unit.ShieldGenerator?.Cost ?? 0); // the fitted shield generator was paid with it
        if (cost > 0)
            title.AddChild(HudStyle.Label($"{HudStyle.Number(cost)} CR", 13, HudStyle.Credits with { A = 0.8f }, HudStyle.Medium));
        info.AddChild(title);

        var subtitle = unit.IsStructure ? StructureSubtitle(unit) : HudCatalog.EquipmentLine(unit.TypeId);
        if (Hud.World.PlatoonOf(unit.Id) is { } own)
            subtitle = (subtitle.Length > 0 ? subtitle + " · " : "") + HudCatalog.PlatoonName(Hud.Faction, own.Banner, own.Number); // a platoon of one
        if (subtitle.Length > 0)
        {
            var sub = HudStyle.Label(subtitle, 13, HudStyle.TextDim);
            sub.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            sub.CustomMinimumSize = new Vector2(HudStyle.Px(100), 0);
            info.AddChild(sub);
        }

        var hp = new HudBar { CustomMinimumSize = new Vector2(0, HudStyle.Px(16)) };
        info.AddChild(hp);
        _updaters.Add(() =>
        {
            hp.Value = unit.MaxHp > 0 ? (float)unit.Hp / unit.MaxHp : 1; // with the experience bonus
            hp.Caption = $"{HudStyle.Number(unit.Hp)} / {HudStyle.Number(unit.MaxHp)}";
        });

        if (unit.MaxShield > 0)
            info.AddChild(BuildShieldBar(unit));

        var statusRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        statusRow.AddThemeConstantOverride("separation", HudStyle.Px(10));
        info.AddChild(statusRow);
        var status = HudStyle.Label("", 14, HudStyle.Text, HudStyle.Medium);
        status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        status.ClipText = true;
        statusRow.AddChild(status);
        _updaters.Add(() =>
        {
            var (text, color) = StatusOf(unit);
            status.Text = text;
            status.AddThemeColorOverride("font_color", color);
        });
        if (unit.Stats.CalorificCapacity > 0)
            statusRow.AddChild(BuildHeatLabel(unit));

        if (HudCatalog.IsFactory(unit))
            info.AddChild(BuildProductionQueue(unit));
        else if (HudCatalog.IsResearchCenter(unit))
            info.AddChild(BuildResearchQueue());
        else
            info.AddChild(BuildChips(unit));
        return row;
    }

    private static string StructureSubtitle(Unit unit)
    {
        var type = HudCatalog.BuildingType(unit.TypeId);
        var weapons = HudCatalog.EquipmentLine(unit.TypeId);
        var role = unit.Stats.Structure?.Role switch
        {
            StructureRole.Factory => Menu.MenuText.T("translateTabBuildingsProductionLong", "Produktion"),
            StructureRole.Mine or StructureRole.Refinery or StructureRole.MiningRefinery => Menu.MenuText.T("translateTabBuildingsEconomyLong", "Wirtschaft"),
            StructureRole.PowerPlant => Menu.MenuText.T("translateInterfaceBarEnergy", "Energie"),
            StructureRole.ResearchCenter => Menu.MenuText.T("translateCommandResearch", "Forschung"),
            _ => type,
        };
        return weapons.Length > 0 ? $"{role} · {weapons}" : role;
    }

    private Control BuildChips(Unit unit)
    {
        var chips = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        chips.AddThemeConstantOverride("h_separation", HudStyle.Px(5));
        chips.AddThemeConstantOverride("v_separation", HudStyle.Px(4));
        if (unit.Stats.Armor > 0)
            chips.AddChild(HudChip.Create(string.Format(Menu.MenuText.T("translateConstructorArmour", "Panzerung: %d%%", raw: true).Replace("%d%%", "{0} %").Replace("%d", "{0}"), unit.Stats.Armor)));
        if (!unit.IsStructure && unit.Stats.Speed.ToFloat() > 0)
            chips.AddChild(HudChip.Create(UiText.F("Geschw. {0:0.#}", unit.Stats.Speed.ToFloat())));
        foreach (var group in unit.Stats.Weapons.GroupBy(w => w.Id))
        {
            var w = group.First();
            var count = group.Count() > 1 ? $"{group.Count()}× " : "";
            // Damage as the original's unit info shows it: per second, all barrels, the owner's ammunition (WeaponRating).
            var rated = WeaponRating.Damage(Hud.World, unit.Owner, w);
            chips.AddChild(HudChip.Create(UiText.F("{0}{1}  ·  {2} / RW {3:0}", count, HudCatalog.Name(w.Id), rated, Hud.World.RangeOf(unit, w).ToFloat()), HudStyle.Text,
                UiText.F("Schaden {0}/s{1} ({2} je Treffer × {3})\nReichweite {4:0.#}\nFeuerrate {5:0.##}/s", rated, (w.Energy ? UiText.L(" (Energie)") : ""),
                    Hud.World.AmmoFor(unit.Owner, w).Damage, Math.Max(w.Projectiles, 1), Hud.World.RangeOf(unit, w).ToFloat(), SimWorld.TicksPerSecond / (float)Math.Max(WeaponPace.IntervalAtStillTarget(w), 1)) +
                WeaponSupplyTooltip(w)));
            var states = unit.Weapons.Where(state => state.Stats.Id == group.Key).ToList();
            if (HasSupply(w) && states.Count > 0)
                chips.AddChild(BuildSupplyChip(states));
        }

        if (unit.Stats.Harvest is { } harvest)
        {
            var cargo = HudChip.Create("");
            chips.AddChild(cargo);
            var label = cargo.GetChild<Label>(0);
            _updaters.Add(() => label.Text = UiText.F("Container {0}/{1}", unit.Containers, harvest.Capacity));

            // A route the player set (Simulation SimWorld.Routes; the dashed line on the ground, GameHud.Routes.cs).
            var route = HudChip.Create("", GameHud.RouteColor, harvest.Mode == HarvestMode.Dig
                ? UiText.L("Erntepunkt: Das Erntefahrzeug erntet dort und nimmt neues Erz nur bis 12 Felder von diesem Punkt oder 10 von seiner Raffinerie.")
                : UiText.L("Feste Route: Der Transporter behält seine Mine und Raffinerie; an einer ausgeförderten Mine wartet er."));
            chips.AddChild(route);
            var routeLabel = route.GetChild<Label>(0);
            var shownPoint = (X: int.MinValue, Y: 0); // the text is set only when it changes (this runs every frame)
            var fixedRoute = (X: int.MinValue + 1, Y: 0); // what shownPoint holds while the label says "Feste Route"
            _updaters.Add(() =>
            {
                route.Visible = unit.RouteSet;
                if (unit.HarvestPoint is { } point)
                {
                    if (point != shownPoint)
                    {
                        shownPoint = point;
                        routeLabel.Text = UiText.F("Erntepunkt {0}, {1}", point.X, point.Y);
                    }
                }
                else if (unit.RouteSet && shownPoint != fixedRoute)
                {
                    shownPoint = fixedRoute;
                    routeLabel.Text = UiText.L("Feste Route");
                }
            });
        }

        // Minelayers: mines on board (Simulation SimWorld.Mines).
        if (unit.Stats.Sapper is { } sapper)
        {
            var mines = HudChip.Create("", HudStyle.Text, UiText.F("{0} Schaden je Mine; Versorgungstransporter füllen nach ({1} CR je Mine).", sapper.Mine.Damage,
                sapper.Mine.Cost));
            chips.AddChild(mines);
            var label = mines.GetChild<Label>(0);
            _updaters.Add(() => label.Text = UiText.F("Minen {0}/{1}", unit.Mines, sapper.MaxMines));
        }

        // Experience (Simulation SimWorld.Experience): the level, the kills, what the level gives, a banner's share.
        if (unit.Weapons.Count > 0 || unit.Kills > 0 || unit.EffectiveLevel > 0)
            chips.AddChild(BuildExperienceChip(unit));
        return Scrolling(chips); // as many chips as a design has weapons: they wrap to any height
    }

    /// <summary>Current production item (progress, waiting for credits) and the queued items; right click cancels.</summary>
    private Control BuildProductionQueue(Unit factory)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", HudStyle.Px(5));
        var queue = factory.ProductionQueue.ToList();
        if (queue.Count == 0)
        {
            row.AddChild(HudStyle.Label(UiText.L("Keine Produktion – Einheit im Produktionsmenü wählen"), 13, HudStyle.TextFaint));
            return row;
        }

        var current = Stats(queue[0]);
        var box = WithProgressBar(row, () => factory.ProductionPaid ? factory.ProductionProgress.ToFloat() / Math.Max(current.BuildTicks, 1) : 0,
            () => !factory.ProductionPaid && Hud.World.Player(Hud.Player).Money < Hud.World.ProductionCost(factory.Owner, current));

        for (var i = 0; i < queue.Count && i < 9; i++)
        {
            var index = i;
            var blueprint = queue[i];
            var tile = new HudTile
            {
                Portrait = Hud.Portraits.Get(blueprint, Hud.Player),
                CustomMinimumSize = index == 0 ? HudStyle.Px(58, 58) : HudStyle.Px(44, 44),
                SizeFlagsVertical = SizeFlags.ShrinkEnd,
                Fallback = HudCatalog.DisplayName(blueprint),
                Highlight = index == 0,
                TooltipFactory = () => HudTooltip.Build(HudCatalog.DisplayName(blueprint), HudCatalog.EquipmentLine(blueprint), [],
                    index == queue.Count - 1 ? UiText.L("Rechtsklick: abbrechen (Kosten werden erstattet)") : null),
            };
            tile.Cancelled += () => Hud.CancelProduction(null);
            if (index == 0)
                _updaters.Add(() => tile.Progress = factory.ProductionPaid ? factory.ProductionProgress.ToFloat() / Math.Max(Stats(blueprint).BuildTicks, 1) : 0);
            row.AddChild(tile);
        }

        if (queue.Count > 9)
            row.AddChild(HudStyle.Label($"+{queue.Count - 9}", 14, HudStyle.TextDim, HudStyle.Bold));
        return box;
    }

    /// <summary>Queue row with a slim progress bar above it (red while waiting for credits).</summary>
    private Control WithProgressBar(Control row, Func<float> progress, Func<bool> waiting)
    {
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(5));
        var bar = new HudBar { CustomMinimumSize = new Vector2(0, HudStyle.Px(6)), FillColor = HudStyle.Accent };
        box.AddChild(bar);
        box.AddChild(row);
        _updaters.Add(() =>
        {
            var wait = waiting();
            bar.Value = wait ? 1 : progress();
            bar.FillColor = wait ? HudStyle.Bad with { A = 0.45f } : HudStyle.Accent;
        });
        return box;
    }

    /// <summary>
    /// The research queue (as the HUD shows it, GameHud.ResearchView): the topic researched now with its progress, the
    /// others with their number or ‖ when paused. A click shows the topic in the research window, a right click cancels it
    /// (and what builds on it).
    /// </summary>
    private Control BuildResearchQueue()
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", HudStyle.Px(5));
        var state = Hud.ResearchView;
        var queue = state.Queue.ToList();
        if (queue.Count == 0)
        {
            row.AddChild(HudStyle.Label(UiText.L("Keine Forschung – Thema im Forschungsmenü wählen"), 13, HudStyle.TextFaint));
            return row;
        }

        var topics = HudCatalog.ResearchTopics(Hud.World, Hud.Faction).ToDictionary(t => t.Id);
        var head = Hud.World.ResearchCatalog.GetValueOrDefault(state.Current);
        var box = WithProgressBar(row, () => head != null && Hud.ResearchView.Started ? (float)Hud.ResearchView.DoneOf(head.Id) : 0,
            () => head != null && Hud.ResearchView.WaitingForCredits);
        // The topic researched now first, then the rest in queue order.
        var shown = queue.OrderBy(id => id == state.Current ? 0 : 1).ToList();
        var number = 0;
        var numbers = queue.ToDictionary(id => id, id => state.IsPaused(id) ? 0 : ++number);
        for (var i = 0; i < shown.Count && i < 9; i++)
        {
            var id = shown[i];
            var current = id == state.Current;
            var topic = topics.GetValueOrDefault(id);
            var name = topic?.Name ?? (Hud.World.ResearchCatalog.TryGetValue(id, out var def) ? HudCatalog.ResearchName(def.Name) : $"#{id}");
            var tile = new HudTile
            {
                Portrait = topic?.Mesh != null ? Hud.Portraits.Get(topic.Mesh, Hud.Player) : null,
                Glyph = topic?.Mesh == null ? "research" : null,
                CustomMinimumSize = current ? HudStyle.Px(58, 58) : HudStyle.Px(44, 44),
                SizeFlagsVertical = SizeFlags.ShrinkEnd,
                Highlight = current,
                Badge = state.IsPaused(id) ? "‖" : numbers[id].ToString(),
                TooltipFactory = () => HudTooltip.Build(name, null, [], UiText.L("Klick: im Forschungsbaum zeigen · Rechtsklick: abbrechen")),
            };
            tile.Activated += _ =>
            {
                Hud.OpenResearchTree();
                Hud.ResearchTree?.Reveal(id);
            };
            tile.Cancelled += () => Hud.CancelResearchTopic(id);
            if (current && topic != null)
                _updaters.Add(() => tile.Progress = Hud.ResearchView.Started ? (float)Hud.ResearchView.DoneOf(id) : 0);
            row.AddChild(tile);
        }

        return box;
    }

    private static UnitStats Stats(string blueprint) => World.RulesAdapter.ForBlueprint(blueprint);

    /// <summary>What the unit is doing, in German.</summary>
    private (string Text, Color Color) StatusOf(Unit u)
    {
        var player = Hud.World.Player(Hud.Player);
        // A building works fully while its power network supplies it, and not at all without (Simulation.SimWorld.Power).
        const float powered = 1f; // times shown at full speed; an unpowered building says so instead (PowerNote)
        // Self-destruction countdown (HudSelectionPanel.Economy.cs), also on construction sites being cancelled.
        if (u.IsStructure && u.SelfDestructTicks > 0)
            return (SelfDestructText(u), HudStyle.Bad);
        // An LC building on its way down: how far it has come (SimWorld.LcDelivery), or its fall.
        if (u.InDelivery && Hud.World.DeliveryOf(u.Id) is { } flight)
        {
            if (flight.Falling)
                return (UiText.L("Stürzt ab"), HudStyle.Bad);
            var top = Math.Min(flight.Foundation + SimWorld.DeliveryStartHeight, SimWorld.DeliveryCeiling);
            var bottom = flight.Foundation + SimWorld.DeliveryHangDepth;
            return (UiText.F("Wird geliefert – {0:0} %", Math.Clamp((top - flight.Height) * 100f / Math.Max(top - bottom, 1), 0f, 100f)), HudStyle.Warn);
        }

        if (u.UnderConstruction)
        {
            var total = Math.Max(u.Stats.BuildTicks, 1);
            return (UiText.F("Im Bau – {0:0} %", u.BuildProgress.ToFloat() / total * 100), HudStyle.Warn);
        }

        // Repair and supply (HudSelectionPanel.Support.cs): "Wird repariert", "Repariert …", "Fliegt Munition zu …", ...
        if (SupportStatus(u) is { } support)
            return support;

        if (u.Stats.Structure is { } s)
        {
            var lowPower = s.PowerNeeded > 0 && !u.HasPower;
            var powerNote = PowerNote(u); // "Keine Energie" / "Strom: aus" (HudSelectionPanel.Power.cs)
            if (s.Headquarters)
                return (GameHud.HeadquartersStatus(u) + powerNote, u.HeadquartersMode != HeadquartersMode.None && !lowPower ? HudStyle.Good : HudStyle.TextDim);
            var color = lowPower ? HudStyle.Warn : HudStyle.Good;
            switch (s.Role)
            {
                case StructureRole.Factory when u.ProductionQueue.Count > 0:
                {
                    var stats = Stats(u.ProductionQueue[0]);
                    var price = Hud.World.ProductionCost(u.Owner, stats); // with the shield generator production fits
                    // The original's military unit limit (only with the option): the factory waits for destroyed units.
                    if (Hud.World.WaitsForUnitLimit(u))
                        return (LimitReachedText + LimitNote(u), HudStyle.Bad);
                    if (!u.ProductionPaid && player.Money < price)
                        return (UiText.F("Warte auf Credits ({0} CR)", HudStyle.Number(price)) + LimitNote(u), HudStyle.Bad);
                    var remaining = (stats.BuildTicks - u.ProductionProgress.ToFloat()) / Math.Max(powered, 0.05f);
                    return (UiText.F("Produziert {0}   ·   {1}{2}", HudCatalog.DisplayName(u.ProductionQueue[0]), HudStyle.Duration(remaining), powerNote) + LimitNote(u), color);
                }
                case StructureRole.Factory:
                    return (UiText.F("Bereit{0}", powerNote) + LimitNote(u), lowPower ? HudStyle.Warn : HudStyle.TextDim);
                case StructureRole.ResearchCenter:
                {
                    var research = Hud.ResearchView;
                    if (research.Queue.Count == 0)
                        return (UiText.F("Bereit{0}", powerNote), lowPower ? HudStyle.Warn : HudStyle.TextDim);
                    if (!Hud.World.ResearchCatalog.TryGetValue(research.Current, out var def))
                        return (Menu.MenuText.T("translateResearchStatusPaused", "Status: Pause"), HudStyle.Warn); // everything queued is on hold
                    // The price is paid in parts; a payment that fell short holds the research (SimWorld.ResearchPayment).
                    if (research.WaitingForCredits && research.EntryOf(def.Id) is { } waiting)
                        return (UiText.F("Warte auf Credits ({0} CR)", HudStyle.Number(waiting.Price - waiting.Paid)), HudStyle.Bad);
                    // The time left is counted at the research centres' speed already (up to three speed research up).
                    var remaining = (research.EntryOf(def.Id)?.TimeLeft ?? Hud.World.ResearchTicksWith(def, Hud.World.ResearchCentresEverywhere(Hud.Player)))
                                    / Math.Max(powered, 0.05f);
                    return (UiText.F("Forscht: {0}   ·   {1}{2}", HudCatalog.ResearchName(def.Name), HudStyle.Duration(remaining), powerNote), color);
                }
                // Resources left around mines, what refineries still hold (the original's texts, HudSelectionPanel.Economy.cs).
                case StructureRole.Mine:
                    return (UiText.F("Container {0}/{1}{2}", u.Containers, s.Storage, powerNote) + "   ·   " + OreLeftText(u), color);
                case StructureRole.Refinery:
                    return (RefineryText(u) + powerNote, u.Containers > 0 ? color : HudStyle.TextDim);
                case StructureRole.MiningRefinery:
                    return (UiText.F("Fördert Erz{0}", powerNote) + "   ·   " + OreLeftText(u), color);
                case StructureRole.PowerPlant:
                    return PlantStatus(u, s);
                case StructureRole.Teleporter:
                    return TeleportStatus(u); // HudSelectionPanel.Stealth.cs
                default:
                    return SuperStatus(u, s) ?? AddOnStatus(u, s) ?? // HudSelectionPanel.SuperWeapons.cs, .Economy.cs
                           (lowPower ? PowerNote(u).Trim(' ', '·') : UiText.L("Bereit") + NetworkNote(u), lowPower ? HudStyle.Warn : HudStyle.TextDim);
            }
        }

        // Electronics at the cap stay broken on ED and UCS units until a repair unit fixes them (SimWorld.Combat).
        if (u.ElectronicsDestroyed)
            return (UiText.F("{0} – Reparatur nötig", DisabledText), DisabledColor);
        if (u.IsDisabled)
            return (UiText.F("{0} – {1:0.0} s", DisabledText, u.DisabledTicks / (float)SimWorld.TicksPerSecond), DisabledColor);
        // Jammed by an enemy screamer, hidden by a shadow generator (HudSelectionPanel.Stealth.cs).
        if (StealthStatus(u) is { } stealth)
            return stealth;

        if (u.Stats.Harvest != null && u.AutoHarvest && u.Order is UnitOrder.Harvest or UnitOrder.Idle)
        {
            return u.Harvest switch
            {
                HarvestState.ToSource => (u.Stats.Harvest.Mode == HarvestMode.Dig ? UiText.L("Fährt zum Erzfeld") : UiText.L("Fährt zur Mine"), HudStyle.Good),
                HarvestState.Loading => (u.Stats.Harvest.Mode == HarvestMode.Dig ? UiText.L("Erntet") : UiText.L("Belädt"), HudStyle.Good),
                HarvestState.ToRefinery => (UiText.L("Fährt zur Raffinerie"), HudStyle.Good),
                HarvestState.Unloading => (UiText.L("Entlädt"), HudStyle.Good),
                _ => (UiText.L("Wartet auf Erz"), HudStyle.TextDim),
            };
        }

        return u.Order switch
        {
            UnitOrder.Move => (UiText.L("Bewegt sich"), HudStyle.Text),
            UnitOrder.Attack => (UiText.L("Greift an"), HudStyle.Bad),
            UnitOrder.Build => (UiText.L("Baut"), HudStyle.Warn),
            UnitOrder.Dig => (UiText.L("Gräbt einen Tunnel"), HudStyle.Warn),
            _ when u.Stats.Harvest != null => (Controls.InputBindings.Label(Controls.KeyActions.Harvest) is { Length: > 0 } harvestKey
                ? UiText.F("Ernte angehalten – {0}: wieder ernten", harvestKey) : UiText.L("Ernte angehalten"), HudStyle.TextDim),
            _ => (UiText.L("Bereit"), HudStyle.TextDim),
        };
    }

    // ------------------------------------------------------------------ several units

    /// <summary>"Boden · Defensiv · Verfolgen · Linie" for the tooltip of a platoon tile.</summary>
    /// <summary>Health of the platoon's weakest member, 0..1 (1 when the platoon is gone); every frame, so without LINQ.</summary>
    private float WeakestHealth(int platoonId)
    {
        if (Hud.World.FindPlatoon(platoonId) is not { } platoon)
            return 1f;
        var weakest = 1f;
        var members = platoon.Members;
        for (var i = 0; i < members.Count; i++)
        {
            if (Hud.World.Find(members[i].UnitId) is { Stats.MaxHp: > 0 } unit)
                weakest = Math.Min(weakest, (float)unit.Hp / unit.Stats.MaxHp);
        }

        return weakest;
    }

    private static string PlatoonSummary(Platoon platoon)
    {
        var kind = platoon.Kind switch
        {
            PlatoonKind.Air => UiText.L("Luft"),
            PlatoonKind.Naval => UiText.L("Wasser"),
            _ => UiText.L("Boden"),
        };
        var type = platoon.Has(PlatoonFlags.HqDefense)
            ? Menu.MenuText.T("translateCommandPlatoonDefensive", "Defensiv", raw: true)
            : Menu.MenuText.T("translateCommandPlatoonNormal", "Normal", raw: true);
        var mode = platoon.MovementMode == PlatoonMovementMode.FollowEnemy
            ? Menu.MenuText.T("translateCommandStateFollowEnemy", "Verfolgen", raw: true)
            : Menu.MenuText.T("translateCommandStateHoldPosition", "Halten", raw: true);
        var formation = PlatoonInfo.Formation(platoon) switch
        {
            PlatoonFormation.Line => Menu.MenuText.T("translateCommandPlatoonFormLine", "Linie", raw: true),
            PlatoonFormation.Square => Menu.MenuText.T("translateCommandPlatoonFormSquare", "Quadrat", raw: true),
            PlatoonFormation.Columns4 => UiText.L("Reihen"),
            _ => UiText.L("Freie Aufstellung"),
        };
        return $"{kind} · {type} · {mode} · {formation}";
    }

    private Control BuildMulti(HudSelection selection)
    {
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(6));
        // Platoons have tiles of their own; the loose units are grouped by type as before.
        var groups = selection.Units.Where(u => u.PlatoonId == 0).GroupBy(u => u.TypeId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();

        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddChild(HudStyle.Label(UiText.F("{0} ausgewählt", selection.Units.Count), 17, HudStyle.Text, HudStyle.Bold));
        if (selection.Platoons.Count > 0)
            header.AddChild(HudStyle.Label("   " + UiText.P("{0} Zug", "{0} Züge", selection.Platoons.Count) + (groups.Count > 0 ? " · " + UiText.P("{0} Typ", "{0} Typen", groups.Count) : ""), 13, HudStyle.TextDim));
        else
            header.AddChild(HudStyle.Label("   " + UiText.P("{0} Typ", "{0} Typen", groups.Count), 13, HudStyle.TextDim));
        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        header.AddChild(spacer);
        header.AddChild(HudStyle.Label(selection.Platoons.Count > 0
            ? UiText.L("Klick: nur dieses Feld   ·   Shift+Klick: abwählen")
            : UiText.L("Klick: nur diesen Typ   ·   Shift+Klick: Typ abwählen"), 12, HudStyle.TextFaint));
        box.AddChild(header);

        var grid = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", HudStyle.Px(4));
        grid.AddThemeConstantOverride("v_separation", HudStyle.Px(4));
        box.AddChild(Scrolling(grid)); // up to 40 tiles: they wrap to any height

        foreach (var platoon in selection.Platoons.Take(20))
        {
            var id = platoon.Id;
            var tile = new HudTile
            {
                Glyph = "platoon",
                Caption = HudCatalog.PlatoonName(Hud.Faction, platoon.Banner, platoon.Number),
                CustomMinimumSize = HudStyle.Px(62, 62),
                Badge = platoon.Members.Count.ToString(),
                TooltipFactory = () => HudTooltip.Build(HudCatalog.PlatoonName(Hud.Faction, platoon.Banner, platoon.Number), PlatoonSummary(platoon), [],
                    UiText.L("Klick: nur diesen Zug · Shift+Klick: Zug abwählen")),
            };
            tile.Activated += shift =>
            {
                var ids = platoon.Members.Select(m => m.UnitId).ToList();
                if (shift)
                    Hud.Selection.Deselect(ids);
                else
                    Hud.Selection.Select(ids);
                Hud.PlayClick();
            };
            var bar = new HudBar { CustomMinimumSize = new Vector2(0, HudStyle.Px(4)), MouseFilter = MouseFilterEnum.Ignore };
            bar.SetAnchorsPreset(LayoutPreset.BottomWide);
            bar.OffsetTop = -HudStyle.Px(6);
            bar.OffsetBottom = -HudStyle.Px(2);
            bar.OffsetLeft = HudStyle.Px(3);
            bar.OffsetRight = -HudStyle.Px(3);
            tile.AddChild(bar);
            _updaters.Add(() => bar.Value = WeakestHealth(id));
            grid.AddChild(tile);
        }

        foreach (var group in groups.Take(20))
        {
            var units = group.ToList();
            var typeId = group.Key;
            var tile = new HudTile
            {
                Portrait = Hud.Portraits.Get(typeId, Hud.Player),
                CustomMinimumSize = HudStyle.Px(62, 62),
                Badge = units.Count > 1 ? $"{units.Count}" : "",
                Fallback = HudCatalog.DisplayName(typeId),
                TooltipFactory = () => HudTooltip.Build(HudCatalog.DisplayName(typeId), HudCatalog.EquipmentLine(typeId),
                    GroupLines(units), UiText.L("Klick: nur diesen Typ · Shift+Klick: abwählen")),
            };
            tile.Activated += shift =>
            {
                var ids = units.Where(u => u.IsAlive).Select(u => u.Id).ToList();
                if (shift)
                    Hud.Selection.Deselect(ids);
                else
                    Hud.Selection.Select(ids);
                Hud.PlayClick();
            };

            // Lowest health of the group as a thin bar along the bottom.
            var bar = new HudBar { CustomMinimumSize = new Vector2(0, HudStyle.Px(4)), MouseFilter = MouseFilterEnum.Ignore };
            bar.SetAnchorsPreset(LayoutPreset.BottomWide);
            bar.OffsetTop = -HudStyle.Px(6);
            bar.OffsetBottom = -HudStyle.Px(2);
            bar.OffsetLeft = HudStyle.Px(3);
            bar.OffsetRight = -HudStyle.Px(3);
            tile.AddChild(bar);
            _updaters.Add(() => bar.Value = units.Min(u => u.Stats.MaxHp > 0 ? (float)u.Hp / u.Stats.MaxHp : 1));
            grid.AddChild(tile);
        }

        if (groups.Count > 20)
            grid.AddChild(HudStyle.Label($"+{groups.Count - 20}", 15, HudStyle.TextDim, HudStyle.Bold));
        return box;
    }
}
