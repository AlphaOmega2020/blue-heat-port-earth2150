// Fog of war in the "Modern" style as a full-screen pass (game/src/World/FogOfWar.cs; the default "Original" style is
// fog_of_war_mist.gdshader). Every pixel is mapped back to the map cell it shows (from the depth buffer) and darkened
// by the local player's vision, so terrain, water beds, scenery and remembered buildings all dim together. The vision
// texture has one texel per cell: R = currently visible, G = explored (B and A belong to the mist), already blended over
// time on the CPU; a small tent filter on top of bilinear sampling gives soft edges a few cells wide. Drawn before the
// weather pass (render priority 98 vs 99), so clouds and their shadows lie over the darkened land too.
shader_type spatial;
render_mode unshaded, blend_mul, depth_draw_never, depth_test_disabled, cull_disabled, fog_disabled;

uniform sampler2D depth_tex : hint_depth_texture, filter_nearest, repeat_disable;
uniform sampler2D fog_vision : hint_default_white, filter_linear, repeat_disable;
uniform vec2 map_cells = vec2(1.0);
// Linear multipliers for explored-but-not-visible and never-seen cells (cool tint, terrain shape stays readable).
uniform vec3 explored_tint = vec3(0.42, 0.46, 0.56);
uniform vec3 unexplored_tint = vec3(0.15, 0.17, 0.23);
// Blur radius in cells and the strength of a slow noise that breaks up the round sight edges.
uniform float edge_softness = 1.25;
uniform float edge_noise = 0.35;
// Beyond the map (outskirts, World/Outskirts.cs) nothing is ever in sight: the edge's own state (blurred along the edge
// more the further out) fades over outside_fade cells, raggedly, into a mild dim (outside_lift of the way from
// explored_tint to no tint), so the playable area stays framed without a hard-edged slab around it.
uniform vec2 outside_fade = vec2(2.0, 24.0);
uniform float outside_lift = 0.55;

float hash(vec2 p) {
	return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
}

float value_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}

void vertex() {
	POSITION = vec4(VERTEX.xy, 1.0, 1.0);
}

vec2 vision_at(vec2 cell) {
	vec2 uv = cell / map_cells;
	vec2 d = edge_softness / map_cells;
	vec2 v = texture(fog_vision, uv).rg * 4.0;
	v += (texture(fog_vision, uv + vec2(d.x, 0.0)).rg + texture(fog_vision, uv - vec2(d.x, 0.0)).rg
		+ texture(fog_vision, uv + vec2(0.0, d.y)).rg + texture(fog_vision, uv - vec2(0.0, d.y)).rg) * 2.0;
	v += texture(fog_vision, uv + d).rg + texture(fog_vision, uv - d).rg
		+ texture(fog_vision, uv + vec2(d.x, -d.y)).rg + texture(fog_vision, uv + vec2(-d.x, d.y)).rg;
	return v / 16.0;
}

// Beyond the edge: the nearest edge point's vision, blurred over a spread that grows with the distance (a clamped
// texture would draw the edge texels out into straight stripes and a constant corner quadrant).
vec2 vision_outside(vec2 cell, float outside) {
	vec2 e = clamp(cell, vec2(0.0), map_cells);
	float s = min(outside * 0.8, 24.0);
	vec2 v = vision_at(e) * 2.0;
	v += vision_at(clamp(e + vec2(s, 0.0), vec2(0.0), map_cells)) + vision_at(clamp(e - vec2(s, 0.0), vec2(0.0), map_cells));
	v += vision_at(clamp(e + vec2(0.0, s), vec2(0.0), map_cells)) + vision_at(clamp(e - vec2(0.0, s), vec2(0.0), map_cells));
	return v / 6.0;
}

void fragment() {
	float depth = textureLod(depth_tex, SCREEN_UV, 0.0).r;
	vec3 multiplier = vec3(1.0);
	// Reverse Z: the sky (nothing drawn) is at depth 0 and stays untouched.
	if (depth > 0.0) {
		vec4 world = INV_VIEW_MATRIX * INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, depth, 1.0);
		vec2 cell = world.xz / world.w;
		float outside = length(max(max(-cell, cell - map_cells), vec2(0.0)));
		vec2 v = outside > 0.0 ? vision_outside(cell, outside) : vision_at(cell);
		// Noise only moves the transition zone (v between 0 and 1), never fully visible or fully hidden cells.
		float n = (value_noise(cell * 0.45 + TIME * 0.06) - 0.5) * edge_noise;
		v = clamp(v + n * v * (1.0 - v) * 4.0, 0.0, 1.0);
		v = smoothstep(0.0, 1.0, v);
		vec3 fogged = mix(unexplored_tint, explored_tint, v.g);
		multiplier = mix(fogged, vec3(1.0), v.r);
		if (outside > 0.0) {
			float ragged = (value_noise(cell * 0.06) * 0.65 + value_noise(cell * 0.21) * 0.35 - 0.5) * 12.0;
			float fade = smoothstep(outside_fade.x, outside_fade.y, outside + ragged) * smoothstep(0.0, 1.5, outside);
			multiplier = mix(multiplier, mix(explored_tint, vec3(1.0), outside_lift), fade);
		}
	}
	ALBEDO = multiplier;
}
