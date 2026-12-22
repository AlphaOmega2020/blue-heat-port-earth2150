using Earth2150.Formats.Lnd;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Msh;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using EarthTool.PAR.Models;

namespace Earth2150.Mission.Tests;

/// <summary>
/// Minimal level setup without Godot (the game's LevelLoader needs meshes for weapon mounts): passable grid with water,
/// MIS units and faction buildings with simple stats (no weapons) on their original footprints (the MSH occupancy masks,
/// turned with the building like LevelLoader.FootprintCells does), research catalog.
/// Enough to run mission logic; combat outcomes are not representative.
/// </summary>
internal static class HeadlessLevel
{
    /// <param name="terrainRules">
    /// Build the navigation grid with the game's terrain rules (LevelLoader.BuildNavGrid: slopes, water, shallow shore
    /// cells, level bridges) instead of water only: what pathfinding checks on real levels need.
    /// </param>
    public static (SimWorld World, MisFile Mission) Load(GameFileSystem fs, ParDatabase rules, string id, bool terrainRules = false)
    {
        var land = LndFile.Load(fs, id);
        var mission = MisFile.Load(fs, id);
        var nav = terrainRules ? TerrainNav(land, mission) : new NavGrid(land.Width, land.Height);
        for (var y = 0; y < land.Height && !terrainRules; y++)
        {
            for (var x = 0; x < land.Width; x++)
                nav.SetWater(x, y, land.IsWet(x, y));
        }

        var ore = new int[land.Width * land.Height];
        for (var i = 0; i < ore.Length; i++)
            ore[i] = land.Resources[i];
        var world = new SimWorld(nav, 2150, new ResourceField(land.Width, land.Height, ore))
        {
            StatsResolver = blueprint => Stats(rules, blueprint, fs),
            ResearchCatalog = rules.Research.ToDictionary(r => r.Id, r => new ResearchDef(r.Id, r.Name, Math.Max(r.CampaignCost, 0),
                Math.Max(r.CampaignTime, 1) * 60 * SimWorld.TicksPerSecond, r.RequiredResearch.Where(i => i != r.Id).ToArray(), r.IsSelfReferencing)),
        };
        if (terrainRules)
            world.Heights = new TerrainHeights(land.Width, land.Height, land.Heights.Select(h => (int)h).ToArray(), land.Water.Select(w => w & 0x1FFF).ToArray());
        foreach (var player in mission.Players.Where(p => p.Active))
            world.SetMoney(player.Index, 20000);

        // The underground layer: tunnel cells of the LND are passable. Scripts look up underground units (GetUnit(x, y, 1)).
        var underground = new NavGrid(nav.Width, nav.Height, NavGrid.Blocked);
        for (var i = 0; i < land.Tunnel.Length; i++)
        {
            if ((land.Tunnel[i] & 0x40) == 0 && underground.InBounds(i % land.Width, i / land.Width))
                underground.SetTerrainCost(i % land.Width, i / land.Width, NavGrid.Normal);
        }

        world.SetUnderground(underground);
        foreach (var obj in mission.Objects)
        {
            var entity = rules.Find(obj.Type);
            var blueprint = obj.Addons.Count > 0 ? $"{obj.Type} # {string.Join(' ', obj.Addons)}" : obj.Type;
            var layer = obj.Layer == 1 ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;
            if (entity?.Category == ParCategory.Unit)
                world.SpawnUnit(blueprint, obj.Player, FixVec2.CellCenter(obj.X, obj.Y), 0, Stats(rules, blueprint, fs), layer);
            else if (entity?.Category == ParCategory.Building && entity.Faction != ParFaction.Neutral)
            {
                var heading = ((obj.Heading - 64) * 256) & 0xFFFF;
                var footprint = FootprintCells(fs, entity, obj);
                var structure = world.SpawnStructure(blueprint, obj.Player, (obj.X, obj.Y), heading, Stats(rules, blueprint, fs), footprint, layer);
                // The level loader puts every building down complete in file order and that levels its ground (SimWorld.SiteGround); a
                // lift pad levels its shape. Surface buildings only; without terrain rules there are no heights and nothing happens.
                if (layer == SimWorld.SurfaceLayer)
                {
                    world.LevelBuildingGround(structure, footprint.Count > 0 ? null
                        : SimWorld.FootprintOf(new UnitStats { MaxHp = 1, Structure = new StructureStats { Footprint = ShapeOf(fs, entity) } }, (obj.X, obj.Y), heading));
                }
            }
            else if (entity != null && layer == SimWorld.SurfaceLayer && (entity.Category == ParCategory.Building || obj.IsBuilding))
            {
                // A neutral building levels its ground like any other (LevelLoader does it in file order too). Objects without a
                // rules entry are skipped here: their shape comes from the mesh the rules name, which LevelLoader reads by type.
                world.LevelGroundUnder(FootprintCells(fs, entity, obj), (obj.X, obj.Y));
            }
        }

        if (terrainRules)
            MarkBridges(nav, mission);

        // Teleporters: each names the partner its pad sends vehicles to (MIS links; LevelLoader does the same).
        foreach (var obj in mission.Objects)
        {
            if (obj.LinkA is not { } partner)
                continue;
            var layer = obj.Layer == 1 ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;
            Unit? At(int x, int y) => world.Units.FirstOrDefault(u => u.IsStructure && u.Layer == layer && u.Position.Cell == (x, y));
            if (At(obj.X, obj.Y) is { Stats.Structure.Role: StructureRole.Teleporter } teleporter && At(partner.X, partner.Y) is { } destination)
                world.LinkTeleporters(teleporter.Id, destination.Id);
        }

        return (world, mission);
    }

    /// <summary>
    /// The game's navigation grid of a level (LevelLoader.BuildNavGrid with the integer rules of
    /// <see cref="TerrainHeights.CellRule"/>): one cell per vertex quad, wet or too steep cells blocked for ground units,
    /// steep ones slow, water cells for hover units, shallow shore cells (a corner under 0.25 cells of water) not for
    /// ships. The level's bridge decks are marked by Load, after the level's buildings levelled their ground.
    /// </summary>
    public static NavGrid TerrainNav(LndFile land, MisFile mission)
    {
        var heights = new TerrainHeights(land.Width, land.Height, land.Heights.Select(h => (int)h).ToArray(), land.Water.Select(w => w & 0x1FFF).ToArray());
        var nav = new NavGrid(land.Width - 1, land.Height - 1);
        int Depth(int vx, int vy) => heights.WaterAt(vx, vy) - heights[vx, vy];
        for (var y = 0; y < nav.Height; y++)
        {
            for (var x = 0; x < nav.Width; x++)
            {
                var (cost, wet) = heights.CellRule(x, y);
                nav.SetWater(x, y, wet);
                // A cell with all four corners under water is of a water class (LevelLoader.CellClass): a shipyard's levelling reads it.
                if (heights.IsWet(x, y) && heights.IsWet(x + 1, y) && heights.IsWet(x, y + 1) && heights.IsWet(x + 1, y + 1))
                    nav.SetClass(x, y, Math.Min(Math.Min(Depth(x, y), Depth(x + 1, y)), Math.Min(Depth(x, y + 1), Depth(x + 1, y + 1))) < 256 ? NavGrid.ClassWater : NavGrid.ClassDeepWater);
                else if (wet)
                    nav.SetClass(x, y, NavGrid.ClassBank); // some corners under water
                else if (heights.Slope(x, y) >= TerrainHeights.SlopeClassLimit)
                    nav.SetClass(x, y, NavGrid.ClassSlope); // the sand class needs the vertex materials, which the headless grid doesn't read
                if (wet && Math.Min(Math.Min(Depth(x, y), Depth(x + 1, y)), Math.Min(Depth(x, y + 1), Depth(x + 1, y + 1))) < 64)
                    nav.SetShallow(x, y, true);
                if (cost != NavGrid.Normal)
                    nav.SetTerrainCost(x, y, cost);
            }
        }

        return nav;
    }

    /// <summary>
    /// The level's bridges: their cells drivable decks. Marked after the level's buildings levelled their ground, as
    /// LevelLoader does (its bridges come after the objects), so the levelling derives the cells under them like the game.
    /// </summary>
    private static void MarkBridges(NavGrid nav, MisFile mission)
    {
        foreach (var bridge in mission.Bridges)
        {
            if (!nav.InBounds(bridge.X, bridge.Y))
                continue;
            nav.SetTerrainCost(bridge.X, bridge.Y, NavGrid.Normal);
            nav.SetDeck(bridge.X, bridge.Y, true);
        }
    }

    private static readonly Dictionary<string, UnitStats> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A mesh attachment slot as a cell offset in model space (x ahead, y to the right), like RulesAdapter.ExitOf.</summary>
    private static (int X, int Y)? Slot(GameFileSystem fs, ParEntity entity, int slot)
    {
        if (fs.Find($"meshes\\{entity.Mesh ?? entity.Name}.msh") is not { } entry ||
            MeshDecoder.Decode(entry.Archive.ReadFramed(entry)).Value is not EarthTool.MSH.Assets.StaticMeshAsset asset)
            return null;
        var table = asset.CommonBaseHeader.AttachmentTable.ToArray();
        if ((slot + 1) * 8 > table.Length || BitConverter.ToInt16(table, slot * 8) == short.MinValue)
            return null;
        return ((int)MathF.Round(BitConverter.ToInt16(table, slot * 8) / 256f), (int)MathF.Round(BitConverter.ToInt16(table, slot * 8 + 2) / 256f));
    }
    private static readonly Dictionary<string, MeshFootprint?> Footprints = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A placed building's cells: its mesh's occupancy mask for the MIS heading; tunnel entrances (lift pads units drive
    /// onto) none; its own cell when the mesh has no mask.
    /// </summary>
    private static List<(int X, int Y)> FootprintCells(GameFileSystem fs, ParEntity entity, MisObject obj)
    {
        if (entity.Model is Building { BuildingType: var type } && type.ToString() == "TunnelEntrance")
            return [];
        return SimWorld.FootprintOf(new UnitStats { MaxHp = 1, Structure = new StructureStats { Footprint = ShapeOf(fs, entity) } }, (obj.X, obj.Y), ((obj.Heading - 64) * 256) & 0xFFFF);
    }

    /// <summary>The building's shape: its mesh's four occupancy masks, the anchor cell alone when the mesh has none.</summary>
    private static FootprintShape ShapeOf(GameFileSystem fs, ParEntity entity)
    {
        MeshFootprint? footprint;
        lock (Footprints)
        {
            var mesh = entity.Mesh ?? entity.Name;
            if (!Footprints.TryGetValue(mesh, out footprint))
            {
                footprint = fs.Find($"meshes\\{mesh}.msh") is { } entry && MeshDecoder.Decode(entry.Archive.ReadFramed(entry)).Value is EarthTool.MSH.Assets.StaticMeshAsset asset
                    ? MeshFootprint.From(asset.CommonBaseHeader)
                    : null;
                Footprints[mesh] = footprint;
            }
        }

        return footprint is { IsEmpty: false }
            ? new FootprintShape(Enumerable.Range(0, 4).Select(q => (IReadOnlyList<(int X, int Y)>)footprint.Offsets(q * 64)).ToArray(),
                Enumerable.Range(0, 4).Select(q => (IReadOnlyList<byte>)footprint.Corners(q * 64)).ToArray(),
                Enumerable.Range(0, 4).Select(q => (IReadOnlyList<byte>)footprint.Clearances(q * 64)).ToArray())
            : FootprintShape.Single;
    }

    /// <summary>The length of an original mesh's class C animation (as MeshInfo.AnimationLengths in the game); 0 without the mesh.</summary>
    internal static int ClassCFrames(GameFileSystem fs, string mesh) =>
        fs.Find($"meshes\\{mesh}.msh") is { } entry && MeshDecoder.Decode(entry.Archive.ReadFramed(entry)).Value is EarthTool.MSH.Assets.StaticMeshAsset asset
            ? asset.CommonBaseHeader.AnimationLengths.C
            : 0;

    private static UnitStats Stats(ParDatabase rules, string blueprint, GameFileSystem fs)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(blueprint, out var cached))
                return cached;
            var chassis = rules.Find(blueprint.Split('#')[0].Trim());
            var dome = ParScaffold.DomeTicksOf(rules, chassis, mesh => ClassCFrames(fs, mesh)); // as in RulesAdapter
            var arm = ParBuilderArm.Ticks(chassis);
            var stats = new UnitStats
            {
                BuildArmRaiseTicks = arm.Raise,
                BuildArmLowerTicks = arm.Lower,
                MaxHp = Math.Max(chassis?.HitPoints ?? 100, 1),
                BuildTicks = 200 + (dome?.Total ?? 0), // UnitStats' own default, the rules' build times are not used here
                Cost = Math.Max(chassis?.Cost ?? 0, 0),
                CanBuild = chassis?.Model is Builder,
                // Landing zones and space ports keep their roles: the two-world campaign flies units and launches credits.
                Structure = chassis?.Model is Building b
                    ? new StructureStats
                    {
                        Footprint = ShapeOf(fs, chassis!),
                        BuildsAlone = dome != null,
                        DomeClosingTicks = dome?.Closing ?? 0,
                        DomeOpeningTicks = dome?.Opening ?? 0,
                        Role = b.BuildingType.ToString() switch
                        {
                            "TransportCenter" => StructureRole.LandingZone, "SpaceStation" => StructureRole.SpacePort, "Teleport" => StructureRole.Teleporter,
                            // Lift pads: a unit sent to the other layer rides down or up where both ends stand (SimWorld.Underground).
                            "TunnelEntrance" => StructureRole.TunnelEntrance,
                            _ => StructureRole.None,
                        },
                        // A shipyard leaves its water vertices alone when the ground is levelled (SimWorld.SiteGround), as in RulesAdapter.
                        Shipyard = b.BuildingType.ToString() == "WaterBase",
                        // A teleporter's pad (PR slot) and door (MV slot), a tunnel entrance's exit and a landing zone's pad (LN
                        // slot), as RulesAdapter takes them from the mesh.
                        Entry = b.BuildingType.ToString() == "Teleport" ? Slot(fs, chassis!, 46) : null,
                        Exit = b.BuildingType.ToString() is "Teleport" or "TunnelEntrance" ? Slot(fs, chassis!, 47) : null,
                        Landing = b.BuildingType.ToString() == "TransportCenter" ? Slot(fs, chassis!, 48) : null,
                        ShipmentSize = Math.Max(b.ResourcesPerTransport, 0),
                        Transporter = b.BuildingType.ToString() == "TransportCenter" && !string.IsNullOrWhiteSpace(b.TransporterId) ? b.TransporterId.Trim() : null,
                    }
                    : null,
                Speed = chassis?.Model is Building ? Fix.Zero : Fix.FromInt(2),
                // The campaign's unit transporter (the original model of the two-world campaign) hovers.
                Movement = chassis?.Model is UnitTransporter ? Simulation.Navigation.MovementClass.Air : Simulation.Navigation.MovementClass.Ground,
                TransportCapacity = chassis?.Model is UnitTransporter carrier ? Math.Max(carrier.UnitsCount, 1) : 0,
            };
            Cache[blueprint] = stats;
            return stats;
        }
    }
}
