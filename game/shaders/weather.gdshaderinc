// Local weather for materials (Atmosphere.WeatherGlobals documents every global). Include in a spatial shader:
//   #include "res://shaders/weather.gdshaderinc"
// and call weather_local(world.xz) for (wetness, snow cover, precipitation now, cloud density) at a world position.
global uniform sampler2D weather_map : filter_linear, repeat_disable;
global uniform vec4 weather_map_rect;
global uniform sampler2D cloud_noise : filter_linear_mipmap, repeat_enable;
global uniform vec2 cloud_offset;
global uniform vec4 cloud_layer;
global uniform vec3 cloud_sun;
// The map-wide values: the fallback while no weather map has been published (weather_map_rect still at its default).
global uniform float weather_rain;
global uniform float weather_wetness;
global uniform float weather_snow_cover;

// R = wetness, G = snow cover, B = precipitation now, A = cloud density.
vec4 weather_local(vec2 world_xz) {
	if (weather_map_rect.z <= 1.0) {
		return vec4(weather_wetness, weather_snow_cover, weather_rain, 0.2);
	}
	return texture(weather_map, (world_xz - weather_map_rect.xy) / max(weather_map_rect.zw, vec2(1.0)));
}

// Cloud thickness 0..1 above a world X/Z position (the cloud layer's own coordinates).
float cloud_density_at(vec2 xz) {
	float cover = weather_local(xz).a;
	vec2 uv = (xz + cloud_offset) * cloud_layer.y;
	vec2 n = texture(cloud_noise, uv).rg;
	float shape = n.r * 0.75 + texture(cloud_noise, uv * 2.7 + 0.37).g * 0.25;
	// Thin cover leaves scattered cumulus; dense cover closes the deck.
	float threshold = mix(0.78, 0.18, cover);
	// Even a closed deck keeps some structure (thicker and thinner parts).
	return smoothstep(threshold, threshold + 0.25, shape) * (0.35 + 0.65 * cover) * (0.75 + 0.25 * shape);
}

// Shadow factor 0..1 (1 = full light) for a lit world position: cloud above it along the sun direction.
float cloud_shadow(vec3 world) {
	if (cloud_layer.z <= 0.001) {
		return 1.0;
	}
	vec3 s = normalize(vec3(cloud_sun.x, max(cloud_sun.y, 0.15), cloud_sun.z));
	float climb = max(cloud_layer.x - world.y, 0.0);
	vec2 at = world.xz + s.xz / s.y * climb;
	return 1.0 - cloud_layer.z * cloud_density_at(at);
}
