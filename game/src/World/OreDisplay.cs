using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Units;

namespace Earth2150.World;

/// <summary>
/// The original's ore glint (console variable <c>Graph.Resources</c>, on by default; <c>Textures\resource.tex</c>),
/// read from Earth2150.exe 2.9 (docs/ROADMAP.md, "Ore deposits"): every renderer draws, after a terrain cell with ore,
/// the glint texture over that cell's own quad with texture coordinates 0.5 ± 32 / (ore + 16), clamped. The 64-texel
/// texture therefore spans (ore + 16) / 64 cells, centred on the cell: a speck on a cell with 5 ore, the cell's width at
/// 48, a large soft glow at 255. It does not move or blink, shrinks as the cell is mined and is gone when the cell is
/// empty. The terrain shader does the same per pixel (<c>shaders/ore_glints.gdshaderinc</c>). Godot-free (tests).
/// </summary>
public static class OreGlint
{
    /// <summary>Texels of resource.tex's glint from its centre to where it fades out (alpha below about 10 %).</summary>
    public const float GlintTexels = 6f;

    /// <summary>
    /// The original minimap (<c>WorldMap.Flags</c> bit 8, set by default) draws cells with more ore than this in the ore
    /// colour of <c>Interface\Legend.tex</c> (its last ore entry, white).
    /// </summary>
    public const int MinimapThreshold = 112;

    /// <summary>Cells the glint texture spans on a cell with this much ore (0 without ore).</summary>
    public static float TextureCells(int ore) => ore <= 0 ? 0f : (ore + 16) / 64f;

    /// <summary>The texture coordinate at the cell's west (north) edge, 0.5 − 32 / (ore + 16); the east (south) edge mirrors it.</summary>
    public static float EdgeUv(int ore) => 0.5f - 32f / (Math.Max(ore, 0) + 16);

    /// <summary>Radius of the visible glint in cells (0 without ore); beyond half a cell it is cut at the cell's edge.</summary>
    public static float GlintRadius(int ore) => TextureCells(ore) * GlintTexels / 64f;

    /// <summary>Whether the original minimap marks the cell.</summary>
    public static bool OnMinimap(int ore) => ore > MinimapThreshold;
}

/// <summary>
/// The ore a player knows of, per cell, for the presentation (glints, minimap, the mine placement's catchment): the
/// live amount where the player sees the cell now, the amount seen there last where it is explored but out of sight,
/// nothing where it is unexplored; with fog of war off, everything live. Ore never appears on a cell that had none,
/// so only the cells with ore at the start are tracked. The original drew the live ore on every explored cell (its
/// terrain had no "out of sight" state); the port keeps the last seen amount like its other fog rules (buildings, the
/// computer players' ore memory), so mining behind the fog is not given away. Godot-free.
/// </summary>
public sealed class OreMemory
{
    private readonly int[] _cells;
    private readonly byte[] _known;

    public int Width { get; }
    public int Height { get; }

    /// <summary>Starts from the field as it is now (a level's start, or a loaded game).</summary>
    public OreMemory(ResourceField field)
    {
        Width = field.Width;
        Height = field.Height;
        _known = new byte[Width * Height];
        var cells = new List<int>();
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var ore = field[x, y];
                if (ore <= 0)
                    continue;
                cells.Add(y * Width + x);
                _known[y * Width + x] = Clamp(ore);
            }
        }

        _cells = cells.ToArray();
    }

    /// <summary>Cells that can hold ore (row-major indices).</summary>
    public ReadOnlySpan<int> Cells => _cells;

    /// <summary>The amount last seen on a cell (or the start's amount if it was never in sight).</summary>
    public int Known(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height ? _known[y * Width + x] : 0;

    /// <summary>Remembers the live amount of every cell the player sees now (bit <paramref name="player"/> of the visible masks).</summary>
    public void Observe(ResourceField live, ReadOnlySpan<ushort> visible, int player)
    {
        if (!Simulation.Vision.VisionGrid.IsPlayer(player))
            return;
        var bit = 1 << player;
        foreach (var i in _cells)
        {
            if ((visible[i] & bit) != 0)
                _known[i] = Clamp(live[i % Width, i / Width]);
        }
    }

    /// <summary>
    /// Writes what the player is shown per cell into <paramref name="shown"/> (row-major, 0 = nothing): with
    /// <paramref name="fog"/> the visibility rule above, without it the live amounts. Returns whether anything changed.
    /// </summary>
    public bool Fill(Span<byte> shown, ResourceField live, ReadOnlySpan<ushort> visible, ReadOnlySpan<ushort> explored, int player, bool fog)
    {
        fog &= Simulation.Vision.VisionGrid.IsPlayer(player);
        var bit = fog ? 1 << player : 0;
        var changed = false;
        foreach (var i in _cells)
        {
            byte value;
            if (!fog || (visible[i] & bit) != 0)
                value = Clamp(live[i % Width, i / Width]);
            else
                value = (explored[i] & bit) != 0 ? _known[i] : (byte)0;
            if (shown[i] == value)
                continue;
            shown[i] = value;
            changed = true;
        }

        return changed;
    }

    private static byte Clamp(int ore) => (byte)Math.Clamp(ore, 0, 255);
}

/// <summary>
/// Where a mine (ED) or an LC mining refinery takes its ore from: every cell within <see cref="SimWorld.MineRadius"/>
/// (3) of the building's anchor cell, a 7 × 7 square clipped to the map, as in the simulation (ResourceField.Take /
/// HasAny) and in the original (Earth2150.exe 2.9: the mine's ore search and its "%d Rohstoffe" sum both scan x ± 3,
/// y ± 3 around the building's cell; the ED tutorial: "die Rohstoffe innerhalb eines Bereiches von 2 Feldern", two
/// fields beyond the mine's body). The placement ghost shows it (port: the original showed no catchment). Godot-free.
/// </summary>
public static class MineCatchment
{
    public const int Radius = SimWorld.MineRadius;

    /// <summary>Whether a building takes ore from the ground around it.</summary>
    public static bool Applies(StructureStats? structure) =>
        structure?.Role is StructureRole.Mine or StructureRole.MiningRefinery;

    /// <summary>The catchment's cells around anchor (x, y), row by row, inside a map of the given size.</summary>
    public static IEnumerable<(int X, int Y)> Cells(int x, int y, int width, int height)
    {
        for (var cy = Math.Max(y - Radius, 0); cy <= Math.Min(y + Radius, height - 1); cy++)
        {
            for (var cx = Math.Max(x - Radius, 0); cx <= Math.Min(x + Radius, width - 1); cx++)
                yield return (cx, cy);
        }
    }

    /// <summary>How many cells <see cref="Cells"/> gives (49 away from the map's edge).</summary>
    public static int CellCount(int x, int y, int width, int height) =>
        Math.Max(Math.Min(x + Radius, width - 1) - Math.Max(x - Radius, 0) + 1, 0) *
        Math.Max(Math.Min(y + Radius, height - 1) - Math.Max(y - Radius, 0) + 1, 0);

    /// <summary>The ore within reach of anchor (x, y), counted with <paramref name="ore"/> (for the player: the ore they know of).</summary>
    public static int Ore(Func<int, int, int> ore, int x, int y, int width, int height)
    {
        var sum = 0;
        foreach (var (cx, cy) in Cells(x, y, width, height))
            sum += Math.Max(ore(cx, cy), 0);
        return sum;
    }

    /// <summary>
    /// Credits the building would make from <paramref name="ore"/> units on its own: a mine fills a container from up to
    /// <see cref="SimWorld.OrePerContainer"/> ore and each container pays <see cref="SimWorld.CreditsPerContainer"/>, so the
    /// last part-filled one counts whole (the original's mine label rounds the same way); an LC mining refinery pays for
    /// the ore it takes.
    /// </summary>
    public static int Credits(StructureRole role, int ore) => ore <= 0 ? 0 : role == StructureRole.MiningRefinery
        ? (int)((long)ore * SimWorld.CreditsPerContainer / SimWorld.OrePerContainer)
        : (ore + SimWorld.OrePerContainer - 1) / SimWorld.OrePerContainer * SimWorld.CreditsPerContainer;
}
