// Selection frames of buildings on the surface (World/BuildingFrames.cs, issue #60): an overlay drawn as the next pass
// of the ground's, the outskirts' and the liquid's materials, so the frame lies on the triangles as drawn on any slope
// and after the ground changed. It looks as the ring did: unlit, no fog, drawn after the transparent effects (render
// priority 1). The surfaces' vertex shaders do not move their vertices, so this pass meets them at the same depth;
// buildings and units in front hide it, and the water's surface (which writes depth and draws first) hides the
// ground's copy under it, so the line shows once, on whichever surface is in front.
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_back, shadows_disabled, fog_disabled;

#include "res://shaders/building_frame.gdshaderinc"

// Three texels per frame: (centre x, centre z, reach of its corners from the centre, centre y), (axis x, axis z, half
// side x, half side z), (linear colour, alpha). The axis is the frame's own x in the map's x/z; its z is the axis
// turned a quarter.
uniform sampler2D frame_data : filter_nearest, repeat_disable;
// The frames by area: the map cut into squares of bin_cells cells; per square (R, G) where its frames start in
// frame_list and how many there are; frame_list holds frame numbers, 256 a row. A pixel tests only its square's frames.
uniform sampler2D frame_bins : filter_nearest, repeat_disable;
uniform sampler2D frame_list : filter_nearest, repeat_disable;
uniform float bin_cells = 8.0;
// The frames' reach on the map (min x, min z, max x, max z), without their least size on screen and glow.
uniform vec4 frame_bounds = vec4(0.0);
// Corner radius as a share of the shorter half side (SelectionRing.BoxCorner).
uniform float corner_share = 0.35;
uniform float line_px = 2.0;
uniform float min_radius_px = 10.0;
uniform float ui_scale = 1.0;
// Pixels beyond the outline where the glow has faded out.
const float GLOW_PX = 16.0;

varying vec3 world_pos;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	vec2 p = world_pos.xz;
	vec2 dpx = dFdx(p);
	vec2 dpy = dFdy(p);
	// World units per pixel here: the least size and the glow reach this far beyond a frame's sides.
	float reach = max(length(dpx), length(dpy)) * (min_radius_px + GLOW_PX) * ui_scale;
	vec4 best = vec4(0.0);
	if (all(greaterThan(p, frame_bounds.xy - reach)) && all(lessThan(p, frame_bounds.zw + reach))) {
		ivec2 bins = textureSize(frame_bins, 0);
		ivec2 bin = clamp(ivec2(floor(p / bin_cells)), ivec2(0), bins - 1);
		vec2 range = texelFetch(frame_bins, bin, 0).rg;
		int start = int(range.x);
		int n = int(range.y);
		for (int k = 0; k < n; k++) {
			int e = start + k;
			int i = int(texelFetch(frame_list, ivec2(e % 256, e / 256), 0).r);
			vec4 place = texelFetch(frame_data, ivec2(i * 3, 0), 0);
			vec2 rel = p - place.xy;
			// Far from this frame even at its least size (by the pixel's own scale, with room for the centre's
			// depth): one texel read and no more.
			float rough = place.z + 2.0 * reach;
			if (dot(rel, rel) > rough * rough) {
				continue;
			}
			vec4 shape = texelFetch(frame_data, ivec2(i * 3 + 1, 0), 0);
			// The least size on screen as the ring had it: 10 px from the centre at the centre's depth.
			vec3 centre_view = (VIEW_MATRIX * vec4(place.x, place.w, place.y, 1.0)).xyz;
			float px_per_unit = abs(PROJECTION_MATRIX[1][1]) * VIEWPORT_SIZE.y * 0.5 / max(-centre_view.z, 0.01);
			vec2 h = max(shape.zw, vec2(min_radius_px * ui_scale / px_per_unit));
			float extent = max(h.x, h.y) * 1.415 + reach;
			if (dot(rel, rel) > extent * extent) {
				continue;
			}
			vec2 axis_x = shape.xy;
			vec2 axis_z = vec2(-axis_x.y, axis_x.x);
			vec2 local = vec2(dot(rel, axis_x), dot(rel, axis_z));
			vec2 grad;
			float d = bf_distance(local, h, corner_share * min(h.x, h.y), grad);
			// Pixels across the outline: its gradient on the map against the screen's steps over the surface.
			vec2 grad_map = axis_x * grad.x + axis_z * grad.y;
			float per_px = abs(dot(grad_map, dpx)) + abs(dot(grad_map, dpy));
			vec4 colour = texelFetch(frame_data, ivec2(i * 3 + 2, 0), 0);
			float alpha = bf_coverage(d, per_px, line_px, ui_scale) * colour.a;
			if (alpha > best.a) {
				best = vec4(colour.rgb, alpha);
			}
		}
	}
	if (best.a <= 0.002) {
		discard;
	}
	ALBEDO = best.rgb;
	ALPHA = best.a;
}
