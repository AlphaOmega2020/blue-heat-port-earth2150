using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The repair units' other commands and the buildings' weapons (Simulation SimWorld.Refit), with the original's terms:
/// "Übernahme" (pick a disabled enemy; an order click on one does the same), "Upgrade" (pick an own unit or building; UPG1
/// repair units), "Umfärben" (the original's Repaint: pick an own or allied unit), the automatic take-over
/// ("*CaptureModus" / "*Capture aus"), the upgrade toggles ("? Waffen", "? Chassis", "? Schild") and the repaint colour
/// ("Rasse best."); buildings: "Waffenwechsel" (a weapon for each hard point) and "Waffenupgrade". Keys are rebindable
/// (Controls.KeyActions).
/// </summary>
public partial class GameHud
{
    private PopupMenu? _refitMenu;

    /// <summary>The upgrade/colour or weapon popup is open (QA).</summary>
    public bool RefitMenuOpen => _refitMenu?.Visible == true;

    /// <summary>Entries of the open popup (QA).</summary>
    public IEnumerable<string> RefitMenuItems => _refitMenu == null ? [] : Enumerable.Range(0, _refitMenu.ItemCount).Select(i => _refitMenu.GetItemText(i));
    /// <summary>What the open popup's item ids mean: (kind, value): 0 upgrade part bit, 1 colour slot, 2 hard point and mount.</summary>
    private readonly Dictionary<long, (int Kind, int Value, string Parts)> _refitItems = [];

    /// <summary>Selected repair units that take over enemies (capabilities 0x4/0x8).</summary>
    public static IEnumerable<Unit> Capturers(HudSelection s) => s.Repairers.Where(r => r.Stats.Repair is { CapturesUnits: true } or { CapturesBuildings: true });

    /// <summary>Selected repair units that upgrade (capability 0x20, the UPG1 repairers).</summary>
    public static IEnumerable<Unit> Upgraders(HudSelection s) => s.Repairers.Where(r => r.Stats.Repair is { Upgrades: true });

    /// <summary>Selected repair units that repaint (capability 0x10).</summary>
    public static IEnumerable<Unit> Repainters(HudSelection s) => s.Repairers.Where(r => r.Stats.Repair is { Repaints: true });

    /// <summary>Selected finished buildings with hard points whose weapons can be changed (not during a change).</summary>
    public IEnumerable<Unit> Armable(HudSelection s) =>
        s.Units.Where(u => u is { IsStructure: true, UnderConstruction: false, IsRefitting: false } && u.Stats.Works == WorksKind.None &&
                           World.HardPointsOf(u).Any(m => m != 0));

    /// <summary>Selected buildings with a weapon whose line has a better one researched ("Waffenupgrade").</summary>
    public IEnumerable<Unit> WeaponUpgradable(HudSelection s) =>
        s.Units.Where(u => u is { IsStructure: true, UnderConstruction: false, IsRefitting: false } && World.UpgradeSteps(u, UpgradeParts.Weapons).Count > 0);

    public void BeginCapture()
    {
        if (Capturers(Current).Any())
            EnterMode(HudMode.Capture);
    }

    public void BeginUpgrade()
    {
        if (Upgraders(Current).Any())
            EnterMode(HudMode.Upgrade);
    }

    public void BeginRepaint()
    {
        if (Repainters(Current).Any())
            EnterMode(HudMode.Repaint);
    }

    /// <summary>The living own entity under the mouse.</summary>
    private Unit? TargetAt(Vector2 screen) =>
        Selection.UnitAtScreen(screen) is { } view && World.Find(view.Unit.Id) is { IsAlive: true } target ? target : null;

    private void ConfirmCapture(Vector2 screen, bool keep)
    {
        if ((Selection.UnitAtScreen(screen, enemies: true) ?? Selection.UnitAtScreen(screen)) is { } view)
        {
            // A remembered building out of sight is judged by what was seen last, whatever became of it (SelectionController.CanCapture).
            var target = view.Unit;
            var capturers = Capturers(Current).Where(r => Selection.CanCapture(r, view)).Select(r => r.Id).ToList();
            if (capturers.Count == 0)
            {
                var disabled = view.FogFrozen || view.Ghost ? view.SeenDisabled : target.IsDisabled;
                Toast(disabled || view.SeenOwner == Player ? UiText.L("Kann nicht übernommen werden") : UiText.L("Nur gelähmte feindliche Einheiten und Gebäude"), HudStyle.Warn);
            }
            else
            {
                Selection.IssueCapture(view, capturers);
                MoveMarker.Spawn(View, View.ToWorld(target.Position), HudStyle.Good);
            }
        }

        if (!keep)
            CancelMode();
    }

    private void ConfirmUpgrade(Vector2 screen, bool keep)
    {
        if (TargetAt(screen) is { } target)
        {
            var upgraders = Upgraders(Current).Where(r => World.CanUpgrade(r, target)).Select(r => r.Id).ToList();
            if (upgraders.Count == 0)
                Toast(UiText.L("Nichts zu verbessern"), HudStyle.TextDim);
            else
            {
                Selection.IssueOrder(new UpgradeUnitCommand(Player, upgraders, target.Id));
                MoveMarker.Spawn(View, View.ToWorld(target.Position), HudStyle.Good);
            }
        }

        if (!keep)
            CancelMode();
    }

    private void ConfirmRepaint(Vector2 screen, bool keep)
    {
        if (TargetAt(screen) is { } target)
        {
            var painters = Repainters(Current).Where(r => World.CanRepaint(r, target) && target.ColorOwner != World.RepaintColorOf(r)).Select(r => r.Id).ToList();
            if (painters.Count == 0)
                Toast(UiText.L("Kann nicht umgefärbt werden"), HudStyle.Warn);
            else
            {
                Selection.IssueOrder(new RepaintCommand(Player, painters, target.Id));
                MoveMarker.Spawn(View, View.ToWorld(target.Position), GameAssets.PlayerColor(World.RepaintColorOf(World.Find(painters[0])!)));
            }
        }

        if (!keep)
            CancelMode();
    }

    /// <summary>Switches the automatic take-over: off when any selected repair unit has it on, otherwise on.</summary>
    public void ToggleAutoCapture()
    {
        var units = Capturers(Current).ToList();
        if (units.Count == 0)
            return;
        var on = !units.Any(r => r.AutoCapture);
        Selection.IssueOrder(new SetAutoCaptureCommand(Player, units.Select(r => r.Id).ToList(), on));
        Toast(AutoCaptureText(on), on ? HudStyle.Good : HudStyle.TextDim);
        PlayClick();
    }

    /// <summary>"CaptureModus" / "Capture aus" (the original command states, without their marker).</summary>
    public static string AutoCaptureText(bool on) =>
        (on ? Menu.MenuText.T("translateCommandStateAutoCapture", "Auto-Übernahme", raw: true)
            : Menu.MenuText.T("translateCommandStateDontCapture", "Übernahme aus", raw: true)).TrimStart('*', '?', ' ');

    // ------------------------------------------------------------------ popups (upgrade parts, repaint colour, weapons)

    private PopupMenu RefitMenu()
    {
        if (_refitMenu != null)
        {
            _refitMenu.Clear();
            _refitItems.Clear();
            return _refitMenu;
        }

        _refitMenu = new PopupMenu { HideOnCheckableItemSelection = false };
        _refitMenu.AddThemeFontSizeOverride("font_size", HudStyle.Px(15));
        _refitMenu.IdPressed += OnRefitItem;
        AddChild(_refitMenu);
        return _refitMenu;
    }

    private void ShowRefitMenu(PopupMenu menu)
    {
        var at = (Vector2I)GetViewport().GetMousePosition();
        menu.ResetSize();
        menu.Popup(new Rect2I(at - new Vector2I(0, (int)menu.GetContentsMinimumSize().Y), Vector2I.Zero));
        PlayClick();
    }

    /// <summary>
    /// The repair units' settings: which parts an upgrade changes ("? Waffen", "? Chassis", "? Schild") and the repaint
    /// colour ("Rasse best.": the colours of the player slots in the game).
    /// </summary>
    public void OpenRepairerOptions()
    {
        var upgraders = Upgraders(Current).ToList();
        var painters = Repainters(Current).ToList();
        if (upgraders.Count + painters.Count == 0)
            return;
        var menu = RefitMenu();
        if (upgraders.Count > 0)
        {
            menu.AddSeparator(Menu.MenuText.T("translateCommandUpgrade", "Upgrade", raw: true));
            var parts = upgraders[0].UpgradeParts;
            AddCheck(menu, Menu.MenuText.T("translateCommandStateUpgradeWeaponsMode", "Waffen", raw: true), (int)UpgradeParts.Weapons, parts.HasFlag(UpgradeParts.Weapons));
            AddCheck(menu, Menu.MenuText.T("translateCommandStateUpgradeChasisMode", "Chassis", raw: true), (int)UpgradeParts.Chassis, parts.HasFlag(UpgradeParts.Chassis));
            AddCheck(menu, Menu.MenuText.T("translateCommandStateUpgradeShieldMode", "Schild", raw: true), (int)UpgradeParts.Shield, parts.HasFlag(UpgradeParts.Shield));
        }

        if (painters.Count > 0)
        {
            menu.AddSeparator(Menu.MenuText.T("translateCommandSetColor", "Rasse best.", raw: true));
            var chosen = World.RepaintColorOf(painters[0]);
            for (var color = 0; color <= World.MaxSideColor(); color++)
            {
                var id = 100 + color;
                menu.AddRadioCheckItem(UiText.F("Farbe von Spieler {0}", color + 1), id);
                var index = menu.GetItemIndex(id);
                menu.SetItemIcon(index, Swatch(GameAssets.PlayerColor(color)));
                menu.SetItemChecked(index, color == chosen);
                _refitItems[id] = (1, color, "");
            }
        }

        ShowRefitMenu(menu);
    }

    private void AddCheck(PopupMenu menu, string text, int bit, bool on)
    {
        menu.AddCheckItem(text.TrimStart('?', '*', ' '), bit);
        menu.SetItemChecked(menu.GetItemIndex(bit), on);
        _refitItems[bit] = (0, bit, "");
    }

    private static readonly Dictionary<Color, ImageTexture> Swatches = [];

    private static ImageTexture Swatch(Color color)
    {
        if (Swatches.TryGetValue(color, out var texture))
            return texture;
        var size = HudStyle.Px(14);
        var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        image.Fill(color);
        return Swatches[color] = ImageTexture.CreateFromImage(image);
    }

    /// <summary>
    /// "Waffenwechsel": for each hard point of the selected building, the parts that fit it and are researched, with the
    /// price of the change (the new part's price, half for a better one of the same line), and "Entfernen".
    /// </summary>
    public void OpenWeaponChange()
    {
        if (Armable(Current).FirstOrDefault() is not { } building)
            return;
        var menu = RefitMenu();
        var blueprint = BlueprintParts.Parse(building.TypeId);
        var faction = HudCatalog.FactionOf(building.TypeId);
        var hardPoints = World.HardPointsOf(building);
        var id = 1000;
        for (var slot = 0; slot < hardPoints.Count; slot++)
        {
            var mask = hardPoints[slot];
            if (mask == 0)
                continue;
            var current = blueprint.At(slot);
            menu.AddSeparator(UiText.F("Waffenposition {0}: {1}", slot + 1, current.Count == 0 ? UiText.L("leer") : HudCatalog.Name(current[0])));
            var choices = GameAssets.Rules.Entities
                .Where(e => (e.Faction == faction || e.Faction == ParFaction.Neutral) && e.PlugType is { } plug && SimWorld.Fits(plug, mask) && (e.Cost ?? 0) > 0 &&
                            e.Kind != ParEntityKind.UpgradeCopula && World.MeetsRequirements(Player, e.RequiredResearch))
                .OrderBy(e => e.Cost).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
            foreach (var part in choices)
            {
                if (current.Count > 0 && current[0] == part.Name)
                    continue;
                var cost = World.WeaponChangeCost(building, slot, [part.Name]);
                menu.AddItem($"{HudCatalog.Name(part.Name)} – {HudStyle.Number(cost)} CR", id);
                menu.SetItemDisabled(menu.GetItemIndex(id), World.Player(Player).Money < cost);
                _refitItems[id++] = (2, slot, part.Name);
            }

            if (current.Count > 0)
            {
                menu.AddItem(UiText.L("Entfernen"), id);
                _refitItems[id++] = (2, slot, "");
            }
        }

        if (id == 1000 && menu.ItemCount == 0)
            return;
        ShowRefitMenu(menu);
    }

    private void OnRefitItem(long id)
    {
        if (!_refitItems.TryGetValue(id, out var item))
            return;
        switch (item.Kind)
        {
            case 0:
            {
                var units = Upgraders(Current).ToList();
                if (units.Count == 0)
                    return;
                var parts = units[0].UpgradeParts ^ (UpgradeParts)item.Value;
                Selection.IssueOrder(new SetUpgradePartsCommand(Player, units.Select(u => u.Id).ToList(), parts));
                _refitMenu?.SetItemChecked(_refitMenu.GetItemIndex((int)id), parts.HasFlag((UpgradeParts)item.Value));
                break;
            }

            case 1:
            {
                var units = Repainters(Current).ToList();
                Selection.IssueOrder(new SetRepaintColorCommand(Player, units.Select(u => u.Id).ToList(), item.Value));
                foreach (var (other, entry) in _refitItems.Where(e => e.Value.Kind == 1))
                    _refitMenu?.SetItemChecked(_refitMenu.GetItemIndex((int)other), entry.Value == item.Value);
                break;
            }

            case 2 when Armable(Current).FirstOrDefault() is { } building:
                Selection.IssueOrder(new ChangeWeaponCommand(Player, building.Id, item.Value, item.Parts));
                _refitMenu?.Hide();
                break;
        }

        PlayClick();
    }

    /// <summary>"Waffenupgrade": every selected building refits its weapons with the best researched (half price each).</summary>
    public void UpgradeAllWeapons()
    {
        var buildings = WeaponUpgradable(Current).ToList();
        if (buildings.Count == 0)
            return;
        foreach (var building in buildings)
            Selection.IssueOrder(new UpgradeAllWeaponsCommand(Player, building.Id));
        PlayClick();
    }

    private bool HandleRefitKey(InputEventKey key)
    {
        if (Capturers(Current).Any() && InputBindings.Is(KeyActions.Capture, key))
            BeginCapture();
        else if (Capturers(Current).Any() && InputBindings.Is(KeyActions.AutoCapture, key))
            ToggleAutoCapture();
        else if (Upgraders(Current).Any() && InputBindings.Is(KeyActions.RepairerUpgrade, key))
            BeginUpgrade();
        else if (Repainters(Current).Any() && InputBindings.Is(KeyActions.Repaint, key))
            BeginRepaint();
        else if (BuildingUpgradable(Current).Any() && InputBindings.Is(KeyActions.ChangeWeapon, key))
            OpenBuildingDialog(); // the building upgrade window (GameHud.Power.cs); OpenWeaponChange is the quick menu
        else if (WeaponUpgradable(Current).Any() && InputBindings.Is(KeyActions.UpgradeAllWeapons, key))
            UpgradeAllWeapons();
        else
            return false;
        return true;
    }

    /// <summary>Cursor while picking a target for a take-over, upgrade or repaint.</summary>
    private CursorKind RefitCursor(Vector2 mouse)
    {
        if (Mode == HudMode.Capture)
            return Selection.UnitAtScreen(mouse, enemies: true) is { } enemy && AnyCanCapture(enemy) ? CursorKind.Attack : CursorKind.Forbidden;
        return CanRefit(TargetAt(mouse)) ? CursorKind.Repair : CursorKind.Forbidden;
    }

    /// <summary>Whether a selected repair unit can upgrade or repaint the target, whichever is being picked for.</summary>
    private bool CanRefit(Unit? target) =>
        Mode switch
        {
            HudMode.Upgrade => target != null && Upgraders(Current).Any(r => World.CanUpgrade(r, target)),
            HudMode.Repaint => target != null && Repainters(Current).Any(r => World.CanRepaint(r, target) && target.ColorOwner != World.RepaintColorOf(r)),
            _ => false,
        };

    /// <summary>Whether a selected repair unit can take the target over (a loop: the cursor is polled).</summary>
    private bool AnyCanCapture(UnitView target)
    {
        var repairers = Current.Repairers;
        for (var i = 0; i < repairers.Count; i++)
        {
            if (Selection.CanCapture(repairers[i], target))
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ feedback

    /// <summary>Toasts and the message history for take-overs, upgrades and weapon changes of the local player.</summary>
    private void ShowRefitEvent(SimEvent e)
    {
        switch (e)
        {
            case UnitCaptured captured when World.Find(captured.TargetId) is { } unit && (captured.NewOwner == Player || captured.OldOwner == Player):
            {
                var name = HudCatalog.DisplayName(unit.TypeId);
                var mine = captured.NewOwner == Player;
                var text = mine ? UiText.F("Übernommen: {0}", name) : UiText.F("Vom Gegner übernommen: {0}", name);
                Toast(text, mine ? HudStyle.Good : HudStyle.Bad);
                HudMessageLog.Record(HistoryKind.Note, text, World, View.ToWorld(unit.Position), mine ? HistoryTone.Good : HistoryTone.Bad);
                Flash.Spawn(_worldRoot, View.ToWorld(unit.Position, 0.8f), new Color(0.55f, 0.95f, 1f), size: 0.6f, life: 0.4f, light: 1.5f);
                break;
            }

            case UnitUpgraded upgraded when World.Find(upgraded.TargetId) is { } unit && unit.Owner == Player:
            {
                var text = UiText.F("Verbessert: {0}", HudCatalog.DisplayName(unit.TypeId));
                Toast(upgraded.Cost > 0 ? $"{text}  −{HudStyle.Number(upgraded.Cost)} CR" : text, HudStyle.Good);
                break;
            }

            case WeaponChangeStarted started when World.Find(started.StructureId) is { } building && building.Owner == Player && started.Cost > 0:
                FloatingText.Spawn(_worldRoot, View.ToWorld(building.Position, 2.2f), $"−{HudStyle.Number(started.Cost)} CR", HudStyle.Credits);
                break;
        }
    }
}
