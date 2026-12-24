using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;

namespace Earth2150.World;

/// <summary>
/// Starting base for a skirmish slot whose chosen faction differs from the one the map placed there. Skirmish maps
/// pre-build a small base per start position (HQ, power, factory, ore processing, a builder and harvesters); this
/// builds the same set for the chosen faction around the start position: buildings on the nearest free sites, ore
/// buildings on the nearest ore field, units next to the base.
/// </summary>
public static class StartingKit
{
    private enum Site { Base, Ore, NearOre }

    /// <param name="AddOns">Add-ons the first building of that type gets at once (attached, finished): LC's solar cells.</param>
    private sealed record Kit((string Type, Site Site)[] Buildings, string[] Units, (string Master, int Count)[]? AddOns = null);

    /// <summary>The sets the skirmish maps place for each faction (e.g. Summer Bay's slots).</summary>
    private static readonly Dictionary<ParFaction, Kit> Kits = new()
    {
        [ParFaction.ED] = new Kit(
            [("EDBBA", Site.Base), ("EDBPP", Site.Base), ("EDBFA", Site.Base), ("EDBPP", Site.Base), ("EDBMI", Site.Ore), ("EDBRE", Site.NearOre)],
            ["EDUBU1", "EDUOH1 # EDSCA1", "EDUOH1 # EDSCA1"]),
        [ParFaction.UCS] = new Kit(
            [("UCSBBA", Site.Base), ("UCSBPP", Site.Base), ("UCSBFA", Site.Base), ("UCSBRF", Site.NearOre)],
            ["UCSUBU1", "UCSUOH1", "UCSUOH1"]),
        // The solar power plant gives power only through its solar cells (SimWorld.AddOns): five, as Summer Bay's LC slot.
        [ParFaction.LC] = new Kit(
            [("LCBBA", Site.Base), ("LCBPP", Site.Base), ("LCBBF", Site.Base), ("LCBMR", Site.Ore)],
            ["LCUOB1 # LCSOB1"], [("LCBPP", 5)]),
    };

    private const int SearchRadius = 24;
    private const int OreSearchRadius = 40;

    /// <summary>Spawns <paramref name="faction"/>'s starting base for <paramref name="player"/> around <paramref name="start"/>.</summary>
    public static void Spawn(SimWorld world, int player, ParFaction faction, (int X, int Y) start, int misHeading)
    {
        if (!Kits.TryGetValue(faction, out var kit))
            return;

        var ore = world.Resources.Nearest(start.X, start.Y, OreSearchRadius);
        // Ore buildings go between the base and the field, so harvesters have a short trip.
        var nearOre = ore is { } o ? ((start.X + o.X * 2) / 3, (start.Y + o.Y * 2) / 3) : start;
        foreach (var (type, site) in kit.Buildings)
        {
            var blueprint = RulesAdapter.BuildingBlueprint(type, []);
            var anchor = site switch { Site.Ore => ore ?? start, Site.NearOre => nearOre, _ => start };
            if (FindSite(world, blueprint, anchor, misHeading, onOre: site == Site.Ore) is not { } placed)
                continue;
            var building = world.SpawnStructure(blueprint, player, (placed.X, placed.Y), LevelLoader.SimHeading(misHeading), RulesAdapter.ForBlueprint(blueprint), placed.Cells);
            // Put down complete, like a level's buildings: its ground levelled at once (SimWorld.SiteGround; the level loader
            // carries the heights into the terrain grid).
            world.LevelBuildingGround(building);
            if (kit.AddOns?.FirstOrDefault(a => a.Master == type) is { Count: > 0 } addOns && world.AddOnsOf(building).Count() == 0)
                PlaceAddOns(world, building, addOns.Count, misHeading);
        }

        var taken = new HashSet<(int, int)>(world.Units.Where(u => !u.IsStructure).Select(u => u.Position.Cell));
        foreach (var blueprint in kit.Units)
        {
            if (FreeCell(world, start, taken) is not { } cell)
                continue;
            taken.Add(cell);
            world.SpawnUnit(blueprint, player, FixVec2.CellCenter(cell.X, cell.Y), LevelLoader.SimHeading(misHeading), RulesAdapter.ForBlueprint(blueprint));
        }
    }

    /// <summary>
    /// Nearest anchor (ring search) whose footprint is free, level ground with a free ring around it. Ore buildings need ore
    /// within their extraction radius; all others keep off ore so fields stay open.
    /// </summary>
    private static (int X, int Y, List<(int X, int Y)> Cells)? FindSite(SimWorld world, string blueprint, (int X, int Y) anchor, int misHeading, bool onOre)
    {
        var nav = world.Nav;
        for (var r = 0; r <= SearchRadius; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    int x = anchor.X + dx, y = anchor.Y + dy;
                    if (!nav.InBounds(x, y))
                        continue;
                    if (onOre && !world.Resources.HasAny(x, y, SimWorld.MineRadius))
                        continue;
                    var cells = LevelLoader.FootprintCells(blueprint, x, y, misHeading);
                    // Normal cost: free and not steep; dry (a bank is open to vehicles too), no bridge deck (0x428630 refuses both on a
                    // site) and not in the map's border; and ground the original would build on (SimWorld.SiteGround).
                    if (cells.All(c => nav.Cost(c.X, c.Y) == NavGrid.Normal && !nav.IsWater(c.X, c.Y) && !nav.IsDeck(c.X, c.Y) && !world.InBorder(c.X, c.Y) && (onOre || world.Resources[c.X, c.Y] == 0)) &&
                        Ring(cells).All(c => nav.InBounds(c.X, c.Y) && !nav.IsOccupied(c.X, c.Y)) &&
                        world.GroundProblem(RulesAdapter.ForBlueprint(blueprint), cells, LevelLoader.SimHeading(misHeading), (x, y)) == null)
                        return (x, y, cells);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Finished add-ons of <paramref name="master"/> (its rules' add-on type), each on the nearest free site touching the
    /// master or an add-on placed before (SimWorld.AddOnSiteProblem), attached to it.
    /// </summary>
    private static void PlaceAddOns(SimWorld world, Simulation.Units.Unit master, int count, int misHeading)
    {
        if (master.Stats.Structure?.AddOn is not { } type)
            return;
        var blueprint = RulesAdapter.BuildingBlueprint(type, []);
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var (mx, my) = master.Position.Cell;
        var heading = LevelLoader.SimHeading(misHeading);
        for (var n = 0; n < count && world.AddOnRoom(master) > 0; n++)
        {
            (int X, int Y, List<(int X, int Y)> Cells)? site = null;
            for (var r = 1; r <= 8 && site == null; r++)
            {
                for (var dy = -r; dy <= r && site == null; dy++)
                {
                    for (var dx = -r; dx <= r && site == null; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                            continue;
                        var cells = LevelLoader.FootprintCells(blueprint, mx + dx, my + dy, misHeading);
                        if (world.AddOnSiteProblem(master, stats, cells, heading, (mx + dx, my + dy)) == null)
                            site = (mx + dx, my + dy, cells);
                    }
                }
            }

            if (site is not { } found)
                return;
            var addOn = world.SpawnStructure(blueprint, master.Owner, (found.X, found.Y), heading, stats, found.Cells);
            world.LevelBuildingGround(addOn);
            world.AttachAddOn(addOn.Id, master.Id);
        }
    }

    private static (int X, int Y)? FreeCell(SimWorld world, (int X, int Y) start, HashSet<(int, int)> taken)
    {
        for (var r = 1; r <= SearchRadius; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    int x = start.X + dx, y = start.Y + dy;
                    // Open ground only: never in a pocket between the new buildings and a cliff (see SimWorld.Access).
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && world.Nav.IsPassable(x, y, MovementClass.Ground) && !taken.Contains((x, y)) &&
                        world.IsOpenCell(x, y, MovementClass.Ground))
                        return (x, y);
                }
            }
        }

        return null;
    }

    private static IEnumerable<(int X, int Y)> Ring(List<(int X, int Y)> cells)
    {
        var set = cells.ToHashSet();
        return cells.SelectMany(c => new[] { (c.X - 1, c.Y), (c.X + 1, c.Y), (c.X, c.Y - 1), (c.X, c.Y + 1) }).Where(c => !set.Contains(c)).Distinct();
    }
}
