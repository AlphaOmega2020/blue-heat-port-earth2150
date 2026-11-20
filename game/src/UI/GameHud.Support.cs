using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Repair and supply commands (Simulation SimWorld.Support): "Reparieren" (pick a damaged own unit or building; right
/// click does the same, see SelectionController.Support), "Auto-Reparatur" on/off for repair units, "Munition anfordern"
/// for units with ammunition weapons (a request to their supply centre, SimWorld.SupplyQueue), "Nachladen" (supply
/// transporters fly to their depot and load for its requests; aircraft rearm over its pad; other units request) and a
/// supply centre's "Reaktion". Keys are rebindable (Controls.KeyActions: F2, F3, F4, F6 by default).
/// <para>
/// Debug: "--hud-demo=repair" spawns a repair unit next to a damaged tank and a damaged building of the local player;
/// "--hud-demo=supply" a supply centre, a transporter and three units with empty magazines. Both select the working unit
/// and follow it with the camera (hidden captures of repair and resupply in action).
/// </para>
/// </summary>
public partial class GameHud
{
    private void ClassifySupport(HudSelection s, Unit unit)
    {
        if (unit.IsStructure)
        {
            if (unit.Stats.Structure?.Role == StructureRole.SupplyCenter && !unit.UnderConstruction)
                s.SupplyCentres.Add(unit);
            return;
        }

        if (unit.Stats.Repair != null)
            s.Repairers.Add(unit);
        if (unit.Stats.Supply != null)
            s.Suppliers.Add(unit);
        if (SimWorld.AmmoOf(unit).Max > 0)
            s.AmmoUnits.Add(unit);
    }

    public void BeginRepair()
    {
        if (Current.Repairers.Count == 0)
            return;
        EnterMode(HudMode.Repair);
    }

    private void ConfirmRepair(Vector2 screen, bool keep)
    {
        if (Selection.UnitAtScreen(screen) is { } view && World.Find(view.Unit.Id) is { IsAlive: true } target)
        {
            var repairers = Current.Repairers.Where(r => World.CanRepair(r, target)).Select(r => r.Id).ToList();
            if (repairers.Count == 0)
                Toast(UiText.L("Kann nicht repariert werden"), HudStyle.Warn);
            else if (!World.RepairNeeded(target))
                Toast(UiText.L("Nicht beschädigt"), HudStyle.TextDim);
            else
            {
                // Shift keeps the mode and puts the repair at the end of the repair units' lists.
                var queue = Selection.QueueFor(keep);
                Selection.IssueOrder(new RepairCommand(Player, repairers, target.Id, queue));
                MoveMarker.Spawn(View, view.GlobalPosition, SelectionController.QueueColor(queue) ?? HudStyle.Good);
            }
        }

        if (!keep)
            CancelMode();
    }

    /// <summary>Switches automatic repair: off when any selected repair unit has it on, otherwise on.</summary>
    public void ToggleAutoRepair()
    {
        if (Current.Repairers.Count == 0)
            return;
        var on = !Current.Repairers.Any(r => r.AutoRepair);
        Selection.IssueOrder(new SetAutoRepairCommand(Player, Current.Repairers.Select(r => r.Id).ToList(), on));
        Toast(AutoRepairText(on), on ? HudStyle.Good : HudStyle.TextDim);
        PlayClick();
    }

    /// <summary>"AutoReparatur" / "Reparatur aus" (the original command states, without their marker).</summary>
    public static string AutoRepairText(bool on) =>
        (on ? Menu.MenuText.T("translateCommandStateAutoRepair", "Auto-Reparatur", raw: true)
            : Menu.MenuText.T("translateCommandStateDontRepair", "Reparatur aus", raw: true)).TrimStart('*', '?', ' ');

    public void RequestSupply()
    {
        var units = Current.AmmoUnits.Where(SimWorld.NeedsAmmo).Select(u => u.Id).ToList();
        if (units.Count == 0)
        {
            Toast(UiText.L("Munition ist voll"), HudStyle.TextDim);
            return;
        }

        Selection.IssueOrder(new RequestSupplyCommand(Player, units));
        if (!World.Units.Any(u => u.Owner == Player && World.IsSupplyCenterFor(u, Player))) // requests go to own centres only
            Toast(UiText.L("Kein Versorgungsdepot vorhanden"), HudStyle.Warn); // requests go to a supply centre (SimWorld.SupplyQueue)
        else if (!World.Units.Any(u => u.IsAlive && u.Owner == Player && u.Stats.Supply != null))
            Toast(UiText.L("Keine Versorgungstransporter vorhanden"), HudStyle.Warn);
        PlayClick();
    }

    /// <summary>"Reaktion auf Munitionsanfrage": quick, average, slow and round again, for every selected supply centre.</summary>
    public void CycleSupplyReaction()
    {
        if (Current.SupplyCentres.Count == 0)
            return;
        var next = Current.SupplyCentres[0].SupplyReaction switch
        {
            SupplyReaction.Quick => SupplyReaction.Average,
            SupplyReaction.Average => SupplyReaction.Slow,
            _ => SupplyReaction.Quick,
        };
        foreach (var centre in Current.SupplyCentres)
            Selection.IssueOrder(new SetSupplyReactionCommand(Player, centre.Id, next));
        Toast(SupplyReactionText(next), HudStyle.Good);
        PlayClick();
    }

    /// <summary>"Zeigen" (translateCommandShowSuppliersLandingZone): the camera to the first selected supply centre's rally point.</summary>
    public void ShowSupplyAssembly()
    {
        if (Current.SupplyCentres.Count == 0)
            return;
        var centre = Current.SupplyCentres[0];
        var (x, y) = World.SupplyAssemblyOf(centre);
        if (centre.Layer != LayerView.ActiveLayer)
            LayerView.Active?.RequestLayer(centre.Layer);
        Camera.LookAtPoint(View.ToWorld(FixVec2.CellCenter(x, y)), instant: false);
        PlayClick();
    }

    /// <summary>The original's command names of the three settings (building command 0xFC).</summary>
    public static string SupplyReactionText(SupplyReaction reaction) => (reaction switch
    {
        SupplyReaction.Slow => Menu.MenuText.T("translateCommandSetSuppliersResponseSlow", "Langsame Reaktion", raw: true),
        SupplyReaction.Average => Menu.MenuText.T("translateCommandSetSuppliersResponseAverage", "Mittlere Reaktion", raw: true),
        _ => Menu.MenuText.T("translateCommandSetSuppliersResponseQuick", "Schnelle Reaktion", raw: true),
    }).TrimStart('*', '?', ' ');

    public void FetchSupply()
    {
        var units = Current.Suppliers.Concat(Current.AmmoUnits.Where(SimWorld.NeedsAmmo)).Select(u => u.Id).Distinct().ToList();
        if (units.Count == 0)
            return;
        if (!World.Units.Any(u => u.Owner == Player && World.IsSupplyCenterFor(u, Player))) // rearming and loading use own centres only
        {
            Toast(UiText.L("Kein Versorgungsdepot vorhanden"), HudStyle.Warn);
            return;
        }

        Selection.IssueOrder(new FetchSupplyCommand(Player, units));
        PlayClick();
    }

    private bool HandleSupportKey(InputEventKey key)
    {
        if (Current.Repairers.Count > 0 && InputBindings.Is(KeyActions.Repair, key))
            BeginRepair();
        else if (Current.Repairers.Count > 0 && InputBindings.Is(KeyActions.AutoRepair, key))
            ToggleAutoRepair();
        else if (Current.AmmoUnits.Count > 0 && InputBindings.Is(KeyActions.SupplyRequest, key))
            RequestSupply();
        else if (Current.Suppliers.Count + Current.AmmoUnits.Count > 0 && InputBindings.Is(KeyActions.FetchSupply, key))
            FetchSupply();
        else
            return HandleRefitKey(key); // take-over, upgrade, repaint, building weapons (GameHud.Refit.cs)
        return true;
    }

    // ------------------------------------------------------------------ feedback

    /// <summary>
    /// Repair: a short welding beam from the repair unit to the target and a spark per step. Supply: sparks at the
    /// unit and the rounds handed over as floating text ("+60 Munition"; with their price for own units). Only what the
    /// local player can see.
    /// </summary>
    private void ShowSupportEvent(SimEvent e)
    {
        switch (e)
        {
            case UnitRepaired repaired when World.Find(repaired.TargetId) is { } target && World.Find(repaired.RepairerId) is { } repairer &&
                                            target.Layer == LayerView.ActiveLayer && World.IsVisibleTo(Player, target):
            {
                var to = View.ToWorld(target.Position, target.IsStructure ? 1.2f : 0.5f) +
                         new Vector3(GD.Randf() - 0.5f, GD.Randf() * 0.4f, GD.Randf() - 0.5f) * (target.IsStructure ? 1.6f : 0.6f);
                var from = View.ToWorld(repairer.Position, 0.6f);
                var color = new Color(0.55f, 0.95f, 1f);
                if ((repaired.Tick / 4) % 2 == 0)
                    Beam.Spawn(_worldRoot, from, to, color);
                Flash.Spawn(_worldRoot, to, color.Lightened(0.3f), size: 0.16f, life: 0.12f, light: 0.6f);
                break;
            }

            case UnitResupplied supplied when World.Find(supplied.TargetId) is { } unit && unit.Layer == LayerView.ActiveLayer && World.IsVisibleTo(Player, unit):
            {
                var at = View.ToWorld(unit.Position, 0.6f);
                Flash.Spawn(_worldRoot, at, new Color(1f, 0.85f, 0.35f), size: 0.3f, life: 0.25f, light: 1f);
                if (unit.Owner == Player)
                {
                    var text = $"+{supplied.Rounds} {Menu.MenuText.T("translateTabAmmo", "Munition")}" + (supplied.Cost > 0 ? $"  −{HudStyle.Number(supplied.Cost)} CR" : "");
                    FloatingText.Spawn(_worldRoot, View.ToWorld(unit.Position, 1.6f), text, new Color(1f, 0.85f, 0.4f));
                }

                break;
            }
        }
    }

    // ------------------------------------------------------------------ demos (hidden captures)

    private int _supportDemoUnit = -1;

    private void StartSupportDemo(string demo)
    {
        var own = World.Units.Where(u => u.Owner == Player && u.IsAlive).ToList();
        var anchor = own.FirstOrDefault(u => u.Stats.CanBuild) ?? own.FirstOrDefault(u => !u.IsStructure) ?? own.FirstOrDefault();
        if (anchor == null)
            return;
        var (ax, ay) = anchor.Position.Cell;
        var tankDesign = HudCatalog.Designs(Faction).FirstOrDefault(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Any(w => w.NeedsSupply))
                         ?? HudCatalog.Designs(Faction).FirstOrDefault(d => d.Group == DesignGroup.Land);
        if (demo == "repair")
        {
            // LC has no repair unit (its units and buildings regenerate); the demo borrows the ED one.
            var repairer = Faction == ParFaction.UCS ? "UCSUSL1 # UCSREPAIR1" : "EDUOH1 # EDREPAIR1";
            var unit = World.SpawnUnit(repairer, Player, FixVec2.CellCenter(ax + 4, ay + 3), 0, RulesAdapter.ForBlueprint(repairer));
            if (tankDesign != null)
            {
                var tank = World.SpawnUnit(tankDesign.Blueprint, Player, FixVec2.CellCenter(ax + 7, ay + 4), 0, tankDesign.Stats);
                World.ScriptSetHp(tank.Id, Math.Max(tankDesign.Stats.MaxHp * 3 / 10, 1));
                World.Issue(new RepairCommand(Player, [unit.Id], tank.Id));
            }

            if (own.Where(u => u.IsStructure && !u.UnderConstruction && u.Stats.Works == WorksKind.None)
                    .OrderBy(u => (u.Position - anchor.Position).LengthSquared).FirstOrDefault() is { } building)
                World.ScriptSetHp(building.Id, Math.Max(building.Stats.MaxHp / 2, 1));
            _supportDemoUnit = unit.Id;
            GD.Print($"Support demo: repair unit {unit.Id} ({repairer}), tank {tankDesign?.Blueprint}");
        }
        else
        {
            if (HudCatalog.Buildings(Faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.SupplyCenter) is { } depot)
            {
                var (x, y) = FindFreeSite(depot, ax + 4, ay - 4);
                World.SpawnStructure(depot.Blueprint, Player, (x, y), LevelLoader.SimHeading(128), depot.Stats, LevelLoader.FootprintCells(depot.Blueprint, x, y, 128));
                GD.Print($"Support demo: supply centre {depot.Blueprint} at {x},{y}");
                // A supply centre works its queue only while it has power (SimWorld.SupplyQueue): a power plant next to it, as QaDriver.Support does.
                if (HudCatalog.Buildings(Faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.PowerPlant) is { } plant)
                {
                    var (px, py) = FindFreeSite(plant, x + 5, y);
                    World.SpawnStructure(plant.Blueprint, Player, (px, py), LevelLoader.SimHeading(128), plant.Stats, LevelLoader.FootprintCells(plant.Blueprint, px, py, 128));
                    GD.Print($"Support demo: power plant {plant.Blueprint} at {px},{py}");
                }
            }

            if (tankDesign != null)
            {
                for (var i = 0; i < 3; i++)
                {
                    var tank = World.SpawnUnit(tankDesign.Blueprint, Player, FixVec2.CellCenter(ax + 12 + i * 2, ay + 6 + i % 2), 0, tankDesign.Stats);
                    World.ScriptSetAmmo(tank.Id, i == 0 ? 0 : 20);
                }
            }

            var transporter = Faction switch { ParFaction.UCS => "UCSUAS1", ParFaction.LC => "LCUAS1", _ => "EDUAS1" };
            var supplier = World.SpawnUnit(transporter, Player, FixVec2.CellCenter(ax + 5, ay - 1), 0, RulesAdapter.ForBlueprint(transporter));
            _supportDemoUnit = supplier.Id;
            GD.Print($"Support demo: transporter {supplier.Id} ({transporter}) stock {supplier.SupplyStock}, units {tankDesign?.Blueprint}");
        }

        var id = _supportDemoUnit;
        Callable.From(() => Selection.Select([id])).CallDeferred();
    }

    private void SupportDemoFrame()
    {
        if (World.Find(_supportDemoUnit) is not { IsAlive: true } unit)
            return;
        if (_demoFrames % 2 == 0)
            Camera.LookAtPoint(View.ToWorld(unit.Position) + new Vector3(1f, 0, 1f), float.TryParse(Arg("support-distance"), out var d) ? d : 9);
        if (_demoFrames % 60 == 0)
            GD.Print($"Support demo frame {_demoFrames}: tick {World.Tick} {unit.TypeId} order {unit.Order} phase {unit.SupplyPhase} stock {unit.SupplyStock} " +
                     $"repair target {unit.RepairTargetId} supply target {unit.SupplyTargetId} view {View.ViewOf(unit.Id)?.GlobalPosition} " +
                     $"visible {View.ViewOf(unit.Id)?.IsVisibleInTree()} children {View.ViewOf(unit.Id)?.GetChildCount()}");
    }
}
