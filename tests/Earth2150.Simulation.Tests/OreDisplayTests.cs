using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The ore deposits' presentation rules (game/src/World/OreDisplay.cs, linked): the original's glint size per cell, what
/// the local player is shown under the fog of war, and the mine catchment the placement ghost shows, checked against
/// the simulation's own mining.
/// </summary>
public class OreDisplayTests
{
    private const int Size = 40;

    [Fact]
    public void Glint_size_follows_the_cells_ore_like_the_original()
    {
        // Earth2150.exe 2.9: u = 0.5 ± 32 / (ore + 16) at the cell's edges, so the 64-texel texture spans (ore + 16) / 64 cells.
        Assert.Equal(0f, OreGlint.TextureCells(0));
        Assert.Equal(21f / 64f, OreGlint.TextureCells(5), 5);
        Assert.Equal(1f, OreGlint.TextureCells(48), 5);
        Assert.Equal(271f / 64f, OreGlint.TextureCells(255), 5);
        Assert.Equal(0f, OreGlint.EdgeUv(48), 5);
        Assert.Equal(0.5f - 32f / 271f, OreGlint.EdgeUv(255), 5);
        Assert.Equal(1f / OreGlint.TextureCells(100), 1f - 2f * OreGlint.EdgeUv(100), 4);

        // More ore, a bigger glint: a speck at 5, about a tenth of a cell at 48, most of the cell at 255.
        var previous = 0f;
        for (var ore = 5; ore <= 255; ore += 5)
        {
            var radius = OreGlint.GlintRadius(ore);
            Assert.True(radius > previous, $"ore {ore}");
            previous = radius;
        }

        Assert.InRange(OreGlint.GlintRadius(5), 0.02f, 0.04f);
        Assert.InRange(OreGlint.GlintRadius(255), 0.35f, 0.5f);

        // The original minimap marks cells with more than 112.
        Assert.False(OreGlint.OnMinimap(112));
        Assert.True(OreGlint.OnMinimap(113));
    }

    [Fact]
    public void Player_sees_no_ore_unexplored_live_ore_in_sight_and_the_last_seen_ore_out_of_sight()
    {
        var ore = new int[Size * Size];
        ore[10 * Size + 12] = 255; // next to the scout
        ore[30 * Size + 30] = 200; // far away, unexplored
        var world = new SimWorld(new NavGrid(Size, Size), seed: 5, new ResourceField(Size, Size, ore));
        var scout = world.SpawnUnit("SCOUT", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 100, SightRadius = 5, Speed = Fix.FromInt(3) });
        world.Step();

        var memory = new OreMemory(world.Resources);
        var shown = new byte[Size * Size];
        bool Update(bool fog = true)
        {
            memory.Observe(world.Resources, world.Vision.VisibleMasks, 1);
            return memory.Fill(shown, world.Resources, world.Vision.VisibleMasks, world.Vision.ExploredMasks, 1, fog);
        }

        Assert.Equal(2, memory.Cells.Length);
        Assert.True(Update());
        Assert.Equal(255, shown[10 * Size + 12]);
        Assert.Equal(0, shown[30 * Size + 30]); // unexplored: nothing, although there is ore

        // Mined in sight: shown as it is now.
        world.Resources.Take(12, 10, 0, 100);
        Assert.True(Update());
        Assert.Equal(155, shown[10 * Size + 12]);

        // The scout leaves: the field is explored but out of sight, and what is mined there now stays unseen.
        world.Issue(new MoveCommand(1, [scout.Id], 30, 25));
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond && !world.IsCellVisible(1, 30, 30); i++)
            world.Step();
        Assert.False(world.IsCellVisible(1, 12, 10));
        Assert.True(world.IsExplored(1, 12, 10));
        world.Resources.Take(12, 10, 0, 100);
        Update();
        Assert.Equal(155, shown[10 * Size + 12]);
        Assert.Equal(200, shown[30 * Size + 30]); // now in sight

        // Without fog of war: everything live.
        Update(fog: false);
        Assert.Equal(55, shown[10 * Size + 12]);

        // Back in sight: the field shows what is left; a mined-out cell shows nothing.
        world.Resources.Take(30, 30, 0, 200); // mined out while in sight
        Update();
        Assert.Equal(0, shown[30 * Size + 30]);
        world.Issue(new MoveCommand(1, [scout.Id], 11, 10));
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond && !world.IsCellVisible(1, 12, 10); i++)
            world.Step();
        Update();
        Assert.Equal(55, shown[10 * Size + 12]);
        Assert.Equal(0, shown[30 * Size + 30]);
        Assert.False(Update()); // nothing changed since
    }

    [Theory]
    [InlineData(StructureRole.Mine)]
    [InlineData(StructureRole.MiningRefinery)]
    public void Catchment_is_the_square_of_cells_the_simulation_mines(StructureRole role)
    {
        // A 15 × 15 field of 4 ore per cell around (20, 20); a mine (or LC mining refinery) at (20, 20) takes everything
        // within its catchment (49 cells, 196 ore) and nothing outside it.
        var ore = new int[Size * Size];
        for (var y = 13; y <= 27; y++)
        {
            for (var x = 13; x <= 27; x++)
                ore[y * Size + x] = 4;
        }

        var world = new SimWorld(new NavGrid(Size, Size), seed: 5, new ResourceField(Size, Size, ore));
        var cells = MineCatchment.Cells(20, 20, Size, Size).ToHashSet();
        Assert.Equal(49, cells.Count);
        Assert.Equal(49, MineCatchment.CellCount(20, 20, Size, Size));
        Assert.All(cells, c => Assert.True(System.Math.Abs(c.X - 20) <= 3 && System.Math.Abs(c.Y - 20) <= 3));
        Assert.Equal(196, MineCatchment.Ore((x, y) => world.Resources[x, y], 20, 20, Size, Size));
        // A mine fills 5 containers from 196 ore (the last one part-filled), at 500 CR each; an LC refinery pays per ore.
        Assert.Equal(role == StructureRole.Mine ? 2500 : 2450, MineCatchment.Credits(role, 196));

        var stats = new UnitStats { MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats { Role = role, TicksPerContainer = 2, Storage = 10 } };
        Assert.True(MineCatchment.Applies(stats.Structure));
        world.SpawnStructure("MINE", 1, (20, 20), 0, stats, [(20, 20), (21, 20), (20, 21), (21, 21)]);
        for (var i = 0; i < 400; i++)
            world.Step();

        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var expected = cells.Contains((x, y)) ? 0 : ore[y * Size + x];
                Assert.True(expected == world.Resources[x, y], $"cell ({x}, {y}): {world.Resources[x, y]}, expected {expected}");
            }
        }

        // Clipped at the map's edge; other buildings have none.
        Assert.Equal(16, MineCatchment.Cells(0, 0, Size, Size).Count());
        Assert.Equal(16, MineCatchment.CellCount(0, 0, Size, Size));
        Assert.Equal(20, MineCatchment.CellCount(Size - 2, 0, Size, Size));
        Assert.False(MineCatchment.Applies(new StructureStats { Role = StructureRole.Refinery }));
        Assert.False(MineCatchment.Applies(null));
        Assert.Equal(0, MineCatchment.Credits(StructureRole.Mine, 0));
    }
}
