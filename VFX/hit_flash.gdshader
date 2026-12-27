shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, shadows_disabled, fog_disabled;

uniform float intensity : hint_range(0.0, 1.0) = 1.0;

void fragment() {
	float rim = 1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	ALBEDO = mix(vec3(1.0, 0.12, 0.08), vec3(1.0, 0.85, 0.72), rim);
	ALPHA = intensity * (0.65 + 0.35 * rim);
}
