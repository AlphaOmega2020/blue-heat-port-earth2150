using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Godot;

namespace Earth2150.World;

/// <summary>An original level loaded into the remake.</summary>
public sealed class LoadedLevel
{
    public required string Id { get; init; }
    public required LndFile Land { get; init; }
    public required MisFile Mission { get; init; }
    public required TerrainGrid Terrain { get; init; }
    public required SimWorld World { get; init; }
    /// <summary>Player slot controlled locally (first active slot owning units, else first active slot).</summary>
    public required int LocalPlayer { get; init; }
    public required Vector3 CameraStart { get; init; }
    /// <summary>The underground layer's cells (tunnel corridors and rooms; levels without tunnels are all rock).</summary>
    public TunnelMap? Tunnels { get; init; }
}

/// <summary>
/// Loads Levels\{id}.lnd/.mis: terrain, static scenery/buildings/bridges (presentation only for now) and units
/// (simulated). Objects stand at cell centres; MIS headings are 256 per turn clockwise from north, and 64 (east) is
/// a mesh's native orientation.
/// </summary>
public static class LevelLoader
{
    /// <summary>Slopes steeper than this (height difference across a cell, in cells) block ground units.</summary>
    private const float MaxSlope = 1.1f;

    /// <summary>Starting credits for every active player when no game setup chose them.</summary>
    public const int StartingMoney = 20000;

    /// <summary>
    /// Loads a level. With <paramref name="skirmish"/> settings, open slots stay empty, slots playing another faction
    /// than the map placed get that faction's <see cref="StartingKit"/>, and colours, teams and credits follow the setup.
    /// Underground (layer 1) units and buildings are simulated on the underground layer; underground scenery is placed
    /// under <paramref name="undergroundRoot"/> on the tunnel floor (skipped without one). A setup with its own game seed
    /// (<see cref="SkirmishSettings.Seed"/>) overrides <paramref name="seed"/>.
    /// </summary>
    public static LoadedLevel Load(string id, Node3D staticRoot, ulong seed = 2150, SkirmishSettings? skirmish = null, Node3D? undergroundRoot = null)
    {
        if (skirmish is { Seed: not 0 })
            seed = skirmish.Seed;
        var fs = GameAssets.RequireFiles();
        // Option "Texturen hochskalieren" changed since the last map: switch textures before models and terrain load.
        TextureUpscale.SyncForLevel();
        var land = LndFile.Load(fs, id);
        var mission = MisFile.Load(fs, id);
        var terrain = LevelTerrain.Build(land, Formats.Lnd.TileSet.Load(fs, land.TileSet));
        var nav = BuildNavGrid(terrain, land);
        // The setup's game type (Mission.GameType): its RemoveUnits and RemoveResources answers drop the level's player
        // units and buildings and its ore while loading, as the original's loader does (Earth2150.exe 0x640706, 0x46A3A0).
        var removals = skirmish?.GameType is { } gameTypeName && Earth2150.Mission.GameTypeCatalog.Find(fs, gameTypeName) is { } gameType
            ? gameType.Removals(skirmish.GameOptions)
            : (RemoveUnits: false, RemoveResources: false);
        var world = new SimWorld(nav, seed, removals.RemoveResources ? new ResourceField(terrain.CellsX, terrain.CellsY) : BuildResources(land, terrain))
        {
            StatsResolver = RulesAdapter.ForBlueprint,
            // Upgrade lines, prices, hard points and copulas for refitting (SimWorld.Refit).
            PartResolver = RulesAdapter.PartOf,
            // Artefacts (NEAAMMO, NEAMAXHP, ...) with their rules' effects and respawn time (SimWorld.Artefacts).
            ArtefactResolver = type => Earth2150.Mission.ArtefactRules.Of(GameAssets.Rules, type),
            // What experience levels give: the rules' EXPERIENCE_PARAM0-8 (SimWorld.Experience).
            ExperienceTable = RulesAdapter.ExperienceTable(),
            ResearchCatalog = RulesAdapter.ResearchCatalog(skirmish: id.StartsWith("_Skirmish", StringComparison.OrdinalIgnoreCase)),
            // Heights for builders' flatten and trench orders (the nav grid above follows the same rules).
            Heights = new TerrainHeights(land.Width, land.Height, land.Heights.Select(h => (int)h).ToArray(),
                land.Water.Select(w => w & 0x1FFF).ToArray()),
        };
        // The underground layer: tunnel corridors and rooms under the map, joined to the surface by tunnel entrances
        // (every level has one: builders can dig new tunnels below entrances they build).
        var tunnels = TunnelMap.FromLand(land);
        world.SetUnderground(BuildUndergroundNav(tunnels), tunnels.CopyCells());
        // The weather's lightning and meteors, and the season the weather control centres need (SimWorld.Weather): the
        // tile set (TEREN1..7, LND 0..6) is the season 0..6 (winter .. lava pits).
        world.WeatherRules = RulesAdapter.Weather();
        world.Season = Math.Clamp(land.TileSet, 0, 7);
        var rules = GameAssets.Rules;
        GameAssets.SetPlayerColorFrames(skirmish?.ActiveSlots.ToDictionary(s => s.Player, s => s.Color));
        foreach (var player in mission.Players.Where(p => p.Active && (skirmish == null || skirmish.Slot(p.Index)?.IsActive == true)))
            world.SetMoney(player.Index, skirmish?.StartingMoney ?? StartingMoney);

        // Faction of the units and buildings the map places for each player (the first one decides), and the heading
        // of its first building (a starting kit is built the same way round).
        var placedFaction = new Dictionary<int, ParFaction>();
        var placedHeading = new Dictionary<int, int>();
        foreach (var obj in mission.Objects)
        {
            if (obj.Layer != 0 || rules.Find(obj.Type) is not { Category: ParCategory.Unit or ParCategory.Building, Faction: not ParFaction.Neutral } owned)
                continue;
            placedFaction.TryAdd(obj.Player, owned.Faction);
            if (owned.Category == ParCategory.Building)
                placedHeading.TryAdd(obj.Player, obj.Heading);
        }

        // Skirmish setup: a player's placed objects are dropped when the slot is open or plays another faction.
        bool Dropped(int owner) =>
            removals.RemoveUnits ||
            (skirmish != null && (skirmish.Slot(owner) is not { IsActive: true } slot || placedFaction.GetValueOrDefault(owner) != slot.Faction));

        var placed = 0;
        var placedUnderground = 0;
        // The surface models placed in the loop, set on the ground again once every building has levelled it (below).
        // Level: the height a neutral building stands at (SimWorld.LevelGroundUnder), null for scenery and a building off the map.
        var surfaceModels = new List<(Node3D Model, int X, int Y, int? Level)>();
        var laserPosts = new Dictionary<(int X, int Y), int>();
        // Faction buildings by cell and layer: add-ons (solar cells, reactors, silos) attach to the building their link names.
        var buildingsAt = new Dictionary<(int X, int Y, int Layer), int>();
        foreach (var obj in mission.Objects)
        {
            var entity = rules.Find(obj.Type);
            if (entity is { Category: ParCategory.Unit or ParCategory.Building, Faction: not ParFaction.Neutral } && Dropped(obj.Player))
                continue;
            // Layer 1 objects stand in the tunnels (all on open tunnel cells).
            var layer = obj.Layer == 1 && world.HasUnderground ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;
            if (entity?.Category == ParCategory.Unit)
            {
                var blueprint = obj.Addons.Count > 0 ? $"{obj.Type} # {string.Join(' ', obj.Addons)}" : obj.Type;
                world.SpawnUnit(blueprint, obj.Player, FixVec2.CellCenter(obj.X, obj.Y), heading: SimHeading(obj.Heading), stats: RulesAdapter.ForBlueprint(blueprint),
                    layer: layer);
                continue;
            }

            // Faction buildings are simulated (economy, power, defence, can be destroyed). Slot 0 is a real player on
            // skirmish maps, so neutrality comes from the entity's faction, not from owner 0.
            if (entity?.Category == ParCategory.Building && entity.Faction != ParFaction.Neutral)
            {
                var blueprint = RulesAdapter.BuildingBlueprint(obj.Type, obj.Addons);
                var stats = RulesAdapter.ForBlueprint(blueprint);
                // Tunnel entrances are lift pads (EN1 on the surface, EN2 below): units drive onto them, nothing is blocked.
                var footprint = stats.Structure?.Role == Simulation.Units.StructureRole.TunnelEntrance ? [] : FootprintCells(blueprint, obj.X, obj.Y, obj.Heading);
                var structure = world.SpawnStructure(blueprint, obj.Player, (obj.X, obj.Y), SimHeading(obj.Heading), stats, footprint, layer);
                // The original puts every building of the level down complete, in file order, and that levels its ground
                // (0x468060 → 0x55EB20 → 0x479420 → 0x418310 → 0x418D50; SimWorld.SiteGround). A lift pad levels its shape.
                world.LevelBuildingGround(structure, footprint.Count > 0 ? null : FootprintCells(blueprint, obj.X, obj.Y, obj.Heading));
                if (structure.Stats.Works == Simulation.Units.WorksKind.LaserWall)
                    laserPosts[(obj.X, obj.Y)] = structure.Id;
                buildingsAt[(obj.X, obj.Y, layer)] = structure.Id;
                continue;
            }

            // Artefacts are simulated (SimWorld.Artefacts: vehicles pick them up) and shown by the ArtefactPresenter.
            if (entity is { Kind: ParEntityKind.Artifact })
            {
                world.PlaceArtefact(obj.Type, obj.X, obj.Y, layer);
                continue;
            }

            // Scenery, wrecks and neutral buildings are presentation only for now; a neutral building levels its ground like
            // any other (above); the terrain grid and the models take the final ground once the level is placed (below).
            int? neutralLevel = null;
            if (layer == SimWorld.SurfaceLayer && (entity?.Category == ParCategory.Building || obj.IsBuilding))
                neutralLevel = world.LevelGroundUnder(FootprintCells(obj.Type, obj.X, obj.Y, obj.Heading), (obj.X, obj.Y))?.Level;
            if (layer == SimWorld.UndergroundLayer && undergroundRoot == null)
                continue;
            var model = obj.Addons.Count > 0 ? UnitComposer.Compose($"{obj.Type} # {string.Join(' ', obj.Addons)}") : InstantiateEntity(obj.Type, entity);
            if (model == null)
                continue;
            if (obj.Player > 0)
                UnitComposer.ApplyPlayer(model, obj.Player, entity?.Faction ?? ParFaction.ED);
            model.Rotation = new Vector3(0, GodotYaw(obj.Heading), 0);
            if (layer == SimWorld.UndergroundLayer)
            {
                model.Position = new Vector3(obj.X + 0.5f, TunnelMap.FloorHeight, obj.Y + 0.5f);
                undergroundRoot!.AddChild(model);
                placedUnderground++;
                if (entity?.Category == ParCategory.Building || obj.IsBuilding)
                {
                    foreach (var (x, y) in FootprintCells(obj.Type, obj.X, obj.Y, obj.Heading))
                        world.Underground.Occupy(x, y, true);
                }

                continue;
            }

            model.Position = CellCenter(terrain, obj.X, obj.Y);
            staticRoot.AddChild(model);
            placed++;
            surfaceModels.Add((model, obj.X, obj.Y, neutralLevel));

            if (entity?.Category == ParCategory.Building || obj.IsBuilding)
            {
                var cells = FootprintCells(obj.Type, obj.X, obj.Y, obj.Heading);
                var corners = ShapeOf(obj.Type).Corners((obj.Heading & 0xFF) >> 6);
                for (var i = 0; i < cells.Count; i++)
                {
                    nav.Occupy(cells[i].X, cells[i].Y, true);
                    if (corners != null && corners[i] != 0)
                        nav.SetOpenCorners(cells[i].X, cells[i].Y, corners[i]);
                }
            }
            else if (IsLevelWall(entity))
            {
                // Walls block ground units, as in the original (scenery for now: they can't be destroyed yet).
                nav.Occupy(obj.X, obj.Y, true);
            }
        }

        // Laser fences: the posts a level links (up to two neighbours each) span their beams from the first tick.
        foreach (var obj in mission.Objects)
        {
            if (!laserPosts.TryGetValue((obj.X, obj.Y), out var post))
                continue;
            foreach (var link in new[] { obj.LinkA, obj.LinkB })
            {
                if (link is { } cell && laserPosts.TryGetValue(cell, out var other))
                    world.LinkLaserTowers(post, other);
            }
        }

        // Teleporters (UCSBTE): each names the partner its pad sends vehicles to (docs/formats/MIS.md §3.1; SimWorld.Teleport).
        foreach (var obj in mission.Objects)
        {
            var layer = obj.Layer == 1 && world.HasUnderground ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;
            if (obj.LinkA is { } partner && buildingsAt.TryGetValue((obj.X, obj.Y, layer), out var teleporter) &&
                world.Find(teleporter)?.Stats.Structure?.Role == Simulation.Units.StructureRole.Teleporter &&
                buildingsAt.TryGetValue((partner.X, partner.Y, layer), out var destination))
                world.LinkTeleporters(teleporter, destination);
        }

        // Add-ons a level places (LC solar cells, UCS reactors, ED silos, UCS plasma cannons) link to their master building
        // (docs/formats/MIS.md §3.1): attach them, so their power counts with it (SimWorld.AddOns). Unlinked ones stay
        // without a master, as in the original.
        foreach (var obj in mission.Objects)
        {
            if (obj.LinkA is not { } master || !RulesAdapter.IsAddOnType(obj.Type))
                continue;
            var layer = obj.Layer == 1 && world.HasUnderground ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;
            if (buildingsAt.TryGetValue((obj.X, obj.Y, layer), out var addOn) && buildingsAt.TryGetValue((master.X, master.Y, layer), out var plant))
                world.AttachAddOn(addOn, plant);
        }

        foreach (var bridge in mission.Bridges)
        {
            if (InstantiateEntity(bridge.Type, rules.Find(bridge.Type)) is not { } model)
                continue;
            model.Position = new Vector3(bridge.X + 0.5f, bridge.DeckHeight / 256f, bridge.Y + 0.5f);
            model.Rotation = new Vector3(0, GodotYaw(bridge.Heading), 0);
            staticRoot.AddChild(model);
            // Units drive on the deck (the terrain reports the deck height over this cell).
            model.AddChild(new BridgeDeck { Name = "Deck", X = bridge.X, Y = bridge.Y, Height = bridge.DeckHeight / 256f });
            // Bridges make the water cell below passable (and block ships).
            nav.SetTerrainCost(bridge.X, bridge.Y, NavGrid.Normal);
            nav.SetDeck(bridge.X, bridge.Y, true);
        }

        if (skirmish != null)
        {
            foreach (var slot in skirmish.ActiveSlots)
            {
                // Not when the game type removes the level's units: its script gives each player its default unit.
                if (!removals.RemoveUnits && placedFaction.GetValueOrDefault(slot.Player) != slot.Faction &&
                    mission.Players.FirstOrDefault(p => p.Index == slot.Player) is { } start)
                    StartingKit.Spawn(world, slot.Player, slot.Faction, (start.StartX, start.StartY), placedHeading.GetValueOrDefault(slot.Player, 64));
                foreach (var other in skirmish.ActiveSlots.Where(o => skirmish.AreAllied(slot.Player, o.Player)))
                    world.Scripting.SetRelation(slot.Player, other.Player, Relation.Ally);
            }
        }

        // The ground the level's buildings, its neutral buildings and the starting kits levelled (SimWorld.SiteGround) goes into
        // the terrain grid in one copy: the terrain, the minimap and the scenery positions below are taken from it.
        if (world.Heights is { } heights)
        {
            foreach (var (index, height) in heights.Changes)
                SetGridHeight(terrain, index % heights.VerticesX, index / heights.VerticesX, height);
        }

        // Scenery earlier in file order was set on the ground before a later building levelled the vertices it stands on:
        // set it on the final ground (the models' Y only). A neutral building stands at its level, as the buildings do
        // (SimWorld.LevelGroundUnder), though a later building may have written over a vertex it shares.
        foreach (var (model, x, y, level) in surfaceModels)
        {
            var position = CellCenter(terrain, x, y);
            model.Position = level is { } stored ? position with { Y = stored / 256f } : position;
        }

        // Units placed where they could not get away (on a shore cell, ships in shallows or a small pool) drive to
        // open ground when the game starts (SimWorld.Access).
        world.ReleaseStrandedUnits();

        // Skirmish setup, else campaign missions: the player slot their campaign script plays; otherwise the active
        // slot with most units.
        var localPlayer = skirmish?.LocalPlayer ?? MissionBridge.CampaignLocalPlayer(id) ?? mission.Players.Where(p => p.Active).Select(p => p.Index)
            .OrderByDescending(p => world.Units.Count(u => u.Owner == p)).ThenBy(p => p).FirstOrDefault();
        var startSlot = mission.Players.FirstOrDefault(p => p.Index == localPlayer && p.Active);
        var cameraStart = startSlot != null
            ? new Vector3(startSlot.StartX + 0.5f, 0, startSlot.StartY + 0.5f)
            : new Vector3(land.Width / 2f, 0, land.Height / 2f);

        GD.Print($"Level {id} '{land.Name}': {land.Width}x{land.Height}, tileset {land.TileSet + 1}, {placed} scenery objects, " +
                 $"{world.Units.Count(u => u.IsStructure)} buildings, {world.Units.Count(u => !u.IsStructure)} units, " +
                 $"{mission.Bridges.Count} bridge pieces, ore {world.Resources.Total}, local player {localPlayer}, " +
                 $"{tunnels.TunnelCells} tunnel cells ({world.Units.Count(u => u.Layer == SimWorld.UndergroundLayer)} entities, " +
                 $"{placedUnderground} scenery objects underground)");

        return new LoadedLevel
        {
            Id = id, Land = land, Mission = mission, Terrain = terrain, World = world, LocalPlayer = localPlayer, CameraStart = cameraStart,
            Tunnels = tunnels,
        };
    }

    private static void SetGridHeight(TerrainGrid terrain, int x, int y, int height)
    {
        if (x < terrain.VerticesX && y < terrain.VerticesY)
            terrain.Heights[y * terrain.VerticesX + x] = height / 256f;
    }

    /// <summary>Ore per cell from the LND resources plane (stored per vertex; cell (x, y) takes vertex (x, y)).</summary>
    private static ResourceField BuildResources(LndFile land, TerrainGrid terrain)
    {
        var ore = new int[terrain.CellsX * terrain.CellsY];
        for (var y = 0; y < terrain.CellsY; y++)
        {
            for (var x = 0; x < terrain.CellsX; x++)
                ore[y * terrain.CellsX + x] = land.Resources[land.VertexIndex(x, y)];
        }

        return new ResourceField(terrain.CellsX, terrain.CellsY, ore);
    }
    /// <summary>Lists level ids available in the installation (campaign "!â€¦", skirmish "_Skirmishâ€¦").</summary>
    public static IEnumerable<string> AvailableLevels() =>
        GameAssets.RequireFiles().List("levels\\", ".lnd").Select(e => System.IO.Path.GetFileNameWithoutExtension(e.Name));

    /// <summary>MIS heading (256/turn, clockwise from north) â†’ simulation binary angle (0 = +X east, clockwise).</summary>
    public static int SimHeading(int misHeading) => ((misHeading - 64) * 256) & 0xFFFF;

    private static float GodotYaw(int misHeading) => -BinaryAngle.ToRadians(SimHeading(misHeading));

    private static Vector3 CellCenter(TerrainGrid terrain, int x, int y)
    {
        // Average of the cell's corners: objects rest on the cell, not on one vertex.
        var h = (terrain.HeightAt(x, y) + terrain.HeightAt(x + 1, y) + terrain.HeightAt(x, y + 1) + terrain.HeightAt(x + 1, y + 1)) / 4f;
        return new Vector3(x + 0.5f, h, y + 0.5f);
    }

    /// <summary>Wall segments placed as scenery: passive objects with the wall bits of PassiveMask (ED 2, UCS 4, neutral 0x402).</summary>
    private static bool IsLevelWall(ParEntity? entity) =>
        entity is { Kind: ParEntityKind.Passive, Model: EarthTool.PAR.Models.Passive passive } && ((int)passive.PassiveMask & 0x6) != 0;

    private static Node3D? InstantiateEntity(string type, ParEntity? entity)
    {
        var mesh = entity?.Mesh ?? type;
        var node = GameAssets.InstantiateMesh($"meshes\\{mesh}.msh");
        if (node != null)
            node.Name = type;
        return node;
    }

    /// <summary>Underground navigation: open tunnel cells are passable, rock is not.</summary>
    private static NavGrid BuildUndergroundNav(TunnelMap tunnels)
    {
        var nav = new NavGrid(tunnels.Width, tunnels.Height, NavGrid.Blocked);
        for (var y = 0; y < tunnels.Height; y++)
        {
            for (var x = 0; x < tunnels.Width; x++)
            {
                if (tunnels.IsTunnel(x, y))
                    nav.SetTerrainCost(x, y, NavGrid.Normal);
            }
        }

        return nav;
    }

    /// <summary>
    /// Water depth (cells) every corner of a cell needs for ships. 0.25 keeps the seas of the water maps connected
    /// (Summer Bay: one sea of 9709 cells; Islands: 8375 of 8477) while ships stay off the sandy shallows.
    /// </summary>
    private const float MinShipDepth = 0.25f;

    /// <summary>
    /// The slopes (height difference across a cell, in cells) from which the original's bake turns a cell into class 7, the sand speeds
    /// (94 of 256, Earth2150.exe 0x6ABD00; steeper than 179 it is closed, here the port's own <see cref="MaxSlope"/> decides).
    /// </summary>
    private const float SlopeClassLimit = TerrainHeights.SlopeClassLimit / 256f; // the simulation derives the class again with the raw limit (SimWorld.SiteGround)

    private static NavGrid BuildNavGrid(TerrainGrid terrain, LndFile land)
    {
        float Depth(int vx, int vy) => terrain.WaterAt(vx, vy) - terrain.HeightAt(vx, vy);
        var nav = new NavGrid(terrain.CellsX, terrain.CellsY);
        for (var y = 0; y < terrain.CellsY; y++)
        {
            for (var x = 0; x < terrain.CellsX; x++)
            {
                float h0 = terrain.HeightAt(x, y), h1 = terrain.HeightAt(x + 1, y), h2 = terrain.HeightAt(x, y + 1), h3 = terrain.HeightAt(x + 1, y + 1);
                var slope = Math.Max(Math.Max(h0, h1), Math.Max(h2, h3)) - Math.Min(Math.Min(h0, h1), Math.Min(h2, h3));
                var wet = terrain.IsWet(x, y) || terrain.IsWet(x + 1, y) || terrain.IsWet(x, y + 1) || terrain.IsWet(x + 1, y + 1);
                // Water blocks ground units but carries hover units and ships; ships keep off the shallow shore cells
                // (any corner dry or barely covered: they would sit on the sand).
                nav.SetWater(x, y, wet);
                if (wet && Math.Min(Math.Min(Depth(x, y), Depth(x + 1, y)), Math.Min(Depth(x, y + 1), Depth(x + 1, y + 1))) < MinShipDepth)
                    nav.SetShallow(x, y, true);
                if (wet || slope > MaxSlope)
                    nav.SetTerrainCost(x, y, NavGrid.Blocked);
                else if (slope > MaxSlope * 0.6f)
                    nav.SetTerrainCost(x, y, 16); // steep: passable but slow and avoided
                nav.SetClass(x, y, CellClass(land, terrain, x, y, slope));
            }
        }

        return nav;
    }

    /// <summary>
    /// The class of a cell as the original's bake gives it (0x6ABD00, 0x6ABBD0), for the movement delays: the most frequent vertex
    /// material of its four corners (the terrain byte's bits 0 to 2) decides soil (0) or sand (1, materials 5 and 6); a slope of 94/256
    /// or more turns soil into 7 (sand speeds); a cell with all four corners under water is 8, or 9 where deeper than a cell; one
    /// with some is the bank, 6.
    /// </summary>
    private static byte CellClass(LndFile land, TerrainGrid terrain, int x, int y, float slope)
    {
        var corners = new[] { terrain.IsWet(x, y), terrain.IsWet(x + 1, y), terrain.IsWet(x + 1, y + 1), terrain.IsWet(x, y + 1) };
        var wet = corners.Count(c => c);
        if (wet == 4)
        {
            var depth = Math.Min(Math.Min(terrain.WaterAt(x, y) - terrain.HeightAt(x, y), terrain.WaterAt(x + 1, y) - terrain.HeightAt(x + 1, y)),
                Math.Min(terrain.WaterAt(x, y + 1) - terrain.HeightAt(x, y + 1), terrain.WaterAt(x + 1, y + 1) - terrain.HeightAt(x + 1, y + 1)));
            return depth < 1f ? NavGrid.ClassWater : NavGrid.ClassDeepWater;
        }

        if (wet > 0)
            return NavGrid.ClassBank;
        var counts = new int[8];
        foreach (var (vx, vy) in new[] { (x, y), (x + 1, y), (x + 1, y + 1), (x, y + 1) })
            counts[land.Terrain[land.VertexIndex(Math.Min(vx, land.Width - 1), Math.Min(vy, land.Height - 1))] & 7]++;
        var material = 0;
        for (var m = 1; m < 8; m++)
        {
            if (counts[m] > counts[material])
                material = m;
        }

        if (material is 5 or 6)
            return NavGrid.ClassSand;
        return slope >= SlopeClassLimit ? NavGrid.ClassSlope : NavGrid.ClassSoil;
    }

    private static readonly Dictionary<string, Simulation.Units.FootprintShape> ShapeCache = new();

    /// <summary>
    /// The cells a building takes for each of the four quarter turns: the original's footprint, i.e. the rotated 4×4
    /// occupancy masks in its MSH header (docs/formats/MSH.md, "Footprint"), read from the original mesh even when a mod
    /// replaces the model, so the simulation stays the same with and without mods. Meshes without one fall back to the
    /// bounds of the original mesh, likewise read past model overrides and never from a mod's model (local transforms only,
    /// no scene tree needed; edges shrunk slightly so models that barely touch a neighbouring cell don't block it); a mesh
    /// the original lacks gives no cells (<see cref="BoundsOffsets"/>). The rules' stats carry it
    /// (<see cref="Simulation.Units.StructureStats.Footprint"/>) and the simulation computes the cells from it.
    /// </summary>
    public static Simulation.Units.FootprintShape ShapeOf(string blueprint)
    {
        var type = blueprint.Split('#')[0].Trim();
        if (!ShapeCache.TryGetValue(type, out var shape))
        {
            var mesh = GameAssets.Rules.Find(type)?.Mesh ?? type;
            var mask = GameAssets.GetMeshInfo($"meshes\\{mesh}.msh")?.Footprint is { IsEmpty: false } m ? m : null;
            var offsets = Enumerable.Range(0, 4).Select(q => (IReadOnlyList<(int X, int Y)>)(mask?.Offsets(q * 64) ?? BoundsOffsets(type, q * 64))).ToArray();
            // The mesh's corner maps (corners past which a diagonal step stays open) and box tops (the height bands its
            // cells take from aircraft) come with its mask.
            shape = mask != null
                ? new Simulation.Units.FootprintShape(offsets, Enumerable.Range(0, 4).Select(q => (IReadOnlyList<byte>)mask.Corners(q * 64)).ToArray(),
                    Enumerable.Range(0, 4).Select(q => (IReadOnlyList<byte>)mask.Clearances(q * 64)).ToArray())
                : new Simulation.Units.FootprintShape(offsets);
            ShapeCache[type] = shape;
        }

        return shape;
    }

    /// <summary>Cells a building occupies when placed at cell (x, y) with the given MIS heading (see <see cref="ShapeOf"/>).</summary>
    public static List<(int X, int Y)> FootprintCells(string blueprint, int x, int y, int misHeading) =>
        ShapeOf(blueprint).Offsets((misHeading & 0xFF) >> 6).Select(o => (x + o.X, y + o.Y)).ToList();

    /// <summary>
    /// Fallback footprint: the cells under a model's horizontal bounds, relative to its anchor cell. Read from the original
    /// mesh only, never from a mod's model (the footprint feeds the simulation, the occupancy and the levelled ground, which
    /// must not depend on a client's mods: the network hello checks versions only); a mesh missing from the original, an
    /// original dynamic mesh (no static model) included, gives no cells: such a building takes no cell (as before this rule)
    /// and levels no ground. No shipped building gets here: all 88 building meshes have a mask.
    /// </summary>
    private static (int X, int Y)[] BoundsOffsets(string type, int misHeading)
    {
        var path = $"meshes\\{GameAssets.Rules.Find(type)?.Mesh ?? type}.msh";
        var model = GameAssets.InstantiateMesh(path, original: true);
        if (model == null)
            return [];
        var bounds = LocalBounds(model, Transform3D.Identity);
        model.Free();
        if (bounds is not { } box)
            return [];

        var basis = new Basis(Vector3.Up, GodotYaw(misHeading));
        var corners = new[] { box.Position, box.End, new Vector3(box.Position.X, 0, box.End.Z), new Vector3(box.End.X, 0, box.Position.Z) }
            .Select(p => basis * new Vector3(p.X, 0, p.Z)).ToArray();
        // Model origin is the anchor cell's centre.
        int minX = (int)MathF.Floor(corners.Min(p => p.X) + 0.5f + 0.15f), maxX = (int)MathF.Ceiling(corners.Max(p => p.X) + 0.5f - 0.15f) - 1;
        int minZ = (int)MathF.Floor(corners.Min(p => p.Z) + 0.5f + 0.15f), maxZ = (int)MathF.Ceiling(corners.Max(p => p.Z) + 0.5f - 0.15f) - 1;
        var cells = new List<(int, int)>();
        for (var dz = minZ; dz <= maxZ; dz++)
        {
            for (var dx = minX; dx <= maxX; dx++)
                cells.Add((dx, dz));
        }

        return cells.Count > 0 ? cells.ToArray() : [(0, 0)];
    }

    private static Aabb? LocalBounds(Node node, Transform3D parent)
    {
        var transform = node is Node3D n3 ? parent * n3.Transform : parent;
        Aabb? result = node is MeshInstance3D { Mesh: not null } mesh ? transform * mesh.Mesh.GetAabb() : null;
        foreach (var child in node.GetChildren())
        {
            if (LocalBounds(child, transform) is { } childBounds)
                result = result is { } r ? r.Merge(childBounds) : childBounds;
        }

        return result;
    }
}