using Earth2150.Menu;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Which water shader the levels use: the default (<c>shaders/water.gdshader</c>) or the modern one (option "Neues
/// Wasser", <c>shaders/water_modern.gdshader</c> with <c>water_modern_absorb.gdshader</c> as its first pass).
/// Test argument (after "--"): <c>--new-water=on|off</c> overrides the option for the run. Lava is never affected.
/// <see cref="TerrainRenderer"/> follows <see cref="Changed"/> and swaps the material of a loaded level live.
/// </summary>
public static class WaterStyle
{
    private static bool? _forced;

    /// <summary>Whether water uses the modern shader: the option, unless <c>--new-water=on|off</c> decides.</summary>
    public static bool Modern
    {
        get
        {
            _forced ??= OS.GetCmdlineUserArgs().Select(a => a.StartsWith("--new-water=", StringComparison.OrdinalIgnoreCase) ? a[12..] : null)
                .LastOrDefault(a => a != null) is { } value
                ? !(value.Equals("off", StringComparison.OrdinalIgnoreCase) || value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase))
                : null;
            if (_forced is { } forced)
                return forced;
            GameSettings.EnsureLoaded();
            return GameSettings.NewWater;
        }
    }

    /// <summary>Raised by <see cref="Refresh"/> (the option may have changed); renderers compare with what they show.</summary>
    public static event Action? Changed;

    /// <summary>Called when the world settings are applied (GameSettings.ApplyWorld).</summary>
    public static void Refresh() => Changed?.Invoke();
}
