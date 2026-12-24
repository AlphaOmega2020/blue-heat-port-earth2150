using System.Diagnostics;
using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// Pathfinding on the original levels with the game's terrain rules (<see cref="HeadlessLevel.TerrainNav"/>): every
/// reachable goal is reached, unreachable goals end at the closest reachable cell, and the cost per search (expanded
/// cells, time) is printed per level for the record (docs/ROADMAP.md, "Navigation").
/// </summary>
public class PathfindingLevelTests(ITestOutputHelper output)
{
    private sealed record Install(GameFileSystem Fs, ParDatabase Rules);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        var fs = GameFileSystem.Mount(dir);
        return new Install(fs, ParDatabase.Load(fs));
    });

    private bool TryGame(out Install game)
    {
        game = Game.Value!;
        if (game != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    private static IEnumerable<string> SkirmishLevels(GameFileSystem fs) =>
        fs.Paths.Where(p => p.StartsWith("levels\\_skirmish", StringComparison.Ordinal) && p.EndsWith(".lnd", StringComparison.Ordinal))
            .Select(p => Path.GetFileNameWithoutExtension(p)).Order(StringComparer.Ordinal);

    private static int Octile(int dx, int dy)
    {
        dx = Math.Abs(dx);
        dy = Math.Abs(dy);
        return 10 * (dx + dy) - 6 * Math.Min(dx, dy);
    }

    private static int Turns(IReadOnlyList<(int X, int Y)> path, (int X, int Y) start)
    {
        var turns = 0;
        (int, int) last = (0, 0);
        var previous = start;
        foreach (var cell in path)
        {
            var step = (cell.X - previous.X, cell.Y - previous.Y);
            if (last != (0, 0) && step != last)
                turns++;
            last = step;
            previous = cell;
        }

        return turns;
    }

    [Fact]
    public void Paths_on_the_skirmish_maps_reach_every_reachable_goal()
    {
        if (!TryGame(out var game))
            return;
        var failures = new List<string>();
        foreach (var id in SkirmishLevels(game.Fs))
        {
            var (world, _) = HeadlessLevel.Load(game.Fs, game.Rules, id, terrainRules: true);
            var nav = world.Nav;
            var pathfinder = new Pathfinder(nav);
            var random = new Random(2150);
            // Cells of the largest ground region (where the armies drive).
            var regionCells = new Dictionary<int, List<int>>();
            for (var i = 0; i < nav.Width * nav.Height; i++)
            {
                var region = pathfinder.Region(i % nav.Width, i / nav.Width, MovementClass.Ground, out _);
                if (region == 0)
                    continue;
                if (!regionCells.TryGetValue(region, out var list))
                    regionCells[region] = list = [];
                list.Add(i);
            }

            var main = regionCells.Values.OrderByDescending(l => l.Count).First();
            var expanded = new List<long>();
            var micros = new List<double>();
            var turnsOpen = new List<int>();
            var detours = new List<double>();
            for (var n = 0; n < 200; n++)
            {
                var a = main[random.Next(main.Count)];
                var b = main[random.Next(main.Count)];
                (int X, int Y) start = (a % nav.Width, a / nav.Width), goal = (b % nav.Width, b / nav.Width);
                if (start == goal)
                    continue;
                var before = pathfinder.TotalExpanded;
                var clock = Stopwatch.GetTimestamp();
                var path = pathfinder.FindPath(start, goal);
                micros.Add(Stopwatch.GetElapsedTime(clock).TotalMicroseconds);
                expanded.Add(pathfinder.TotalExpanded - before);
                if (path.Count == 0 || path[^1] != goal)
                {
                    failures.Add($"{id}: {start} -> {goal} reachable but the path ends at {(path.Count > 0 ? path[^1] : start)} after {expanded[^1]} expansions");
                    continue;
                }

                var cost = 0;
                var previous = start;
                foreach (var cell in path)
                {
                    cost += (cell.X != previous.X && cell.Y != previous.Y ? 14 : 10) * nav.Cost(cell.X, cell.Y) / NavGrid.Normal;
                    previous = cell;
                }

                detours.Add((double)cost / Octile(goal.X - start.X, goal.Y - start.Y));
                if (cost == Octile(goal.X - start.X, goal.Y - start.Y))
                    turnsOpen.Add(Turns(path, start)); // open ground: any shortest path needs at most one turn
            }

            expanded.Sort();
            micros.Sort();
            output.WriteLine($"{id} {nav.Width}x{nav.Height}: main region {main.Count} cells, {regionCells.Count} regions; reachable paths: " +
                             $"expanded avg {expanded.Average():F0} p95 {expanded[expanded.Count * 95 / 100]} max {expanded[^1]}, " +
                             $"time avg {micros.Average():F0} us p95 {micros[micros.Count * 95 / 100]:F0} max {micros[^1]:F0}; " +
                             $"detour avg {detours.Average():F2} max {detours.Max():F2}; open-ground paths {turnsOpen.Count}, turns avg " +
                             $"{(turnsOpen.Count > 0 ? turnsOpen.Average() : 0):F1} max {(turnsOpen.Count > 0 ? turnsOpen.Max() : 0)}");
        }

        foreach (var failure in failures)
            output.WriteLine("FAIL " + failure);
        Assert.Empty(failures);
    }

    [Fact]
    public void Layered_paths_on_levels_with_tunnel_entrances_cost_about_as_much_as_plain_ones()
    {
        // On levels with tunnel entrances every ground path is planned across both layers. Searches towards a building
        // (attack orders, re-planned every second) used to expand the whole reachable area of both layers.
        if (!TryGame(out var game))
            return;
        var levels = game.Fs.Paths.Where(p => p.StartsWith("levels\\", StringComparison.Ordinal) && p.EndsWith(".mis", StringComparison.Ordinal))
            .Select(p => Path.GetFileNameWithoutExtension(p)).Order(StringComparer.Ordinal).ToList();
        var measured = 0;
        var slow = new List<string>();
        foreach (var id in levels)
        {
            if (!game.Fs.Exists($"Levels\\{id}.lnd"))
                continue;
            var mission = Formats.Mis.MisFile.Load(game.Fs, id);
            bool IsEntrance(string type) => game.Rules.Find(type)?.Model is EarthTool.PAR.Models.Building { BuildingType: var t } && t.ToString() == "TunnelEntrance";
            var surface = mission.Objects.Where(o => o.Layer == 0 && IsEntrance(o.Type)).Select(o => (o.X, o.Y)).ToHashSet();
            var below = mission.Objects.Where(o => o.Layer == 1 && IsEntrance(o.Type)).Select(o => (o.X, o.Y)).ToHashSet();
            surface.IntersectWith(below);
            if (surface.Count == 0)
                continue;
            var (world, _) = HeadlessLevel.Load(game.Fs, game.Rules, id, terrainRules: true);
            var nav = world.Nav;
            var entrances = surface.Select(c => c.Y * nav.Width + c.X).ToHashSet();
            var layered = new LayeredPathfinder(nav, world.Underground);
            var plain = new Pathfinder(nav);
            var random = new Random(7);
            var passable = Enumerable.Range(0, nav.Width * nav.Height).Where(i => nav.IsPassable(i % nav.Width, i / nav.Width)).ToList();
            var blockedGoals = world.Units.Where(u => u.IsStructure && u.Layer == 0 && u.Footprint.Count > 0).Select(u => u.Footprint[0]).ToList();
            double layeredMicros = 0, plainMicros = 0;
            long layeredBlocked = 0, plainBlocked = 0;
            const int samples = 40;
            for (var n = 0; n < samples; n++)
            {
                var a = passable[random.Next(passable.Count)];
                var b = passable[random.Next(passable.Count)];
                (int X, int Y) start = (a % nav.Width, a / nav.Width), goal = (b % nav.Width, b / nav.Width);
                var clock = Stopwatch.GetTimestamp();
                layered.FindPath(start, 0, goal, 0, MovementClass.Ground, entrances);
                layeredMicros += Stopwatch.GetElapsedTime(clock).TotalMicroseconds;
                clock = Stopwatch.GetTimestamp();
                plain.FindPath(start, goal);
                plainMicros += Stopwatch.GetElapsedTime(clock).TotalMicroseconds;
                if (blockedGoals.Count == 0)
                    continue;
                // An attack order on a building: its blocked cell is the goal.
                var target = blockedGoals[random.Next(blockedGoals.Count)];
                var before = (layered.TotalExpanded, plain.TotalExpanded);
                layered.FindPath(start, 0, target, 0, MovementClass.Ground, entrances);
                plain.FindPath(start, target);
                layeredBlocked += layered.TotalExpanded - before.Item1;
                plainBlocked += plain.TotalExpanded - before.Item2;
            }

            measured++;
            output.WriteLine($"{id} {nav.Width}x{nav.Height}, {entrances.Count} entrance pairs: random goals {layeredMicros / samples:F0} us layered vs " +
                             $"{plainMicros / samples:F0} us plain; building goals {layeredBlocked / samples} vs {plainBlocked / samples} cells expanded");
            // Through the tunnels the search may look further than on the surface alone, but not across the whole map.
            if (layeredBlocked > 3 * plainBlocked + 2000 * samples)
                slow.Add($"{id}: {layeredBlocked / samples} vs {plainBlocked / samples}");
        }

        output.WriteLine($"{measured} levels with entrance pairs");
        Assert.True(measured >= 20);
        Assert.Empty(slow);
    }

    [Fact]
    public void Group_order_across_the_largest_map()
    {
        // 80 units at one base ordered to the far side (one tick plans every path): the cost of a big group order.
        if (!TryGame(out var game))
            return;
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, "_Skirmish21", terrainRules: true);
        var nav = world.Nav;
        var pathfinder = new Pathfinder(nav);
        var bases = mission.Players.Where(p => p.Active).Select(p => (p.StartX, p.StartY)).ToList();
        var from = bases.First();
        var to = bases.OrderByDescending(b => Math.Abs(b.StartX - from.StartX) + Math.Abs(b.StartY - from.StartY)).First();
        var region = pathfinder.Region(from.StartX, from.StartY, MovementClass.Ground, out _);
        var starts = new List<(int X, int Y)>();
        for (var r = 2; starts.Count < 80 && r < 30; r++)
        {
            for (var dy = -r; dy <= r && starts.Count < 80; dy += 2)
            {
                for (var dx = -r; dx <= r && starts.Count < 80; dx += 2)
                {
                    int x = from.StartX + dx, y = from.StartY + dy;
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && pathfinder.Region(x, y, MovementClass.Ground, out _) == region && !starts.Contains((x, y)))
                        starts.Add((x, y));
                }
            }
        }

        var expanded = pathfinder.TotalExpanded;
        var clock = Stopwatch.GetTimestamp();
        var lengths = starts.Select(s => pathfinder.FindPath(s, (to.StartX, to.StartY)).Count).ToList();
        var ms = Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
        output.WriteLine($"_Skirmish21: {starts.Count} paths from {from} to {to}: {ms:F1} ms in all, {(pathfinder.TotalExpanded - expanded) / starts.Count} cells " +
                         $"expanded and {lengths.Average():F0} cells long on average");
        Assert.Equal(80, starts.Count);
    }

    /// <summary>Way from the target to a goal cell (10 per straight step, 14 per diagonal one), or -1 when it cannot be driven.</summary>
    private static int WayCost(Pathfinder pathfinder, (int X, int Y) from, (int X, int Y) to)
    {
        if (from == to)
            return 0;
        var path = pathfinder.FindPath(from, to);
        if (path.Count == 0 || path[^1] != to)
            return -1;
        var cost = 0;
        var previous = from;
        foreach (var cell in path)
        {
            cost += cell.X != previous.X && cell.Y != previous.Y ? 14 : 10;
            previous = cell;
        }

        return cost;
    }

    [Fact]
    public void Group_goals_on_the_skirmish_maps_stay_on_the_clicked_side()
    {
        // 20 units ordered to random points of the maps' main areas: their goal cells must be ones they can drive to from
        // the clicked point, not cells behind a river, a cliff or a wall (which the old square spiral handed out: on
        // Summer Bay 47 of 300 such orders sent units round to the far side, up to 64 cells further).
        if (!TryGame(out var game))
            return;
        var failures = new List<string>();
        foreach (var id in new[] { "_Skirmish8", "_Skirmish21", "_Skirmish2", "_Skirmish6", "_Skirmish24", "_Skirmish1" })
        {
            var (level, _) = HeadlessLevel.Load(game.Fs, game.Rules, id, terrainRules: true);
            var nav = level.Nav;
            var pathfinder = new Pathfinder(nav);
            var random = new Random(11);
            // Main areas: since the original's limits (#108) close the slopes of 180 to 281, no area of Summer Bay (_Skirmish8) holds more than
            // 5000 cells; the other five maps still have areas above 5000.
            var cells = Enumerable.Range(0, nav.Width * nav.Height)
                .Where(i => pathfinder.Region(i % nav.Width, i / nav.Width, MovementClass.Ground, out var size) != 0 && size > 3000).ToList();
            int orders = 0, strayOrders = 0, strayGoals = 0, unreachable = 0;
            for (var k = 0; k < 300; k++)
            {
                var t = cells[random.Next(cells.Count)];
                (int X, int Y) target = (t % nav.Width, t / nav.Width);
                // A fresh world on the level's grid: 20 units on the cells nearest the target (one to a cell), ordered onto it.
                var world = new SimWorld(nav, 1);
                var spots = cells.Where(c => Math.Abs(c % nav.Width - target.X) <= 6 && Math.Abs(c / nav.Width - target.Y) <= 6)
                    .OrderBy(c => Math.Max(Math.Abs(c % nav.Width - target.X), Math.Abs(c / nav.Width - target.Y))).ThenBy(c => c).Take(20).ToList();
                var ids = spots.Select(c => world.SpawnUnit("U", 1, FixVec2.CellCenter(c % nav.Width, c / nav.Width)).Id).ToList();
                world.Issue(new MoveCommand(1, ids, target.X, target.Y));
                world.Step();
                orders++;
                var stray = false;
                foreach (var unit in world.Units)
                {
                    var goal = unit.CurrentPath.Count > 0 ? unit.CurrentPath[^1] : unit.Position.Cell;
                    var cost = WayCost(pathfinder, target, goal);
                    int dx = Math.Abs(goal.X - target.X), dy = Math.Abs(goal.Y - target.Y);
                    var straight = 10 * Math.Max(dx, dy) + 4 * Math.Min(dx, dy);
                    if (cost < 0)
                        unreachable++;
                    if (cost < 0 || cost > 2 * straight + 40)
                    {
                        strayGoals++;
                        stray = true;
                    }
                }

                if (stray)
                    strayOrders++;
            }

            output.WriteLine($"{id}: {orders} orders of 20 units: {strayOrders} send units round obstacles ({strayGoals} goals, {unreachable} unreachable)");
            if (unreachable > 0 || strayOrders > orders / 50)
                failures.Add($"{id}: {strayOrders} of {orders} orders, {unreachable} unreachable goals");
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void On_every_level_the_vehicles_stand_on_open_ground_and_nothing_owned_lies_in_the_border()
    {
        if (!TryGame(out var game))
            return;
        var failures = new List<string>();
        int levels = 0, vehicles = 0, bridges = 0, closedCells = 0, closedSteps = 0;
        var endsByPart = new int[4];
        foreach (var id in game.Fs.Paths.Where(p => p.StartsWith("levels\\", StringComparison.Ordinal) && p.EndsWith(".lnd", StringComparison.Ordinal))
                     .Select(p => Path.GetFileNameWithoutExtension(p)).Where(i => game.Fs.Find($"levels\\{i}.mis") != null).Order(StringComparer.Ordinal))
        {
            // Every building's ground levelled, the bridges laid, no unit released yet (SimWorld.ReleaseStrandedUnits).
            var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, id, terrainRules: true);
            var nav = world.Nav;
            levels++;
            bridges += mission.Bridges.Count;
            foreach (var bridge in mission.Bridges.Where(b => b.Part is >= 0 and <= 3 && nav.InBounds(b.X, b.Y)))
            {
                // The MIS record's end numbers, written out: 0 north, 1 south, 2 west, 3 east (an end piece's one open step is outwards).
                var (dx, dy) = bridge.Part switch { 0 => (0, -1), 1 => (0, 1), 2 => (-1, 0), _ => (1, 0) };
                endsByPart[bridge.Part]++;
                // Open ground by its terrain: a building the level puts beside the end (as on !322) stands on ground a unit could use.
                if (!nav.StepOpen(bridge.X, bridge.Y, dx, dy) || nav.TerrainCost(bridge.X + dx, bridge.Y + dy) == NavGrid.Blocked)
                    failures.Add($"{id}: the end piece {bridge.Part} at ({bridge.X}, {bridge.Y}) does not open onto open ground (step {nav.StepOpen(bridge.X, bridge.Y, dx, dy)}, " +
                                 $"terrain {nav.TerrainCost(bridge.X + dx, bridge.Y + dy)})");
            }

            foreach (var unit in world.Units.Where(u => u.Layer == SimWorld.SurfaceLayer))
            {
                var (x, y) = unit.Position.Cell;
                if (unit.Stats.Movement != MovementClass.Air && world.InBorder(x, y))
                    failures.Add($"{id}: {unit.TypeId} at ({x}, {y}) in the border");
                if (unit.IsStructure || unit.Stats.Movement == MovementClass.Air)
                    continue;
                vehicles++;
                if (!nav.IsPassable(x, y, unit.Stats.Movement))
                    failures.Add($"{id}: {unit.TypeId} ({unit.Stats.Movement}) at ({x}, {y}) on closed ground");
            }

            for (var y = 1; y < nav.Height; y++)
            {
                for (var x = 1; x < nav.Width; x++)
                {
                    closedCells += nav.IsPassable(x, y) ? 0 : 1;
                    closedSteps += nav.IsPassable(x, y) && nav.IsPassable(x - 1, y) && !nav.StepOpen(x, y, -1, 0) ? 1 : 0;
                }
            }
        }

        output.WriteLine($"{levels} levels, {vehicles} vehicles, {bridges} bridge pieces ({string.Join(", ", endsByPart)} ends north, south, west, east), {closedCells} closed cells, {closedSteps} closed steps west between open cells");
        Assert.True(levels > 50 && vehicles > 500 && closedSteps > 1000, $"{levels} levels, {vehicles} vehicles, {closedSteps} closed steps");
        Assert.True(endsByPart.All(n => n > 50), $"ends north, south, west, east: {string.Join(", ", endsByPart)}"); // each direction is held, not only the one in front
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
