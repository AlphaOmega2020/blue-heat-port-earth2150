// The lines of the edge grid (UI/HudEdgeGrid.cs, issue #107): from a cell's centre to its edge, one for each open step of
// the quad's mask, with a dot at the centre. The pattern is the one of the original's Textures\Arrows.tex, whose own lines
// (two texels of 64, a quarter opaque, grass green) are lost on green ground and, through the mipmaps, from any height.
// So the lines are worked out here: never thinner on screen than twice line_px at any distance and slant, in a colour no
// ground has, with a dark rim that keeps them readable on snow and sand. Where the cells get too small for lines they
// fade into an even, light tint of the passable ground. Unlit and without fog.
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

// The mask, as a frame of the original's texture: 1 north, 2 west, 4 north-west, 8 north-east. UV (0, 0) is the cell's
// north-west corner; the quad of the southern steps has it turned by 180 degrees.
uniform int frame = 0;
uniform vec3 line_color : source_color = vec3(0.1, 0.85, 1.0);
uniform float line_alpha = 0.8;
uniform float rim_alpha = 0.5;
// The pixels below are those of a picture 1080 high at interface scale 1 (UnitOverlayScale).
uniform float ui_scale = 1.0;
// Half the width of a line and the radius of the dot: at least so many pixels, and at least so much of a cell.
uniform float line_px = 0.6;
uniform float line_cell = 0.011;
uniform float dot_px = 1.6;
uniform float dot_cell = 0.045;
// The rim's width in pixels.
uniform float rim_px = 1.3;
// A cell so many pixels wide has its lines in full; at fade_px.x and below only far_alpha of them is left.
uniform vec2 fade_px = vec2(5.0, 20.0);
uniform float far_alpha = 0.22;

// How much of the pixel a shape covers (x) and its rim (y), from its edge's distance in pixels (negative inside).
vec2 cover(float edge) {
	return vec2(1.0 - smoothstep(-0.5, 0.5, edge), 1.0 - smoothstep(0.0, rim_px * ui_scale + 0.5, edge));
}

// The line from the centre along direction (a unit vector in cells); p is the place from the centre, step_x and step_y
// are the cells a pixel covers across and down the screen.
vec2 step_line(vec2 p, vec2 direction, vec2 step_x, vec2 step_y) {
	if (dot(p, direction) < 0.0) {
		return vec2(0.0); // the other side of the centre
	}
	vec2 across = vec2(-direction.y, direction.x);
	float cells_per_px = max(length(vec2(dot(across, step_x), dot(across, step_y))), 1e-5);
	vec2 covered = cover(abs(dot(p, across)) / cells_per_px - max(line_px * ui_scale, line_cell / cells_per_px));
	return covered * mix(far_alpha, 1.0, smoothstep(fade_px.x, fade_px.y, 1.0 / (cells_per_px * ui_scale)));
}

void fragment() {
	vec2 p = UV - vec2(0.5);
	vec2 step_x = dFdx(UV), step_y = dFdy(UV);
	vec2 lines = vec2(0.0);
	if ((frame & 1) != 0) {
		lines = max(lines, step_line(p, vec2(0.0, -1.0), step_x, step_y));
	}
	if ((frame & 2) != 0) {
		lines = max(lines, step_line(p, vec2(-1.0, 0.0), step_x, step_y));
	}
	if ((frame & 4) != 0) {
		lines = max(lines, step_line(p, vec2(-0.70710678, -0.70710678), step_x, step_y));
	}
	if ((frame & 8) != 0) {
		lines = max(lines, step_line(p, vec2(0.70710678, -0.70710678), step_x, step_y));
	}

	float far = length(p);
	vec2 outward = far > 1e-5 ? p / far : vec2(1.0, 0.0);
	float dot_cells_per_px = max(length(vec2(dot(outward, step_x), dot(outward, step_y))), 1e-5);
	vec2 centre = cover(far / dot_cells_per_px - max(dot_px * ui_scale, dot_cell / dot_cells_per_px));
	centre *= smoothstep(fade_px.x, fade_px.y, 1.0 / (dot_cells_per_px * ui_scale));

	float line = max(lines.x * line_alpha, centre.x);
	float rim = max(lines.y, centre.y) * rim_alpha;
	ALPHA = line + rim * (1.0 - line);
	ALBEDO = line_color * (line / max(ALPHA, 1e-4)); // the rim is black
}
