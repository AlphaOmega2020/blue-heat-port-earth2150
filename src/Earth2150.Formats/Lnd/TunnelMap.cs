namespace Earth2150.Formats.Lnd;

/// <summary>
/// The underground layer of a level: the LND <c>tunnel</c> plane per cell (cell (x, y) takes vertex (x, y), like the
/// resources plane). 0x00..0x3F are open tunnel cells whose value is a <c>Tunnels.atd</c> profile id (families of 4:
/// <c>id &gt;&gt; 2</c>), 0x40 is solid rock and 0x41 rock that builders cannot dig through (the editor's "Felsen
/// setzen"). See docs/formats/LND.md §2.6.
/// </summary>
public sealed class TunnelMap
{
    public const byte SolidRock = 0x40;
    public const byte HardRock = 0x41;

    /// <summary>Floor height of the underground layer in world units (the engine's constant support height 0x0800 / 256).</summary>
    public const float FloorHeight = 8f;

    private readonly byte[] _cells;

    public int Width { get; }
    public int Height { get; }

    /// <summary>Number of open tunnel cells.</summary>
    public int TunnelCells { get; private set; }

    public TunnelMap(int width, int height, byte[] cells)
    {
        if (cells.Length != width * height)
            throw new ArgumentException("Tunnel plane size does not match the map.", nameof(cells));
        Width = width;
        Height = height;
        _cells = cells;
        TunnelCells = cells.Count(v => (v & SolidRock) == 0);
    }

    /// <summary>
    /// The level's underground cells ((W-1) × (H-1), matching the terrain cells). <c>!112</c> stores its whole interior
    /// as tunnel id 0 (editor leftover, no underground objects): a plane in which every open cell is id 0 and open cells
    /// cover most of the map is treated as solid rock.
    /// </summary>
    public static TunnelMap FromLand(LndFile land)
    {
        int width = land.Width - 1, height = land.Height - 1;
        var cells = new byte[width * height];
        var open = 0;
        var allZero = true;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = land.Tunnel[land.VertexIndex(x, y)];
                cells[y * width + x] = value;
                if ((value & SolidRock) != 0)
                    continue;
                open++;
                allZero &= value == 0;
            }
        }

        if (allZero && open > cells.Length / 2)
            Array.Fill(cells, SolidRock);
        return new TunnelMap(width, height, cells);
    }

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    /// <summary>Raw plane value (solid rock outside the map).</summary>
    public byte ValueAt(int x, int y) => InBounds(x, y) ? _cells[y * Width + x] : SolidRock;

    public bool IsTunnel(int x, int y) => (ValueAt(x, y) & SolidRock) == 0;

    /// <summary>Tunnel profile id 0..63 of an open cell, or -1 for rock.</summary>
    public int TunnelId(int x, int y)
    {
        var value = ValueAt(x, y);
        return (value & SolidRock) == 0 ? value & 0x3F : -1;
    }

    /// <summary>Rock that cannot be dug (0x41).</summary>
    public bool IsHardRock(int x, int y) => ValueAt(x, y) == HardRock;

    /// <summary>Row-major copy of the plane (one value per cell).</summary>
    public byte[] CopyCells() => _cells.ToArray();

    /// <summary>Changes a cell (a builder dug a tunnel); returns whether it changed.</summary>
    public bool Set(int x, int y, byte value)
    {
        if (!InBounds(x, y) || _cells[y * Width + x] == value)
            return false;
        var wasOpen = (_cells[y * Width + x] & SolidRock) == 0;
        _cells[y * Width + x] = value;
        TunnelCells += ((value & SolidRock) == 0 ? 1 : 0) - (wasOpen ? 1 : 0);
        return true;
    }
}
