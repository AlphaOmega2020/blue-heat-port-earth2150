using Earth2150.Formats;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Msh;
using Earth2150.Formats.Par;
using Earth2150.Formats.Wd;
using EarthTool.MSH.Assets;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// Building footprints are the MSH header's rotated 4×4 occupancy masks (docs/formats/MSH.md, "Footprint"): the decoding
/// and its heading rotation, and on the real data the checks that verified it (every building has one, factory doors
/// open next to it, and across all levels no placed unit stands on a placed building's cell and no two buildings overlap).
/// </summary>
public class FootprintTests(ITestOutputHelper output)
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

    private static readonly Dictionary<string, StaticMeshAsset?> Meshes = new(StringComparer.OrdinalIgnoreCase);

    private static StaticMeshAsset? Mesh(GameFileSystem fs, string name)
    {
        lock (Meshes)
        {
            if (!Meshes.TryGetValue(name, out var mesh))
            {
                mesh = fs.Find($"meshes\\{name}.msh") is { } entry ? MeshDecoder.Decode(entry.Archive.ReadFramed(entry)).Value as StaticMeshAsset : null;
                Meshes[name] = mesh;
            }

            return mesh;
        }
    }

    [Fact]
    public void DescriptorsTurnWithTheHeading()
    {
        // EDBMI (ED mine): an L of five cells, the transporters' landing pad in the notch at (2, 1).
        var mine = MeshFootprint.FromDescriptors(0xEC00, [0x360008CC, 0x0500EC00, 0xCA003310, 0xFE000037]);
        (int, int)[] east = [(0, 0), (1, 0), (2, 0), (0, 1), (1, 1)];
        Assert.Equal(east.Order(), mine.Offsets(64).Order());
        // North (heading 0) turns (x, y) to (y, -x), south to (-y, x), west to (-x, -y): the anchor cell stays put.
        Assert.Equal(east.Select(c => (c.Item2, -c.Item1)).Order(), mine.Offsets(0).Order());
        Assert.Equal(east.Select(c => (-c.Item2, c.Item1)).Order(), mine.Offsets(128).Order());
        Assert.Equal(east.Select(c => (-c.Item1, -c.Item2)).Order(), mine.Offsets(192).Order());
        // Buckets are heading >> 6.
        Assert.Equal(mine.Offsets(64).Order(), mine.Offsets(127).Order());
        Assert.Equal(["###.", "##..", "....", "...."], mine.Grid());
    }

    [Fact]
    public void BoxTopsTurnWithTheirCells()
    {
        // EDBMI's descriptors with a different box top on each native slot p (row y, column x: p = 4y + x): 384 + 64 (p + 1),
        // i.e. a clearance of p + 1 bands. Turned, every cell keeps the box top of the native cell it came from (0x419E80).
        int[] heights = [.. Enumerable.Range(0, 16).Select(p => 384 + 64 * (p + 1))];
        var mine = MeshFootprint.FromDescriptors(0xEC00, [0x360008CC, 0x0500EC00, 0xCA003310, 0xFE000037], heights);
        (int X, int Y)[] east = [(0, 0), (1, 0), (2, 0), (0, 1), (1, 1)];
        var turns = new Func<(int X, int Y), (int, int)>[] { c => (c.Y, -c.X), c => c, c => (-c.Y, c.X), c => (-c.X, -c.Y) };
        for (var q = 0; q < 4; q++)
        {
            var offsets = mine.Offsets(q * 64);
            var clearances = mine.Clearances(q * 64);
            Assert.Equal(offsets.Length, clearances.Length);
            foreach (var native in east)
                Assert.Equal(4 * native.Y + native.X + 1, clearances[Array.IndexOf(offsets, turns[q](native))]);
        }

        // No band up to 1.5 cells, then one per 64 started.
        Assert.Equal([0, 0, 1, 1, 2, 15], new[] { 0, 384, 385, 448, 449, 5000 }.Select(MeshFootprint.Clearance).Select(c => (int)c));
    }

    [Fact]
    public void OnlyFourBuildingsReachAboveTheCruisingBand()
    {
        if (!TryGame(out var game))
            return;
        // Clearance 4 or more takes band 3, the lowest an aircraft cruising in band 4 holds: LC's solar plant and battery, and ED's
        // large tunnel entrance with its copula. LC's solar plant (two cells facing east): the second one, at any heading.
        var tall = game.Rules.Entities.Where(e => e.Category == ParCategory.Building && e.Mesh != null && Mesh(game.Fs, e.Mesh) is { } mesh &&
                                                  MeshFootprint.From(mesh.CommonBaseHeader).Clearances(64).Any(c => c >= 4))
            .Select(e => e.Mesh!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["EDBBEN2", "EDBEN2", "LCBBA", "LCBPP"], tall);
        var solar = MeshFootprint.From(Mesh(game.Fs, "LCBPP")!.CommonBaseHeader);
        foreach (var heading in new[] { 0, 64, 128, 192 })
            Assert.Equal([(byte)0, (byte)4], solar.Clearances(heading).Order());
    }

    [Fact]
    public void CornerMapsKeepThePassedCornersOfTowersAndLcBuildingsOpenAndTheRestShut()
    {
        if (!TryGame(out var game))
            return;
        // The ED defence tower (one cell): all four corners open, whatever its heading. The ED power plant (two cells): none.
        var tower = MeshFootprint.From(Mesh(game.Fs, "EDBST")!.CommonBaseHeader);
        foreach (var heading in new[] { 0, 64, 128, 192 })
            Assert.Equal([(byte)15], tower.Corners(heading));
        var plant = MeshFootprint.From(Mesh(game.Fs, "EDBPP")!.CommonBaseHeader);
        Assert.Equal([(byte)0, (byte)0], plant.Corners(64));
        // The LC factory (3 × 3 facing east): the north-east corner of the cell at (2, 0) and the south-east one of the cell at (2, 2).
        var factory = MeshFootprint.From(Mesh(game.Fs, "LCBBF")!.CommonBaseHeader);
        Assert.Equal(factory.Offsets(64).Length, factory.Corners(64).Length);
        Assert.Equal(2, factory.Corners(64)[Array.IndexOf(factory.Offsets(64), (2, 0))]);
        Assert.Equal(4, factory.Corners(64)[Array.IndexOf(factory.Offsets(64), (2, 2))]);

        // About a quarter of the buildings keep some corner open.
        var withOpen = game.Rules.Entities.Count(e => e.Category == ParCategory.Building && e.Mesh != null && Mesh(game.Fs, e.Mesh) is { } mesh &&
                                                      Enumerable.Range(0, 4).Any(q => MeshFootprint.From(mesh.CommonBaseHeader).Corners(q * 64).Any(c => c != 0)));
        output.WriteLine($"{withOpen} buildings keep a corner open");
        Assert.InRange(withOpen, 15, 40);
    }

    [Fact]
    public void EveryBuildingHasAFootprintAndFactoriesOpenNextToIt()
    {
        if (!TryGame(out var game))
            return;
        int buildings = 0, doors = 0;
        foreach (var entity in game.Rules.Entities.Where(e => e.Category == ParCategory.Building && e.Mesh != null))
        {
            if (Mesh(game.Fs, entity.Mesh!) is not { } mesh)
                continue; // LC's dynamic-mesh buildings
            buildings++;
            var footprint = MeshFootprint.From(mesh.CommonBaseHeader);
            Assert.False(footprint.IsEmpty, entity.Name);
            // The serialized native-heading descriptor reproduces the raw box mask.
            Assert.Equal(footprint.PresenceMask & 0xFFFF, footprint.Descriptors[1] & 0xFFFF);

            // The MV slot (where a produced unit drives to) lies just outside the footprint.
            var table = mesh.CommonBaseHeader.AttachmentTable.ToArray();
            const int move = 47;
            var x = BitConverter.ToInt16(table, move * 8);
            if (x == short.MinValue)
                continue;
            var door = ((int)MathF.Round(x / 256f), (int)MathF.Round(BitConverter.ToInt16(table, move * 8 + 2) / 256f));
            var cells = footprint.Offsets(64);
            Assert.DoesNotContain(door, cells);
            Assert.Contains(cells, c => Math.Max(Math.Abs(c.X - door.Item1), Math.Abs(c.Y - door.Item2)) == 1);
            doors++;
        }

        output.WriteLine($"{buildings} building meshes, {doors} doors");
        Assert.True(buildings >= 80);
        Assert.True(doors >= 10);
    }

    /// <summary>
    /// The cells the plan marks next to a building (docs/roadmap/interface.md, "Building placement"): the exit (MV) of
    /// bases, factories, shipyards, teleporters and tunnel entrances, a landing zone's pad (LN), and the loading points
    /// (TR1, TR2) of the buildings that take or hand over containers. All of them lie next to the footprint, outside it,
    /// and none on a half cell, so rounding the model offset (RulesAdapter.SlotOf) gives the original's cell
    /// ((anchor · 256 + 128 + turned offset) / 256, rounded down) at every heading.
    /// </summary>
    [Fact]
    public void ServiceSlotsLieNextToTheFootprint()
    {
        if (!TryGame(out var game))
            return;
        var expected = new Dictionary<string, (int X, int Y)[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["EDBFA"] = [(2, 1)], ["EDBBA"] = [(2, 1)], ["UCSBFA"] = [(2, 0)], ["UCSBBA"] = [(2, 1)], ["UCSBTE"] = [(2, 1)],
            ["LCBBF"] = [(3, 1)], ["EDBWB"] = [(3, 1)], ["UCSBWB"] = [(3, 1)], ["EDBEN1"] = [(1, 0)], ["UCSBEN1"] = [(1, 0)],
            ["EDBLZ"] = [(1, 0)], ["UCSBLZ"] = [(1, 0)], ["LCBLZ"] = [(1, 0)],
            ["EDBMI"] = [(2, 1), (2, -1)], ["EDBRE"] = [(2, 1), (2, -1)], ["EDBTC"] = [(2, 1), (2, -1)],
            ["UCSBRF"] = [(2, 1)], ["UCSBTB"] = [(2, 1)], ["LCBMR"] = [], ["LCBSR"] = [],
        };
        var found = new Dictionary<string, (int X, int Y)[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in game.Rules.Entities.Where(e => e.Category == ParCategory.Building && e.Mesh != null))
        {
            if (entity.Model is not EarthTool.PAR.Models.Building b || Mesh(game.Fs, entity.Mesh!) is not { } mesh)
                continue;
            var type = b.BuildingType.ToString();
            int[] slots = type switch
            {
                "Base" or "Factory" or "WaterBase" or "MinningResourceTransportBase" or "Teleport" or "TunnelEntrance" => [47],
                "TransportCenter" => [48],
                "Mine" or "Refinery" or "ResourceTransportBase" or "Recycler" or "MinningRefinery" when ((int)b.ResourceInputOutput & 0x31) != 0 => [20, 21],
                _ => [],
            };
            var table = mesh.CommonBaseHeader.AttachmentTable.ToArray();
            var cells = MeshFootprint.From(mesh.CommonBaseHeader).Offsets(64);
            var service = new List<(int X, int Y)>();
            foreach (var slot in slots)
            {
                short x = BitConverter.ToInt16(table, slot * 8), y = BitConverter.ToInt16(table, slot * 8 + 2);
                if (x == short.MinValue)
                    continue;
                Assert.True(Math.Abs(x % 256) != 128 && Math.Abs(y % 256) != 128, $"{entity.Name} slot {slot} on a half cell: {x}, {y}");
                var cell = ((int)MathF.Round(x / 256f), (int)MathF.Round(y / 256f));
                Assert.DoesNotContain(cell, cells);
                Assert.Contains(cells, c => Math.Max(Math.Abs(c.X - cell.Item1), Math.Abs(c.Y - cell.Item2)) == 1);
                service.Add(cell);
            }

            found[entity.Mesh!] = [.. service];
        }

        foreach (var (mesh, cells) in expected)
        {
            Assert.True(found.TryGetValue(mesh, out var actual), mesh);
            Assert.Equal(cells, actual);
            output.WriteLine($"{mesh}: {string.Join(" ", cells)}");
        }
    }

    [Fact]
    public void PlacedUnitsAndBuildingsKeepOffEachOthersCells()
    {
        if (!TryGame(out var game))
            return;
        int levels = 0, buildings = 0, units = 0;
        var conflicts = new List<string>();
        foreach (var entry in game.Fs.List("levels\\", ".mis"))
        {
            var level = Path.GetFileNameWithoutExtension(entry.Name);
            var mission = MisFile.Load(game.Fs, level);
            levels++;
            var owner = new Dictionary<(int, int, int), MisObject>();
            foreach (var obj in mission.Objects)
            {
                var entity = game.Rules.Find(obj.Type);
                if (entity?.Category != ParCategory.Building && !obj.IsBuilding)
                    continue;
                if (Mesh(game.Fs, entity?.Mesh ?? obj.Type) is not { } mesh)
                    continue;
                buildings++;
                foreach (var (dx, dy) in MeshFootprint.From(mesh.CommonBaseHeader).Offsets(obj.Heading))
                {
                    var cell = (obj.X + dx, obj.Y + dy, obj.Layer);
                    // A few levels place the same object twice on one cell (editor leftovers): not an overlap.
                    if (owner.TryGetValue(cell, out var other) && !(other.Type == obj.Type && other.X == obj.X && other.Y == obj.Y))
                        conflicts.Add($"{level}: {obj.Type}@{obj.X},{obj.Y} overlaps {other.Type}@{other.X},{other.Y}");
                    owner.TryAdd(cell, obj);
                }
            }

            foreach (var obj in mission.Objects.Where(o => game.Rules.Find(o.Type)?.Category == ParCategory.Unit))
            {
                units++;
                if (owner.TryGetValue((obj.X, obj.Y, obj.Layer), out var building))
                    conflicts.Add($"{level}: unit {obj.Type}@{obj.X},{obj.Y} on {building.Type}@{building.X},{building.Y}");
            }
        }

        output.WriteLine($"{levels} levels, {buildings} buildings, {units} units");
        Assert.True(levels >= 100);
        Assert.Empty(conflicts);
    }
}
