// Fog of war in the original's look ("Original" style, game/src/World/FogOfWar.cs): unexplored land lies under a thick,
// slowly drifting mist that follows the light (light grey-white by day, warm at dusk, dark blue-grey at night), like a
// low cloud bank on the land. Full-screen pass drawn after the scene and before the weather pass (render priority 98 vs
// 99), so cloud shadows, visible clouds, ground fog and haze lie over the mist like over the rest of the land (the
// weather pass never looks at units or vision, and units out of sight are not drawn at all). Every pixel is mapped back
// to the world point it shows (depth buffer) and covered by mist by how far that point lies inside the unexplored area.
// fog_vision has one texel per cell, blended over time on the CPU:
//   R = currently visible, G = explored, B = distance into the unexplored area (cells / depth_cells, 0 = explored),
//   A = local ground height (height_range.x + A * height_range.y), a blurred reference for "hill" and "valley".
// The mist starts at the explored edge, thickens inwards (opaque after about mist_reach cells), hills near the edge
// rise out of it and valleys fill up. Explored land stays clear (out_of_sight adds an optional faint shade where it is
// not in sight right now). Beyond the map edge (outskirts) the edge's mist reaches out and thins away over a couple of
// dozen cells, so the unexplored map ends in a soft, ragged bank instead of a box; beyond explored edges the land is
// clear. Zoomed out, the mist shows more of its own structure (billows lit from the sun side, a slow swell) and the
// relief of the land beneath (shaded from the blurred ground heights, never from the scene), so it is never a flat sheet.
// Output is premultiplied: result = mist * a + scene * (1 - a) * cue.
shader_type spatial;
render_mode unshaded, blend_premul_alpha, depth_draw_never, depth_test_disabled, cull_disabled, fog_disabled, shadows_disabled;

// Weather globals and weather_local() (falls back to the map-wide values until the weather map is published).
#include "res://shaders/weather.gdshaderinc"
global uniform float env_daylight;
global uniform vec3 env_sky_color;

uniform sampler2D depth_tex : hint_depth_texture, filter_nearest, repeat_disable;
uniform sampler2D fog_vision : hint_default_white, filter_linear, repeat_disable;
uniform vec2 map_cells = vec2(1.0);
// B channel scale (cells at B = 1) and the ground height encoding of the A channel.
uniform float depth_cells = 16.0;
uniform vec2 height_range = vec2(0.0, 1.0);
// Cells into the unexplored area at which the mist hides the ground completely, and its greatest opacity.
uniform float mist_reach = 5.0;
uniform float mist_opacity = 1.0;
// Mist depth (cells) given or taken per world unit of height below or above the local ground, near the edge only.
uniform float hill_rise = 0.4;
// Darkening of explored cells that are out of sight right now (0 = none, as in the original).
uniform float out_of_sight = 0.0;
// Mist colour at full daylight and at night (linear, before exposure and tonemapping), and how much it takes the
// sky's hue (dusk, overcast, night blue).
uniform vec3 mist_day = vec3(0.6, 0.61, 0.63);
uniform vec3 mist_night = vec3(0.075, 0.09, 0.13);
uniform float sky_tint = 0.4;
// The scene's light (FogOfWar sets it every frame from the sun/moon and the ambient light, linear): the mist is then a
// grey-white albedo lit like the terrain, so it warms at dusk and turns blue at night with the rest of the picture.
// light_mix = 0 uses the env_daylight colours above instead (no light found).
uniform vec3 mist_light = vec3(1.0);
uniform float light_mix = 0.0;
uniform vec3 mist_albedo = vec3(0.34, 0.345, 0.355);
// Underground (tunnels): a dark smoke instead of the white mist.
uniform float underground = 0.0;
uniform vec3 mist_underground = vec3(0.012, 0.011, 0.010);
// Beyond the map (outskirts): cells beyond the edge over which the edge's mist thins away (ragged by the billows).
uniform vec2 outside_fade = vec2(0.0, 22.0);
// Zoom (camera height above the mist's ground, cells) over which the far look takes over.
uniform vec2 far_zoom = vec2(70.0, 240.0);
// Relief of the land beneath in the mist's light and shade: slope exaggeration of the blurred ground, and strength
// close up and zoomed out.
uniform float relief_scale = 3.0;
uniform vec2 relief_strength = vec2(0.12, 0.4);

float hash12(vec2 p) {
	vec3 p3 = fract(vec3(p.xyx) * 0.1031);
	p3 += dot(p3, p3.yzx + 33.33);
	return fract((p3.x + p3.y) * p3.z);
}

float vnoise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash12(i), hash12(i + vec2(1.0, 0.0)), u.x), mix(hash12(i + vec2(0.0, 1.0)), hash12(i + vec2(1.0, 1.0)), u.x), u.y);
}

// Four octaves, each turned against the last so the grid never shows.
float fbm(vec2 p) {
	const mat2 turn = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));
	float sum = 0.0;
	float amp = 0.5;
	for (int i = 0; i < 4; i++) {
		sum += amp * vnoise(p);
		p = turn * p * 2.03 + vec2(17.3, 9.1);
		amp *= 0.5;
	}
	return sum / 0.9375;
}

// Vision at a map position. Beyond the edge: the nearest edge point's, blurred over a spread that grows with the
// distance (a clamped texture would draw its edge texels out into straight stripes and a constant corner quadrant).
vec4 vision(vec2 cell, float outside) {
	if (outside <= 0.0) {
		return texture(fog_vision, cell / map_cells);
	}
	vec2 e = clamp(cell, vec2(0.0), map_cells);
	float s = min(outside * 0.8, 24.0);
	vec4 v = texture(fog_vision, e / map_cells) * 2.0;
	v += texture(fog_vision, clamp(e + vec2(s, 0.0), vec2(0.0), map_cells) / map_cells);
	v += texture(fog_vision, clamp(e - vec2(s, 0.0), vec2(0.0), map_cells) / map_cells);
	v += texture(fog_vision, clamp(e + vec2(0.0, s), vec2(0.0), map_cells) / map_cells);
	v += texture(fog_vision, clamp(e - vec2(0.0, s), vec2(0.0), map_cells) / map_cells);
	return v / 6.0;
}

float ground_at(vec2 cell) {
	return height_range.x + texture(fog_vision, cell / map_cells).a * height_range.y;
}

void vertex() {
	POSITION = vec4(VERTEX.xy, 1.0, 1.0);
}

void fragment() {
	float depth = textureLod(depth_tex, SCREEN_UV, 0.0).r;
	vec3 mist = vec3(0.0);
	float keep = 1.0;
	// Reverse Z: the sky (nothing drawn) is at depth 0 and stays untouched.
	if (depth > 0.0) {
		vec4 wp = INV_VIEW_MATRIX * INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, depth, 1.0);
		vec3 world = wp.xyz / wp.w;
		vec2 cell = world.xz;
		float outside = length(max(max(-cell, cell - map_cells), vec2(0.0)));
		vec4 v = vision(cell, outside);
		float inside = v.b * depth_cells;
		// Slow drift (the weather's wind moves it a little), two layers: large billows and finer, warped wisps.
		vec2 drift = vec2(0.11, 0.05) * TIME + cloud_offset * 0.08;
		float billow = fbm(cell * 0.085 + drift);
		// Beyond the edge the mist thins away over outside_fade, its front frayed by large, slow swirls and the billows.
		float fray = outside > 0.0 ? (fbm(cell * 0.055 + drift * 0.2 + vec2(5.3, 1.9)) - 0.5) * 36.0 + (billow - 0.5) * 10.0 : 0.0;
		// The fray grows with the distance, so the mist leaves the edge itself evenly (no line along it).
		float thin = smoothstep(outside_fade.x, outside_fade.y, max(outside + fray * smoothstep(0.0, 14.0, outside), 0.0));
		float d = inside * (1.0 - 0.5 * thin);
		if (d > 0.02) {
			float wisp = fbm(cell * 0.29 - drift * 1.6 + vec2(billow * 1.7, -billow));
			float ground = height_range.x + v.a * height_range.y;
			float near_edge = 1.0 - smoothstep(mist_reach * 0.6, mist_reach * 1.6, inside);
			float rise = underground > 0.5 ? 0.0 : (world.y - ground) * hill_rise * near_edge;
			rise = clamp(rise, -3.0, 2.5);
			// Cloudy edge: the noise speeds up or slows down the thickening, and frays the edge from a cell inside.
			float m = d * (0.6 + 0.8 * billow) + (wisp - 0.5) * 2.2 * smoothstep(0.3, 2.0, d) - rise;
			float a = smoothstep(0.0, 1.0, clamp(m / mist_reach, 0.0, 1.0));
			a = sqrt(a) * mist_opacity * (1.0 - thin);

			float day = clamp(env_daylight, 0.0, 1.0);
			vec3 sky = max(env_sky_color, vec3(0.0));
			vec3 hue = clamp(sky / max(dot(sky, vec3(0.2126, 0.7152, 0.0722)), 0.02), vec3(0.0), vec3(1.8));
			vec3 col = mix(mist_night, mist_day, smoothstep(0.0, 1.0, day)) * mix(vec3(1.0), hue, sky_tint);
			vec3 lit = mist_albedo * max(mist_light, vec3(0.0));
			lit = mix(vec3(dot(lit, vec3(0.2126, 0.7152, 0.0722))), lit, 0.6);
			col = mix(col, lit, light_mix);
			// Local weather: snow on the ground whitens it, thick cloud greys it a little.
			vec4 w = weather_local(cell);
			float grey = dot(col, vec3(0.2126, 0.7152, 0.0722));
			col = mix(col, vec3(grey) * vec3(1.0, 1.015, 1.04) * 1.05, clamp(max(w.g, weather_snow_cover), 0.0, 1.0) * 0.6);
			col *= 1.0 - 0.12 * clamp(w.a, 0.0, 1.0);

			// Zoomed out the mist's own structure counts for more: deeper billows, a slow swell, billows lit from the
			// sun side, and the land beneath in light and shade.
			float far = smoothstep(far_zoom.x, far_zoom.y, CAMERA_POSITION_WORLD.y - ground);
			vec3 sun = normalize(cloud_sun + vec3(0.0, 1e-3, 0.0));
			// Billows lit on top, darker in their folds.
			float grain = 0.3 * wisp + 0.16 * (billow - 0.5);
			col *= (0.84 + grain + (grain - 0.15) * 0.25 * far) * (1.0 + 0.18 * far);
			if (far > 0.001) {
				float swell = fbm(cell * 0.021 + drift * 0.35 + vec2(3.1, 7.7));
				float toward = fbm((cell + sun.xz * 3.5) * 0.085 + drift);
				col *= (1.0 + (swell - 0.5) * 0.16 * far) * (1.0 + clamp((billow - toward) * 1.2, -0.12, 0.12) * far);
			}
			// Relief from the blurred ground heights (terrain only), fading out beyond the edge where they clamp.
			float relief = mix(relief_strength.x, relief_strength.y, far) * (1.0 - smoothstep(0.0, 4.0, outside)) * (1.0 - underground);
			if (relief > 0.001) {
				const float R = 2.0;
				vec2 grad = vec2(ground_at(cell + vec2(R, 0.0)) - ground_at(cell - vec2(R, 0.0)),
					ground_at(cell + vec2(0.0, R)) - ground_at(cell - vec2(0.0, R))) / (2.0 * R) * relief_scale;
				vec3 n = normalize(vec3(-grad.x, 1.0, -grad.y));
				float shade = (dot(n, sun) - sun.y) / max(sun.y + 0.3, 0.3);
				col *= 1.0 + clamp(shade, -0.6, 0.6) * relief;
			}
			col = underground > 0.5 ? mist_underground * (0.75 + 0.5 * wisp) : col;
			mist = col * a;
			keep = 1.0 - a;
		}
		// Explored but out of sight: an optional faint shade (none by default, like the original).
		keep *= 1.0 - out_of_sight * (1.0 - smoothstep(0.0, 1.0, v.r)) * step(outside, 0.0);
	}
	ALBEDO = mist;
	ALPHA = 1.0 - keep;
}
