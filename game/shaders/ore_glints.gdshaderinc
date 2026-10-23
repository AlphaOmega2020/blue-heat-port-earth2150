// Ore deposits (World/OreDeposits.cs, option "Rohstoffvorkommen anzeigen"): the original's glint (Textures\resource.tex,
// console variable Graph.Resources, on by default) on every cell with ore the player knows of. As in Earth2150.exe 2.9,
// the glint is mapped over the whole cell with texture coordinates 0.5 +- 32 / (ore + 16) and clamped, so the 64-texel
// glint spans (ore + 16) / 64 cells: a speck on a cell with little ore, a large soft glow on a full one (255). It shrinks
// as the cell is mined and is gone when the cell is empty. The original's glints stood still; from texture quality
// Medium up (`quality`, declared by the including shader) each one twinkles a little (port).
// Needs `map_cells` (cells of the map) and `quality` declared before the include.

// R: the ore shown per cell / 255 (0 = nothing: no ore, unexplored, or the option off).
uniform sampler2D ore_map : filter_nearest, repeat_disable;
uniform sampler2D ore_glint : source_color, filter_linear_mipmap, repeat_disable;
// 0 = off (also the default for every material that never gets the ore map, e.g. the outskirts), 1 = on; eased.
uniform float ore_strength = 0.0;
// How far a glint's twinkle dims it at its darkest (0 = still, like the original).
uniform float ore_twinkle = 0.4;
// Share of the glint that glows by itself, so it reads at night and in shade.
uniform float ore_emission = 0.45;

// The glint at map position p: colour and coverage (alpha 0 where there is none). The texture is sampled with the
// gradients of p (continuous across cells), so the mip level does not jump at the cell borders.
vec4 ore_glint_at(vec2 p, vec2 dpdx, vec2 dpdy) {
	if (ore_strength <= 0.0 || p.x < 0.0 || p.y < 0.0 || p.x >= map_cells.x || p.y >= map_cells.y) {
		return vec4(0.0);
	}
	ivec2 cell = ivec2(floor(p));
	float ore = texelFetch(ore_map, cell, 0).r * 255.0;
	if (ore < 0.5) {
		return vec4(0.0);
	}
	// Texture widths per cell: the original's u = 0.5 +- 32 / (ore + 16) at the cell's edges.
	float span = 64.0 / (ore + 16.0);
	vec2 uv = 0.5 + (p - vec2(cell) - 0.5) * span;
	vec4 glint = textureGrad(ore_glint, uv, dpdx * span, dpdy * span);
	float alpha = glint.a * ore_strength;
	if (quality >= 1 && ore_twinkle > 0.0) {
		// Each cell on its own phase and rate (0.2-0.4 Hz), dimming briefly rather than flashing.
		float h = fract(sin(dot(vec2(cell), vec2(12.9898, 78.233))) * 43758.5453);
		float rate = 1.3 + 1.2 * fract(h * 7.31 + 0.13);
		float wave = 0.5 + 0.5 * sin(TIME * rate + 6.2831853 * h);
		alpha *= 1.0 - ore_twinkle * (1.0 - wave) * (1.0 - wave);
	}
	return vec4(glint.rgb, alpha);
}
