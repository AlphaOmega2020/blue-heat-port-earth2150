using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI.Designer;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Debug state "--hud-demo=combat" for hidden captures of the combat status (shields, laser heat, disabling). At the
/// start it puts a small arena next to the local player's units: three laser tanks of the local player against ion and
/// electro units of two enemies, every other unit with its chassis' biggest shield, and sends all armed units to attack-move to
/// the middle. Then it selects the local unit that shows the most of the status and follows it with a close camera.
/// "--combat-focus=disabled|heat|shield" prefers that status (on any side); "--combat-distance=D" sets the camera distance (default 7).
/// "--combat-arena=X,Y" stages the fight at a chosen cell instead (e.g. across a hill, for the line of fire): the local
/// player's laser squad west of it and an enemy's squad east of it ("--combat-weapons=laser": lasers too, else ion
/// cannons), in lines north to south, attack-moving at each other; the camera stays where "--camera" put it.
/// Like the other demos it sets up the simulation once at the start (between ticks); afterwards only selection and camera.
/// </summary>
public partial class GameHud
{
    private int _combatDemoUnit = -1;

    private void StartCombatDemo()
    {
        if (CombatArena() is { } arena)
        {
            StartArena(arena);
            return;
        }

        var own = World.Units.Where(u => u.Owner == Player && u.IsAlive && !u.IsStructure).ToList();
        List<Unit> lasers = [], ions = [];
        if (own.Count > 0)
        {
            var x = (int)own.Average(u => u.Position.X.ToFloat()) + 6;
            var y = (int)own.Average(u => u.Position.Y.ToFloat());
            var enemies = World.Units.Select(u => u.Owner).Where(o => o != Player && o != SimWorld.NeutralOwner).Distinct().OrderBy(o => o).ToList();
            lasers = ArenaSquad(Player, ArenaDesign(Faction, WeaponEffect.Heat), x, y, 3);
            if (enemies.Count > 0)
                ions = ArenaSquad(enemies[0], ArenaDesign(null, WeaponEffect.Disable), x + 7, y - 2, 3);
            if (enemies.Count > 1)
                ArenaSquad(enemies[1], ArenaDesign(null, WeaponEffect.DamageAndDisable), x + 6, y + 5, 2);
        }

        var mobile = World.Units.Where(u => u.IsAlive && !u.IsStructure && u.Weapons.Count > 0).ToList();
        if (mobile.Count == 0)
            return;
        var cx = (int)mobile.Average(u => u.Position.X.ToFloat());
        var cy = (int)mobile.Average(u => u.Position.Y.ToFloat());
        foreach (var side in mobile.GroupBy(u => u.Owner))
            World.Issue(new AttackMoveCommand(side.Key, side.Select(u => u.Id).ToList(), cx, cy));
        // The ion squad goes for an unshielded laser tank, so disabling shows without waiting for its shield to drop.
        if (ions.Count > 0 && lasers.FirstOrDefault(u => u.MaxShield == 0) is { } target)
            World.Issue(new AttackCommand(ions[0].Owner, ions.Select(u => u.Id).ToList(), target.Id));
    }

    /// <summary>"--combat-arena=X,Y": the cell between the two squads, or null.</summary>
    private (int X, int Y)? CombatArena() =>
        Arg("combat-arena")?.Split(',') is [var x, var y] && int.TryParse(x, out var ax) && int.TryParse(y, out var ay) ? (ax, ay) : null;

    /// <summary>The fight of "--combat-arena": two lines of three, 7 cells apart across the chosen cell, attack-moving at each other.</summary>
    private void StartArena((int X, int Y) arena)
    {
        // Another player with units, else the next slot (with --ai=off the other slots may have none).
        var enemy = World.Units.Select(u => u.Owner).Where(o => o != Player && o != SimWorld.NeutralOwner).Distinct().OrderBy(o => o)
            .FirstOrDefault(Player == 0 ? 1 : 0);
        var lasers = Arg("combat-weapons") == "laser";
        var west = ArenaLine(Player, ArenaDesign(Faction, WeaponEffect.Heat), arena.X - 4, arena.Y, 0);
        var effect = lasers ? WeaponEffect.Heat : WeaponEffect.Disable;
        var design = (lasers ? ArenaDesign(Faction == ParFaction.LC ? ParFaction.ED : ParFaction.LC, effect) : null) ?? ArenaDesign(null, effect);
        var east = ArenaLine(enemy, design, arena.X + 3, arena.Y, 32768);
        if (west.Count > 0)
            World.Issue(new AttackMoveCommand(Player, west.Select(u => u.Id).ToList(), arena.X + 3, arena.Y));
        if (east.Count > 0)
            World.Issue(new AttackMoveCommand(enemy, east.Select(u => u.Id).ToList(), arena.X - 4, arena.Y));
    }

    private List<Unit> ArenaLine(int owner, string? blueprint, int x, int y, int heading)
    {
        if (blueprint == null)
            return [];
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var line = new List<Unit>();
        for (var i = 0; i < 3; i++)
            line.Add(World.SpawnUnit(blueprint, owner, FixVec2.CellCenter(x, y - 2 + i * 2), heading, stats));
        GD.Print($"Combat arena: 3x {blueprint} for player {owner} at ({x}, {y})");
        return line;
    }

    private List<Unit> ArenaSquad(int owner, string? blueprint, int x, int y, int count)
    {
        if (blueprint == null)
            return [];
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var squad = new List<Unit>();
        for (var i = 0; i < count; i++)
        {
            var unit = World.SpawnUnit(blueprint, owner, FixVec2.CellCenter(x + i * 2, y + i % 2), 0, stats);
            if (stats.ShieldOptions.Count > 0 && i % 2 == 0) // every other one: shield hits, and direct heat and disabling
                World.FitShield(unit, stats.ShieldOptions[^1]);
            squad.Add(unit);
        }

        GD.Print($"Combat demo: {count}x {blueprint} for player {owner}");
        return squad;
    }

    /// <summary>A legal ground or hover design whose first weapon has the wanted effect (of <paramref name="faction"/>, or of any).</summary>
    private static string? ArenaDesign(ParFaction? faction, WeaponEffect effect)
    {
        var rules = DesignStore.Rules;
        foreach (var side in faction is { } f ? [f] : new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC })
        {
            foreach (var chassis in rules.Chassis(side))
            {
                foreach (var part in rules.PartsFor(chassis, 0))
                {
                    var blueprint = $"{chassis.Name} # {part.Name}";
                    if (!rules.IsLegal(blueprint, requireAvailable: false))
                        continue;
                    var stats = RulesAdapter.ForBlueprint(blueprint);
                    if (stats.Movement is Simulation.Navigation.MovementClass.Ground or Simulation.Navigation.MovementClass.Hover && stats.Weapons.Count > 0 && stats.Weapons[0].Effect == effect)
                        return blueprint;
                }
            }
        }

        return null;
    }

    private void CombatDemoFrame(List<Unit> own)
    {
        if (CombatArena() != null)
            return; // the arena's camera stays where --camera put it
        var focus = Arg("combat-focus") ?? "";
        var ambient = World.AmbientTemperature;
        int Score(Unit u)
        {
            var heated = u.Temperature > SimWorld.BaseHeat(u.Stats.CalorificCapacity, ambient); // above the air's warmth
            var score = (u.IsDisabled ? 4 : 0) + (heated ? 2 : 0) + (u.Shield < u.MaxShield ? 1 : 0);
            var preferred = focus switch
            {
                "disabled" => u.IsDisabled,
                "heat" => heated,
                "shield" => u.Shield < u.MaxShield,
                _ => false,
            };
            return score + (preferred ? 8 : 0);
        }

        var current = World.Find(_combatDemoUnit);
        // Stay on the chosen unit while it lives and still shows something; look for a better one twice a second.
        if (current is not { IsAlive: true } || _demoFrames % 30 == 0)
        {
            // With a focus every side counts (lasers heat the enemies); the selection panel then shows an enemy unit.
            var pool = focus.Length > 0 ? World.Units : own;
            var best = pool.Where(u => u.IsAlive && !u.IsStructure).MaxBy(Score);
            if (best != null && Score(best) > (current is { IsAlive: true } ? Score(current) : 0) && best.Id != _combatDemoUnit)
            {
                _combatDemoUnit = best.Id;
                Selection.Select([best.Id]);
                GD.Print($"Combat demo: following {best.TypeId} #{best.Id} at frame {_demoFrames} (shield {best.Shield}/{best.MaxShield}, heat {best.Temperature}, disabled {best.DisabledTicks})");
            }
        }

        var distance = float.TryParse(Arg("combat-distance"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 7f;
        if (World.Find(_combatDemoUnit) is { IsAlive: true } follow)
            Camera.LookAtPoint(View.ToWorld(follow.Position), distance);
    }
}
