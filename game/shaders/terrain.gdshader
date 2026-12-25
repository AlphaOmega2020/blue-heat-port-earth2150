// Terrain made of 64x64 tiles from the original tile sets (TERENn.TEX, 512 tiles), one tile per cell.
// Tiles live in a Texture2DArray; a per-cell lookup texture selects the layer and its orientation.
// Sampling uses gradients of the continuous cell coordinate, so mip selection is seamless across cell borders.
// Remaster (textures derived from the tiles by TerrainTextures; `quality` follows RenderQuality):
//   1+ normal maps from the tiles' luminance give the painted ground relief, and close up each tile cross-fades into its
//      neighbours near the cell border, which hides seams where the art of neighbouring tiles does not match;
//   2  magnified tiles are filtered bicubically, and a detail layer made from each terrain type's own plain tiles adds
//      grain finer than a tile texel (projected from the side on slopes, so it never stretches); on cliffs, where the
//      top-down tile stretches, the types' plain tiles projected from the side take over.
shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2DArray tiles : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
// Tile normal maps: RGB = normal in tile uv space (u right, v down, z up), A = height (luminance).
uniform sampler2DArray tile_normals : filter_linear_mipmap_anisotropic, repeat_disable;
// R = tile layer, G = orientation (bit 0..1 = quarter turns, bit 2 = mirror U, bit 3 = mirror V),
// B = the cell's corner terrain types (top-left + 8 top-right + 64 bottom-left + 512 bottom-right).
uniform sampler2D tile_map : filter_nearest, repeat_disable;
// Per terrain type, tileable: RG = normal xy, B = luminance relative to its surroundings (x 0.5).
uniform sampler2DArray type_detail : filter_linear_mipmap_anisotropic, repeat_enable;
// Per terrain type, tileable colour (2x2 plain tiles), projected from the side onto cliffs.
uniform sampler2DArray type_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
// Average linear colour per terrain type: in transitions the detail follows the type whose colour the tile shows.
uniform vec3 type_color[8];
uniform vec2 map_cells;
// 0 = original sampling only, 1 = + relief and soft tile borders, 2 = + bicubic close-ups and the detail layer.
uniform int quality = 2;
uniform float tile_roughness = 0.9;
uniform float normal_strength = 1.0;
// Detail layer: luminance modulation, relief, and repetitions of a type texture (2x2 tiles) per cell.
uniform float detail_strength = 0.45;
uniform float detail_normal_strength = 0.5;
uniform float detail_scale = 2.3;
// Cliffs: slope range (1 - normal.y) over which the side projection takes over, and how far.
uniform vec2 cliff_range = vec2(0.2, 0.45);
uniform float cliff_blend = 0.85;
// Width of the cross-fade at cell borders (cells), and how much the tiles' heights sharpen it.
uniform float seam_width = 0.12;
uniform float seam_height_blend = 0.8;
// Subtle large-scale brightness variation to break up tiling when zoomed far out.
uniform float macro_variation = 0.08;
// Outskirts (game/src/World/Outskirts.cs): the generated, non-playable land around the map draws with a copy of this
// material. The map's tiles continue mirrored at its border for about a cell, then the level's terrain types follow two
// generated type maps (layer 0 = weights of types 0-3, layer 1 = types 4-7; rect = origin and size in cells), and the
// ground is desaturated and darkened a little outward so the border of the playable area shows.
uniform bool outskirts = false;
uniform sampler2DArray outskirt_near : filter_linear_mipmap, repeat_disable;
uniform sampler2DArray outskirt_far : filter_linear_mipmap, repeat_disable;
uniform vec4 outskirt_near_rect = vec4(0.0, 0.0, 1.0, 1.0);
uniform vec4 outskirt_far_rect = vec4(0.0, 0.0, 1.0, 1.0);
// Distance beyond the edge (cells) over which the mirrored tiles give way to the generated ground: about a cell, just
// enough to hide the seam, so features along the edge (a road, a dark border row) are not doubled into a frame.
uniform vec2 outskirt_mirror = vec2(0.0, 1.6);
// Border cue: desaturation and darkening reached at outskirt_cue_width cells beyond the edge (a little more far out).
// The map barrier (World/MapBoundary.cs) makes it a little stronger and narrower while it is shown.
uniform float outskirt_desaturate = 0.2;
uniform float outskirt_darken = 0.1;
uniform float outskirt_cue_width = 24.0;
// Per terrain type, a bit mask of its plain tiles (layers type * 16 + 0..7) without decoration, which the generated
// ground picks from (Outskirts sets it from TERENn.dat; 0 = the first plain tile).
uniform int outskirt_plain[8];
// With the outskirts, on the map and around it: the tiles of this many rows along each map edge are replaced by the rows
// just inside them, mirrored. Many levels end in a border row or two of their own (another type, a ridge) that the
// original never showed; they framed the map as a thin line (0 = the level's own tiles, as without outskirts).
uniform int seam_rows = 0;
// Weather (Atmosphere.WeatherGlobals, declared in project.godot): the local weather map gives wet ground and snow
// cover 0..1 per place (under a passing storm only); without weather systems it holds the map-wide values.
#include "res://shaders/weather.gdshaderinc"
// Building lamps' pools on the ground, one texel per vertex (UnitLights, LampLight): the original's light factor, in
// gamma space, of the automatic lamps and of those switched on, each times its strength (the darkness, which is also the
// gloom of heavy weather, or at least the lights-on strength, over the exposure); added as emission on the albedo. The original adds a pool to the ground's light and clamps the sum at 1;
// here nothing clamps the sum, only the pool's own linear light is at most 1 / exposure.
global uniform sampler2D lamp_light : filter_linear, repeat_disable;
global uniform sampler2D lamp_light_on : filter_linear, repeat_disable;
global uniform vec4 lamp_light_rect;
global uniform vec2 lamp_light_strength;
// The light map barrier along the edge of the playable square (World/MapBoundary.cs; off without the outskirts).
#include "res://shaders/map_boundary.gdshaderinc"
// The original's ore glints on cells with ore the player knows of (World/OreDeposits.cs; off without the ore map).
#include "res://shaders/ore_glints.gdshaderinc"
// The plan of a building being placed: the original's symbols on the cells (World/PlacementMarks.cs; off without a plan).
#include "res://shaders/placement_marks.gdshaderinc"

// Texels per cell of the original tiles: the zoom-dependent blends below are tuned to it.
const float TILE_TEXELS = 64.0;
// Texels per cell of the tiles shown: 64, or more with upscaled tiles (Rendering.TextureUpscale).
uniform float tile_texels = 64.0;
// The detail is sampled twice, rotated by 50 degrees and at an unrelated scale, so its repetition does not show.
const mat2 DETAIL_ROTATION = mat2(vec2(0.6428, 0.7660), vec2(-0.7660, 0.6428));
const float DETAIL_SCALE_2 = 0.613;

varying vec3 world_pos;

struct TileSample {
	vec3 albedo;
	vec3 normal; // cell space: x = +X, y = +Z, z = up (not normalized)
	float height; // luminance height (border blending)
};

float hash(vec2 p) {
	return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
}

float value_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}

// Integer hash of the lattice point p lies in (no sine): exact at any distance. The sine hash above loses precision
// with large arguments, and thousands of cells out (the outskirts) its rounding differs between the cells that share a
// lattice point, which broke value noise into straight-edged facets and stair steps.
float stable_hash(vec2 p) {
	uvec2 q = uvec2(ivec2(floor(p)) + 65536) * uvec2(1597334673u, 3812015801u);
	uint n = (q.x ^ q.y) * 1597334673u;
	return float(n >> 8u) * (1.0 / 16777216.0);
}

float stable_noise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = p - i;
	vec2 u = f * f * (3.0 - 2.0 * f);
	return mix(mix(stable_hash(i), stable_hash(i + vec2(1.0, 0.0)), u.x), mix(stable_hash(i + vec2(0.0, 1.0)), stable_hash(i + vec2(1.0, 1.0)), u.x), u.y);
}

// Value noise for both: the map keeps its own (unchanged look), the outskirts get the stable one.
float terrain_noise(vec2 p) {
	return outskirts ? stable_noise(p) : value_noise(p);
}

vec2 orient(vec2 uv, int flags) {
	if ((flags & 4) != 0) uv.x = 1.0 - uv.x;
	if ((flags & 8) != 0) uv.y = 1.0 - uv.y;
	int turns = flags & 3;
	for (int i = 0; i < turns; i++) {
		uv = vec2(1.0 - uv.y, uv.x);
	}
	return uv;
}

vec2 orient_dir(vec2 d, int flags) {
	if ((flags & 4) != 0) d.x = -d.x;
	if ((flags & 8) != 0) d.y = -d.y;
	int turns = flags & 3;
	for (int i = 0; i < turns; i++) {
		d = vec2(-d.y, d.x);
	}
	return d;
}

// Inverse of orient_dir: a direction in tile uv space back to cell space.
vec2 unorient_dir(vec2 d, int flags) {
	int turns = flags & 3;
	for (int i = 0; i < turns; i++) {
		d = vec2(d.y, -d.x);
	}
	if ((flags & 4) != 0) d.x = -d.x;
	if ((flags & 8) != 0) d.y = -d.y;
	return d;
}

// Catmull-Rom filtering of mip 0 in 5 bilinear taps (corner taps dropped): sharper than bilinear when magnified.
vec3 tile_bicubic(vec2 uv, float layer) {
	vec2 pos = uv * tile_texels;
	vec2 center = floor(pos - 0.5) + 0.5;
	vec2 f = pos - center;
	vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
	vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
	vec2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
	vec2 w3 = f * f * (-0.5 + 0.5 * f);
	vec2 w12 = w1 + w2;
	vec2 p0 = (center - 1.0) / tile_texels;
	vec2 p3 = (center + 2.0) / tile_texels;
	vec2 p12 = (center + w2 / w12) / tile_texels;
	vec3 c = textureLod(tiles, vec3(p12.x, p0.y, layer), 0.0).rgb * (w12.x * w0.y)
		+ textureLod(tiles, vec3(p0.x, p12.y, layer), 0.0).rgb * (w0.x * w12.y)
		+ textureLod(tiles, vec3(p12, layer), 0.0).rgb * (w12.x * w12.y)
		+ textureLod(tiles, vec3(p3.x, p12.y, layer), 0.0).rgb * (w3.x * w12.y)
		+ textureLod(tiles, vec3(p12.x, p3.y, layer), 0.0).rgb * (w12.x * w3.y);
	float total = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
	return max(c / total, vec3(0.0));
}

// One tile at cell-local position f (0..1) with the world-space gradients of the cell coordinate.
TileSample tile_sample(vec4 info, vec2 f, vec2 dx, vec2 dy, bool bicubic) {
	int flags = int(info.g + 0.5);
	vec2 uv = orient(f, flags);
	vec2 odx = orient_dir(dx, flags);
	vec2 ody = orient_dir(dy, flags);
	TileSample s;
	s.albedo = bicubic ? tile_bicubic(uv, info.r) : textureGrad(tiles, vec3(uv, info.r), odx, ody).rgb;
	vec4 n = textureGrad(tile_normals, vec3(uv, info.r), odx, ody);
	n.xyz = n.xyz * 2.0 - 1.0;
	s.normal = vec3(unorient_dir(n.xy, flags), n.z);
	s.height = n.a;
	return s;
}

// The tile of the neighbour cell at offset o, continued past its border by mirroring (for the border cross-fade).
TileSample neighbour_sample(ivec2 cell, ivec2 o, vec2 f, vec2 dx, vec2 dy, bool bicubic) {
	ivec2 other = clamp(cell + o, ivec2(seam_rows), ivec2(map_cells) - 1 - seam_rows);
	vec2 g = f - vec2(other - cell);
	g = mix(g, -g, step(g, vec2(0.0)));
	g = mix(g, 2.0 - g, step(vec2(1.0), g));
	return tile_sample(texelFetch(tile_map, other, 0), g, dx, dy, bicubic);
}

// Detail of one terrain type in one projection: xy = normal (in the projection's uv space), z = relative luminance.
vec3 detail_tap(vec2 uv, vec2 dx, vec2 dy, float type) {
	vec4 a = textureGrad(type_detail, vec3(uv, type), dx, dy);
	vec2 uv2 = DETAIL_ROTATION * uv * DETAIL_SCALE_2 + 0.37;
	vec4 b = textureGrad(type_detail, vec3(uv2, type), DETAIL_ROTATION * dx * DETAIL_SCALE_2, DETAIL_ROTATION * dy * DETAIL_SCALE_2);
	vec2 n = (a.rg * 2.0 - 1.0) + transpose(DETAIL_ROTATION) * (b.rg * 2.0 - 1.0);
	return vec3(n * 0.5, a.b + b.b);
}

// Where the tiles are looked up for map position p: beyond the map's border (outskirts) mirrored back into it, and with
// seam_rows mirrored once more that many rows inside it. fold_sign gets the orientation per axis (-1 = mirrored) for
// the gradients and the relief: gradients taken of the folded position itself would collapse where a pixel quad
// straddles a fold and pick the sharpest mip there, drawing the fold as a thin glittering line.
vec2 tile_position(vec2 p, out vec2 fold_sign) {
	vec2 q = p;
	fold_sign = vec2(1.0);
	if (outskirts) {
		vec2 below = vec2(lessThan(q, vec2(0.0)));
		q = mix(q, -q, below);
		fold_sign *= 1.0 - 2.0 * below;
		vec2 above = vec2(greaterThan(q, map_cells));
		q = mix(q, 2.0 * map_cells - q, above);
		fold_sign *= 1.0 - 2.0 * above;
	}
	if (seam_rows > 0) {
		vec2 low = vec2(float(seam_rows));
		vec2 high = map_cells - low;
		vec2 below = vec2(lessThan(q, low));
		q = mix(q, 2.0 * low - q, below);
		fold_sign *= 1.0 - 2.0 * below;
		vec2 above = vec2(greaterThan(q, high));
		q = mix(q, 2.0 * high - q, above);
		fold_sign *= 1.0 - 2.0 * above;
	}
	return q;
}

// Local position g of a neighbour cell's tile continued past its border by mirroring (as neighbour_sample does).
vec2 fold(vec2 g) {
	g = mix(g, -g, step(g, vec2(0.0)));
	return mix(g, 2.0 - g, step(vec2(1.0), g));
}

// The generated ground's tile of type t in cell c at local position g: one of the type's undecorated plain tiles
// (layers t * 16 + 0..7, chosen by the cell's hash) in a turn and mirroring chosen by the hash too. Returns the albedo;
// normal_height gets the relief normal (cell space) and the tile's height.
vec3 plain_tile(int t, vec2 c, vec2 g, vec2 dx, vec2 dy, out vec4 normal_height) {
	int flags = int(stable_hash(c) * 8.0) & 7;
	float pick = stable_hash(c + vec2(7919.0, 3571.0));
	int mask = outskirt_plain[t];
	int count = 0;
	for (int k = 0; k < 8; k++) {
		count += (mask >> k) & 1;
	}
	int nth = int(pick * float(max(count, 1)));
	int variant = 0;
	for (int k = 0; k < 8; k++) {
		if (((mask >> k) & 1) != 0) {
			if (nth == 0) {
				variant = k;
				break;
			}
			nth--;
		}
	}
	vec3 layer = vec3(orient(g, flags), float(t * 16 + variant));
	vec2 odx = orient_dir(dx, flags), ody = orient_dir(dy, flags);
	vec4 n = textureGrad(tile_normals, layer, odx, ody);
	normal_height = vec4(unorient_dir(n.xy * 2.0 - 1.0, flags), n.z * 2.0 - 1.0, n.a);
	return textureGrad(tiles, layer, odx, ody).rgb;
}

// Cubic B-spline filtering of one type map layer in four bilinear taps: the weights blend smoothly over two texels
// each way, so the borders between types are round curves instead of following the texel grid in steps. The mip level
// comes from the pixel's footprint in cells (smooth over the surface): derivatives of the position are constant per
// triangle, and on the coarse outskirts rings their mip level jumped from triangle to triangle, which the sharp cut
// between types drew as straight shards along the borders.
vec4 type_weights(sampler2DArray map, vec2 uv, float layer, float footprint, vec2 rect_size) {
	vec2 size = vec2(textureSize(map, 0).xy);
	float lod = max(log2(max(footprint * size.x / rect_size.x, 1e-5)), 0.0);
	vec2 pos = uv * size - 0.5;
	vec2 base = floor(pos);
	vec2 f = pos - base;
	vec2 f2 = f * f;
	vec2 f3 = f2 * f;
	vec2 w0 = (1.0 - 3.0 * f + 3.0 * f2 - f3) / 6.0;
	vec2 w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0;
	vec2 w2 = (1.0 + 3.0 * f + 3.0 * f2 - 3.0 * f3) / 6.0;
	vec2 w3 = f3 / 6.0;
	vec2 g0 = w0 + w1;
	vec2 g1 = w2 + w3;
	vec2 p0 = (base - 0.5 + w1 / g0) / size;
	vec2 p1 = (base + 1.5 + w3 / g1) / size;
	return (textureLod(map, vec3(p0, layer), lod) * g0.x + textureLod(map, vec3(p1.x, p0.y, layer), lod) * g1.x) * g0.y
		+ (textureLod(map, vec3(p0.x, p1.y, layer), lod) * g0.x + textureLod(map, vec3(p1, layer), lod) * g1.x) * g1.y;
}

// Generated ground of the outskirts at p: the type maps' weights (near map, fading into the far one at its border); per
// type, like the auto-tiler fills uniform ground, one of its 8 plain tiles (layers type * 16 + 0..7) per cell in a
// random orientation, with its relief, and on slopes the type's plain tiles projected from the side. Gradients are
// passed in (uniform flow), and `footprint` is the pixel's size in cells (smooth, unlike the per-triangle gradients).
// Returns the albedo; `normal` gets the cell-space relief.
vec3 outskirt_ground(vec2 p, vec3 world, vec3 up, vec2 dx, vec2 dy, vec2 dx_zy, vec2 dy_zy, vec2 dx_xy, vec2 dy_xy, float footprint, out vec3 normal) {
	// Gentle warps of the lookup (in a turned frame), so the borders do not run along the type maps' axes. Their slope
	// stays well below 1: a steeper warp folds the plane over itself, and the folds of value noise run along its lattice
	// as straight, stair-stepped creases.
	vec2 pr = DETAIL_ROTATION * p;
	vec2 wobble = (vec2(stable_noise(pr * 0.05), stable_noise(pr * 0.05 + 7.3)) - 0.5) * 5.0
		+ (vec2(stable_noise(pr * 0.11 + 2.1), stable_noise(pr * 0.11 + 5.7)) - 0.5) * 1.2;
	vec2 far_wobble = (vec2(stable_noise(pr * 0.012 + 3.1), stable_noise(pr * 0.012 + 8.9)) - 0.5) * 24.0;
	vec2 uv_near = (p + wobble - outskirt_near_rect.xy) / outskirt_near_rect.zw;
	vec2 uv_far = (p + far_wobble - outskirt_far_rect.xy) / outskirt_far_rect.zw;
	vec2 edge = min(uv_near, 1.0 - uv_near);
	float near = smoothstep(0.0, 0.08, min(edge.x, edge.y));
	vec4 wa = type_weights(outskirt_far, uv_far, 0.0, footprint, outskirt_far_rect.zw);
	vec4 wb = type_weights(outskirt_far, uv_far, 1.0, footprint, outskirt_far_rect.zw);
	if (near > 0.0) {
		wa = mix(wa, type_weights(outskirt_near, uv_near, 0.0, footprint, outskirt_near_rect.zw), near);
		wb = mix(wb, type_weights(outskirt_near, uv_near, 1.0, footprint, outskirt_near_rect.zw), near);
	}
	float w[8] = float[8](wa.r, wa.g, wa.b, wa.a, wb.r, wb.g, wb.b, wb.a);
	// Ragged borders instead of the texel grid's soft steps: each type present here gets its own noise, and only the
	// types close to the strongest one stay. The noise fades in with the weight: a type's weight is zero exactly on
	// whole texel squares, and full noise right at that border would cut it out as straight steps.
	float top = 0.0;
	for (int t = 0; t < 8; t++) {
		if (w[t] > 0.0) {
			// In turned frames, so the value noise's lattice does not line up with the map's axes.
			float n = stable_noise(DETAIL_ROTATION * p * 0.21 + float(t) * 13.7) * 0.45
				+ stable_noise(transpose(DETAIL_ROTATION) * p * 0.07 + float(t) * 5.3) * 0.4
				+ stable_noise(p * 0.63 + float(t) * 3.1) * 0.15;
			w[t] += (n - 0.5) * 0.8 * smoothstep(0.0, 0.3, w[t]);
			top = max(top, w[t]);
		}
	}
	for (int t = 0; t < 8; t++) {
		w[t] = w[t] > 0.0 ? max(w[t] - (top - 0.1), 0.0) : 0.0;
	}
	vec3 proj = pow(abs(up), vec3(6.0));
	proj /= proj.x + proj.y + proj.z;
	vec3 color = vec3(0.0);
	normal = vec3(0.0);
	float total = 0.0;
	vec2 cell = floor(p);
	vec2 f = p - cell;
	float lod = log2(max(footprint * TILE_TEXELS, 1e-5));
	// Far out, where a cell is a few pixels, the tiles lean on the type's average colour so the variants do not speckle.
	float calm = smoothstep(2.5, 4.5, lod) * 0.75;
	// Neighbouring cells pick other variants and turns, which would show as a grid of squares: like the map's tiles,
	// each cell cross-fades into its neighbours near its border (wider here), sharpened by the tiles' heights.
	float band = 0.3 * clamp(4.0 - lod, 0.0, 1.0);
	vec2 side = vec2(f.x < 0.5 ? -1.0 : 1.0, f.y < 0.5 ? -1.0 : 1.0);
	vec2 tw = band > 0.0 ? 0.5 * (1.0 - smoothstep(vec2(0.0), vec2(band), min(f, 1.0 - f))) : vec2(0.0);
	vec4 bw = vec4((1.0 - tw.x) * (1.0 - tw.y), tw.x * (1.0 - tw.y), (1.0 - tw.x) * tw.y, tw.x * tw.y);
	for (int t = 0; t < 8; t++) {
		if (w[t] < 0.03) {
			continue;
		}
		float layer = float(t);
		vec4 nh0;
		vec3 albedo = plain_tile(t, cell, f, dx, dy, nh0);
		vec3 relief = nh0.xyz;
		if (tw.x > 0.0 || tw.y > 0.0) {
			vec4 nh1 = nh0, nh2 = nh0, nh3 = nh0;
			vec3 a1 = albedo, a2 = albedo, a3 = albedo;
			if (tw.x > 0.0) {
				a1 = plain_tile(t, cell + vec2(side.x, 0.0), fold(f - vec2(side.x, 0.0)), dx, dy, nh1);
			}
			if (tw.y > 0.0) {
				a2 = plain_tile(t, cell + vec2(0.0, side.y), fold(f - vec2(0.0, side.y)), dx, dy, nh2);
			}
			if (tw.x > 0.0 && tw.y > 0.0) {
				a3 = plain_tile(t, cell + side, fold(f - side), dx, dy, nh3);
			}
			vec4 score = bw * 2.0 + vec4(nh0.w, nh1.w, nh2.w, nh3.w) * seam_height_blend;
			float best = max(max(score.x, score.y), max(score.z, score.w));
			vec4 k = max(score - (best - 0.3), vec4(0.0)) * step(vec4(1e-5), bw);
			k /= k.x + k.y + k.z + k.w;
			albedo = albedo * k.x + a1 * k.y + a2 * k.z + a3 * k.w;
			relief = nh0.xyz * k.x + nh1.xyz * k.y + nh2.xyz * k.z + nh3.xyz * k.w;
		}
		normal += relief * w[t] * proj.y;
		vec3 c = mix(albedo, type_color[t], calm) * proj.y;
		if (proj.x > 0.05) {
			c += textureGrad(type_albedo, vec3(world.zy * 0.5, layer), dx_zy * 0.5, dy_zy * 0.5).rgb * proj.x;
		}
		if (proj.z > 0.05) {
			c += textureGrad(type_albedo, vec3(world.xy * 0.5, layer), dx_xy * 0.5, dy_xy * 0.5).rgb * proj.z;
		}
		color += c * w[t];
		total += w[t];
	}
	normal = total > 0.0 ? normal / total + vec3(0.0, 0.0, 1.0 - proj.y) : vec3(0.0, 0.0, 1.0);
	return total > 0.0 ? color / total : type_color[0];
}

// Surface modifiers (weather): snow settles on upward-facing ground, judged by the final normal so relief and detail
// break it up, patchy while it builds; wet ground darkens and turns glossy except under snow. n_world is the final
// world-space normal, up the geometric one, cell the map position.
void surface_modifiers(inout vec3 albedo, inout float roughness, inout vec3 n_world, vec3 up, vec2 cell) {
	float snow = 0.0;
	vec4 local = weather_local(cell);
	float snow_cover = local.g;
	if (snow_cover > 0.001) {
		// Mostly the geometric slope; the relief only roughens the edge (tile normals differ from cell to cell). The
		// outskirts' triangles are up to many cells wide, and their interpolated normals would draw the snow line as
		// straight polygon edges: noise frays it there.
		float jitter = outskirts ? (stable_noise(cell * 0.31) - 0.5) * 0.24 + (stable_noise(cell * 1.7) - 0.5) * 0.1 : 0.0;
		float facing = smoothstep(0.75, 0.95, mix(up.y, n_world.y, 0.35) + jitter);
		float patches = terrain_noise(cell * 0.9) * 0.6 + terrain_noise(cell * 3.7) * 0.25 + 0.4 * snow_cover;
		snow = snow_cover * facing * smoothstep(0.35, 0.65, patches);
		n_world = normalize(mix(n_world, up, snow * 0.6));
	}
	float wet = local.r * (1.0 - snow);
	albedo = mix(albedo * (1.0 - 0.35 * wet), vec3(0.74, 0.77, 0.82), snow);
	roughness = mix(mix(roughness, 0.35, wet), 0.75, snow);
}

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

vec3 lamp_srgb_to_linear(vec3 c) {
	return mix(pow((c + 0.055) / 1.055, vec3(2.4)), c / 12.92, step(c, vec3(0.04045)));
}

void fragment() {
	vec2 p = world_pos.xz;
	// Outskirts: the tile lookup mirrors at the map border; `outside` is the distance beyond it, `generated` how much
	// of the generated ground replaces the mirrored tiles there.
	vec2 fold_sign;
	vec2 pt = tile_position(p, fold_sign);
	float outside = outskirts ? length(max(max(-p, p - map_cells), vec2(0.0))) : 0.0;
	float generated = outskirts ? smoothstep(outskirt_mirror.x, outskirt_mirror.y, outside + (stable_noise(p * 0.37) - 0.5) * 1.6) * smoothstep(0.0, 0.6, outside) : 0.0;
	vec2 dx_world = dFdx(p), dy_world = dFdy(p);
	// Map barrier: distance to the edge of the playable square and its size in pixels (in uniform control flow).
	float boundary_s = boundary_signed(p);
	float boundary_px = fwidth(boundary_s);
	ivec2 cell = clamp(ivec2(floor(pt)), ivec2(0), ivec2(map_cells) - 1);
	vec4 info = texelFetch(tile_map, cell, 0);
	vec2 f = pt - vec2(cell);
	vec2 dx = dFdx(p) * fold_sign;
	vec2 dy = dFdy(p) * fold_sign;
	// Tile mip level here: log2 of tile texels per pixel along the longer axis of the pixel footprint.
	float lod = log2(max(max(length(dx), length(dy)) * TILE_TEXELS, 1e-5));
	vec3 up = normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);
	// Detail layer gradients, in uniform control flow (top-down and the two side projections).
	vec2 dx_top = dx * detail_scale, dy_top = dy * detail_scale;
	vec2 dx_zy = dFdx(world_pos.zy), dy_zy = dFdy(world_pos.zy);
	vec2 dx_xy = dFdx(world_pos.xy), dy_xy = dFdy(world_pos.xy);
	vec2 dx_side_x = dx_zy * detail_scale, dy_side_x = dy_zy * detail_scale;
	vec2 dx_side_z = dx_xy * detail_scale, dy_side_z = dy_xy * detail_scale;

	vec3 albedo;
	vec3 n_cell = vec3(0.0, 0.0, 1.0);
	vec3 detail_world = vec3(0.0);
	if (generated >= 0.999) {
		albedo = vec3(0.0);
	} else if (quality <= 0) {
		int flags = int(info.g + 0.5);
		albedo = textureGrad(tiles, vec3(orient(f, flags), info.r), orient_dir(dx, flags), orient_dir(dy, flags)).rgb;
	} else {
		bool bicubic = quality >= 2 && lod + log2(tile_texels / TILE_TEXELS) < 0.0; // magnified tiles
		TileSample s = tile_sample(info, f, dx, dy, bicubic);
		// Border cross-fade: 50/50 on the border itself, fading out over seam_width; only where cells are large on screen.
		float band = seam_width * clamp(1.5 - lod, 0.0, 1.0);
		if (band > 0.0) {
			ivec2 side = ivec2(f.x < 0.5 ? -1 : 1, f.y < 0.5 ? -1 : 1);
			vec2 t = 0.5 * (1.0 - smoothstep(vec2(0.0), vec2(band), min(f, 1.0 - f)));
			if (t.x > 0.0 || t.y > 0.0) {
				// Up to four tiles meet here: bilinear weights, sharpened by the tiles' heights so that stones and tufts
				// overlap their neighbours instead of ghosting through them. Both sides of a border compute the same.
				TileSample sx = s, sy = s, sxy = s;
				if (t.x > 0.0) {
					sx = neighbour_sample(cell, ivec2(side.x, 0), f, dx, dy, bicubic);
				}
				if (t.y > 0.0) {
					sy = neighbour_sample(cell, ivec2(0, side.y), f, dx, dy, bicubic);
				}
				if (t.x > 0.0 && t.y > 0.0) {
					sxy = neighbour_sample(cell, side, f, dx, dy, bicubic);
				}
				vec4 w = vec4((1.0 - t.x) * (1.0 - t.y), t.x * (1.0 - t.y), (1.0 - t.x) * t.y, t.x * t.y);
				vec4 score = w * 2.0 + vec4(s.height, sx.height, sy.height, sxy.height) * seam_height_blend;
				float top = max(max(score.x, score.y), max(score.z, score.w));
				w = max(score - (top - 0.3), vec4(0.0)) * step(vec4(1e-5), w);
				w /= w.x + w.y + w.z + w.w;
				s.albedo = s.albedo * w.x + sx.albedo * w.y + sy.albedo * w.z + sxy.albedo * w.w;
				s.normal = s.normal * w.x + sx.normal * w.y + sy.normal * w.z + sxy.normal * w.w;
			}
		}
		albedo = s.albedo;
		n_cell = s.normal;

		// Detail layer and cliffs: the corner types' own textures, weighted by position in the cell and by how closely
		// the tile's colour here matches each type, projected along the dominant axes of the surface.
		float detail_fade = quality >= 2 ? smoothstep(1.0, -0.5, lod) : 0.0;
		// Cliffs only while a tile covers more than about 10 pixels; further out the stretching cannot be seen.
		float cliff = quality >= 2 ? smoothstep(cliff_range.x, cliff_range.y, 1.0 - up.y) * cliff_blend * smoothstep(2.6, 1.8, lod) : 0.0;
		if (detail_fade > 0.0 || cliff > 0.0) {
			int packed = int(info.b + 0.5);
			int types[4] = int[4](packed & 7, (packed >> 3) & 7, (packed >> 6) & 7, (packed >> 9) & 7);
			vec4 w = vec4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y);
			// Merge corners of the same type, then weight by colour affinity.
			int unique[4] = int[4](types[0], -1, -1, -1);
			float weight[4] = float[4](w[0], 0.0, 0.0, 0.0);
			int count = 1;
			for (int k = 1; k < 4; k++) {
				bool merged = false;
				for (int j = 0; j < count; j++) {
					if (unique[j] == types[k]) {
						weight[j] += w[k];
						merged = true;
					}
				}
				if (!merged) {
					unique[count] = types[k];
					weight[count] = w[k];
					count++;
				}
			}
			float total = 0.0;
			for (int j = 0; j < count; j++) {
				vec3 d = albedo - type_color[unique[j]];
				weight[j] *= count > 1 ? exp(-dot(d, d) * 30.0) + 1e-3 : 1.0;
				total += weight[j];
			}
			vec3 proj = pow(abs(up), vec3(6.0));
			proj /= proj.x + proj.y + proj.z;
			float ratio = 0.0;
			float used = 0.0;
			vec3 side_color = vec3(0.0);
			float side_used = 0.0;
			bool detail = detail_fade > 0.0;
			bool cliffs = cliff > 0.0;
			for (int j = 0; j < count; j++) {
				float wj = weight[j] / total;
				if (wj < 0.02) {
					continue;
				}
				float type = float(unique[j]);
				if (detail && proj.y > 0.02) {
					vec3 d = detail_tap(p * detail_scale, dx_top, dy_top, type);
					ratio += wj * proj.y * d.z;
					used += wj * proj.y;
					detail_world += wj * proj.y * vec3(d.x, 0.0, d.y);
				}
				if (proj.x > 0.02) {
					if (detail) {
						vec3 d = detail_tap(world_pos.zy * detail_scale, dx_side_x, dy_side_x, type);
						ratio += wj * proj.x * d.z;
						used += wj * proj.x;
						detail_world += wj * proj.x * vec3(0.0, d.y, d.x);
					}
					if (cliffs) {
						// The 2x2 block covers two cells, so one tile per unit: the same texel density as flat ground.
						side_color += wj * proj.x * textureGrad(type_albedo, vec3(world_pos.zy * 0.5, type), dx_zy * 0.5, dy_zy * 0.5).rgb;
						side_used += wj * proj.x;
					}
				}
				if (proj.z > 0.02) {
					if (detail) {
						vec3 d = detail_tap(world_pos.xy * detail_scale, dx_side_z, dy_side_z, type);
						ratio += wj * proj.z * d.z;
						used += wj * proj.z;
						detail_world += wj * proj.z * vec3(d.x, d.y, 0.0);
					}
					if (cliffs) {
						side_color += wj * proj.z * textureGrad(type_albedo, vec3(world_pos.xy * 0.5, type), dx_xy * 0.5, dy_xy * 0.5).rgb;
						side_used += wj * proj.z;
					}
				}
			}
			// On cliffs the side projection replaces the stretched tile (and its stretched relief).
			if (side_used > 0.0) {
				float take = cliff * min(side_used, 1.0);
				albedo = mix(albedo, side_color / side_used, take);
				n_cell = mix(n_cell, vec3(0.0, 0.0, 1.0), take);
			}
			// Steep slopes lean more on the side-projected grain.
			float steep = 1.0 - smoothstep(0.6, 0.9, up.y);
			albedo *= mix(1.0, ratio / max(used, 1e-3), detail_strength * detail_fade * (1.0 + steep * 0.6));
			detail_world *= detail_normal_strength * detail_fade;
		}
	}

	// Mirrored tiles have mirrored relief.
	n_cell.xy *= fold_sign;
	if (outskirts) {
		if (generated > 0.0) {
			vec3 ground_normal;
			// The pixel's footprint in cells, from its distance and how obliquely the ground is seen (smooth over the mesh).
			float footprint = 2.0 * length(VERTEX) / (PROJECTION_MATRIX[1][1] * VIEWPORT_SIZE.y) / max(abs(dot(NORMAL, VIEW)), 0.25);
			vec3 ground = outskirt_ground(p, world_pos, up, dx_world, dy_world, dx_zy, dy_zy, dx_xy, dy_xy, footprint, ground_normal);
			albedo = mix(albedo, ground, generated);
			n_cell = mix(n_cell, ground_normal, generated);
			detail_world *= 1.0 - generated;
		}
		float cue = smoothstep(0.0, outskirt_cue_width, outside) * (1.0 + smoothstep(outskirt_cue_width, outskirt_cue_width * 12.0, outside) * 0.6);
		float luma = dot(albedo, vec3(0.299, 0.587, 0.114));
		albedo = mix(albedo, vec3(luma), min(outskirt_desaturate * cue, 0.8)) * (1.0 - outskirt_darken * min(cue, 1.0));
	}

	float macro = terrain_noise(p * 0.07) * 0.6 + terrain_noise(p * 0.23) * 0.4;
	albedo *= 1.0 + (macro - 0.5) * 2.0 * macro_variation;

	// Tile relief: cell-space normal on the geometric normal's frame, then the detail on top.
	vec3 t = normalize(vec3(1.0, 0.0, 0.0) - up * up.x + vec3(1e-4, 0.0, 0.0));
	vec3 b = normalize(vec3(0.0, 0.0, 1.0) - up * up.z + vec3(0.0, 0.0, 1e-4));
	vec3 n_world = normalize(t * n_cell.x * normal_strength + b * n_cell.y * normal_strength + up * max(n_cell.z, 0.05) + detail_world);
	float roughness = tile_roughness;
	surface_modifiers(albedo, roughness, n_world, up, p);

	// Ore deposits: the cell's glint over the ground (wet or snowy), partly glowing by itself.
	vec4 ore = ore_glint_at(p, dx_world, dy_world);
	albedo = mix(albedo, ore.rgb, ore.a);
	EMISSION = ore.rgb * (ore.a * ore_emission);

	// The plan of a building being placed: its symbols over the ground, a blocking cell tinted red (glowing a little).
	float plan_blocked;
	vec4 plan = plan_mark_at(p, dx_world, dy_world, plan_blocked);
	albedo = mix(albedo, plan.rgb, plan.a);
	albedo = mix(albedo, plan_blocked_tint.rgb, plan_blocked_tint.a * plan_blocked);
	EMISSION += plan_blocked_tint.rgb * (0.2 * plan_blocked);

	if (boundary_strength > 0.0) {
		vec4 boundary_light = boundary_line(p, boundary_s, boundary_px, length(VERTEX), dot(albedo, vec3(0.299, 0.587, 0.114)), world_pos.y, false);
		albedo *= mix(vec3(1.0), boundary_tint, boundary_light.a);
		EMISSION += boundary_light.rgb;
	}

	// Lamp pools: only on the map, from its first vertex to its last (texel i is at vertex i, the rect starts half a cell
	// before the first one; the outskirts' copy of this material draws the same shader and gets nothing beyond the edge),
	// sampled at lod 0 in this non-uniform branch; the filtered gamma-space factor becomes linear like the flares' colour,
	// and where pools overlap each channel keeps the brighter, as in the original's buffer (exact at the vertices; between
	// them the maximum of the two filtered maps may be slightly darker than one filtered map).
	vec2 lamp_uv = (p - lamp_light_rect.xy) / lamp_light_rect.zw;
	if ((lamp_light_strength.x > 0.0 || lamp_light_strength.y > 0.0) && all(greaterThanEqual(p, vec2(0.0))) && all(lessThanEqual(p, map_cells))) {
		vec3 pool = vec3(0.0);
		if (lamp_light_strength.x > 0.0) {
			pool = lamp_srgb_to_linear(textureLod(lamp_light, lamp_uv, 0.0).rgb) * lamp_light_strength.x;
		}
		if (lamp_light_strength.y > 0.0) {
			pool = max(pool, lamp_srgb_to_linear(textureLod(lamp_light_on, lamp_uv, 0.0).rgb) * lamp_light_strength.y);
		}
		EMISSION += albedo * pool;
	}

	ALBEDO = albedo;
	ROUGHNESS = roughness;
	METALLIC = 0.0;
	NORMAL = normalize((VIEW_MATRIX * vec4(n_world, 0.0)).xyz);
}
