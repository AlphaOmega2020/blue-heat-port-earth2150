using Earth2150.World;
using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// Full-screen pass (<c>shaders/weather_pass.gdshader</c>) for cloud shadows, atmospheric ground fog, fog banks, dust,
/// ash haze and visible clouds. Drawn after the scene and right after the fog of war (render priority 99 vs 98), so it
/// covers terrain, water beds, units, buildings, any outer terrain and the fog of war alike (clouds drift over unexplored
/// land) and reveals nothing hidden (it reads no vision, and units out of sight are not drawn).
/// </summary>
public partial class WeatherPass : MeshInstance3D
{
    public ShaderMaterial Material { get; private set; } = null!;

    public override void _Ready()
    {
        Material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/weather_pass.gdshader"), RenderPriority = 99 };
        Mesh = new QuadMesh { Size = new Vector2(2, 2) };
        MaterialOverride = Material;
        CastShadow = ShadowCastingSetting.Off;
        ExtraCullMargin = 16384;
        IgnoreOcclusionCulling = true;
        Layers = 1;
    }

    /// <summary>Shown above ground only, and only while it has something to draw.</summary>
    public void SetActive(bool active) => Visible = active && !LayerView.IsUnderground;
}
