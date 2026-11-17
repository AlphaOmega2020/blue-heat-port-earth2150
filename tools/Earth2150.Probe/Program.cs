using Earth2150.Formats;
using Earth2150.Formats.Msh;
using Earth2150.Formats.Tex;
using Earth2150.Formats.Wd;
using Earth2150.Probe;
using EarthTool.MSH.Assets;

// Usage: Earth2150.Probe <command> [args]   (game dir from EARTH2150_DIR or auto-detected)
//   summary                 archive and file-type counts
//   msh                     decode every .msh, report failures
//   tex                     decode every .tex, report flag combinations
//   png <path> <out.png> [frame] [mip]

var gameDir = GameInstall.Find() ?? throw new InvalidOperationException("Earth 2150 installation not found; set EARTH2150_DIR.");
using var fs = GameFileSystem.Mount(gameDir);
var command = args.Length > 0 ? args[0] : "summary";

switch (command)
{
    case "summary":
        Console.WriteLine($"Game: {gameDir}");
        foreach (var a in fs.Archives)
            Console.WriteLine($"  {Path.GetFileName(a.Path),-16} {a.Entries.Count,5} entries");
        foreach (var g in fs.Paths.GroupBy(p => Path.GetExtension(p)).OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {g.Key,-6} {g.Count(),5}");
        break;

    case "msh":
    {
        int ok = 0, failed = 0, staticCount = 0, dynamicCount = 0;
        long vertices = 0, triangles = 0, windingAlongNormal = 0, windingAgainstNormal = 0;
        var failures = new List<string>();
        foreach (var entry in fs.List("meshes\\", ".msh"))
        {
            var result = MeshDecoder.Decode(entry.Archive.ReadFramed(entry));
            if (!result.Succeeded || result.Value is null)
            {
                failed++;
                failures.Add($"{entry.Name}: {string.Join("; ", result.Diagnostics.Select(d => d.ToString()))}");
                continue;
            }

            ok++;
            if (result.Value is StaticMeshAsset s)
            {
                staticCount++;
                vertices += s.StaticRenderObjectSequence.Sum(o => o.RenderVertices.Count);
                triangles += s.StaticRenderObjectSequence.Sum(o => o.Triangles.Count);
                foreach (var o in s.StaticRenderObjectSequence)
                {
                    foreach (var t in o.Triangles)
                    {
                        var (a, b, c) = (o.RenderVertices[t.Vertex0], o.RenderVertices[t.Vertex1], o.RenderVertices[t.Vertex2]);
                        var face = System.Numerics.Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                        var dot = System.Numerics.Vector3.Dot(face, a.Normal + b.Normal + c.Normal);
                        if (dot > 1e-9f) windingAlongNormal++;
                        else if (dot < -1e-9f) windingAgainstNormal++;
                    }
                }
            }
            else
            {
                dynamicCount++;
            }
        }

        Console.WriteLine($"MSH decoded {ok}, failed {failed} (static {staticCount}, dynamic {dynamicCount}); {vertices} verts, {triangles} tris total");
        Console.WriteLine($"Winding (game space, right-hand cross product): along normal {windingAlongNormal}, against normal {windingAgainstNormal}");
        foreach (var f in failures.Take(25))
            Console.WriteLine("  FAIL " + f);
        break;
    }

    case "tex":
    {
        int ok = 0, failed = 0;
        var combos = new Dictionary<string, int>();
        foreach (var entry in fs.Paths.Where(p => p.EndsWith(".tex")).Select(p => fs.Find(p)!))
        {
            try
            {
                var tex = TexFile.Parse(entry.Read());
                var f0 = tex.Frames[0];
                var key = $"{tex.Flags} / frame {f0.Flags} x{tex.Frames.Count}";
                combos[key] = combos.GetValueOrDefault(key) + 1;
                ok++;
            }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine($"  FAIL {entry.Name}: {e.Message}");
            }
        }

        Console.WriteLine($"TEX decoded {ok}, failed {failed}");
        foreach (var (k, v) in combos.OrderByDescending(kv => kv.Value))
            Console.WriteLine($"  {v,4}  {k}");
        break;
    }

    case "mshinfo":
    {
        var result = MeshDecoder.Decode(fs.ReadFramed(args[1]));
        if (result.Value is not StaticMeshAsset mesh)
        {
            Console.WriteLine($"{args[1]}: {(result.Value?.Kind.ToString() ?? "failed")}");
            break;
        }

        void Dump(StaticSourceObject node, int depth)
        {
            Console.WriteLine($"{new string(' ', depth * 2)}[source object: {node.StaticRenderObjects.Count} render objects, {node.Children.Count} children]");
            foreach (var o in node.StaticRenderObjects)
            {
                var tex = System.Text.Encoding.ASCII.GetString(o.TexturePathBytes.ToArray());
                var min = new System.Numerics.Vector3(float.MaxValue);
                var max = new System.Numerics.Vector3(float.MinValue);
                foreach (var v in o.RenderVertices)
                {
                    min = System.Numerics.Vector3.Min(min, v.Position);
                    max = System.Numerics.Vector3.Max(max, v.Position);
                }

                Console.WriteLine($"{new string(' ', depth * 2)}- '{tex}' flags=0x{o.ObjectFlags:X} verts={o.RenderVertices.Count} tris={o.Triangles.Count} " +
                                  $"pivot={o.Pivot} anim={o.AnimationClassValue} tracks(s/t/m)={o.AnimationTracks.ScaleFrames.Count}/{o.AnimationTracks.TranslationFrames.Count}/{o.AnimationTracks.Matrices.Count} " +
                                  $"bounds={min}..{max}");
            }

            foreach (var child in node.Children)
                Dump(child, depth + 1);
        }

        Dump(mesh.RootSourceObject, 0);

        var table = mesh.CommonBaseHeader.AttachmentTable.ToArray();
        for (var i = 0; i < table.Length / 8; i++)
        {
            var x = BitConverter.ToInt16(table, i * 8);
            if (x == short.MinValue)
                continue;
            var y = BitConverter.ToInt16(table, i * 8 + 2);
            var z = BitConverter.ToInt16(table, i * 8 + 4);
            Console.WriteLine($"  attachment[{i}] = ({x / 256f:0.###}, {-y / 256f:0.###}, {z / 256f:0.###}) heading={table[i * 8 + 6]} halfRange={table[i * 8 + 7]}");
        }

        var cannons = mesh.CommonBaseHeader.CannonRenderPositions.ToArray();
        for (var i = 0; i + 12 <= cannons.Length; i += 12)
            Console.WriteLine($"  cannon[{i / 12}] = ({BitConverter.ToSingle(cannons, i):0.###}, {BitConverter.ToSingle(cannons, i + 4):0.###}, {BitConverter.ToSingle(cannons, i + 8):0.###})");
        break;
    }

    case "par":
    {
        // par [KIND|CATEGORY] : list entities with key economy fields
        var rules = Earth2150.Formats.Par.ParDatabase.Load(fs);
        var filter = args.Length > 1 ? args[1] : "";
        foreach (var e in rules.Entities.Where(e => filter == "" || e.Kind.ToString().Equals(filter, StringComparison.OrdinalIgnoreCase) || e.Category.ToString().Equals(filter, StringComparison.OrdinalIgnoreCase)))
        {
            var extra = e.Model switch
            {
                EarthTool.PAR.Models.Building b => $"type={b.BuildingType} tab={b.BuildingTabType} power={b.PowerLevel} needPower={b.NeedPower} io={b.ResourceInputOutput} tickPerContainer={b.TickPerContainer} container={b.ContainerId} smelt={b.ContainerSmeltingTicks} perTransport={b.ResourcesPerTransport} transporter={b.TransporterId} cannons={b.InitCannonId1},{b.InitCannonId2} tunnel={b.BuildingTunnelNumber}",
                EarthTool.PAR.Models.Harvester h => $"containers={h.ContainerCount} ticksPerContainer={h.TicksPerContainer}",
                EarthTool.PAR.Models.ContainerTransporter c => $"down={c.AnimContainerDownStart}..{c.AnimContainerDownEnd} up={c.AnimContainerUpStart}..{c.AnimContainerUpEnd}",
                EarthTool.PAR.Models.Builder bu => $"wall={bu.WallId} bridge={bu.BridgeId} road={bu.RoadBuildTime} flat={bu.FlatBuildTime} trench={bu.TrenchBuildTime} tunnel={bu.TunnelNumber} tunnelTime={bu.TunnelBuildTime}",
                _ => "",
            };
            Console.WriteLine($"{e.Faction,-7} {e.Kind,-22} {e.Name,-16} mesh={e.Mesh} hp={e.HitPoints} cost={e.Cost} time={e.BuildTime} {extra}");
        }

        break;
    }

    case "transport": // transport: the two-world campaign's rules (landing zones, transport bases, space ports, transporters)
    {
        var rules = Earth2150.Formats.Par.ParDatabase.Load(fs);
        foreach (var e in rules.Entities)
        {
            var line = e.Model switch
            {
                EarthTool.PAR.Models.UnitTransporter t => $"units={t.UnitsCount} docking={t.DockingHeight} speed={t.VehicleSpeed} anim={t.VerticalVehicleAnimationType} load={t.AnimLoadingStartStart}-{t.AnimLoadingEndEnd} unload={t.AnimUnloadingStartStart}-{t.AnimUnloadingEndEnd}",
                EarthTool.PAR.Models.ResourceTransporter r => $"kind={r.ResourceVehicleType} speed={r.VehicleSpeed} anim={r.VerticalVehicleAnimationType} stop={r.AnimatedTransporterStop} videoPer={r.ShowVideoPerTransportersCount} orbitalTotal={r.TotalOrbitalMoney}",
                EarthTool.PAR.Models.Building b when b.BuildingType is EarthTool.PAR.Enums.BuildingType.TransportCenter or EarthTool.PAR.Enums.BuildingType.SpaceStation
                    or EarthTool.PAR.Enums.BuildingType.ResourceTransportBase or EarthTool.PAR.Enums.BuildingType.MinningResourceTransportBase =>
                    $"type={b.BuildingType} perTransport={b.ResourcesPerTransport} transporter={b.TransporterId} container={b.ContainerId} io={b.ResourceInputOutput}",
                _ => null,
            };
            if (line != null)
                Console.WriteLine($"{e.Faction,-7} {e.Kind,-20} {e.Name,-10} cost={e.Cost} hp={e.HitPoints} {line}");
        }

        break;
    }

    case "mshanim": // mshanim <path> [frames]: animation classes and per-part track motion
        MshAnim.Dump(fs, args[1], args.Length > 2 && args[2] == "frames");
        break;

    case "mshanimscan": // mshanimscan [prefix]: animation lengths and moving parts per class for every static mesh
        MshAnim.Scan(fs, args.Length > 1 ? args[1] : "");
        break;

    case "mshanimfeet": // mshanimfeet <path> <class>: per-frame model-space position of each leaf part's lowest point
        MshAnimFeet.Run(fs, args[1], int.Parse(args[2]));
        break;

    case "footprints": // footprints [mesh|ENTITY]: MSH 4x4 occupancy footprints of the buildings, checked against geometry and levels
        Footprints.Run(fs, args.Length > 1 ? args[1] : "");
        break;

    case "parmove": // parmove: movement delays and ObjectType flags of every vehicle-like entity
        foreach (var e in Earth2150.Formats.Par.ParDatabase.Load(fs).Entities.Where(e => e.Movement != null))
            Console.WriteLine($"{e.Name,-14} {e.Kind,-20} mesh={e.Mesh,-10} {e.Movement}");
        break;

    case "research":
    {
        var rules = Earth2150.Formats.Par.ParDatabase.Load(fs);
        foreach (var faction in new[] { Earth2150.Formats.Par.ParFaction.ED, Earth2150.Formats.Par.ParFaction.UCS, Earth2150.Formats.Par.ParFaction.LC })
        {
            var buildable = rules.Entities.Where(e => e.Faction == faction && e.Category is Earth2150.Formats.Par.ParCategory.Unit or Earth2150.Formats.Par.ParCategory.Building or Earth2150.Formats.Par.ParCategory.Weapon).ToList();
            var free = buildable.Where(e => e.RequiredResearch.Count == 0).Select(e => e.Name).ToList();
            Console.WriteLine($"{faction}: {buildable.Count} units/buildings/weapons, {free.Count} need no research: {string.Join(" ", free.Take(40))}");
        }

        foreach (var r in rules.Research.Take(int.Parse(args.Length > 1 ? args[1] : "25")))
            Console.WriteLine($"  research {r.Id} {r.Faction} '{r.Name}' type={r.Type} cost={r.SkirmishCost}/{r.CampaignCost} time={r.SkirmishTime}/{r.CampaignTime} requires=[{string.Join(",", r.RequiredResearch)}]{(r.IsSelfReferencing ? " (gate)" : "")}");
        break;
    }

    case "parmesh": // parmesh <mesh>: entities using a mesh, with their kind and a few weapon fields
        foreach (var e in Earth2150.Formats.Par.ParDatabase.Load(fs).Entities.Where(e => e.MeshNames.Any(m => m.Equals(args[1], StringComparison.OrdinalIgnoreCase))))
            Console.WriteLine($"{e.Name,-14} {e.Kind,-20} {e.Model?.GetType().Name} ammo={e.Ammo} range={e.RangeOfFire}");
        break;

    case "levels":
    {
        // Parse every level (LND + MIS + auto-tiling) and cross-check sizes and resources.
        int ok = 0, failed = 0;
        var tileSets = new Dictionary<int, Earth2150.Formats.Lnd.TileSet>();
        foreach (var entry in fs.List("levels\\", ".lnd"))
        {
            var level = Path.GetFileNameWithoutExtension(entry.Name);
            try
            {
                var lnd = Earth2150.Formats.Lnd.LndFile.Load(fs, level);
                var mis = Earth2150.Formats.Mis.MisFile.Load(fs, level);
                if (!tileSets.TryGetValue(lnd.TileSet, out var tiles))
                    tileSets[lnd.TileSet] = tiles = Earth2150.Formats.Lnd.TileSet.Load(fs, lnd.TileSet);
                var grid = Earth2150.Formats.Lnd.LevelTerrain.Build(lnd, tiles);
                var resources = lnd.Resources.Sum(b => (long)b);
                var problems = new List<string>();
                if (mis.Width != lnd.Width || mis.Height != lnd.Height) problems.Add("size mismatch");
                if (resources != mis.TotalResources) problems.Add($"resources {resources} != {mis.TotalResources}");
                if (problems.Count > 0) throw new InvalidDataException(string.Join(", ", problems));
                ok++;
                Console.WriteLine($"  {level,-14} v{lnd.Version} {lnd.Width}x{lnd.Height} set {lnd.TileSet + 1} wet={grid.WaterLevels != null} " +
                                  $"players={mis.Players.Count(p => p.Active)} objects={mis.Objects.Count} bridges={mis.Bridges.Count} '{lnd.Name}'");
            }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine($"  FAIL {level}: {e.Message}");
            }
        }

        Console.WriteLine($"Levels OK {ok}, failed {failed}");
        break;
    }

    case "png":
    {
        var tex = TexFile.Parse(fs.Read(args[1]));
        var frame = tex.Frames[args.Length > 3 ? int.Parse(args[3]) : 0];
        var mip = args.Length > 4 ? int.Parse(args[4]) : 0;
        Png.Write(args[2], Math.Max(frame.Width >> mip, 1), Math.Max(frame.Height >> mip, 1), frame.Mips[mip]);
        Console.WriteLine($"{args[1]}: {tex.Frames.Count} frames, {frame.Width}x{frame.Height}, {frame.Mips.Count} mips -> {args[2]}");
        break;
    }

    default:
        Console.Error.WriteLine($"Unknown command '{command}'.");
        return 1;
}

return 0;

