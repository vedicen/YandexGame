shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never;

void fragment() {
	float meters = length(VERTEX);
	float fade = smoothstep(0.6, 2.5, meters) * (1.0 - smoothstep(8.0, 15.0, meters));
	vec2 edge = abs(UV * 2.0 - 1.0);
	float streak = (1.0 - edge.x * edge.x) * (1.0 - smoothstep(0.1, 1.0, edge.y));
	ALBEDO = vec3(0.55, 0.71, 0.89);
	ALPHA = 0.32 * fade * streak;
}
