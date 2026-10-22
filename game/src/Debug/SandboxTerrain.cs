using Earth2150.Formats.Lnd;

namespace Earth2150.Debug;

/// <summary>Generated rolling terrain using original tiles, for testing before original levels load.</summary>
public static class SandboxTerrain
{
    public static TerrainGrid Create(int cells, int tileSet = 2)
    {
        var vertices = cells + 1;
        var heights = new float[vertices * vertices];
        for (var y = 0; y < vertices; y++)
        {
            for (var x = 0; x < vertices; x++)
            {
                heights[y * vertices + x] =
                    1.6f * MathF.Sin(x * 0.11f) * MathF.Cos(y * 0.09f) +
                    0.7f * MathF.Sin(x * 0.31f + y * 0.17f) +
                    3.5f * MathF.Exp(-((x - 70f) * (x - 70f) + (y - 25f) * (y - 25f)) / 120f);
            }
        }

        var random = new Random(7);
        var tiles = new ushort[cells * cells];
        var orientation = new byte[cells * cells];
        for (var i = 0; i < tiles.Length; i++)
        {
            tiles[i] = (ushort)random.Next(0, 8);
            orientation[i] = (byte)random.Next(0, 4);
        }

        return new TerrainGrid
        {
            VerticesX = vertices,
            VerticesY = vertices,
            Heights = heights,
            Tiles = tiles,
            TileOrientation = orientation,
            TileSet = tileSet,
            WaterLevel = -1.2f,
        };
    }
}
