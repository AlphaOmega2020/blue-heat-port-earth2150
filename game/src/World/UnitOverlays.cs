using Godot;

namespace Earth2150.World;

//// <summary>
/// Health bar drawn at a constant size on screen (green → yellow → red, with a dark frame): about 52 px wide up close,
/// shrinking with the unit's apparent size down to a small tick when zoomed far out, so it never covers the model.
/// It sits above the model's top (see <see cref="UnitView"/>) and is never hidden by geometry.
/// <para>
/// It also shows the combat status (see <see cref="ShowStatus"/>): a thin blue shield row above the hull for units with
/// a shield generator, a heat gauge below it while lasers heat the unit (orange → red, pulsing near the explosion) and,
/// while ion or electro hits disable the electronics, a crackling frame with a lightning icon on the left. Above the bar
/// a row of rank pips shows the experience level: gold for the unit's own, light blue for the levels a banner adds.
/// </para>
/// </summary>
public partial class HealthBar : MeshInstance3D
{
    private const string Code = """
        shader_type spatial;
        render_mode unshaded, blend_mix, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

        instance uniform float ratio = 1.0;
        // World radius of the unit: the bar is about as wide as the unit looks, within the pixel limits below.
        instance uniform float unit_radius = 0.5;
        // Shield charge (0..1); negative without a shield generator (no shield row).
        instance uniform float shield = -1.0;
        // Laser heat relative to the calorific capacity (0 = cold, no heat gauge).
        instance uniform float heat = 0.0;
        // 1 while ion or electro hits disable the electronics.
        instance uniform float disabled = 0.0;
        // Experience level (0..8, with a banner's levels) and the unit's own level from its kills: rank pips above the bar.
        instance uniform float rank = 0.0;
        instance uniform float veteran = 0.0;
        uniform vec2 width_px = vec2(16.0, 52.0);
        uniform float ui_scale = 1.0;
        // Pixels: x from the bar's left edge, y up from the bottom edge of the hull row.
        varying vec2 px;
        // Fill heights of the hull, shield and heat rows, and the bar width (constant over the quad).
        varying flat vec4 rows;
        // Side of the disabled icon left of the bar (0 = none).
        varying flat float icon;
        // Side of a rank pip (0 = no rank row).
        varying flat float pips;

        void vertex() {
            vec4 clip = PROJECTION_MATRIX * (MODELVIEW_MATRIX * vec4(0.0, 0.0, 0.0, 1.0));
            // The projection may flip Y (Vulkan): take the scale from its magnitude and "up" from its sign.
            float flip = sign(PROJECTION_MATRIX[1][1]);
            float px_per_unit = abs(PROJECTION_MATRIX[1][1]) * VIEWPORT_SIZE.y * 0.5 / max(clip.w, 0.01);
            float width = floor(clamp(unit_radius * 2.0 * px_per_unit, width_px.x, width_px.y) * ui_scale);
            float height = floor(clamp(width * 0.12, 3.0, 6.0 * ui_scale));
            // Rows share their 1 px frame lines: heat fill, line, hull fill, line, shield fill, line.
            float hull = height - 2.0;
            float shield_fill = shield >= 0.0 ? max(1.0, ceil(hull * 0.6)) : 0.0;
            float heat_fill = heat > 0.0 ? max(1.0, ceil(hull * 0.5)) : 0.0;
            float top = hull + 2.0 + (shield_fill > 0.0 ? shield_fill + 1.0 : 0.0);
            float bottom = heat_fill > 0.0 ? -(heat_fill + 1.0) : 0.0;
            float side = disabled > 0.5 ? floor(max(9.0 * ui_scale, height * 1.8)) : 0.0;
            float mid = (hull + 2.0) * 0.5;
            float left = side > 0.0 ? -(side + 2.0) : 0.0;
            float pip = rank > 0.5 ? floor(max(3.0 * ui_scale, height * 0.8)) : 0.0;
            float bar_top = top;
            top = max(top, mid + side * 0.5);
            if (pip > 0.0)
                top = max(top, bar_top + pip + 2.0);
            bottom = min(bottom, mid - side * 0.5);
            px = vec2(mix(left, width, UV.x), mix(top, bottom, UV.y));
            rows = vec4(hull, shield_fill, heat_fill, width);
            icon = side;
            pips = pip;
            // Bottom edge of the hull row a few pixels above the anchor, centred on it.
            vec2 offset = vec2(px.x - width * 0.5, px.y + 4.0 * ui_scale);
            clip.xy += offset * vec2(1.0, flip) * 2.0 / VIEWPORT_SIZE * clip.w;
            POSITION = clip;
        }

        float hash(vec2 p) {
            return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453);
        }

        float segment(vec2 p, vec2 a, vec2 b) {
            vec2 pa = p - a, ba = b - a;
            return length(pa - ba * clamp(dot(pa, ba) / dot(ba, ba), 0.0, 1.0));
        }

        // Fill colour of a row at fraction v (0 bottom, 1 top): a soft top highlight gives it some volume.
        vec3 shade(vec3 fill, float v) {
            return fill * (0.8 + 0.35 * v);
        }

        void fragment() {
            float hull = rows.x, shield_fill = rows.y, heat_fill = rows.z, width = rows.w;
            float top = hull + 2.0 + (shield_fill > 0.0 ? shield_fill + 1.0 : 0.0);
            float bottom = heat_fill > 0.0 ? -(heat_fill + 1.0) : 0.0;
            float pulse = 0.5 + 0.5 * sin(TIME * 10.0);
            vec3 color = vec3(0.0);
            float alpha = 0.0;
            if (px.x >= 0.0 && px.x <= width && px.y >= bottom && px.y <= top) {
                float x = px.x, y = px.y;
                float span = width - 2.0;
                bool inner = x >= 1.0 && x < width - 1.0;
                bool frame = true;
                color = vec3(0.02);
                alpha = 0.85;
                if (inner && y >= 1.0 && y < 1.0 + hull) {
                    // Hull: linear colours, green, amber and red as they appear on screen.
                    float r = clamp(ratio, 0.0, 1.0);
                    vec3 fill = r > 0.5 ? mix(vec3(0.85, 0.5, 0.02), vec3(0.08, 0.62, 0.08), (r - 0.5) * 2.0)
                        : mix(vec3(0.78, 0.04, 0.02), vec3(0.85, 0.5, 0.02), r * 2.0);
                    float filled = step(x, 1.0 + span * r);
                    color = mix(vec3(0.05, 0.06, 0.07), shade(fill, (y - 1.0) / max(hull, 1.0)), filled);
                    alpha = mix(0.55, 1.0, filled);
                    frame = false;
                } else if (inner && shield_fill > 0.0 && y >= 2.0 + hull && y < 2.0 + hull + shield_fill) {
                    float s = clamp(shield, 0.0, 1.0);
                    float filled = step(x, 1.0 + span * s) * step(0.001, s);
                    color = mix(vec3(0.03, 0.05, 0.1), shade(vec3(0.1, 0.42, 1.0), (y - 2.0 - hull) / shield_fill), filled);
                    alpha = mix(0.55, 1.0, filled);
                    frame = false;
                } else if (inner && heat_fill > 0.0 && y >= -heat_fill && y < 0.0) {
                    float t = clamp(heat, 0.0, 1.0);
                    vec3 fill = mix(vec3(1.0, 0.62, 0.05), vec3(1.0, 0.06, 0.02), t) * (t > 0.7 ? 0.8 + 0.6 * pulse : 1.0);
                    float filled = step(x, 1.0 + span * t);
                    color = mix(vec3(0.09, 0.04, 0.02), shade(fill, (y + heat_fill) / heat_fill), filled);
                    alpha = mix(0.55, 1.0, filled);
                    frame = false;
                }

                if (frame && disabled > 0.5) {
                    // Disabled electronics: the frame crackles in electric blue.
                    float spark = step(0.8, hash(vec2(floor((x + y) * 0.5), floor(TIME * 24.0))));
                    color = mix(vec3(0.1, 0.3, 0.95) * (0.55 + 0.45 * pulse), vec3(0.85, 0.95, 1.0), spark);
                    alpha = 1.0;
                }
            } else if (icon > 0.0 && px.x < 0.0) {
                // Lightning bolt in a small box left of the bar while disabled.
                float mid = (hull + 2.0) * 0.5;
                vec2 q = vec2(px.x + icon + 2.0, px.y - (mid - icon * 0.5));
                if (q.x >= 0.0 && q.x <= icon && q.y >= 0.0 && q.y <= icon) {
                    vec2 uv = q / icon;
                    float edge = icon * 0.5 - max(abs(q.x - icon * 0.5), abs(q.y - icon * 0.5));
                    float d = min(min(segment(uv, vec2(0.64, 0.94), vec2(0.3, 0.46)), segment(uv, vec2(0.3, 0.46), vec2(0.66, 0.54))),
                        segment(uv, vec2(0.66, 0.54), vec2(0.36, 0.06))) * icon;
                    float bolt = 1.0 - smoothstep(0.55, 1.35, d);
                    float flicker = 0.6 + 0.4 * step(0.3, hash(vec2(floor(TIME * 18.0), 3.0)));
                    color = mix(vec3(0.03, 0.05, 0.1), vec3(0.15, 0.4, 1.0) * (0.6 + 0.4 * pulse), step(edge, 1.0));
                    color = mix(color, vec3(0.75, 0.92, 1.0) * flicker, bolt);
                    alpha = 0.92;
                }
            } else if (pips > 0.0 && px.x >= 0.0 && px.y > top + 1.0 && px.y <= top + 1.0 + pips) {
                // Rank pips: one per experience level, gold for the unit's own, light blue for a banner's.
                float cell = pips + 1.0;
                float i = floor(px.x / cell);
                float lx = px.x - i * cell;
                float ly = px.y - top - 1.0;
                if (i < rank && lx <= pips) {
                    color = i < veteran ? vec3(1.0, 0.76, 0.16) : vec3(0.45, 0.8, 1.0);
                    if (lx < 1.0 || lx > pips - 1.0 || ly < 1.0 || ly > pips - 1.0)
                        color *= 0.4;
                    alpha = 1.0;
                }
            }

            ALBEDO = color;
            ALPHA = alpha;
        }
        """;

    private static Shader? _shader;
    private static ShaderMaterial? _material;

    // Status values last sent to the renderer (each change is a RenderingServer call).
    private float _shield = -1f, _heat, _disabled, _rank, _veteran;

    public float Ratio
    {
        set => SetInstanceShaderParameter("ratio", Mathf.Clamp(value, 0f, 1f));
    }

    /// <summary>World radius of the unit (sizes the bar between its pixel limits).</summary>
    public float UnitRadius
    {
        set => SetInstanceShaderParameter("unit_radius", value);
    }

    public HealthBar()
    {
        _shader ??= new Shader { Code = Code };
        if (_material == null)
        {
            _material = new ShaderMaterial { Shader = _shader, RenderPriority = 110 };
            _material.SetShaderParameter("ui_scale", UnitOverlayScale.Current);
        }

        Mesh = new QuadMesh { Size = Vector2.One };
        MaterialOverride = _material;
        CastShadow = ShadowCastingSetting.Off;
        GIMode = GIModeEnum.Disabled;
        // The quad is moved in the vertex shader; keep it from being culled at the anchor.
        ExtraCullMargin = 4f;
    }

    /// <summary>
    /// A combat status worth a bar on its own, like a damaged hull: the shield is below full, lasers heated the unit or
    /// its electronics are disabled.
    /// </summary>
    public static bool HasStatus(Simulation.SimWorld world, Simulation.Units.Unit unit) =>
        unit.Shield < unit.MaxShield || world.IsHeated(unit) || unit.IsDisabled;

    /// <summary>
    /// Shows the unit's shield, laser heat and disabled electronics (in 1/64 steps; only changes reach the renderer).
    /// The heat row shows what lasers added above the air's warmth (SimWorld.BaseHeat), up to the explosion, and only while
    /// the unit is heated; without a world there is no air to measure it by. Presentation only: reads the unit, never changes it.
    /// </summary>
    public void ShowStatus(Simulation.Units.Unit unit, Simulation.SimWorld? world)
    {
        var shield = unit.MaxShield > 0 ? Step((float)unit.Shield / unit.MaxShield) : -1f;
        var capacity = unit.Stats.CalorificCapacity;
        var heat = 0f;
        if (world != null && world.IsHeated(unit))
        {
            var floor = unit.UntouchedHeat;
            heat = capacity > floor ? Mathf.Max(Step((float)(unit.Temperature - floor) / (capacity - floor)), 1f / 64f) : 0f;
        }

        var disabled = unit.IsDisabled ? 1f : 0f;
        if (shield != _shield)
        {
            _shield = shield;
            SetInstanceShaderParameter("shield", shield);
        }

        if (heat != _heat)
        {
            _heat = heat;
            SetInstanceShaderParameter("heat", heat);
        }

        if (disabled != _disabled)
        {
            _disabled = disabled;
            SetInstanceShaderParameter("disabled", disabled);
        }

        // Experience (Simulation SimWorld.Experience): the level with a banner's, and the unit's own.
        if (unit.EffectiveLevel != _rank || unit.ExperienceLevel != _veteran)
        {
            _rank = unit.EffectiveLevel;
            _veteran = unit.ExperienceLevel;
            SetInstanceShaderParameter("rank", _rank);
            SetInstanceShaderParameter("veteran", _veteran);
        }
    }

    private static float Step(float value) => Mathf.Round(Mathf.Clamp(value, 0f, 1f) * 64f) / 64f;

    /// <summary>Interface scale for all bars (resolution and the UI scale setting).</summary>
    public static void SetUiScale(float scale)
    {
        _material?.SetShaderParameter("ui_scale", scale);
    }
}

/// <summary>
/// Selection marker on the ground: a ring around the unit's footprint with an anti-aliased line of constant pixel
/// width, never smaller than a few pixels on screen. Pulled slightly towards the camera so slopes do not swallow it.
/// Full strength when selected, faint while hovered (red for enemies). Buildings on the surface have their frame drawn
/// on the ground instead (<see cref="BuildingFrames"/>); the ones left here (<see cref="Structure"/>: underground on the
/// flat tunnel floor, bridge pieces on their deck) get a rectangle with rounded corners along their own axes
/// (<see cref="Box"/>) with only a small pull and no fill, so it never tints the model's walls. The line and glow are
/// the frames' own (<c>shaders/building_frame.gdshaderinc</c>).
/// </summary>
public partial class SelectionRing : MeshInstance3D
{
    private const string Code = """
        shader_type spatial;
        render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled, skip_vertex_transform;

        #include "res://shaders/building_frame.gdshaderinc"

        instance uniform vec4 ring_color : source_color = vec4(0.35, 1.0, 0.45, 1.0);
        // Half sides of the outline along the marker's own x and z (world units), and its corner radius as a share of the
        // shorter one: a circle for units (equal sides, corner 1), a rectangle with rounded corners around a building.
        instance uniform vec2 half_size = vec2(0.6);
        instance uniform float corner = 1.0;
        // 1 for buildings: outline on the ground (a small pull by the footprint, not the zoom), no fill disc.
        instance uniform float structure = 0.0;
        // 1 for the leader of a platoon: a second, thinner ring outside the first.
        instance uniform float leader = 0.0;
        uniform float line_px = 2.0;
        uniform float min_radius_px = 10.0;
        uniform float ui_scale = 1.0;
        // The quad reaches beyond the outline by a quarter of its longer half side, for the soft glow.
        const float EXTENT = 1.25;

        // Position in the marker's plane and the outline's half sides and corner radius, all in world units.
        varying vec2 local;
        varying vec3 shape;

        void vertex() {
            vec3 center = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
            vec3 center_view = (VIEW_MATRIX * vec4(center, 1.0)).xyz;
            float px_per_unit = abs(PROJECTION_MATRIX[1][1]) * VIEWPORT_SIZE.y * 0.5 / max(-center_view.z, 0.01);
            vec2 h = max(half_size, vec2(min_radius_px * ui_scale / px_per_unit));
            float reach = max(h.x, h.y);
            shape = vec3(h, corner * min(h.x, h.y));
            local = VERTEX.xz * (h + reach * (EXTENT - 1.0));
            // Along the marker's own axes: a building's frame turns with the building.
            vec3 world = center + normalize(MODEL_MATRIX[0].xyz) * local.x + normalize(MODEL_MATRIX[2].xyz) * local.y;
            vec3 view = (VIEW_MATRIX * vec4(world, 1.0)).xyz;
            // A pull of a fraction of the radius keeps slopes from swallowing the ring without lifting its far side and
            // the disc in front of the model's lower hull (which tinted selected units and buildings).
            VERTEX = view + normalize(-view) * mix(0.1 + reach * 0.15, 0.15 + max(half_size.x, half_size.y) * 0.12, structure);
            NORMAL = (VIEW_MATRIX * vec4(0.0, 1.0, 0.0, 0.0)).xyz;
        }

        void fragment() {
            // Signed distance to the outline (a rounded rectangle; a circle when the corner takes the whole half side).
            vec2 grad;
            float d = bf_distance(local, shape.xy, shape.z, grad);
            float per_px = max(fwidth(d), 1e-5);
            // The line and its soft glow as the buildings' frames on the ground draw them; inside the outline (under the
            // model) only a faint disc, none for buildings.
            float line_glow = bf_coverage(d, per_px, line_px, ui_scale);
            float disc = step(d, 0.0) * 0.035 * (1.0 - structure);
            // The leader's outer ring sits just beyond the glow of the first one.
            float outer_px = abs(d - 0.17 * min(shape.x, shape.y)) / per_px;
            float outer = (1.0 - smoothstep(line_px * ui_scale * 0.35 - 0.5, line_px * ui_scale * 0.35 + 0.5, outer_px)) * leader;
            ALBEDO = ring_color.rgb;
            ALPHA = clamp(max(line_glow, outer) + disc, 0.0, 1.0) * ring_color.a;
        }
        """;

    private static Shader? _shader;
    private static ShaderMaterial? _material;

    public SelectionRing()
    {
        _shader ??= new Shader { Code = Code };
        if (_material == null)
        {
            _material = new ShaderMaterial { Shader = _shader, RenderPriority = 1 };
            _material.SetShaderParameter("ui_scale", UnitOverlayScale.Current);
        }

        Mesh = new PlaneMesh { Size = new Vector2(2f, 2f) };
        MaterialOverride = _material;
        CastShadow = ShadowCastingSetting.Off;
        GIMode = GIModeEnum.Disabled;
        ExtraCullMargin = 4f;
    }

    /// <summary>Least gap between a building's bounds and its frame (cells).</summary>
    private const float BoxMargin = 0.1f;

    /// <summary>Corner radius of a building's frame, as a share of its shorter half side.</summary>
    internal const float BoxCorner = 0.35f;

    /// <summary>
    /// Gap per cell of the bounds' shorter half side that keeps their corners inside the rounded corners: a corner of
    /// radius r passes a square corner at r (1 − 1/√2) from the sides, and r = 0.35 (h + gap) gives a gap of at least
    /// 0.1142 h. With a fixed 0.1 the frame of a 3 × 3 building cut its outer cells' corners by 0.09.
    /// </summary>
    private const float BoxMarginShare = 0.115f;

    /// <summary>World radius of a unit's ring (its footprint): a circle.</summary>
    public float Radius
    {
        set
        {
            SetInstanceShaderParameter("half_size", new Vector2(value, value));
            SetInstanceShaderParameter("corner", 1f);
        }
    }

    /// <summary>
    /// Half sides of a building's bounds along the marker's own x and z (the building's axes): a frame with rounded
    /// corners just outside them, corners included.
    /// </summary>
    public Vector2 Box
    {
        set
        {
            SetInstanceShaderParameter("half_size", BoxHalf(value));
            SetInstanceShaderParameter("corner", BoxCorner);
        }
    }

    /// <summary>Half sides of a building's frame around bounds of half sides <paramref name="bounds"/>: just outside them, corners included.</summary>
    internal static Vector2 BoxHalf(Vector2 bounds)
    {
        var margin = Mathf.Max(BoxMargin, BoxMarginShare * Mathf.Min(bounds.X, bounds.Y));
        return bounds + new Vector2(margin, margin);
    }

    public Color Color
    {
        set => SetInstanceShaderParameter("ring_color", value);
    }

    /// <summary>The unit leads a platoon: a second ring is drawn outside the first.</summary>
    public bool Leader
    {
        set => SetInstanceShaderParameter("leader", value ? 1f : 0f);
    }

    /// <summary>The ring marks a building: it stays on the ground around the footprint, without a fill disc.</summary>
    public bool Structure
    {
        set => SetInstanceShaderParameter("structure", value ? 1f : 0f);
    }

    /// <summary>Interface scale for all rings (resolution and the UI scale setting).</summary>
    public static void SetUiScale(float scale)
    {
        _material?.SetShaderParameter("ui_scale", scale);
    }

    /// <summary>
    /// Footprint radius, top height, ground centre (x, z) and half sides (x, z) of a model in its own space, from the
    /// bounds of its meshes (a radius of at least <paramref name="minRadius"/>). A unit turns about its origin, which stays
    /// the centre. A building's origin is the middle of its anchor cell, not of the building (a 2 × 2 one reaches a cell
    /// beyond it on two sides), so for a <paramref name="structure"/> the centre is the middle of its bounds, the half sides
    /// are measured from there (its <see cref="Box"/>) and the radius reaches about to their corners. The turrets count:
    /// on buildings they never pull the middle aside (on towers by 0.04 cells at most), and on some (UCSBSD, LCBSD) they
    /// are most of the model.
    /// </summary>
    public static (float Radius, float Top, Vector2 Centre, Vector2 Half) Measure(Node3D model, bool structure = false, float minRadius = 0.45f)
    {
        var bounds = new Aabb();
        var any = false;
        Collect(model, Transform3D.Identity, ref bounds, ref any);
        if (!any)
            return (minRadius, 1f, Vector2.Zero, new Vector2(minRadius, minRadius));
        var top = Mathf.Clamp(bounds.End.Y, 0.3f, 6f);
        if (structure)
        {
            var half = new Vector2(bounds.Size.X, bounds.Size.Z) * 0.5f;
            return (Mathf.Clamp(half.Length() * 0.9f, minRadius, 3f), top, new Vector2(bounds.GetCenter().X, bounds.GetCenter().Z), half);
        }

        // Geometric mean of the half extents: long or spiky models do not get oversized rings.
        float x = Mathf.Max(-bounds.Position.X, bounds.End.X), z = Mathf.Max(-bounds.Position.Z, bounds.End.Z);
        var radius = Mathf.Max(Mathf.Sqrt(x * z) * 0.95f, minRadius);
        return (Mathf.Min(radius, 3f), top, Vector2.Zero, new Vector2(x, z));
    }

    // Effects are not the model: a laser fence tower's beams (children of its model) reach to the partner tower and
    // would stretch its bounds over the whole span.
    private static void Collect(Node node, Transform3D transform, ref Aabb bounds, ref bool any)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is not Node3D child3D || child3D is HealthBar or SelectionRing or Earth2150.Effects.EffectInstance)
                continue;
            var local = transform * child3D.Transform;
            if (child is MeshInstance3D { Mesh: not null } instance && instance.Visible)
            {
                var box = local * instance.GetAabb();
                bounds = any ? bounds.Merge(box) : box;
                any = true;
            }

            Collect(child3D, local, ref bounds, ref any);
        }
    }
}

/// <summary>Keeps the pixel sizes of health bars and selection rings in step with the screen height and UI scale.</summary>
public static class UnitOverlayScale
{
    private static ulong _frame = ulong.MaxValue;
    private static float _scale = -1f;

    /// <summary>The last applied scale (1 before the first <see cref="Sync"/>).</summary>
    public static float Current => _scale > 0f ? _scale : 1f;

    /// <summary>Updates the shared overlay materials at most once per frame (resolution / 1080 × UI scale).</summary>
    public static void Sync(Node node)
    {
        var frame = Engine.GetProcessFrames();
        if (frame == _frame || !node.IsInsideTree())
            return;
        _frame = frame;
        var scale = Mathf.Clamp(node.GetViewport().GetVisibleRect().Size.Y / 1080f, 0.75f, 2.5f) * Menu.GameSettings.UiScale;
        if (Mathf.IsEqualApprox(scale, _scale))
            return;
        _scale = scale;
        HealthBar.SetUiScale(scale);
        SelectionRing.SetUiScale(scale);
    }
}
