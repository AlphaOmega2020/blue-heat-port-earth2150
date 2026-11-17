// Modern water (option "Neues Wasser", see World.WaterStyle; the default look is water.gdshader). Two passes on the same
// surface: water_modern_absorb.gdshader runs first and tints what lies below per colour channel (absorption, caustics);
// this pass then adds the light scattered back out of the water body (turquoise over shallows, deep blue further out),
// the Fresnel reflection of the sky and of the drifting clouds, sun and moon glints (the scene's own light, so terrain
// and cloud shadows keep them off), shore foam with surf lines running up the beach, and whitecaps in strong wind.
// Waves: four directional Gerstner waves (normals only: the meshes stay flat, so depths at the shoreline stay exact)
// that grow with the wind, plus three drifting layers of the generated wave normal map; rain adds rings and roughness.
// Blending is plain alpha so the distance fog stays right; ALBEDO and EMISSION are divided by ALPHA so that the body,
// reflection and foam each end up with their own weight, and light() divides the glints by it too, so the sun's
// glitter is as bright over clear shallows as over deep water.
shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_back;

// Light scattered back out of the water: over shallow ground and over deep water (vertical depth depth_fade apart).
uniform vec3 shallow_color : source_color = vec3(0.13, 0.46, 0.46);
uniform vec3 deep_color : source_color = vec3(0.025, 0.13, 0.2);
uniform float depth_fade = 1.8;
// Opacity of the water body per unit of light path, and its maximum (deep water never quite turns solid).
uniform float scatter_density = 0.24;
uniform float max_body = 0.93;
// Vertical depth over which the water fades in at the shoreline.
uniform float shore_fade = 0.05;
uniform sampler2D wave_normals : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
// Wave normal map repeats per cell (coarsest layer) and slope strength; swell height multiplier.
uniform float detail_scale = 0.075;
uniform float detail_strength = 0.32;
uniform float swell_strength = 1.0;
// How much wave faces turned towards the sun lighten the water body (and faces turned away darken it).
uniform float wave_shading = 1.1;
// Fresnel reflection of the sky: reflectance looking straight down, and an overall multiplier.
uniform float reflectance = 0.045;
uniform float reflection_strength = 1.0;
uniform vec3 foam_color : source_color = vec3(0.9, 0.93, 0.94);
// Vertical depth of the foam band along the shore, and the depth up to which surf lines run towards it.
uniform float foam_depth = 0.12;
uniform float surf_reach = 0.5;
uniform float foam_strength = 0.75;
// RenderQuality: 0 = two swell waves, one ripple layer, no foam; 1 = + foam, surf, rain rings, whitecaps;
// 2 = + all four swell waves, a fine ripple layer close up and cloud reflections.
uniform int quality = 2;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear;
// Weather (Atmosphere.WeatherGlobals, declared in project.godot): the wind raises the swell and brings whitecaps, rain
// falling here (weather map B) roughens the surface and scatters rings; the sky colour and daylight drive reflections.
#include "res://shaders/weather.gdshaderinc"
global uniform vec2 weather_wind;
global uniform float env_daylight;
// The light map barrier: its line on the water along the edge of the playable square, and the cue beyond it.
#define MAP_BOUNDARY_HAS_DAYLIGHT
#include "res://shaders/map_boundary.gdshaderinc"
global uniform vec3 env_sky_color;
// The plan of a building being placed on the surface (World/PlacementMarks.cs, which sets map_cells; off without a plan).
uniform vec2 map_cells = vec2(0.0);
#include "res://shaders/placement_marks.gdshaderinc"

// Fog of war (game/src/World/FogOfWar.cs): one texel per cell, R = visible, G = explored; white when unused. The
// full-screen fog pass darkens whatever lies behind the water; here sun glints fade out of sight (they are too bright
// to dim afterwards) and water with nothing opaque behind it (seen past the map edge) is darkened directly.
uniform sampler2D fog_vision : hint_default_white, filter_linear, repeat_disable;
uniform vec2 fog_map_cells = vec2(1.0);
// Wakes (World/WaterWakes.cs): ships and hover units moving over water, xy = position (world X/Z), zw = velocity
// (cells per second).
uniform vec4 wakes[24];
uniform int wake_count = 0;

varying vec3 world_pos;
// From fragment() to light(): reflectance at normal incidence for the glints, and 1 / ALPHA.
varying float glint_f0;
varying float glint_gain;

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

vec3 to_linear(vec3 c) {
	return pow(max(c, vec3(0.0)), vec3(2.2));
}

// Rain rings: one drop per grid cell at a random spot and time, its ring spreading and fading; three offset grids.
// xy = slope, z = how bright the ring crests catch the sky.
vec3 rain_rings(vec2 p) {
	vec3 rings = vec3(0.0);
	for (int layer = 0; layer < 3; layer++) {
		vec2 q = p * (2.3 + float(layer) * 1.1) + float(layer) * 17.3;
		vec2 cell = floor(q);
		vec2 to_drop = fract(q) - (0.25 + 0.5 * vec2(hash(cell), hash(cell + 7.1)));
		float age = fract(TIME * (0.8 + 0.2 * float(layer)) + hash(cell + 3.7));
		float d = length(to_drop);
		float wave = sin((d - age * 0.4) * 45.0) * exp(-abs(d - age * 0.4) * 16.0) * (1.0 - age);
		rings.xy += to_drop / max(d, 1e-3) * wave;
		rings.z += max(wave, 0.0);
	}
	return rings;
}

// Foam behind a moving unit: a churned trail behind the hull and the two arms of the bow wave spreading at about
// 20 degrees (a Kelvin wake), both fading with distance behind it.
float wake_foam(vec2 p) {
	float foam = 0.0;
	for (int i = 0; i < wake_count; i++) {
		vec4 wake = wakes[i];
		vec2 rel = p - wake.xy;
		float speed = length(wake.zw);
		vec2 forward = wake.zw / max(speed, 1e-3);
		float behind = -dot(rel, forward);
		float side = abs(rel.x * forward.y - rel.y * forward.x);
		float wake_length = 2.5 + speed * 5.0;
		if (behind < -0.7 || behind > wake_length || side > behind * 0.45 + 0.9) {
			continue;
		}
		float fade = pow(1.0 - clamp(behind / wake_length, 0.0, 1.0), 1.5) * smoothstep(0.1, 0.8, speed);
		float arm = 1.0 - smoothstep(0.04, 0.12 + behind * 0.04, abs(side - (behind + 0.4) * 0.36));
		float trail = (1.0 - smoothstep(0.1 + behind * 0.04, 0.35 + behind * 0.1, side)) * smoothstep(-0.3, 0.6, behind);
		foam = max(foam, (arm * 0.65 + trail * 0.7) * fade);
	}
	return foam;
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	vec2 p = world_pos.xz;
	float dist = length(VERTEX);
	float boundary_s = boundary_signed(p);
	float boundary_px = fwidth(boundary_s);
	vec4 local = weather_local(p);
	float rain_here = clamp(local.b, 0.0, 1.0);
	// Wind (cells per second at the camera's focus): a breeze is about 0.6, a rain front 2, a storm 3 to 5.
	float wind_speed = length(weather_wind);
	vec2 wind_dir = wind_speed > 0.01 ? weather_wind / wind_speed : vec2(0.8, 0.6);
	float windy = smoothstep(0.5, 3.5, wind_speed);

	// Swell: fixed directions (a turning wind must not sweep the pattern), heights following the wind. Gerstner
	// normals: n = (-sum D.x*WA*cos, 1 - sum Q*WA*sin, -sum D.y*WA*cos) with WA the slope amplitude of a wave.
	vec3 swell = vec3(0.0, 1.0, 0.0);
	float crest = 0.0;
	float crest_norm = 0.0;
	int waves = quality >= 2 ? 4 : 2;
	for (int i = 0; i < waves; i++) {
		float fi = float(i);
		float wavelength = 11.0 * pow(0.61, fi);
		float angle = 0.6 + vec4(0.0, 0.55, -0.7, 1.3)[i];
		vec2 d = vec2(cos(angle), sin(angle));
		float k = 6.2831 / wavelength;
		// Deep-water dispersion with a slow "gravity" (cells/s^2) that suits the map scale.
		float omega = sqrt(1.5 * k);
		float slope_amp = vec4(0.05, 0.055, 0.05, 0.045)[i] * swell_strength * mix(0.9, 2.4, windy)
			* (0.75 + 0.5 * max(dot(d, wind_dir), 0.0)) * (1.0 + 0.3 * rain_here);
		float phase = k * dot(d, p) - omega * TIME + fi * 1.7;
		float c = cos(phase);
		float s = sin(phase);
		crest += s * slope_amp / k;
		crest_norm += slope_amp / k;
		// The waves' slopes fade out with distance (short ones first) before they alias or line up into stripes.
		float wa = slope_amp * (1.0 - smoothstep(wavelength * 7.0, wavelength * 20.0, dist));
		swell.x -= d.x * wa * c;
		swell.z -= d.y * wa * c;
		swell.y -= 0.6 * wa * s;
	}
	crest /= max(crest_norm, 1e-4);

	// Ripples: layers of the wave normal map drifting in different directions, blended as slopes.
	float t = TIME;
	vec3 n1 = texture(wave_normals, p * detail_scale + vec2(0.011, 0.006) * t).xyz * 2.0 - 1.0;
	vec2 ripples = n1.xy / max(n1.z, 0.2);
	float smoothness = length(n1);
	if (quality >= 1) {
		vec3 n2 = texture(wave_normals, p * detail_scale * 2.31 + vec2(-0.019, 0.012) * t + 0.31).xyz * 2.0 - 1.0;
		ripples = (ripples + n2.xy / max(n2.z, 0.2) * 0.7) / 1.7;
		smoothness = (smoothness + length(n2)) * 0.5;
	}
	if (quality >= 2 && dist < 70.0) {
		vec3 n3 = texture(wave_normals, p * detail_scale * 5.7 + vec2(0.029, -0.023) * t + 0.57).xyz * 2.0 - 1.0;
		ripples += n3.xy / max(n3.z, 0.2) * 0.3 * (1.0 - smoothstep(40.0, 70.0, dist));
	}
	ripples *= detail_strength * mix(0.75, 1.5, windy) * (1.0 + rain_here * 0.8);
	float ring_glint = 0.0;
	if (quality >= 1 && rain_here > 0.01 && dist < 45.0) {
		vec3 rings = rain_rings(p) * rain_here * (1.0 - smoothstep(15.0, 45.0, dist));
		ripples += rings.xy * 0.3;
		ring_glint = rings.z;
	}
	vec3 n_world = normalize(vec3(swell.x / swell.y + ripples.x, 1.0, swell.z / swell.y + ripples.y));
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

	// Body: light scattered inside the water, more of it the longer the way through. Wave faces turned towards the
	// sun scatter a little more and crests (thinner water) glow lighter, so the swell reads even from far above.
	float body = (1.0 - exp(-path * scatter_density)) * max_body * shore;
	float deep = 1.0 - exp(-vertical / depth_fade);
	vec3 body_color = mix(shallow_color, deep_color, deep);
	vec2 sun_xz = cloud_sun.xz / max(length(cloud_sun.xz), 1e-3);
	float relief = clamp(1.0 + dot(n_world.xz, sun_xz) * wave_shading, 0.6, 1.4);
	body_color = mix(body_color, shallow_color * 1.15, clamp(crest, 0.0, 1.0) * 0.3 * deep) * relief;
	// By night the water loses most of its colour (moonlight and lamps, no sun shining into it).
	float day = clamp(env_daylight, 0.0, 1.0);
	body_color = mix(vec3(dot(body_color, vec3(0.3, 0.5, 0.2))), body_color, 0.45 + 0.55 * day);

	// Reflection: the sky from horizon to zenith (env_sky_color is the horizon; the zenith is a deeper blue of it),
	// and the cloud layer above where the reflected ray meets it.
	vec3 view_world = normalize((INV_VIEW_MATRIX * vec4(VIEW, 0.0)).xyz);
	float facing = clamp(dot(n_world, view_world), 0.0, 1.0);
	vec3 r = reflect(-view_world, n_world);
	r.y = max(r.y, 0.02);
	vec3 horizon = to_linear(env_sky_color);
	vec3 zenith = to_linear(env_sky_color * vec3(0.47, 0.62, 0.8));
	vec3 sky = mix(horizon, zenith, smoothstep(0.0, 0.75, r.y));
	if (quality >= 2 && cloud_layer.z + cloud_layer.w > 0.001 && world_pos.y < cloud_layer.x) {
		vec2 at = world_pos.xz + r.xz / max(r.y, 0.08) * (cloud_layer.x - world_pos.y);
		float clouds = clamp(cloud_density_at(at) * 1.3, 0.0, 1.0);
		sky = mix(sky, horizon * mix(1.15, 0.7, local.a), clouds * 0.85);
	}
	float fresnel = (reflectance + (1.0 - reflectance) * pow(1.0 - facing, 5.0)) * shore * reflection_strength
		* (1.0 - 0.3 * rain_here);
	fresnel = clamp(fresnel, 0.0, 1.0);

	// Foam: how much of the surface it covers (dense at the waterline, thinning out with depth; surf lines running up to
	// the shore; whitecaps on wind-blown crests) decides how much of a drifting lace pattern turns white.
	float foam = 0.0;
	vec2 fog = fog_at(p);
	if (quality >= 1 && (vertical < surf_reach || windy > 0.3 || wake_count > 0)) {
		float fine = 1.0 - smoothstep(50.0, 130.0, dist);
		float n1 = noise(p * 3.1 + vec2(TIME * 0.16, -TIME * 0.12));
		float n2 = noise(p * 7.7 + vec2(-TIME * 0.23, TIME * 0.19));
		// Far away the lace gives way to a coarse pattern (no shimmer, no regular stripes along the crests).
		float along = noise(p * 0.8 + TIME * 0.04);
		float lace = mix(along, n1 * 0.62 + n2 * 0.38, fine);
		float band = smoothstep(foam_depth, 0.0, vertical) * smoothstep(0.0, 0.012, vertical) * (0.5 + 0.7 * along);
		float reach = vertical / surf_reach;
		float surf = 0.0;
		if (reach < 1.0) {
			float wave = fract(reach * 3.2 + TIME * 0.12 + along * 0.5);
			surf = smoothstep(0.7, 0.96, wave) * smoothstep(1.0, 0.975, wave) * (1.0 - reach) * smoothstep(0.0, 0.2, reach);
		}
		float caps = smoothstep(0.25, 0.75, crest) * smoothstep(0.3, 0.85, windy);
		// Wakes only where the player sees: they must not give away units in the fog of war.
		float wake = wake_count > 0 ? wake_foam(p) * fog.r : 0.0;
		float coverage = clamp(band + surf * 0.75 + caps * 0.75 + wake * 0.9, 0.0, 1.0);
		foam = smoothstep(1.0 - coverage, 1.25 - coverage, lace) * sqrt(coverage) * foam_strength * shore;
	}

	// Weights: reflection (fresnel), body (what the reflection lets through) and foam on top of both.
	float body_w = body * (1.0 - fresnel);
	float cover = fresnel + body_w;
	float alpha = cover + (1.0 - cover) * foam;
	float inv = 1.0 / max(alpha, 1e-3);
	// Foam stays a little greyer by night so the shorelines do not glow in the moonlight.
	ALBEDO = (body_color * body_w * (1.0 - foam) + foam_color * mix(0.6, 1.0, day) * foam) * inv;
	// Rain ring crests catch the sky as small bright circles; the rain-beaten surface a faint grey sheen.
	EMISSION = sky * (fresnel + (ring_glint * 0.5 + rain_here * 0.05) * shore) * (1.0 - foam) * inv;
	ALPHA = clamp(alpha, 0.0, 1.0);
	// Ripples averaged by mip filtering (shorter normals) read as a rougher surface: no glitter far away.
	ROUGHNESS = clamp(0.03 + (1.0 - smoothness) * 1.2 + smoothstep(60.0, 300.0, dist) * 0.06 + rain_here * 0.18, 0.03, 0.45)
		+ foam * 0.6;
	SPECULAR = 0.5 * shore * (1.0 - foam);
	METALLIC = 0.0;

	SPECULAR *= fog.r;
	glint_f0 = 0.03 * shore * (1.0 - foam) * fog.r;
	glint_gain = min(inv, 12.0);
	if (!has_bed) {
		float hidden = mix(mix(0.15, 0.42, fog.g), 1.0, fog.r);
		ALBEDO *= hidden;
		EMISSION *= hidden;
	}

	// The plan of a building being placed, on the surface: under the water its marks would fade with the depth. The
	// glints carry 1 / ALPHA too, and the mark dulls them.
	vec3 plan_albedo = ALBEDO;
	float plan_alpha = ALPHA;
	vec3 plan_glow = EMISSION;
	float plan_hidden = plan_over_surface(p, dFdx(p), dFdy(p), plan_albedo, plan_alpha, plan_glow);
	ALBEDO = plan_albedo;
	ALPHA = plan_alpha;
	EMISSION = plan_glow;
	SPECULAR *= 1.0 - plan_hidden;
	glint_f0 *= 1.0 - plan_hidden;
	glint_gain = min(1.0 / max(ALPHA, 1e-3), 12.0);

	// Map barrier (World/MapBoundary.cs): the line on the surface (the ground's fades out below the water) as light added
	// on top, so the blend does not dim it, and the sea beyond the edge a little greyer and darker. ALBEDO and EMISSION
	// carry 1 / ALPHA, so they are rescaled where the line raises a nearly clear surface's alpha.
	if (boundary_strength > 0.0) {
		ALBEDO = boundary_cue(ALBEDO, p);
		EMISSION = boundary_cue(EMISSION, p);
		vec3 boundary_light = boundary_line(p, boundary_s, boundary_px, dist, 0.0, world_pos.y, true).rgb * shore;
		if (boundary_light.r + boundary_light.g + boundary_light.b > 0.0) {
			float boundary_alpha = max(ALPHA, 0.05);
			ALBEDO *= ALPHA / boundary_alpha;
			EMISSION = EMISSION * (ALPHA / boundary_alpha) + boundary_light / boundary_alpha;
			ALPHA = boundary_alpha;
		}
	}
}

// Lambert diffuse for the body and foam; GGX glints, divided by the blend weight so that clear water glitters fully.
void light() {
	float ndl = clamp(dot(NORMAL, LIGHT), 0.0, 1.0);
	DIFFUSE_LIGHT += LIGHT_COLOR * ATTENUATION * ndl / PI;
	if (ndl > 0.0 && glint_f0 > 0.0) {
		vec3 h = normalize(VIEW + LIGHT);
		float ndh = clamp(dot(NORMAL, h), 0.0, 1.0);
		float ndv = clamp(dot(NORMAL, VIEW), 1e-3, 1.0);
		float a = max(ROUGHNESS * ROUGHNESS, 0.002);
		float a2 = a * a;
		float denom = ndh * ndh * (a2 - 1.0) + 1.0;
		float d = a2 / (PI * denom * denom);
		float k = a * 0.5;
		float vis = 0.25 / ((ndl * (1.0 - k) + k) * (ndv * (1.0 - k) + k));
		// glint_f0 carries the shore fade, foam and fog of war (0.03 on open water).
		float f = (0.03 + 0.97 * pow(1.0 - clamp(dot(LIGHT, h), 0.0, 1.0), 5.0)) * glint_f0 / 0.03;
		SPECULAR_LIGHT += LIGHT_COLOR * ATTENUATION * SPECULAR_AMOUNT * ndl * d * vis * f * glint_gain;
	}
}
