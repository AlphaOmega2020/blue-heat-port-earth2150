// Lava for the liquid of Volcanic / Lava Pits levels (MIS mode 2): the original LAVA.TEX animation, cross-faded and
// drifting slowly with a noise-driven flow, its glowing cracks emitted so they bloom, and a faint heat glow in the crust.
// The edge fades in over a short depth so the shoreline is soft.
shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_back, specular_schlick_ggx;

uniform sampler2DArray lava_frames : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float frame_count = 16.0;
uniform float fps = 5.0;
// Texture repeats per cell, flow drift (repeats per second) and emission strength of the cracks.
uniform float tile_scale = 0.5;
uniform float flow_speed = 0.01;
uniform float glow = 4.0;
uniform vec3 heat_color : source_color = vec3(1.0, 0.32, 0.06);
uniform float shore_fade = 0.06;
// RenderQuality: 2 adds a second, larger texture layer that breaks up the repetition.
uniform int quality = 2;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear;
// The light map barrier: its line on the lava along the edge of the playable square, and the cue beyond it.
#include "res://shaders/map_boundary.gdshaderinc"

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

vec3 lava_at(vec2 uv) {
	float frame = TIME * fps;
	return mix(texture(lava_frames, vec3(uv, mod(floor(frame), frame_count))).rgb,
		texture(lava_frames, vec3(uv, mod(floor(frame) + 1.0, frame_count))).rgb, fract(frame));
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	vec2 p = world_pos.xz;
	float boundary_s = boundary_signed(p);
	float boundary_px = fwidth(boundary_s);
	vec2 flow = vec2(noise(p * 0.11 + TIME * 0.03), noise(p * 0.11 + 7.3 - TIME * 0.025)) - 0.5;
	vec2 uv = p * tile_scale + flow * 0.6 + vec2(TIME * flow_speed, TIME * flow_speed * 0.4);
	vec3 c = lava_at(uv);
	if (quality >= 2) {
		vec2 uv2 = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8)) * p * tile_scale * 0.43 - flow * 0.4 + vec2(-TIME * flow_speed * 0.7, 0.21);
		c = mix(c, lava_at(uv2), 0.35);
	}

	// Red cracks glow; the crust stays dark and dimly hot.
	float heat = smoothstep(0.12, 0.55, c.r - max(c.g, c.b));
	float pulse = 0.8 + 0.4 * noise(p * 0.35 + vec2(TIME * 0.12, -TIME * 0.09));
	// The hottest cores shift from the texture's red towards orange.
	vec3 hot = mix(c, vec3(c.r, c.r * 0.45, c.r * 0.08), heat * heat);
	ALBEDO = c * (1.0 - heat) * 0.6;
	EMISSION = (hot * heat * glow + heat_color * 0.05) * pulse;
	ROUGHNESS = 0.75;
	METALLIC = 0.0;

	float scene_depth = texture(depth_texture, SCREEN_UV).r;
	vec4 scene_view = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, scene_depth, 1.0);
	scene_view.xyz /= scene_view.w;
	float bed_y = (INV_VIEW_MATRIX * vec4(scene_view.xyz, 1.0)).y;
	ALPHA = scene_depth > 0.0 ? smoothstep(0.0, shore_fade, world_pos.y - bed_y) : 1.0;

	// Map barrier (World/MapBoundary.cs): the line on the surface, and the lava beyond the edge a little greyer and darker.
	if (boundary_strength > 0.0) {
		ALBEDO = boundary_cue(ALBEDO, p);
		EMISSION = boundary_cue(EMISSION, p) + boundary_line(p, boundary_s, boundary_px, length(VERTEX), 0.0, world_pos.y, true).rgb;
	}
}
