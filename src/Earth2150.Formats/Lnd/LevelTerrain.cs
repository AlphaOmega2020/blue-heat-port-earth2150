namespace Earth2150.Formats.Lnd;

/// <summary>Builds the engine-neutral <see cref="TerrainGrid"/> of an original level.</summary>
public static class LevelTerrain
{
    public static TerrainGrid Build(LndFile lnd, TileSet tiles)
    {
        int w = lnd.Width, h = lnd.Height, cellsX = w - 1, cellsY = h - 1;
        var heights = new float[w * h];
        var water = new float[w * h];
        var hasWater = false;
        for (var i = 0; i < heights.Length; i++)
        {
            heights[i] = lnd.Heights[i] / 256f;
            var level = lnd.Water[i] & 0x1FFF;
            water[i] = level / 256f;
            hasWater |= level > lnd.Heights[i];
        }

        var tileIndex = new ushort[cellsX * cellsY];
        var orientation = new byte[cellsX * cellsY];
        var diagonals = new byte[cellsX * cellsY];
        for (var y = 0; y < cellsY; y++)
        {
            for (var x = 0; x < cellsX; x++)
            {
                int T(int vx, int vy) => lnd.Terrain[vy * w + vx] & 7;
                var flags = lnd.Terrain[y * w + x];
                var pick = tiles.Pick(T(x, y + 1), T(x + 1, y + 1), T(x + 1, y), T(x, y), (flags & 0x08) != 0, Hash(x, y));
                var c = y * cellsX + x;
                tileIndex[c] = (ushort)pick.Tile;
                orientation[c] = TileSet.ShaderOrientation(pick.Perm);
                diagonals[c] = (byte)((flags & 0x80) != 0 ? 1 : 0);
            }
        }

        return new TerrainGrid
        {
            VerticesX = w,
            VerticesY = h,
            Heights = heights,
            Tiles = tileIndex,
            TileOrientation = orientation,
            Diagonals = diagonals,
            TileSet = lnd.TileSet + 1,
            Margin = lnd.Margin,
            WaterLevels = hasWater ? water : null,
        };
    }

    private static int Hash(int x, int y)
    {
        unchecked
        {
            var h = x * 73856093 ^ y * 19349663;
            h ^= h >> 13;
            return h * 0x5bd1e995;
        }
    }
}
