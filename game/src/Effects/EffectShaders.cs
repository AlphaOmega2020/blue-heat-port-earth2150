using Godot;

namespace Earth2150.Effects;

/// <summary>Primitive families of the original dynamic renderer.</summary>
public enum EffectShaderKind
{
    /// <summary>Camera-facing or flat rectangle sampling a sprite-sheet cell (Explosion, Smoke, FlatExplosion, ...).</summary>
    Sprite,

    /// <summary>Same as <see cref="Sprite"/> but every value is derived per particle from INSTANCE_CUSTOM.y (GPUParticles3D).</summary>
    SpriteParticles,

    /// <summary>Static mesh with an effect texture layer (ScaleableObject, Sphere).</summary>
    Mesh,

    /// <summary>Camera-facing ribbon along a centerline (Laser, LaserWall, ElectricalCannon, Lightning).</summary>
    Beam,
}

/// <summary>
/// Shader sources for the effect primitives. All are unshaded and never write depth (like the original, which disabled
/// depth writes around every dynamic primitive). Additive records use <c>blend_add</c> (source × alpha + destination)
/// with fog disabled so the fog colour is not added; the others use alpha blending. Sprites and meshes fade softly where
/// they intersect opaque geometry (soft particles via the depth texture).
/// </summary>
public static class EffectShaders
{
    private static readonly Dictionary<(EffectShaderKind, bool), Shader> Cache = new();

    public static Shader Get(EffectShaderKind kind, bool additive)
    {
        if (Cache.TryGetValue((kind, additive), out var shader))
            return shader;

        var blend = additive ? "blend_add, fog_disabled" : "blend_mix";
        var code = kind switch
        {
            EffectShaderKind.Sprite => SpriteCode,
            EffectShaderKind.SpriteParticles => "#define PARTICLES\n" + SpriteCode,
            EffectShaderKind.Mesh => MeshCode,
            _ => BeamCode,
        };
        shader = new Shader { Code = code.Replace("BLEND_MODE", blend).Replace("SOFT_FUNCTION", SoftFunction) };
        Cache[(kind, additive)] = shader;
        return shader;
    }

    public static ShaderMaterial CreateMaterial(EffectShaderKind kind, bool additive, EffectTexture texture)
    {
        var material = new ShaderMaterial { Shader = Get(kind, additive) };
        material.SetShaderParameter(P.Tex, texture.Array);
        material.SetShaderParameter(P.Texel, new Vector2(0.5f / texture.Width, 0.5f / texture.Height));
        return material;
    }

    public static void Clear() => Cache.Clear();

    /// <summary>Cached parameter names (avoids StringName allocations every frame).</summary>
    public static class P
    {
        public static readonly StringName Tex = "tex";
        public static readonly StringName Texel = "texel";
        public static readonly StringName Rect = "rect";
        public static readonly StringName CellA = "cell_a";
        public static readonly StringName CellB = "cell_b";
        public static readonly StringName Layers = "layers";
        public static readonly StringName Tint = "tint";
        public static readonly StringName Alpha = "alpha";
        public static readonly StringName Energy = "energy";
        public static readonly StringName DepthOffset = "depth_offset";
        public static readonly StringName SoftDistance = "soft_distance";
        public static readonly StringName FlatMode = "flat_mode";
        public static readonly StringName FlatHeight = "flat_height";
        public static readonly StringName Polar = "polar";
        public static readonly StringName HalfWidth = "half_width";
        public static readonly StringName Rect0 = "rect0";
        public static readonly StringName Rect1 = "rect1";
        public static readonly StringName AlphaRange = "alpha_range";
        public static readonly StringName Frames = "frames";
        public static readonly StringName Reciprocals = "reciprocals";
        public static readonly StringName Smooth = "smooth_frames";
        public static readonly StringName TickRate = "tick_rate";
        public static readonly StringName Spin = "spin";
    }

    private const string SoftFunction = """
        uniform sampler2D depth_tex : hint_depth_texture, filter_nearest, repeat_disable;
        uniform float soft_distance = 0.0;

        float soft_fade(vec2 screen_uv, vec3 vertex, mat4 inv_projection) {
            if (soft_distance <= 0.0) {
                return 1.0;
            }
            float depth = textureLod(depth_tex, screen_uv, 0.0).r;
            vec4 scene = inv_projection * vec4(screen_uv * 2.0 - 1.0, depth, 1.0);
            float scene_z = scene.z / scene.w;
            return clamp((vertex.z - scene_z) / soft_distance, 0.0, 1.0);
        }
        """;

    private const string SpriteCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_draw_never, skip_vertex_transform, BLEND_MODE;

        uniform sampler2DArray tex : source_color, filter_linear_mipmap, repeat_disable;
        uniform vec2 texel = vec2(0.0);
        uniform vec4 tint : source_color = vec4(1.0);
        uniform float energy = 1.0;
        uniform float depth_offset = 0.0;
        uniform bool flat_mode = false;
        uniform float flat_height = 0.0;
        uniform float edge_fade = 0.06;
        uniform bool polar = false;

        #ifdef PARTICLES
        uniform vec4 rect0 = vec4(-0.5, 0.5, 0.5, -0.5);
        uniform vec4 rect1 = vec4(-0.5, 0.5, 0.5, -0.5);
        uniform vec2 alpha_range = vec2(1.0, 1.0);
        uniform vec4 frames = vec4(0.0, 1.0, 1.0, 0.0); // first, count, columns, period ticks
        uniform vec2 reciprocals = vec2(1.0, 1.0);
        uniform float smooth_frames = 1.0;
        uniform float tick_rate = 20.0;
        uniform float spin = 0.0;
        #else
        uniform vec4 rect = vec4(-0.5, 0.5, 0.5, -0.5); // x0, y1, x1, y0
        uniform vec4 cell_a = vec4(0.0, 0.0, 1.0, 1.0); // u0, v0, du, dv
        uniform vec4 cell_b = vec4(0.0, 0.0, 1.0, 1.0);
        uniform vec3 layers = vec3(0.0, 0.0, 0.0); // layer a, layer b, mix
        uniform float alpha = 1.0;
        #endif

        SOFT_FUNCTION

        varying vec4 v_cell_a;
        varying vec4 v_cell_b;
        varying vec3 v_layers;
        varying float v_alpha;

        #ifdef PARTICLES
        vec4 atlas_cell(float frame) {
            float columns = max(frames.z, 1.0);
            float row = floor(frame / columns);
            float column = frame - row * columns;
            return vec4(column * reciprocals.x, row * reciprocals.y, reciprocals.x, reciprocals.y);
        }
        #endif

        void vertex() {
        #ifdef PARTICLES
            float phase = clamp(INSTANCE_CUSTOM.y, 0.0, 1.0);
            vec4 r = mix(rect0, rect1, phase);
            float count = max(frames.y, 1.0);
            float fa;
            float fb;
            float fm;
            if (frames.w <= 0.0) {
                float f = clamp(frames.y * phase, 0.0, count - 1.0);
                fa = floor(f);
                fb = min(fa + 1.0, count - 1.0);
                fm = (f - fa) * smooth_frames;
            } else {
                float cycle = mod(TIME * tick_rate / frames.w, count);
                fa = floor(cycle);
                fb = mod(fa + 1.0, count);
                fm = (cycle - fa) * smooth_frames;
            }
            v_cell_a = atlas_cell(frames.x + fa);
            v_cell_b = atlas_cell(frames.x + fb);
            v_layers = vec3(0.0, 0.0, fm);
            v_alpha = mix(alpha_range.x, alpha_range.y, phase) * COLOR.a;
            float angle = INSTANCE_CUSTOM.x * spin;
        #else
            vec4 r = rect;
            v_cell_a = cell_a;
            v_cell_b = cell_b;
            v_layers = layers;
            v_alpha = alpha;
            float angle = 0.0;
        #endif
            float x = mix(r.x, r.z, UV.x);
            float y = mix(r.y, r.w, UV.y);
            float s = length(MODEL_MATRIX[0].xyz);
            if (flat_mode) {
                VERTEX = (MODELVIEW_MATRIX * vec4(x, flat_height, -y, 1.0)).xyz;
            } else {
                vec2 o = vec2(x, y) * s;
                float c = cos(angle);
                float sn = sin(angle);
                o = vec2(o.x * c - o.y * sn, o.x * sn + o.y * c);
                vec3 p = MODELVIEW_MATRIX[3].xyz + vec3(o, 0.0);
                // Camera-depth offset: move along the view ray, keeping screen position and apparent size.
                float d = -p.z;
                if (d > 0.01) {
                    p *= max(d - depth_offset * s, min(d, 0.05)) / d;
                }
                VERTEX = p;
            }
            NORMAL = vec3(0.0, 0.0, 1.0);
        }

        void fragment() {
            vec2 local = UV;
            float edge;
            if (polar) {
                // Strip textures (U along the band, V across it) wrapped around the centre into a ring.
                vec2 d = UV * 2.0 - 1.0;
                float r = length(d);
                local = vec2(atan(d.y, d.x) / 6.2831853 + 0.5, clamp(r, 0.0, 1.0));
                edge = 1.0 - smoothstep(1.0 - edge_fade * 2.0, 1.0, r);
            } else {
                // Soft cell border: hides non-black atlas corners that HDR glow would otherwise turn into squares.
                vec2 border = min(UV, 1.0 - UV);
                edge = smoothstep(0.0, edge_fade, min(border.x, border.y));
            }
            vec2 ua = v_cell_a.xy + texel + local * max(v_cell_a.zw - 2.0 * texel, vec2(0.0));
            vec2 ub = v_cell_b.xy + texel + local * max(v_cell_b.zw - 2.0 * texel, vec2(0.0));
            vec4 c;
            if (polar) {
                c = mix(textureLod(tex, vec3(ua, v_layers.x), 0.0), textureLod(tex, vec3(ub, v_layers.y), 0.0), v_layers.z);
            } else {
                c = mix(texture(tex, vec3(ua, v_layers.x)), texture(tex, vec3(ub, v_layers.y)), v_layers.z);
            }
        #ifdef PARTICLES
            c.rgb *= COLOR.rgb;
        #endif
            ALBEDO = c.rgb * tint.rgb * energy;
            ALPHA = clamp(c.a * tint.a * v_alpha * edge * soft_fade(SCREEN_UV, VERTEX, INV_PROJECTION_MATRIX), 0.0, 1.0);
        }
        """;

    private const string MeshCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_draw_never, BLEND_MODE;

        uniform sampler2DArray tex : source_color, filter_linear_mipmap, repeat_enable;
        uniform vec2 texel = vec2(0.0);
        uniform vec4 tint : source_color = vec4(1.0);
        uniform float energy = 1.0;
        uniform vec3 layers = vec3(0.0, 0.0, 0.0);
        uniform float alpha = 1.0;

        SOFT_FUNCTION

        void fragment() {
            vec4 c = mix(texture(tex, vec3(UV, layers.x)), texture(tex, vec3(UV, layers.y)), layers.z);
            ALBEDO = c.rgb * tint.rgb * energy;
            ALPHA = clamp(c.a * tint.a * alpha * soft_fade(SCREEN_UV, VERTEX, INV_PROJECTION_MATRIX), 0.0, 1.0);
        }
        """;

    private const string BeamCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_draw_never, skip_vertex_transform, BLEND_MODE;

        uniform sampler2DArray tex : source_color, filter_linear_mipmap, repeat_disable;
        uniform vec2 texel = vec2(0.0);
        uniform vec4 tint : source_color = vec4(1.0);
        uniform float energy = 1.0;
        uniform vec4 cell_a = vec4(0.0, 0.0, 1.0, 1.0);
        uniform vec4 cell_b = vec4(0.0, 0.0, 1.0, 1.0);
        uniform vec3 layers = vec3(0.0, 0.0, 0.0);
        uniform float alpha = 1.0;
        uniform float half_width = 0.1;

        void vertex() {
            // VERTEX is a centerline point, NORMAL the centerline tangent, UV.x the side (0/1), UV.y the position along it.
            vec3 p = (MODELVIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
            vec3 t = (MODELVIEW_MATRIX * vec4(NORMAL, 0.0)).xyz;
            vec3 side = cross(t, p);
            float l = length(side);
            side = l > 1e-6 ? side / l : vec3(1.0, 0.0, 0.0);
            float s = length(MODEL_MATRIX[0].xyz);
            VERTEX = p + side * (UV.x * 2.0 - 1.0) * half_width * s;
            NORMAL = vec3(0.0, 0.0, 1.0);
        }

        void fragment() {
            vec2 ua = cell_a.xy + texel + UV * max(cell_a.zw - 2.0 * texel, vec2(0.0));
            vec2 ub = cell_b.xy + texel + UV * max(cell_b.zw - 2.0 * texel, vec2(0.0));
            vec4 c = mix(texture(tex, vec3(ua, layers.x)), texture(tex, vec3(ub, layers.y)), layers.z);
            ALBEDO = c.rgb * tint.rgb * energy;
            ALPHA = clamp(c.a * tint.a * alpha, 0.0, 1.0);
        }
        """;

}
