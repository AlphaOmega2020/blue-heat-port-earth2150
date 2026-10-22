// Modern water, first pass (option "Neues Wasser", see World.WaterStyle; water_modern.gdshader is the surface). It is
// the surface material's next pass with a lower render priority, so it is drawn just before the surface, and multiplies
// what lies below the water by the light that survives the way down to the bed and back up to the eye, per colour
// channel: red fades first, so sand under shallow water turns turquoise and deeper ground blue and then dark. In sunlight
// the bed also gets moving caustics (a web of focused light from the waves above). Unshaded and unfogged: the bed was
// already lit and fogged when it was drawn.
shader_type spatial;
render_mode unshaded, blend_mul, depth_draw_never, cull_back, fog_disabled, shadows_disabled;

// Extinction per unit of light path (red, green, blue).
uniform vec3 absorption = vec3(0.46, 0.13, 0.085);
// Vertical depth over which the water fades in at the shoreline (as in the surface pass).
uniform float shore_fade = 0.05;
// Caustic cells per cell and brightness.
uniform float caustic_scale = 2.1;
uniform float caustic_strength = 0.85;
// RenderQuality: 0 = absorption only; 1 and 2 = + caustics close up.
uniform int quality = 2;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear;
#include "res://shaders/weather.gdshaderinc"
global uniform float env_daylight;

varying vec3 world_pos;

vec2 hash2(vec2 p) {
	p = vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)));
	return fract(sin(p) * 43758.5453);
}

// Distance from the nearest to the second nearest of drifting feature points (one per cell): 0 on the cell borders.
float cell_borders(vec2 p, float t) {
	vec2 cell = floor(p);
	vec2 f = fract(p);
	float d1 = 8.0;
	float d2 = 8.0;
	for (int y = -1; y <= 1; y++) {
		for (int x = -1; x <= 1; x++) {
			vec2 o = vec2(float(x), float(y));
			vec2 h = hash2(cell + o);
			vec2 d = o + 0.5 + 0.38 * sin(t * (0.5 + 0.5 * h) + 6.2831 * h) - f;
			float dd = dot(d, d);
			if (dd < d1) {
				d2 = d1;
				d1 = dd;
			} else if (dd < d2) {
				d2 = dd;
			}
		}
	}
	return sqrt(d2) - sqrt(d1);
}

// Caustics: two cell patterns with bent borders, bright thin lines where light gathers.
float caustics(vec2 p, float t) {
	vec2 q = p + 0.28 * vec2(sin(p.y * 1.3 + t * 0.7), sin(p.x * 1.1 - t * 0.6));
	float a = cell_borders(q, t);
	float b = cell_borders(q * 1.63 + vec2(4.3, 1.7), t * 1.27 + 2.0);
	return exp(-a * 10.0) + exp(-b * 12.0) * 0.55;
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	float scene_depth = texture(depth_texture, SCREEN_UV).r;
	vec3 tint = vec3(1.0);
	// Reverse Z: nothing behind the water (sky past the map edge) leaves nothing to tint.
	if (scene_depth > 0.0) {
		vec4 scene_view = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, scene_depth, 1.0);
		scene_view.xyz /= scene_view.w;
		vec3 bed = (INV_VIEW_MATRIX * vec4(scene_view.xyz, 1.0)).xyz;
		float path = distance(scene_view.xyz, VERTEX);
		float vertical = max(world_pos.y - bed.y, 0.0);
		// Vertex alpha fades the surface out towards lake corners without a level (TerrainRenderer.BuildWaterChunk).
		float shore = smoothstep(0.0, shore_fade, vertical) * smoothstep(0.0, 1.0, COLOR.a);
		// Sunlight goes down to the bed, then the view ray comes back up through the water.
		tint = exp(-absorption * (path + vertical));
		if (quality >= 1) {
			float dist = length(VERTEX);
			float sun = smoothstep(0.05, 0.35, cloud_sun.y) * clamp(env_daylight, 0.0, 1.0);
			float amount = caustic_strength * sun * smoothstep(0.03, 0.25, vertical) * exp(-vertical * 0.3)
				* (1.0 - smoothstep(35.0, 85.0, dist)) * (1.0 - 0.7 * clamp(weather_local(bed.xz).b, 0.0, 1.0));
			if (amount > 0.004) {
				tint *= 1.0 + min(caustics(bed.xz * caustic_scale, TIME * 0.9), 1.2) * amount;
			}
		}

		tint = mix(vec3(1.0), tint, shore);
	}

	ALBEDO = tint;
}
