using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "rearm" (Simulation SimWorld.Rearm, issue #6), played like a player: an own combat aircraft whose weapons take
/// ammunition is sent at an enemy with a right click; when a weapon runs dry it breaks off, flies to the supply centre's pad,
/// sinks there and is refilled, then flies back and attacks the same enemy again; F6 ("Nachladen") sends a half-empty one to
/// rearm. Screenshots: rearm_pad, rearm_back. Best with --ai=off (the enemy is spawned for a hostile player).
/// </summary>
public partial class QaDriver
{
    private async Task RearmScenario()
    {
        if (!await RequireGame())
            return;
        var faction = _hud.Faction;
        var prefix = faction switch { ParFaction.UCS => "UCSU", ParFaction.LC => "LCU", _ => "EDU" };
        var type = GameAssets.Loadouts.Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && e.Mounts.Count > 0)
            .Select(UnitComposer.Blueprint).Distinct()
            .FirstOrDefault(b => RulesAdapter.ForBlueprint(b) is { Movement: Simulation.Navigation.MovementClass.Air, Supply: null, Weapons: [{ NeedsSupply: true }, ..] });
        var depotDesign = HudCatalog.Buildings(faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.SupplyCenter);
        var enemyOwner = _world.Players.Select(p => p.Id).FirstOrDefault(p => p != _player && _world.AreHostile(_player, p), -1);
        var enemyType = UnarmedBlueprint(faction);
        if (type == null || depotDesign == null || enemyOwner < 0 || enemyType == null)
        {
            Check("an ammunition aircraft, a supply centre and an enemy", false, $"{type} {depotDesign?.Blueprint} {enemyOwner} {enemyType}");
            return;
        }

        var row = OpenRow(Home().Cell, 16);
        var depot = _world.SpawnStructure(depotDesign.Blueprint, _player, row, LevelLoader.SimHeading(128), depotDesign.Stats,
            LevelLoader.FootprintCells(depotDesign.Blueprint, row.X, row.Y, 128));
        // A supply centre rearms only while it has power (SimWorld.Rearm): a power plant next to it, so the scenario does not depend on the start base.
        if (HudCatalog.Buildings(faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.PowerPlant) is { } plantDesign)
            _ = FreeCells(row, 80, 4).Select(c => SpawnFinishedAt(plantDesign.Blueprint, c)).FirstOrDefault(b => b != null);
        var pad = _world.PadCellOf(depot);
        var heli = _world.SpawnUnit(type, _player, FixVec2.CellCenter(row.X + 12, row.Y + 8), 0, RulesAdapter.ForBlueprint(type));
        var (ex, ey) = FreeCellNear((row.X + 15, row.Y + 8), 3);
        var enemy = _world.SpawnUnit(enemyType, enemyOwner, FixVec2.CellCenter(ex, ey), 0, RulesAdapter.ForBlueprint(enemyType));
        _world.ScriptSetHp(enemy.Id, enemy.Stats.MaxHp); // it has to outlast the magazine
        _world.ScriptSetAmmo(heli.Id, 10);
        GD.Print($"QA NOTE rearm: {type} against {enemyType}, depot {depotDesign.Blueprint} at {row}, pad {pad}");

        _selection.Select([heli.Id]);
        Look(heli, 16);
        // A right click only attacks an enemy the player sees: wait for the fog to take in the freshly spawned one (a few ticks).
        await FastForward(() => _world.IsVisibleTo(_player, enemy), 5, 1);
        await Frames(4);
        _orders.Clear();
        await Click(ScreenOf(enemy), MouseButton.Right);
        await Frames(3);
        Check("a right click on the enemy attacks it", _orders.OfType<AttackCommand>().Any(c => c.TargetUnitId == enemy.Id), OrderNames());

        var brokeOff = await FastForward(() => heli.Order == UnitOrder.Supply, 60, 4);
        Check("dry, it breaks off to rearm", brokeOff, $"order {heli.Order}, ammo {SimWorld.AmmoOf(heli)}");
        var onPad = await FastForward(() => heli.AirPhase == AirPhase.OnPad, 60, 4);
        Look(heli, 12);
        await Shot("pad");
        Check("it hangs low over the supply centre's pad", onPad && heli.Position.Cell == pad && heli.AirBand < SimWorld.CruiseBand,
            $"{heli.AirPhase} at {heli.Position.Cell} (pad {pad}), band {heli.AirBand}");
        var full = await FastForward(() => !SimWorld.NeedsAmmo(heli), 10, 2);
        Check("it is refilled over the pad", full, $"ammo {SimWorld.AmmoOf(heli)}");
        var back = await FastForward(() => heli.Order != UnitOrder.Supply, 60, 4);
        Look(heli, 16);
        await Shot("back");
        Check("it comes back and attacks the same enemy", back && heli.Order == UnitOrder.Attack && heli.AttackOrderTargetId == enemy.Id,
            $"order {heli.Order}, target {heli.AttackOrderTargetId} vs {enemy.Id}, at {heli.Position.Cell}");

        // F6 sends an aircraft short of rounds to rearm.
        _world.ScriptKillUnit(enemy.Id);
        await FastForward(() => heli.Order == UnitOrder.Idle, 10, 4);
        _world.ScriptSetAmmo(heli.Id, 50);
        _selection.Select([heli.Id]);
        await Frames(3);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.FetchSupply));
        // The command takes effect on the next simulation tick, which three frames do not always reach.
        await FastForward(() => heli.Order == UnitOrder.Supply, 2, 1);
        Check("F6 sends it to rearm", _orders.OfType<FetchSupplyCommand>().Any() && heli.Order == UnitOrder.Supply, $"{OrderNames()}, order {heli.Order}");
        _world.ScriptKillUnit(heli.Id);
    }
}
