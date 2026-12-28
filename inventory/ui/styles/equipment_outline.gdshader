shader_type spatial;
render_mode unshaded, cull_front, shadows_disabled, depth_draw_never, fog_disabled;

void vertex() {
	vec4 clip = PROJECTION_MATRIX * MODELVIEW_MATRIX * vec4(VERTEX, 1.0);
	vec2 direction = (MODELVIEW_NORMAL_MATRIX * NORMAL).xy;
	clip.xy += direction / max(length(direction), 0.001) * 8.0 * clip.w / VIEWPORT_SIZE;
	POSITION = clip;
}

void fragment() {
	ALBEDO = vec3(0.18, 0.84, 1.0);
}
