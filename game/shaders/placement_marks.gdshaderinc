// The plan of a building being placed (World/PlacementMarks.cs, docs/roadmap/interface.md "Building placement"): as in
// the original, one symbol of Textures\Symbolic.tex lying on each marked cell, following the ground and lit like it (the
// verdict on the building's cells, a pad on its exit, landing or loading cells, the facing arrow, a shipyard's spots on
// the coast). Port: a cell that keeps the building off the site is also tinted red. The symbol's texture coordinates
// run from 1/32 to 31/32 of the cell like the original's.
// Needs `map_cells` (cells of the map) declared before the include.

// R: 0 = no mark; else bits 0-6 = the symbol's frame + 1, bit 7 = the cell blocks the site.
uniform sampler2D plan_map : filter_nearest, repeat_disable;
uniform sampler2DArray plan_symbols : source_color, filter_linear_mipmap, repeat_disable;
// 0 = off (also the default for every material that never gets the plan, e.g. the outskirts), 1 = on.
uniform float plan_strength = 0.0;
uniform vec4 plan_blocked_tint : source_color = vec4(1.0, 0.18, 0.12, 0.5);

// The mark at map position p: the symbol's colour and coverage, and whether the cell blocks (1) or not (0).
vec4 plan_mark_at(vec2 p, vec2 dpdx, vec2 dpdy, out float blocked) {
	blocked = 0.0;
	if (plan_strength <= 0.0 || p.x < 0.0 || p.y < 0.0 || p.x >= map_cells.x || p.y >= map_cells.y) {
		return vec4(0.0);
	}
	ivec2 cell = ivec2(floor(p));
	int value = int(texelFetch(plan_map, cell, 0).r * 255.0 + 0.5);
	if (value == 0) {
		return vec4(0.0);
	}
	blocked = (value & 128) != 0 ? plan_strength : 0.0;
	int frame = (value & 127) - 1;
	if (frame < 0) {
		return vec4(0.0);
	}
	const float inset = 1.0 / 32.0;
	const float span = 1.0 - 2.0 * inset;
	vec2 uv = inset + (p - vec2(cell)) * span;
	vec4 symbol = textureGrad(plan_symbols, vec3(uv, float(frame)), dpdx * span, dpdy * span);
	return vec4(symbol.rgb, symbol.a * plan_strength);
}
