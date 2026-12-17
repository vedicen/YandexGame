shader_type spatial;
render_mode cull_disabled;

uniform sampler2D rock0 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D rock1 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D rock2 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D rock3 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D rock4 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D rock5 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D rock6 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D rock7 : source_color, repeat_enable, filter_linear_mipmap_anisotropic;
uniform float scales[8];
uniform vec3 tints[8];
varying vec3 world_pos;
varying vec3 world_normal;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	world_normal = MODEL_NORMAL_MATRIX * NORMAL;
}

vec3 rock(sampler2D tex, int id, vec3 w) {
	vec3 p = world_pos * scales[id] + 0.5;
	return tints[id] * (texture(tex, p.zy).rgb * w.x + texture(tex, p.xz).rgb * w.y + texture(tex, p.xy).rgb * w.z);
}

void fragment() {
	vec3 w = pow(abs(world_normal), vec3(4.0));
	w /= max(dot(w, vec3(1.0)), 0.0001);
	float total = dot(COLOR, vec4(1.0)) + dot(UV + UV2, vec2(1.0));
	vec3 c = vec3(0.18) * max(0.0, 1.0 - total);
	if (COLOR.r > 0.0) c += COLOR.r * rock(rock0, 0, w);
	if (COLOR.g > 0.0) c += COLOR.g * rock(rock1, 1, w);
	if (COLOR.b > 0.0) c += COLOR.b * rock(rock2, 2, w);
	if (COLOR.a > 0.0) c += COLOR.a * rock(rock3, 3, w);
	if (UV.x > 0.0) c += UV.x * rock(rock4, 4, w);
	if (UV.y > 0.0) c += UV.y * rock(rock5, 5, w);
	if (UV2.x > 0.0) c += UV2.x * rock(rock6, 6, w);
	if (UV2.y > 0.0) c += UV2.y * rock(rock7, 7, w);
	ALBEDO = c;
}
