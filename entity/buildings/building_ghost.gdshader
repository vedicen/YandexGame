shader_type spatial;
render_mode unshaded, blend_mix;

uniform vec4 ghost_color : source_color = vec4(0.4, 0.85, 1.0, 0.5);

void fragment() {
	ALBEDO = ghost_color.rgb;
	ALPHA = ghost_color.a;
}
