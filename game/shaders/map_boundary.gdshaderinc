// The light map barrier (World/MapBoundary.cs, option "Kartengrenze anzeigen"; only with the outskirts): a faint,
// cool white-cyan survey line on the ground and on the water along the inner edge of the map's closed border, where vehicles
// stop, stronger close to the camera and where the player's own units are near it, and a soft desaturation and darkening of the sea
// beyond the map's own edge (the terrain shader's outskirts cue does the same for the land). Included by the terrain, both water styles
// and lava; everything here is off while boundary_strength is 0 (no outskirts, the option off, the menu background).
// The line is part of the surface, so the fog of war passes (render priority 98) and the weather pass (99) draw over it
// like over the ground: unexplored land keeps its mist, and the line shows nothing the player has not seen.
// Shaders that declare env_daylight themselves define MAP_BOUNDARY_HAS_DAYLIGHT before including this file.

uniform float boundary_strength = 0.0;
// Size of the map in cells (it spans 0..boundary_map on X/Z).
uniform vec2 boundary_map = vec2(1.0);
// The line's rectangle in cells: its top-left corner (xy) and size (zw).
uniform vec4 boundary_rect = vec4(0.0, 0.0, 1.0, 1.0);
// One texel per vertex of the line's loop (clockwise from the top-left corner): R = how close the
// player's units are (0..1), G = water level at that vertex as drawn (-1000 where it is dry).
uniform sampler2D boundary_profile : filter_nearest, repeat_disable;
// Linear colour of the line: cool white-cyan, faction-neutral.
uniform vec3 boundary_color = vec3(0.5, 0.86, 1.0);
// Albedo multiplier under the line, so it reads on snow and sand by day, where added light alone washes out.
uniform vec3 boundary_tint = vec3(0.42, 0.8, 1.0);
// Cue beyond the edge on water and lava: desaturation and darkening reached boundary_cue_width cells out.
uniform float boundary_desaturate = 0.0;
uniform float boundary_darken = 0.0;
uniform float boundary_cue_width = 16.0;
#ifndef MAP_BOUNDARY_HAS_DAYLIGHT
global uniform float env_daylight;
#endif

// Every parameter and local below starts with "bd_": an include shares one scope with the shader that includes it, and
// a local named like one of its uniforms (lava's "glow") does not compile.

// Signed distance (cells) from bd_p to the line: negative inside its rectangle, positive beyond it (rounded around the
// corners outside).
float boundary_signed(vec2 bd_p) {
	vec2 bd_m = boundary_rect.zw;
	bd_p -= boundary_rect.xy;
	float bd_outside = length(max(max(-bd_p, bd_p - bd_m), vec2(0.0)));
	float bd_inside = min(min(bd_p.x, bd_p.y), min(bd_m.x - bd_p.x, bd_m.y - bd_p.y));
	return bd_outside > 0.0 ? bd_outside : -bd_inside;
}

// Position along the line's loop of its point nearest to bd_p (north side 0..W, then east, south and west).
float boundary_u(vec2 bd_p) {
	vec2 bd_m = boundary_rect.zw;
	bd_p -= boundary_rect.xy;
	vec2 bd_e = clamp(bd_p, vec2(0.0), bd_m);
	if (all(equal(bd_e, bd_p))) {
		float bd_k = min(min(bd_p.x, bd_m.x - bd_p.x), min(bd_p.y, bd_m.y - bd_p.y));
		bd_e = bd_k == bd_p.y ? vec2(bd_p.x, 0.0) : bd_k == bd_m.y - bd_p.y ? vec2(bd_p.x, bd_m.y) : bd_k == bd_p.x ? vec2(0.0, bd_p.y) : vec2(bd_m.x, bd_p.y);
	}
	if (bd_e.y <= 0.0) {
		return bd_e.x;
	}
	if (bd_e.x >= bd_m.x) {
		return bd_m.x + bd_e.y;
	}
	if (bd_e.y >= bd_m.y) {
		return 2.0 * bd_m.x + bd_m.y - bd_e.x;
	}
	return 2.0 * (bd_m.x + bd_m.y) - bd_e.y;
}

// The survey line at bd_p, with bd_s = boundary_signed(bd_p) and bd_px = fwidth(bd_s) (cells per pixel across the line,
// taken in uniform control flow by the caller). bd_view is the distance from the camera, bd_luma the surface's
// brightness (0..1), bd_y its height; on the ground (bd_liquid false) the line fades out under water, where the
// water's surface draws it instead. Returns rgb = light to add, a = how much the surface below takes boundary_tint.
vec4 boundary_line(vec2 bd_p, float bd_s, float bd_px, float bd_view, float bd_luma, float bd_y, bool bd_liquid) {
	float bd_a = abs(bd_s);
	if (boundary_strength <= 0.0 || bd_a > 4.0) {
		return vec4(0.0);
	}
	float bd_u = boundary_u(bd_p);
	int bd_n = textureSize(boundary_profile, 0).x;
	float bd_w = mod(bd_u, float(bd_n));
	int bd_i = int(floor(bd_w));
	float bd_f = bd_w - float(bd_i);
	vec2 bd_p0 = texelFetch(boundary_profile, ivec2(bd_i % bd_n, 0), 0).rg;
	vec2 bd_p1 = texelFetch(boundary_profile, ivec2((bd_i + 1) % bd_n, 0), 0).rg;
	float bd_units = clamp(mix(bd_p0.r, bd_p1.r, bd_f), 0.0, 1.0);
	float bd_level = bd_f < 0.5 ? bd_p0.g : bd_p1.g;
	float bd_shown = bd_liquid ? 1.0 : smoothstep(bd_level - 0.3, bd_level - 0.03, bd_y);
	// Close to the camera at full strength, far out (whole-map zoom) a barely visible thread.
	float bd_zoom = 1.0 - smoothstep(30.0, 240.0, bd_view);
	// Core: a tenth of a cell wide close up; never thinner than about a pixel, fading in proportion instead, so far out
	// it neither aliases nor grows into a band.
	float bd_width = 0.05;
	float bd_sigma = max(bd_width, bd_px * 0.7);
	float bd_core = exp(-0.5 * (bd_a / bd_sigma) * (bd_a / bd_sigma)) * sqrt(bd_width / bd_sigma);
	// Soft glow around it, wider and brighter where the player's units are near the edge.
	float bd_halo = exp(-bd_a / (mix(0.55, 1.3, bd_units) * max(1.0, bd_px * 1.5))) * (1.0 - smoothstep(3.0, 4.0, bd_a));
	// Survey ticks every 4 cells, close up only.
	float bd_t = abs(fract(bd_u * 0.25 + 0.5) - 0.5) * 4.0;
	float bd_tick = (1.0 - smoothstep(0.025, 0.025 + bd_px * 1.5, bd_t)) * (1.0 - smoothstep(0.18, 0.3, bd_a)) * smoothstep(0.55, 0.85, bd_zoom);
	// A slow shimmer running along the line (holographic, never blinking).
	float bd_shimmer = 0.86 + 0.14 * sin(bd_u * 0.7 - TIME * 1.3) * sin(bd_u * 0.19 + TIME * 0.45);
	float bd_strength = boundary_strength * mix(0.25, 1.0, bd_zoom) * (1.0 + 1.3 * bd_units) * bd_shown;
	float bd_line = ((bd_core + bd_tick * 0.45) * bd_shimmer + bd_halo * mix(0.1, 0.32, bd_units)) * bd_strength;
	float bd_day = clamp(env_daylight, 0.0, 1.0);
	// Bright ground by day (snow, sand) mostly takes the tint, where added light alone would wash out; dark ground and
	// the night get the glow (much less of it by night, when everything around is dark).
	float bd_bright = smoothstep(0.25, 0.65, bd_luma) * bd_day;
	// On water and lava a little less: the line lies on an open, even surface there and reads more easily.
	vec3 bd_light = boundary_color * bd_line * mix(0.1, 0.55, bd_day) * mix(1.0, 0.45, bd_bright) * (bd_liquid ? 0.7 : 1.0);
	float bd_tint = clamp(bd_line * (0.3 + 0.45 * bd_bright), 0.0, 0.85);
	return vec4(bd_light, bd_tint);
}

// Distance beyond the edge of the map (0 inside).
float boundary_outside(vec2 bd_p) {
	return length(max(max(-bd_p, bd_p - boundary_map), vec2(0.0)));
}

// The colour bd_c of water or lava at bd_p, desaturated and darkened beyond the edge (a soft gradient, a little more
// far out).
vec3 boundary_cue(vec3 bd_c, vec2 bd_p) {
	if (boundary_desaturate <= 0.0 && boundary_darken <= 0.0) {
		return bd_c;
	}
	float bd_out = boundary_outside(bd_p);
	float bd_cue = smoothstep(0.0, boundary_cue_width, bd_out) * (1.0 + smoothstep(boundary_cue_width, boundary_cue_width * 12.0, bd_out) * 0.6);
	float bd_gray = dot(bd_c, vec3(0.299, 0.587, 0.114));
	return mix(bd_c, vec3(bd_gray), min(boundary_desaturate * bd_cue, 0.8)) * (1.0 - boundary_darken * min(bd_cue, 1.0));
}
