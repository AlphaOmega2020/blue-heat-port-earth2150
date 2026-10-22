namespace Earth2150.Rendering;

/// <summary>
/// Quality of the remastered look of the original assets: terrain detail (shaders/terrain.gdshader), the material
/// maps generated from the original textures (<see cref="MaterialFactory"/>) and water. Set from the player's settings
/// (GameSettings.TextureQuality); terrain, water and the cached mesh materials follow <see cref="Changed"/>.
/// </summary>
public static class RenderQuality
{
    /// <summary>The original textures as they are (cheapest).</summary>
    public const int Low = 0;
    /// <summary>Generated normal/roughness maps, terrain relief and soft tile borders.</summary>
    public const int Medium = 1;
    /// <summary>Additionally bicubic terrain close-ups, a terrain detail layer and finer water.</summary>
    public const int High = 2;

    public static int Level { get; private set; } = High;

    /// <summary>Raised after <see cref="Level"/> changed.</summary>
    public static event Action? Changed;

    public static void Set(int level)
    {
        level = Math.Clamp(level, Low, High);
        if (level == Level)
            return;
        Level = level;
        Changed?.Invoke();
    }
}
