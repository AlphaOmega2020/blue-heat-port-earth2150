using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "landing" (Simulation SimWorld.Landing, issue #6), played like a player: an own combat aircraft is selected,
/// the command card offers "Landen", its key (Strg+D by default) puts it down on the cell under it, where it holds the cell
/// and counts as a ground unit; a right click on the ground lifts it off (rotor, climb) and flies it there; "Landen" over
/// water leaves it hovering low. Screenshots: landing_down, landing_up. Best with --ai=off.
/// </summary>
public partial class QaDriver
{
    private async Task LandingScenario()
    {
        if (!await RequireGame())
            return;
        var prefix = _hud.Faction switch { Formats.Par.ParFaction.UCS => "UCSU", Formats.Par.ParFaction.LC => "LCU", _ => "EDU" };
        var type = GameAssets.Loadouts.Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && e.Mounts.Count > 0)
            .Select(UnitComposer.Blueprint).Distinct()
            .FirstOrDefault(b => RulesAdapter.ForBlueprint(b) is { Movement: Simulation.Navigation.MovementClass.Air, Weapons.Count: > 0, Supply: null });
        if (type == null)
        {
            Check("a combat aircraft of the side", false, prefix);
            return;
        }

        var row = OpenRow(Home().Cell, 12);
        var heli = _world.SpawnUnit(type, _player, FixVec2.CellCenter(row.X, row.Y), 0, RulesAdapter.ForBlueprint(type));
        _selection.Select([heli.Id]);
        Look(heli, 16);
        await Frames(4);
        Check("the command card offers Landen", GameHud.Landers(_hud.Current).Any(u => u.Id == heli.Id), type);

        _orders.Clear();
        PressLand();
        await FastForward(() => heli.IsGrounded, 8, 4);
        Look(heli, 12);
        await Shot("down");
        Check("the key lands the aircraft", _orders.OfType<LandCommand>().Any() && heli.IsGrounded, $"{OrderNames()}, {heli.AirPhase}, band {heli.AirBand}");
        Check("landed: it holds its cell and is no longer airborne",
            _world.UnitAt(SimWorld.SurfaceLayer, heli.Position.Cell.X, heli.Position.Cell.Y) == heli.Id && !heli.IsAirborne, heli.Position.Cell.ToString());

        var goal = (X: row.X + 10, Y: row.Y);
        _orders.Clear();
        // The goal is framed near the screen centre: further right the click would land on the command card.
        LookCell(goal.X, goal.Y, 18);
        await Frames(3);
        await Click(CellScreen(goal.X, goal.Y), MouseButton.Right);
        await FastForward(() => heli.AirPhase == AirPhase.Climbing, 4, 4);
        Check("a move order spins up and lifts off on the spot", heli.AirPhase is AirPhase.Climbing or AirPhase.Flying && heli.Position.Cell == row,
            $"{heli.AirPhase}, {heli.Position.Cell}");
        await FastForward(() => heli.Position.Cell == goal && heli.AirPhase == AirPhase.Flying, 20, 4);
        Look(heli, 16);
        await Shot("up");
        Check("it flies to the goal at the cruising band", heli.Position.Cell == goal && heli.AirBand == SimWorld.CruiseBand, $"{heli.Position.Cell}, band {heli.AirBand}");
        _world.ScriptKillUnit(heli.Id);

        // Over water a landing is refused: it stays low over the cell. A move order picks goal cells ground units can enter
        // (SimWorld.FormationCells), so the aircraft is put over the water.
        if (WaterCellNear(goal) is { } water)
        {
            var swimmer = _world.SpawnUnit(type, _player, FixVec2.CellCenter(water.X, water.Y), 0, RulesAdapter.ForBlueprint(type));
            _selection.Select([swimmer.Id]);
            Look(swimmer, 14);
            await Frames(4);
            PressLand();
            await FastForward(() => swimmer.AirPhase == AirPhase.Low, 8, 4);
            Check("over water it stays low", swimmer.AirPhase == AirPhase.Low && swimmer.IsAirborne,
                $"{swimmer.AirPhase}, band {swimmer.AirBand}, at {swimmer.Position.Cell}, class {_world.Nav.ClassAt(swimmer.Position.Cell.X, swimmer.Position.Cell.Y)}");
            _world.ScriptKillUnit(swimmer.Id);
        }
        else
        {
            GD.Print("QA NOTE landing: no water near, the refused landing was not tried");
        }
    }

    private void PressLand()
    {
        var chord = InputBindings.Map.Primary(KeyActions.Land);
        Key(chord.Key, ctrl: (chord.Mods & KeyMods.Ctrl) != 0, shift: (chord.Mods & KeyMods.Shift) != 0);
    }

    /// <summary>The nearest water cell within 30 cells, or null.</summary>
    private (int X, int Y)? WaterCellNear((int X, int Y) center)
    {
        var nav = _world.Nav;
        for (var r = 1; r <= 30; r++)
        {
            foreach (var (x, y) in Ring(center, r))
            {
                if (nav.InBounds(x, y) && nav.ClassAt(x, y) >= Simulation.Navigation.NavGrid.ClassWater)
                    return (x, y);
            }
        }

        return null;
    }
}
