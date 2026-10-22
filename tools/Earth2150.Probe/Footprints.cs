using System.Numerics;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Msh;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using EarthTool.MSH.Assets;

namespace Earth2150.Probe;

/// <summary>
/// footprints [mesh|ENTITY]: the MSH 4×4 occupancy footprints (docs/formats/MSH.md, "Footprint") of every building,
/// checked against the mesh geometry and the factory door slot, then against every level (buildings overlapping each
/// other, units placed on occupied cells).
/// </summary>
public static class Footprints
{
    private const int MoveSlot = 47; // MV: where a produced unit drives to, in front of the door

    /// <summary>
    /// Decodings compared by the level check: the serialized descriptors, and deliberately wrong alternatives that show
    /// the check discriminates (rotation sense swapped, north-south mirrored, axes transposed, the filled bounding box).
    /// </summary>
    private static readonly string[] Variants = ["descriptors", "rotation-swapped", "mirrored", "transposed", "filled-box"];

    private static (int X, int Y)[] Offsets(MeshFootprint fp, int heading, int variant)
    {
        // Rotation sense swapped: north (bucket 0) and south (bucket 2) trade places, east and west stay.
        var turned = variant == 1 && MeshFootprint.Bucket(heading) is 0 or 2 ? (heading + 128) & 0xFF : heading;
        var cells = fp.Offsets(turned);
        if (variant == 2 || variant == 3)
        {
            var native = fp.Offsets(64);
            var local = variant == 2 ? native.Select(c => (c.X, -c.Y)) : native.Select(c => (X: c.Y, Y: c.X));
            // Turn the altered native shape like the game turns footprints (north: (x, y) -> (y, -x), ...).
            cells = local.Select(c => MeshFootprint.Bucket(heading) switch
            {
                0 => (c.Item2, -c.Item1),
                1 => c,
                2 => (-c.Item2, c.Item1),
                _ => (-c.Item1, -c.Item2),
            }).ToArray();
        }
        else if (variant == 4 && cells.Length > 0)
        {
            int x0 = cells.Min(c => c.X), x1 = cells.Max(c => c.X), y0 = cells.Min(c => c.Y), y1 = cells.Max(c => c.Y);
            cells = (from y in Enumerable.Range(y0, y1 - y0 + 1) from x in Enumerable.Range(x0, x1 - x0 + 1) select (x, y)).ToArray();
        }

        return cells;
    }

    public static void Run(GameFileSystem fs, string filter)
    {
        var rules = ParDatabase.Load(fs);
        var cache = new Dictionary<string, (MeshFootprint? Footprint, StaticMeshAsset? Mesh)>(StringComparer.OrdinalIgnoreCase);

        (MeshFootprint? Footprint, StaticMeshAsset? Mesh) Load(string mesh)
        {
            if (cache.TryGetValue(mesh, out var hit))
                return hit;
            hit = (null, null);
            if (fs.Find($"meshes\\{mesh}.msh") is { } entry && MeshDecoder.Decode(entry.Archive.ReadFramed(entry)).Value is StaticMeshAsset asset)
                hit = (MeshFootprint.From(asset.CommonBaseHeader), asset);
            return cache[mesh] = hit;
        }

        // ---- per building entity
        int buildings = 0, empty = 0, maskMismatch = 0, boundsMismatch = 0, boundsExact = 0, doors = 0, doorsInside = 0, doorsAway = 0;
        foreach (var e in rules.Entities.Where(e => e.Category == ParCategory.Building && e.Mesh != null))
        {
            if (filter != "" && !e.Name.Equals(filter, StringComparison.OrdinalIgnoreCase) && !e.Mesh!.Equals(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            var (fp, mesh) = Load(e.Mesh!);
            if (fp == null || mesh == null)
            {
                Console.WriteLine($"{e.Faction,-7} {e.Name,-12} mesh={e.Mesh}: not a static mesh");
                continue;
            }

            buildings++;
            var notes = new List<string>();
            if (fp.IsEmpty)
            {
                empty++;
                notes.Add("EMPTY");
            }

            // Raw mask (logical bit i = physical slot 15 - i) against the native descriptor (bit j = physical slot 15 - j).
            if ((fp.Descriptors[1] & 0xFFFF) != (fp.PresenceMask & 0xFFFF))
            {
                maskMismatch++;
                notes.Add($"mask {fp.PresenceMask:X4} != q1 {fp.Descriptors[1] & 0xFFFF:X4}");
            }

            // Geometry bounds in game space (decoded Y is negated): the footprint's cells should cover them (origin = centre of
            // the anchor cell, cells reach ±0.5 around their centres).
            var (min, max) = Bounds(mesh);
            var cells = fp.Offsets(64);
            if (cells.Length > 0)
            {
                int cMin = cells.Min(c => c.X), cMax = cells.Max(c => c.X), rMin = cells.Min(c => c.Y), rMax = cells.Max(c => c.Y);
                // Cells the body's bounds reach into (ignoring overhangs below 0.3 of a cell).
                int bxMin = (int)MathF.Floor(min.X + 0.5f + 0.3f), bxMax = (int)MathF.Ceiling(max.X + 0.5f - 0.3f) - 1;
                int byMin = (int)MathF.Floor(min.Y + 0.5f + 0.3f), byMax = (int)MathF.Ceiling(max.Y + 0.5f - 0.3f) - 1;
                var fits = bxMin >= cMin - 1 && bxMax <= cMax + 1 && byMin >= rMin - 1 && byMax <= rMax + 1;
                var swapped = bxMin >= rMin - 1 && bxMax <= rMax + 1 && byMin >= cMin - 1 && byMax <= cMax + 1;
                notes.Add($"cells x {cMin}..{cMax} y {rMin}..{rMax}, body x {bxMin}..{bxMax} y {byMin}..{byMax}");
                if (bxMin == cMin && bxMax == cMax && byMin == rMin && byMax == rMax)
                    boundsExact++;
                if (!fits)
                {
                    boundsMismatch++;
                    notes.Add(swapped ? "BODY OUTSIDE (fits swapped)" : "BODY OUTSIDE");
                }
            }

            // Factory door: the MV slot should be just outside the footprint.
            var table = mesh.CommonBaseHeader.AttachmentTable.ToArray();
            var mvX = BitConverter.ToInt16(table, MoveSlot * 8);
            if (mvX != short.MinValue && cells.Length > 0)
            {
                var mv = (X: (int)MathF.Round(mvX / 256f), Y: (int)MathF.Round(BitConverter.ToInt16(table, MoveSlot * 8 + 2) / 256f));
                var inside = cells.Contains(mv);
                var gap = cells.Min(c => Math.Max(Math.Abs(c.X - mv.X), Math.Abs(c.Y - mv.Y)));
                notes.Add($"MV ({mv.X},{mv.Y}){(inside ? " INSIDE" : gap > 1 ? $" {gap} away" : " next to it")}");
                doors++;
                if (inside) doorsInside++;
                else if (gap > 1) doorsAway++;
            }

            var heights = string.Join(",", Enumerable.Range(0, 16).Where(p => (fp.Descriptors[1] & (1u << (15 - p))) != 0).Select(p => fp.Heights[p]));
            var role = e.Model is EarthTool.PAR.Models.Building b ? b.BuildingType.ToString() : "";
            Console.WriteLine($"{e.Faction,-7} {e.Name,-12} {role,-22} mesh={e.Mesh,-10} grid={string.Join("/", fp.Grid())} " +
                              $"d=[{string.Join(" ", fp.Descriptors.Select(d => d.ToString("X8")))}] h=[{heights}] {string.Join("; ", notes)}");
        }

        Console.WriteLine($"FOOTPRINT buildings={buildings} empty={empty} maskMismatch={maskMismatch} bodyExact={boundsExact} bodyOutside={boundsMismatch} " +
                          $"doors={doors} doorsInside={doorsInside} doorsAway={doorsAway}");
        if (filter != "")
            return;

        // ---- headings used by placed buildings, and the levels cross-check
        for (var variant = 0; variant < Variants.Length; variant++)
            CheckLevels(fs, rules, Load, variant, verbose: variant == 0);
    }

    private static void CheckLevels(GameFileSystem fs, ParDatabase rules, Func<string, (MeshFootprint? Footprint, StaticMeshAsset? Mesh)> Load, int variant, bool verbose)
    {
        var headings = new Dictionary<int, int>();
        int levels = 0, overlapCells = 0, duplicates = 0, unitsOnBuildings = 0, placedUnits = 0, placedBuildings = 0, noFootprint = 0;
        var unitHits = new Dictionary<string, int>();
        foreach (var entry in fs.List("levels\\", ".lnd"))
        {
            var level = Path.GetFileNameWithoutExtension(entry.Name);
            MisFile mis;
            try
            {
                mis = MisFile.Load(fs, level);
            }
            catch
            {
                continue;
            }

            levels++;
            var owner = new Dictionary<(int, int, int), (MisObject Obj, ParEntity? Entity)>();
            foreach (var obj in mis.Objects)
            {
                var entity = rules.Find(obj.Type);
                if (entity?.Category != ParCategory.Building && !obj.IsBuilding)
                    continue;
                var meshName = entity?.Mesh ?? obj.Type;
                var (fp, _) = Load(meshName);
                if (fp == null || fp.IsEmpty)
                {
                    noFootprint++;
                    continue;
                }

                placedBuildings++;
                headings[obj.Heading & 0xFF] = headings.GetValueOrDefault(obj.Heading & 0xFF) + 1;
                foreach (var (dx, dy) in Offsets(fp, obj.Heading, variant))
                {
                    var key = (obj.X + dx, obj.Y + dy, obj.Layer);
                    if (owner.TryGetValue(key, out var other))
                    {
                        overlapCells++;
                        if (other.Obj == obj || (other.Obj.X == obj.X && other.Obj.Y == obj.Y && other.Obj.Type == obj.Type))
                            duplicates++;
                        if (verbose)
                            Console.WriteLine($"  {level}: {obj.Type}@{obj.X},{obj.Y} h{obj.Heading} overlaps {other.Obj.Type}@{other.Obj.X},{other.Obj.Y} " +
                                          $"h{other.Obj.Heading} at {key.Item1},{key.Item2}");
                    }
                    else
                    {
                        owner[key] = (obj, entity);
                    }
                }
            }

            foreach (var obj in mis.Objects)
            {
                if (rules.Find(obj.Type) is not { Category: ParCategory.Unit } unit)
                    continue;
                placedUnits++;
                if (!owner.TryGetValue((obj.X, obj.Y, obj.Layer), out var b))
                    continue;
                unitsOnBuildings++;
                var k = $"{unit.Kind} on {b.Obj.Type}";
                unitHits[k] = unitHits.GetValueOrDefault(k) + 1;
                if (verbose)
                    Console.WriteLine($"  {level}: unit {obj.Type} ({unit.Kind}) @{obj.X},{obj.Y} on {b.Obj.Type}@{b.Obj.X},{b.Obj.Y} h{b.Obj.Heading}");
            }
        }

        Console.WriteLine($"LEVELS {Variants[variant]}: levels={levels} buildings={placedBuildings} withoutFootprint={noFootprint} " +
                          $"overlapCells={overlapCells} (same object placed twice: {duplicates}) units={placedUnits} unitsOnBuildings={unitsOnBuildings}");
        if (verbose)
            Console.WriteLine("  headings: " + string.Join(" ", headings.OrderBy(h => h.Key).Select(h => $"{h.Key}:{h.Value}")));
        foreach (var (k, v) in unitHits.OrderByDescending(kv => kv.Value))
            Console.WriteLine($"  {v,4} {k}");
    }

    /// <summary>Bounds of a mesh's geometry in game space (X east, Y south), parts offset by their pivots.</summary>
    private static (Vector3 Min, Vector3 Max) Bounds(StaticMeshAsset mesh)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        void Visit(StaticSourceObject node, Vector3 offset, bool root)
        {
            var origin = offset;
            if (!root && node.StaticRenderObjects.Count > 0)
                origin += node.StaticRenderObjects[0].Pivot;
            foreach (var o in node.StaticRenderObjects)
            {
                foreach (var v in o.RenderVertices)
                {
                    var p = v.Position + origin;
                    var game = new Vector3(p.X, -p.Y, p.Z);
                    min = Vector3.Min(min, game);
                    max = Vector3.Max(max, game);
                }
            }

            foreach (var child in node.Children)
                Visit(child, origin, false);
        }

        Visit(mesh.RootSourceObject, Vector3.Zero, true);
        return (min, max);
    }
}
