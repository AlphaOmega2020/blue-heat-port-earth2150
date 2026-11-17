using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// Shaders for weather and unit-light presentation. All are unshaded and never write depth; scene brightness reaches
/// them through the <c>tint</c> / <c>strength</c> uniforms set once per frame on the shared materials.
/// </summary>
public static class WeatherShaders
{
    /// <summary>
    /// Rain streak: a quad stretched along the particle's Y axis (aligned to its velocity by the process material) and
    /// turned around it to face the camera. Length and width follow the emitter scale.
    /// </summary>
    public const string Rain = """
        shader_type spatial;
        render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled, skip_vertex_transform, fog_disabled;

        uniform vec3 tint : source_color = vec3(0.75, 0.8, 0.88);
        uniform float opacity = 0.42;
        uniform float streak_length = 0.042;
        uniform float streak_width = 0.0017;
        // Weather systems: precipitation falls only where the weather map says so (B), relative to the emitted level.
        global uniform sampler2D weather_map : filter_linear, repeat_disable;
        global uniform vec4 weather_map_rect;
        uniform float local_level = 0.0;
        varying float v_fade;

        void vertex() {
            vec3 origin = MODEL_MATRIX[3].xyz;
            vec3 axis = MODEL_MATRIX[1].xyz;
            float scale = length(MODEL_MATRIX[0].xyz);
            vec3 to_camera = CAMERA_POSITION_WORLD - origin;
            float distance = length(to_camera);
            vec3 side = normalize(cross(normalize(axis), to_camera / max(distance, 0.001)));
            vec3 world = origin + side * (UV.x - 0.5) * streak_width * scale + axis * (0.5 - UV.y) * streak_length;
            VERTEX = (VIEW_MATRIX * vec4(world, 1.0)).xyz;
            NORMAL = vec3(0.0, 0.0, 1.0);
            v_fade = smoothstep(0.08, 0.3, distance / max(scale, 0.001));
            if (local_level > 0.0) {
                float here = textureLod(weather_map, (origin.xz - weather_map_rect.xy) / max(weather_map_rect.zw, vec2(1.0)), 0.0).b;
                v_fade *= clamp(here / local_level, 0.0, 1.6);
            }
        }

        void fragment() {
            float across = 1.0 - abs(UV.x - 0.5) * 2.0;
            float along = smoothstep(0.0, 0.45, UV.y) * smoothstep(1.0, 0.85, UV.y);
            ALBEDO = tint;
            ALPHA = min(opacity * across * along * v_fade, 1.0);
        }
        """;

    /// <summary>Snow / ash flake: a camera-facing soft disc whose size follows the particle and emitter scale.</summary>
    public const string Flake = """
        shader_type spatial;
        render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled, skip_vertex_transform, fog_disabled;

        uniform vec3 tint : source_color = vec3(0.95, 0.97, 1.0);
        uniform float opacity = 0.85;
        uniform float flake_size = 0.006;
        // Weather systems: precipitation falls only where the weather map says so (B), relative to the emitted level.
        global uniform sampler2D weather_map : filter_linear, repeat_disable;
        global uniform vec4 weather_map_rect;
        uniform float local_level = 0.0;
        varying float v_fade;

        void vertex() {
            vec3 origin = MODEL_MATRIX[3].xyz;
            float scale = length(MODEL_MATRIX[0].xyz);
            vec3 right = INV_VIEW_MATRIX[0].xyz;
            vec3 up = INV_VIEW_MATRIX[1].xyz;
            vec3 world = origin + (right * (UV.x - 0.5) + up * (0.5 - UV.y)) * flake_size * scale;
            VERTEX = (VIEW_MATRIX * vec4(world, 1.0)).xyz;
            NORMAL = vec3(0.0, 0.0, 1.0);
            float distance = length(CAMERA_POSITION_WORLD - origin);
            v_fade = smoothstep(0.08, 0.3, distance / max(scale, 0.001));
            if (local_level > 0.0) {
                float here = textureLod(weather_map, (origin.xz - weather_map_rect.xy) / max(weather_map_rect.zw, vec2(1.0)), 0.0).b;
                v_fade *= clamp(here / local_level, 0.0, 1.6);
            }
        }

        void fragment() {
            float d = length(UV - 0.5) * 2.0;
            ALBEDO = tint;
            ALPHA = min(opacity * smoothstep(1.0, 0.25, d) * v_fade, 1.0);
        }
        """;

    /// <summary>Lightning bolt ribbon: additive, very bright so the glow pass blooms it.</summary>
    public const string Bolt = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

        uniform vec3 color : source_color = vec3(0.78, 0.84, 1.0);
        instance uniform float bolt_strength = 1.0;

        void fragment() {
            float core = 1.0 - abs(UV.x - 0.5) * 2.0;
            ALBEDO = color * (1.5 + 24.0 * core * core * core) * bolt_strength;
            ALPHA = 1.0;
        }
        """;

    /// <summary>
    /// Light flare: a camera-facing additive glow on a lamp or headlight, pushed slightly towards the camera so it is
    /// not swallowed by the model. Drawn as a MultiMesh (<see cref="UnitLights"/>): the instance's custom data is its
    /// linear colour times its brightness (how dark it is).
    /// </summary>
    public const string Flare = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled, skip_vertex_transform, fog_disabled;

        uniform float size = 0.22;
        varying vec3 v_color;

        void vertex() {
            v_color = INSTANCE_CUSTOM.rgb;
            vec3 origin = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
            vec3 to_camera = normalize(CAMERA_POSITION_WORLD - origin);
            float distance = length(CAMERA_POSITION_WORLD - origin);
            // Grows a little when zoomed out so lit bases still read as points of light.
            float s = size * clamp(distance / 30.0, 1.0, 3.5);
            vec3 world = origin + to_camera * 0.12 + (INV_VIEW_MATRIX[0].xyz * (UV.x - 0.5) + INV_VIEW_MATRIX[1].xyz * (0.5 - UV.y)) * s;
            VERTEX = (VIEW_MATRIX * vec4(world, 1.0)).xyz;
            NORMAL = vec3(0.0, 0.0, 1.0);
        }

        void fragment() {
            float d = length(UV - 0.5) * 2.0;
            float glow = pow(max(1.0 - d, 0.0), 2.2);
            float core = smoothstep(0.35, 0.0, d);
            ALBEDO = v_color * (glow * 1.6 + core * 3.0);
            ALPHA = 1.0;
        }
        """;

    /// <summary>
    /// Headlight beam: a cone along -Z of its node, additive, fading along its length and towards the silhouette so
    /// only a soft shaft of light remains (the original also drew visible cones). Drawn as a MultiMesh
    /// (<see cref="UnitLights"/>): the instance's custom data is its linear colour times its brightness, and the vertex
    /// function corrects the normal for the instance's uneven scale (see there).
    /// </summary>
    public const string Beam = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;

        varying float v_along;
        varying vec3 v_color;

        void vertex() {
            v_along = clamp(-VERTEX.z, 0.0, 1.0);
            v_color = INSTANCE_CUSTOM.rgb;
            // A MultiMesh instance's NORMAL is multiplied by the instance's basis, not by its inverse transpose, and the
            // cone's basis is scaled unevenly. Godot's product m * (inverse(mT * m) * N) is inverse(mT) * N, the proper one.
            mat3 m = mat3(MODEL_MATRIX);
            NORMAL = inverse(transpose(m) * m) * NORMAL;
        }

        void fragment() {
            float facing = abs(dot(NORMAL, VIEW));
            float fade = (1.0 - v_along) * (1.0 - v_along) * smoothstep(0.0, 0.08, v_along);
            ALBEDO = v_color * 0.16 * fade * facing * facing;
            ALPHA = 1.0;
        }
        """;

    private static readonly Dictionary<string, Shader> Cache = new();

    public static ShaderMaterial Material(string code)
    {
        if (!Cache.TryGetValue(code, out var shader))
        {
            shader = new Shader { Code = code };
            Cache[code] = shader;
        }

        return new ShaderMaterial { Shader = shader };
    }
}
