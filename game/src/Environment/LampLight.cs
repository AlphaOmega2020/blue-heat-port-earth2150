using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// The light that building lamps throw on the ground, one RGBA8 texel per terrain vertex, as the original keeps it
/// (EarthTool <c>docs/MSH_FORMAT.md</c>, "Static light runtime semantics"; the addresses that document lists are those of
/// TheMoonProject.exe, those below are Earth2150.exe's): every lamp stamps a radial pool round its terrain point,
/// <c>colour × amplitude / (d² + 1)</c> with d the distance in cells from a point one cell above the ground, dropped below
/// 0.05, over a fixed 12 × 12 vertex footprint (offsets −5..+6; the large kernel 0x617880, reached from the spot handler
/// 0x6060E0 and the omni handler 0x606FC0, which test the lit-state byte at entity+0x40: its low nibble picks the spots,
/// its high nibble the omnis). Where pools overlap each channel keeps the brighter one, it does not add up. The ground
/// drawer then adds the buffer to the vertex's light and clamps the sum to 1 (0x5BC310), so a value above 1 lights no
/// more than 1: the texels store it clamped, as the original's gamma-space factor (the terrain shader makes it linear).
/// Allocates only in the constructor.
/// </summary>
public sealed class LampLight
{
    /// <summary>The original's footprint round the lamp's cell: vertex offsets −5..+6 on both axes.</summary>
    public const int FootprintBelow = 5, FootprintAbove = 6;

    /// <summary>Below this the original drops a pool's light (exactly 0.05 is kept).</summary>
    public const float Cutoff = 0.05f;

    /// <summary>
    /// The original's amplitude factors (console variables, defaults at 0x750E4C and 0x750E54): <c>Graph.Mesh.Light.Mul</c>
    /// 1.5 for a spot's pool, <c>Graph.Mesh.Omni.Mul</c> 1 for an omni's.
    /// </summary>
    public const float SpotMul = 1.5f, OmniMul = 1f;

    private readonly byte[] _texels;
    private bool _empty = true;

    /// <param name="cellsX">Map width in cells; the texture has one more texel per row, one per vertex.</param>
    /// <param name="cellsY">Map height in cells.</param>
    public LampLight(int cellsX, int cellsY)
    {
        Width = cellsX + 1;
        Height = cellsY + 1;
        _texels = new byte[Width * Height * 4];
    }

    /// <summary>Texels per row: map cells + 1.</summary>
    public int Width { get; }

    /// <summary>Rows: map cells + 1.</summary>
    public int Height { get; }

    /// <summary>The texels, RGBA8 row by row (A unused).</summary>
    public byte[] Texels => _texels;

    /// <summary>No lamp has lit a texel since the last <see cref="Clear"/>.</summary>
    public bool Empty => _empty;

    /// <summary>
    /// Shader rect of the texture: texel (i, j) centred on vertex (i, j) at world X = i, Z = j, so
    /// <c>uv = (world.xz − rect.xy) / rect.zw</c>.
    /// </summary>
    public Vector4 Rect => new(-0.5f, -0.5f, Width, Height);

    /// <summary>Puts out every pool.</summary>
    public void Clear()
    {
        if (_empty)
            return;
        Array.Clear(_texels);
        _empty = true;
    }

    /// <summary>The light at vertex (<paramref name="x"/>, <paramref name="y"/>), 0..1 per channel.</summary>
    public Color At(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return new Color(_texels[i] / 255f, _texels[i + 1] / 255f, _texels[i + 2] / 255f);
    }

    /// <summary>
    /// The original's kernel for one lamp whose terrain point is world (<paramref name="x"/>, <paramref name="z"/>) in
    /// cells, its colour <paramref name="color"/> and its amplitude already times <see cref="SpotMul"/> or
    /// <see cref="OmniMul"/>.
    /// </summary>
    public void Stamp(float x, float z, Color color, float amplitude)
    {
        if (!(amplitude > 0f) || !float.IsFinite(x) || !float.IsFinite(z))
            return;
        // Fixed point as the original works: 256 per cell, the footprint round the cell the point is in.
        var fx = (int)MathF.Floor(x * 256f);
        var fz = (int)MathF.Floor(z * 256f);
        int cx = fx >> 8, cz = fz >> 8;
        int x0 = Math.Max(cx - FootprintBelow, 0), x1 = Math.Min(cx + FootprintAbove, Width - 1);
        int z0 = Math.Max(cz - FootprintBelow, 0), z1 = Math.Min(cz + FootprintAbove, Height - 1);
        for (var vz = z0; vz <= z1; vz++)
        {
            for (var vx = x0; vx <= x1; vx++)
            {
                var attenuation = Attenuation(fx - (vx << 8), fz - (vz << 8), amplitude);
                if (attenuation <= 0f)
                    continue;
                var i = (vz * Width + vx) * 4;
                Keep(i, color.R * attenuation);
                Keep(i + 1, color.G * attenuation);
                Keep(i + 2, color.B * attenuation);
            }
        }
    }

    /// <summary>
    /// <c>amplitude / (d² + 1)</c>, d = (largest + middle / 2 + smallest / 4) / 256 of |dx|, |dy| and the constant 256 (one cell
    /// above the ground), 0 below <see cref="Cutoff"/>. Deltas in 1/256 cell.
    /// </summary>
    public static float Attenuation(int dx, int dy, float amplitude)
    {
        int a = Math.Abs(dx), b = Math.Abs(dy), c = 256;
        // Sort descending: a ≥ b ≥ c.
        if (a < b)
            (a, b) = (b, a);
        if (b < c)
            (b, c) = (c, b);
        if (a < b)
            (a, b) = (b, a);
        var d = (a + b / 2 + c / 4) / 256f; // integer halves and quarters, as the original's fixed point
        var attenuation = amplitude / (d * d + 1f);
        return attenuation < Cutoff ? 0f : attenuation;
    }

    private void Keep(int i, float value)
    {
        var level = (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
        if (level > _texels[i])
        {
            _texels[i] = level;
            _empty = false;
        }
    }
}
