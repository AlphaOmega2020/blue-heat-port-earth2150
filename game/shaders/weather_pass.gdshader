// Weather as a full-screen pass (Atmosphere.WeatherPass), drawn after the scene and the fog of war. Every pixel
// is mapped back to the world point it shows (depth buffer), which then gets, in this order:
//   1. cloud shadow: the cloud layer above it along the sun direction (weather.gdshaderinc);
//   2. atmospheric ground fog: by horizontal distance from the camera focus (the area around it stays clear), thicker
//      in low ground; strength and colour follow the time of day and the weather at the focus;
//   3. local haze from the weather systems at that point: rain and snow showers, fog banks (filling low ground), dust
//      storms, ash;
//   4. visible clouds where the view ray crosses the cloud base (only when zoomed out far, see cloud_layer.w).
// Output is premultiplied: result = add + scene * (1 - alpha), i.e. a multiply (shadow) and an over (fog, clouds) in
// one blend. The pass never looks at units or vision, so it cannot reveal anything (units out of sight are not drawn
// at all); it lies over the fog of war (render priority 99 after its 98), so clouds and haze drift over unexplored land.
shader_type spatial;
render_mode unshaded, blend_premul_alpha, depth_draw_never, depth_test_disabled, cull_disabled, fog_disabled, shadows_disabled;

#include "res://shaders/weather.gdshaderinc"

uniform sampler2D depth_tex : hint_depth_texture, filter_nearest, repeat_disable;
// R = fog bank, G = dust, B = ash (WeatherMap, same rect as weather_map).
uniform sampler2D haze_map : hint_default_black, filter_linear, repeat_disable;
uniform vec3 focus;
// Ground fog as in the original: hidden share = clamp(A * d^B + C, 0, 255) / 255 with x = A, y = B, z = C, and
// w = how much hills rise out of it. d = atmo_view.x + horizontal distance from the focus * atmo_view.y (cells);
// atmo_view.z caps the share and atmo_view.w scales it (a light haze by the clock, stronger in thick weather).
uniform vec4 atmo = vec4(0.0, 1.0, -255.0, 0.35);
uniform vec4 atmo_view = vec4(8.0, 1.0, 0.9, 0.35);
uniform vec3 atmo_color = vec3(0.5);
// World heights: fog fills ground below x completely, thinning out up to y.
uniform vec2 low_ground = vec2(0.0, 6.0);
uniform vec3 bank_color = vec3(0.6);
uniform vec3 dust_color = vec3(0.55, 0.42, 0.28);
uniform vec3 ash_color = vec3(0.2, 0.18, 0.17);
uniform vec3 cloud_lit = vec3(0.9);
uniform vec3 cloud_dark = vec3(0.4);

float hash21(vec2 p) {
	return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
}

float vnoise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x), mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x), u.y);
}

void vertex() {
	POSITION = vec4(VERTEX.xy, 1.0, 1.0);
}

void fragment() {
	float depth = textureLod(depth_tex, SCREEN_UV, 0.0).r;
	vec4 wp = INV_VIEW_MATRIX * INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, depth, 1.0);
	vec3 world = wp.xyz / wp.w;
	vec3 cam = CAMERA_POSITION_WORLD;
	// Reverse Z: the sky (nothing drawn) is at depth 0.
	bool sky = depth <= 0.0;

	float keep = 1.0;
	vec3 add = vec3(0.0);

	if (!sky) {
		keep = cloud_shadow(world);
	}

	// Atmospheric fog by distance from the focus, the sky counting as far away. Low ground holds more of it; the height
	// threshold is frayed by noise, since on coarse geometry (the outskirts' outer rings) a plain one would draw the
	// triangles' straight edges.
	float fray = vnoise(world.xz * 0.11 + 3.1) * 0.65 + vnoise(world.xz * 0.37 - 1.7) * 0.35;
	float low = 1.0 - smoothstep(low_ground.x, low_ground.y, world.y + (fray - 0.5) * 3.0);
	if (atmo.x > 0.001) {
		float h = sky ? 1e4 : length(world.xz - focus.xz);
		float wisp = vnoise(world.xz * 0.06 + cloud_offset * 0.02) * 0.5 + vnoise(world.xz * 0.17 - cloud_offset * 0.03) * 0.5;
		float d = atmo_view.x + max(h + (wisp - 0.5) * 8.0, 0.0) * atmo_view.y;
		float a = min(clamp((atmo.x * pow(d, atmo.y) + atmo.z) / 255.0, 0.0, 1.0) * atmo_view.w, atmo_view.z);
		a *= mix(1.0 - atmo.w, 1.0, sky ? 1.0 : low);
		add = add * (1.0 - a) + atmo_color * a;
		keep *= 1.0 - a;
	}

	if (!sky) {
		vec2 uv = (world.xz - weather_map_rect.xy) / max(weather_map_rect.zw, vec2(1.0));
		vec3 haze = texture(haze_map, uv).rgb;
		// Rain and snow showers veil the ground under them (seen from afar, where they fall shows).
		float zoomed = smoothstep(50.0, 160.0, distance(cam, focus));
		float veil = clamp(texture(weather_map, uv).b, 0.0, 1.0) * mix(0.06, 0.26, zoomed);
		add = add * (1.0 - veil) + bank_color * 0.85 * veil;
		keep *= 1.0 - veil;
		if (haze.r + haze.g + haze.b > 0.004) {
			float n = vnoise(world.xz * 0.08 + cloud_offset * 0.05) * 0.6 + vnoise(world.xz * 0.23 - cloud_offset * 0.04) * 0.4;
			// Fog banks lie in low ground; their tops are ragged.
			float bank = clamp(haze.r * (0.6 + 0.8 * n) * mix(0.3, 1.0, low), 0.0, 0.72);
			add = add * (1.0 - bank) + bank_color * bank;
			keep *= 1.0 - bank;
			float dust = clamp(haze.g * (0.55 + 0.6 * n) * 0.6, 0.0, 0.6);
			add = add * (1.0 - dust) + dust_color * dust;
			keep *= 1.0 - dust;
			float ash = clamp(haze.b * (0.5 + 0.6 * n) * 0.6, 0.0, 0.7);
			add = add * (1.0 - ash) + ash_color * ash;
			keep *= 1.0 - ash;
		}
	}

	// Visible clouds between a high camera and the ground: one slab, lit from the sun side.
	if (cloud_layer.w > 0.001) {
		vec3 dir = world - cam;
		float base = cloud_layer.x + (sky ? 0.0 : 0.0);
		if (cam.y > base && dir.y < 0.0 && (sky || world.y < base)) {
			vec3 p = cam + dir * ((base - cam.y) / dir.y);
			float dens = cloud_density_at(p.xz);
			if (dens > 0.004) {
				float lit = cloud_density_at(p.xz + normalize(cloud_sun.xz + vec2(1e-4)) * 4.0);
				float c = clamp(dens * 1.4, 0.0, 1.0) * cloud_layer.w;
				// Darker where thick, lit where the sun side is thinner (cheap relief).
				// Rain clouds (dense cover below them) are grey.
				float cover = weather_local(p.xz).a;
				vec3 col = mix(cloud_lit, cloud_dark, clamp(dens * 0.4 + cover * 0.45 + (lit - dens) * 2.0, 0.0, 1.0));
				add = add * (1.0 - c) + col * c;
				keep *= 1.0 - c;
			}
		}
	}

	ALBEDO = add;
	ALPHA = 1.0 - keep;
}
