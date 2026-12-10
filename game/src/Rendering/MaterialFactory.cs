using Godot;

namespace Earth2150.Rendering;

public static class MaterialFactory
{
    /// <summary>Maps derived from one original texture (see <see cref="TextureMaps"/>), shared by all its frames.</summary>
    public sealed record DerivedMaps(Texture2D Normal, Texture2D Orm);

    /// <summary>
    /// Physically based stand-in for the original fixed-function material: the diffuse texture is reused as albedo,
    /// and textures with cut-out alpha are alpha-tested (with alpha to coverage, which smooths their edges under MSAA).
    /// <see cref="ApplyMaps"/> adds the maps derived from the texture. Replacement assets bring their own materials,
    /// except on their side-colour surfaces (<see cref="UnitComposer.ApplyPlayer"/>).
    /// </summary>
    public static StandardMaterial3D CreateMeshMaterial(string name, Texture2D? albedo, Image.AlphaMode alpha)
    {
        var material = new StandardMaterial3D
        {
            ResourceName = name,
            AlbedoTexture = albedo,
            AlbedoColor = albedo == null ? new Color(0.8f, 0.2f, 0.8f) : Colors.White,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            Roughness = 0.8f,
            Metallic = 0.05f,
            CullMode = BaseMaterial3D.CullModeEnum.Back,
        };

        switch (alpha)
        {
            case Image.AlphaMode.Bit:
                material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                material.AlphaScissorThreshold = 0.5f;
                material.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage;
                material.AlphaAntialiasingEdge = 0.3f;
                material.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                break;
            case Image.AlphaMode.Blend:
                material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
                material.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                break;
        }

        return material;
    }

    /// <summary>
    /// Switches a mesh material between the original look (<paramref name="maps"/> null or <see cref="RenderQuality.Low"/>)
    /// and the remastered one: derived normal map, roughness/metal/occlusion per texel, and a faint rim light that
    /// separates units from the ground.
    /// </summary>
    public static void ApplyMaps(StandardMaterial3D material, DerivedMaps? maps, int quality)
    {
        var on = maps != null && quality >= RenderQuality.Medium;
        material.SetMeta(MapsMeta, on);
        material.NormalEnabled = on;
        material.NormalTexture = on ? maps!.Normal : null;
        material.NormalScale = 1f;
        material.RoughnessTexture = on ? maps!.Orm : null;
        material.RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Green;
        material.Roughness = on ? 1f : 0.8f;
        material.MetallicTexture = on ? maps!.Orm : null;
        material.MetallicTextureChannel = BaseMaterial3D.TextureChannel.Blue;
        material.Metallic = on ? 1f : 0.05f;
        material.MetallicSpecular = 0.5f;
        material.AOEnabled = on;
        material.AOTexture = on ? maps!.Orm : null;
        material.AOTextureChannel = BaseMaterial3D.TextureChannel.Red;
        material.AOLightAffect = 0.15f;
        material.RimEnabled = on;
        material.Rim = 0.2f;
        material.RimTint = 0.5f;
        ApplyWetness(material, Wetness);
    }

    private const string MapsMeta = "e2150_derived_maps";

    /// <summary>Current wetness 0..1 (rain, see <see cref="ApplyWetness"/>).</summary>
    public static float Wetness { get; private set; }

    /// <summary>
    /// Wet look of a mesh material (0 dry .. 1 soaked): darker and glossier, so units and buildings shine in the rain
    /// like the wet ground. Textured materials only; the dry values are the ones <see cref="ApplyMaps"/> sets.
    /// </summary>
    public static void ApplyWetness(StandardMaterial3D material, float wetness)
    {
        if (material.AlbedoTexture == null)
            return;
        var mapped = material.HasMeta(MapsMeta) && material.GetMeta(MapsMeta).AsBool();
        material.Roughness = (mapped ? 1f : 0.8f) * (1f - 0.45f * wetness);
        var shade = 1f - 0.18f * wetness;
        material.AlbedoColor = new Color(shade, shade, shade);
    }

    /// <summary>Sets <see cref="Wetness"/> (quantized, so materials change only in visible steps); true if it changed.</summary>
    public static bool SetWetness(float wetness)
    {
        var quantized = Mathf.Round(Mathf.Clamp(wetness, 0f, 1f) * 32f) / 32f;
        if (Mathf.IsEqualApprox(quantized, Wetness))
            return false;
        Wetness = quantized;
        return true;
    }
}
