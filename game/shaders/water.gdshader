// Water: the body absorbs light along the view ray (the bed fades into the water colour with depth), the surface
// reflects the sky with a Fresnel falloff, waves come from a generated tileable normal map (mipmapped, so ripples never
// sparkle in the distance), the original WATER.TEX animation adds a faint sheen, and foam lines the shore.
// ALPHA is how much of what lies below is hidden: the body's opacity plus the reflected share. Where the reflection
// makes up most of it (grazing views over shallow water) the body colour steps back so the sky shows. Plain alpha
// blending keeps the distance fog right (it is applied once, weighted by alpha).
shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_back, specular_schlick_ggx;

uniform vec3 shallow_color : source_color = vec3(0.12, 0.29, 0.32);
uniform vec3 deep_color : source_color = vec3(0.025, 0.09, 0.14);
// Opacity per unit of light path through the water, and the path length over which the colour turns deep.
uniform float density = 0.75;
uniform float depth_fade = 2.5;
// Vertical depth over which the water fades in at the shoreline.
uniform float shore_fade = 0.08;
uniform sampler2D wave_normals : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
// Wave texture repeats per cell, drift speed (repeats per second) and slope strength.
uniform float wave_scale = 0.09;
uniform float wave_speed = 0.012;
uniform float wave_strength = 0.4;
// Original WATER.TEX frames (RGBA, cross-faded): a faint animated sheen like the original surface.
uniform sampler2DArray sheen_frames : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float sheen_frame_count = 24.0;
uniform float sheen_fps = 8.0;
uniform float sheen_strength = 0.22;
uniform vec3 foam_color : source_color = vec3(0.86, 0.9, 0.9);
// Vertical depth of the foam band along the shore.
uniform float foam_depth = 0.1;
uniform float foam_strength = 0.45;
// RenderQuality: 0 = two wave layers, no foam or sheen; 1 = + foam and sheen; 2 = + a fine wave layer close up.
uniform int quality = 2;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear;
// Weather (Atmosphere.WeatherGlobals, declared in project.godot): rain falling here now (weather map B) roughens the
// surface, raises the waves and scatters rain rings.
#include "res://shaders/weather.gdshaderinc"
// The light map barrier: its line on the water along the edge of the playable square, and the cue beyond it.
#include "res://shaders/map_boundary.gdshaderinc"
// The plan of a building being placed on the surface (World/PlacementMarks.cs, which sets map_cells; off without a plan).
uniform vec2 map_cells = vec2(0.0);
#include "res://shaders/placement_marks.gdshaderinc"

// Fog of war (game/src/World/FogOfWar.cs): one texel per cell, R = visible, G = explored; white when unused. The
// full-screen fog pass darkens whatever lies behind the water; here sun glints fade out of sight (they are too bright
// to dim afterwards) and water with nothing opaque behind it (seen past the map edge) is darkened directly.
uniform sampler2D fog_vision : hint_default_white, filter_linear, repeat_disable;
uniform vec2 fog_map_cells = vec2(1.0);

vec2 fog_at(vec2 cell) {
	return texture(fog_vision, cell / fog_map_cells).rg;
}

float hash(vec2 p) {
	return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
}

float noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}

varying vec3 world_pos;

// Rain rings: one drop per grid cell at a random spot and time, its ring spreading and fading; two offset grids.
vec2 rain_rings(vec2 p) {
	vec2 slope = vec2(0.0);
	for (int layer = 0; layer < 2; layer++) {
		vec2 q = p * (2.3 + float(layer) * 1.1) + float(layer) * 17.3;
		vec2 cell = floor(q);
		vec2 to_drop = fract(q) - (0.25 + 0.5 * vec2(hash(cell), hash(cell + 7.1)));
		float age = fract(TIME * 0.9 + hash(cell + 3.7));
		float d = length(to_drop);
		float wave = sin((d - age * 0.4) * 45.0) * exp(-abs(d - age * 0.4) * 22.0) * (1.0 - age);
		slope += to_drop / max(d, 1e-3) * wave;
	}
	return slope;
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	vec2 p = world_pos.xz;
	float boundary_s = boundary_signed(p);
	float boundary_px = fwidth(boundary_s);
	float rain_here = weather_local(p).b;
	float t = TIME * wave_speed;
	// Two wave layers drifting in different directions (and a fine third one), blended as slopes.
	vec3 n1 = texture(wave_normals, p * wave_scale + vec2(t, t * 0.6)).xyz * 2.0 - 1.0;
	vec3 n2 = texture(wave_normals, p * wave_scale * 2.37 + vec2(-t * 1.7, t * 1.1) + 0.31).xyz * 2.0 - 1.0;
	vec2 slope = (n1.xy / max(n1.z, 0.2) + n2.xy / max(n2.z, 0.2) * 0.6) / 1.6;
	float smoothness = (length(n1) + length(n2)) * 0.5;
	if (quality >= 2) {
		vec3 n3 = texture(wave_normals, p * wave_scale * 6.13 + vec2(t * 2.9, -t * 2.3) + 0.57).xyz * 2.0 - 1.0;
		slope += n3.xy / max(n3.z, 0.2) * 0.25;
	}
	slope *= 1.0 + rain_here * 0.8;
	if (quality >= 1 && rain_here > 0.01) {
		slope += rain_rings(p) * rain_here * 0.5 * (1.0 - smoothstep(15.0, 45.0, length(VERTEX)));
	}
	vec3 n_world = normalize(vec3(slope.x * wave_strength, 1.0, slope.y * wave_strength));
	NORMAL = normalize((VIEW_MATRIX * vec4(n_world, 0.0)).xyz);

	// Light path through the water (view ray from the surface to the bed) and vertical depth (shoreline, foam).
	float scene_depth = texture(depth_texture, SCREEN_UV).r;
	vec4 scene_view = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, scene_depth, 1.0);
	scene_view.xyz /= scene_view.w;
	bool has_bed = scene_depth > 0.0;
	float path = has_bed ? distance(scene_view.xyz, VERTEX) : 1000.0;
	float bed_y = (INV_VIEW_MATRIX * vec4(scene_view.xyz, 1.0)).y;
	float vertical = has_bed ? max(world_pos.y - bed_y, 0.0) : 1000.0;

	// Vertex alpha fades the surface out towards lake corners without a level (TerrainRenderer.BuildWaterChunk).
	float shore = smoothstep(0.0, shore_fade, vertical) * smoothstep(0.0, 1.0, COLOR.a);
	float body = (1.0 - exp(-path * density)) * shore;
	vec3 color = mix(shallow_color, deep_color, 1.0 - exp(-path / depth_fade));
	float foam = 0.0;
	float sheen_amount = 0.0;
	vec3 sheen_color = vec3(0.0);
	if (quality >= 1) {
		float frame = TIME * sheen_fps;
		vec2 sheen_uv = p * 0.5 + slope * 0.02;
		vec4 sheen = mix(texture(sheen_frames, vec3(sheen_uv, mod(floor(frame), sheen_frame_count))),
			texture(sheen_frames, vec3(sheen_uv, mod(floor(frame) + 1.0, sheen_frame_count))), fract(frame));
		// A surface layer, independent of the depth below, so the surface reads the same over shallow shelves.
		sheen_amount = sheen.a * sheen_strength * shore * (1.0 - smoothstep(20.0, 60.0, length(VERTEX)));
		sheen_color = sheen.rgb;
		// Foam: a broken band a little off the shoreline, slowly moving.
		float n = noise(p * 2.7 + vec2(TIME * 0.21, -TIME * 0.17)) * 0.6 + noise(p * 6.3 - TIME * 0.33) * 0.4;
		float band = smoothstep(foam_depth, foam_depth * 0.35, vertical) * smoothstep(0.004, 0.03, vertical);
		foam = smoothstep(0.5, 0.9, band * (0.3 + n * 0.9)) * foam_strength * shore;
	}

	float facing = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	float fresnel = (0.02 + 0.98 * pow(1.0 - facing, 5.0)) * shore;
	float cover = body + (1.0 - body) * fresnel;
	float alpha = mix(cover, 1.0, sheen_amount);
	vec3 surface = color * (body / max(cover, 1e-3));
	surface = mix(surface, sheen_color, sheen_amount / max(alpha, 1e-3));
	ALBEDO = mix(surface, foam_color, foam);
	ALPHA = clamp(alpha + foam, 0.0, 1.0);
	// Waves averaged by mip filtering (shorter normals) read as a rougher surface: no glitter far away.
	ROUGHNESS = clamp(0.04 + (1.0 - smoothness) * 1.4 + rain_here * 0.15, 0.04, 0.45) + foam * 0.6;
	SPECULAR = 0.35 * shore * (1.0 - foam);
	METALLIC = 0.0;

	vec2 fog = fog_at(p);
	SPECULAR *= fog.r;
	if (!has_bed) {
		ALBEDO *= mix(mix(0.15, 0.42, fog.g), 1.0, fog.r);
	}

	// The plan of a building being placed, on the surface: under the water its marks would fade with the depth.
	vec3 plan_albedo = ALBEDO;
	float plan_alpha = ALPHA;
	vec3 plan_glow = vec3(0.0);
	float plan_hidden = plan_over_surface(p, dFdx(p), dFdy(p), plan_albedo, plan_alpha, plan_glow);
	ALBEDO = plan_albedo;
	ALPHA = plan_alpha;
	EMISSION = plan_glow;
	SPECULAR *= 1.0 - plan_hidden;

	// Map barrier (World/MapBoundary.cs): the line on the surface (the ground's fades out below the water) as light added
	// on top, so the blend does not dim it, and the sea beyond the edge a little greyer and darker.
	if (boundary_strength > 0.0) {
		ALBEDO = boundary_cue(ALBEDO, p);
		vec3 boundary_light = boundary_line(p, boundary_s, boundary_px, length(VERTEX), 0.0, world_pos.y, true).rgb * shore;
		if (boundary_light.r + boundary_light.g + boundary_light.b > 0.0) {
			float boundary_alpha = max(ALPHA, 0.05);
			ALBEDO *= ALPHA / boundary_alpha;
			EMISSION = boundary_light / boundary_alpha;
			ALPHA = boundary_alpha;
		}
	}
}
