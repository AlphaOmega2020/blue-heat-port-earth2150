// Underground layer (game/src/World/TunnelRenderer.cs): tunnel floors, walls and the rock rims around them. Every tunnel
// id has its own 64x64 floor, wall and ceiling texture (Textures\TunnelFloor/TunnelWall/TunnelCeiling.tex, 64 frames
// each), held in three texture arrays. UV2.x selects the frame (the tunnel id), UV2.y the kind (0 floor, 1 wall,
// 2 rim); vertex colours carry the profiles' brightness and a soft occlusion.
shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2DArray floor_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray wall_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray ceiling_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float roughness = 0.88;
uniform float brightness = 1.0;

varying flat float frame;
varying flat float kind;

void vertex() {
	frame = UV2.x;
	kind = UV2.y;
}

void fragment() {
	vec3 albedo;
	if (kind < 0.5) {
		albedo = texture(floor_tex, vec3(UV, frame)).rgb;
	} else if (kind < 1.5) {
		albedo = texture(wall_tex, vec3(UV, frame)).rgb;
	} else {
		albedo = texture(ceiling_tex, vec3(UV, frame)).rgb;
	}
	ALBEDO = albedo * COLOR.rgb * brightness;
	ROUGHNESS = roughness;
	SPECULAR = 0.25;
}
