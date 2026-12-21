using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;

namespace Earth2150.Debug;

public partial class QaDriver
{
    /// <summary>
    /// Planned buildings on the ground (UI.PlannedBuildings): a builder is given three buildings with Shift through the HUD's
    /// placement (it sets out for the first at once); the first site goes up, and is paid, only when the builder is beside it
    /// (SimWorld.PlannedSites), its plan shown until then; the two waiting ones show their plan on the terrain (the verdict on every cell, pads, the
    /// arrow) while the first is built, the second's plan goes when its site starts (UCS: while the first site is still going up,
    /// StructureStats.BuildsAlone; ED: once it is done), and a stop order takes the last one off.
    /// </summary>
    private async Task PlannedScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var builder = Constructor();
        var marks = _view.Marks;
        // The smallest building of the build menu that needs no research, no shore and no carrier (ED/UCS builders).
        var design = HudCatalog.Buildings(_hud.Faction)
            .Where(d => d.Stats.Structure is { Shipyard: false, DeliveredBy: null } && d.Stats.Works == WorksKind.None && d.Stats.RequiredResearch.Count == 0)
            .OrderBy(d => LevelLoader.FootprintCells(d.Blueprint, 0, 0, 128).Count).ThenBy(d => d.Stats.BuildTicks).FirstOrDefault();
        if (builder == null || design == null || marks == null)
        {
            Check("a builder, a building to plan and the marks", false, $"builder {builder?.Id}, design {design?.Blueprint}, marks {marks != null}, faction {_hud.Faction}");
            return;
        }

        SelectBuilder(builder);
        Look(builder, 26);
        await Frames(5);
        _hud.BeginPlacement(design);
        await Frames(2);
        Check("placement mode", _hud.Mode == HudMode.Place);

        // Three sites apart from each other (a waiting building does not keep the next off its cells).
        var sites = new List<(int X, int Y)>();
        var taken = new List<(int X, int Y)>();
        for (var n = 0; n < 3; n++)
        {
            var site = FindSite(builder.Position.Cell, cell => LevelLoader.FootprintCells(design.Blueprint, cell.X, cell.Y, _hud.Ghost.MisHeading)
                .All(c => taken.All(t => Math.Abs(t.X - c.X) > 3 || Math.Abs(t.Y - c.Y) > 3)));
            if (site is not { } s)
                break;
            sites.Add(s);
            taken.AddRange(LevelLoader.FootprintCells(design.Blueprint, s.X, s.Y, _hud.Ghost.MisHeading));
        }

        Check("three free sites", sites.Count == 3, $"{sites.Count} of {design.Blueprint}");
        if (sites.Count < 3)
        {
            await CancelMode();
            return;
        }

        _orders.Clear();
        for (var n = 0; n < sites.Count; n++)
        {
            var (x, y) = sites[n];
            LookCell(x, y, 30);
            await Frames(3);
            _hud.Ghost.MoveTo(x, y); // the ghost follows the mouse in a real game
            await Frames(2);
            await Click(CellScreen(x, y), shift: true); // Shift keeps the placement on; an idle builder starts the first at once
            await Frames(3);
        }

        await CancelMode();
        var orders = _orders.OfType<BuildCommand>().ToList();
        Check("three orders with Shift", orders.Count == 3 && orders.All(o => o.Queue == OrderQueue.Append),
            string.Join(", ", orders.Select(o => $"({o.X},{o.Y}) {o.Queue}")));

        // The first site goes up only when the builder gets there (SimWorld.PlannedSites): until then all three are plans and
        // nothing is paid.
        var planned = _hud.PlannedBuildings;
        var heading = _hud.Ghost.MisHeading;
        bool FirstUp() => _world.Units.Any(u => u is { IsStructure: true, IsAlive: true } && u.Position.Cell == sites[0] && u.TypeId == design.Blueprint);
        var money = _world.Player(_player).Money;
        await Frames(2);
        // Income may come in meanwhile (the start's own mining), so: nothing taken before, and a drop when the site goes up.
        Check("the first site waits for its builder", !FirstUp() && builder.PlannedBuild != null && planned.Count == 3 &&
                                                       _world.Player(_player).Money >= money && PlannedProblem(planned, marks, design.Blueprint, heading, sites) == null,
            $"site up {FirstUp()}, plan {builder.PlannedBuild?.Blueprint}, planned {planned.Count}, money {money} → {_world.Player(_player).Money}");
        var before = money;
        var up = await FastForward(() =>
        {
            if (FirstUp())
                return true;
            before = _world.Player(_player).Money;
            return false;
        }, 60);
        var after = _world.Player(_player).Money;
        Check("the first site goes up when the builder is there, paid then", up && builder.PlannedBuild == null && builder.BuildSiteId != 0 && after < before &&
                                                                              BesideSite(builder.Position.Cell, LevelLoader.FootprintCells(design.Blueprint, sites[0].X, sites[0].Y, heading)),
            $"up {up}, builder at {builder.Position.Cell}, money {before} → {after}, cost {design.Stats.Cost}");
        await FastForward(() => planned.Count == 2, 2);
        Check("two buildings planned", planned.Count == 2 && builder.Behaviour.QueuedOrders.Count(o => o is BuildCommand) == 2,
            $"planned {planned.Count}, queued {builder.Behaviour.QueuedOrders.Count}");
        var problem = PlannedProblem(planned, marks, design.Blueprint, heading, sites.Skip(1));
        Check("their plans on the ground", problem == null && marks.OnTerrain, problem ?? $"on terrain {marks.OnTerrain}");
        LookCell(sites[1].X, sites[1].Y, 14);
        await Frames(10);
        await Shot("planned");

        // The second site starts once the first is built, or while it still goes up when it builds itself: its plan goes, the third's stays.
        var started = await FastForward(() => _world.Units.Any(u => u is { IsStructure: true, UnderConstruction: true } && u.Position.Cell == sites[1]), 240);
        var firstSite = _world.Units.FirstOrDefault(u => u is { IsStructure: true, IsAlive: true } && u.Position.Cell == sites[0]);
        var alone = _hud.Faction == ParFaction.UCS; // the side whose sites build themselves, as the original has it, not read from the flag under test
        Check(alone ? "the next site goes up while the first is under construction" : "the next site goes up once the first is done",
            started && firstSite != null && firstSite.UnderConstruction == alone, $"first site {firstSite?.BuildProgress} of {design.Stats.BuildTicks}, under construction {firstSite?.UnderConstruction}");
        await Frames(3);
        var nextProblem = PlannedProblem(planned, marks, design.Blueprint, heading, sites.Skip(2));
        Check("the next building starts and its plan goes", started && planned.Count == 1 && nextProblem == null && marks.MarkAt(sites[1].X, sites[1].Y) == 0,
            $"started {started}, planned {planned.Count}, mark on the site {marks.MarkAt(sites[1].X, sites[1].Y)}, {nextProblem}");
        await Shot("planned_next");

        // A stop order clears the builder's list, and the plan with it.
        _world.Issue(new StopCommand(_player, [builder.Id]));
        await FastForward(() => planned.Count == 0, 2);
        Check("a stop order takes the plan off", planned.Count == 0 && marks.PlannedCount == 0, $"planned {planned.Count}, cells {marks.PlannedCount}");
    }

    /// <summary>Whether a cell lies beside one of the footprint's cells along a side, not on it.</summary>
    private static bool BesideSite((int X, int Y) cell, IReadOnlyList<(int X, int Y)> footprint) =>
        !footprint.Contains(cell) && footprint.Any(c => Math.Abs(c.X - cell.X) + Math.Abs(c.Y - cell.Y) == 1);

    /// <summary>
    /// Why the planned marks are not those of <paramref name="sites"/> (a placeable verdict on every footprint cell, and every
    /// mark shown on the terrain), or null.
    /// </summary>
    private string? PlannedProblem(PlannedBuildings planned, PlacementMarks marks, string blueprint, int misHeading, IEnumerable<(int X, int Y)> sites)
    {
        var shown = planned.Marks;
        foreach (var (sx, sy) in sites)
        {
            foreach (var (x, y) in LevelLoader.FootprintCells(blueprint, sx, sy, misHeading))
            {
                if (!shown.Any(m => m.X == x && m.Y == y && (m.Mark & ~PlacementMarks.BlockingBit) - 1 is PlacementMarks.OkFrame or PlacementMarks.NoNetworkFrame
                        or PlacementMarks.NoRoomFrame))
                    return $"no placeable mark at ({x},{y}) of the site ({sx},{sy})";
            }
        }

        foreach (var (x, y, mark) in shown)
        {
            if (_world.Nav.InBounds(x, y) && marks.MarkAt(x, y) != mark)
                return $"the terrain shows {marks.MarkAt(x, y)} at ({x},{y}), the plan {mark}";
        }

        return null;
    }
}
