shader_type spatial;
render_mode world_vertex_coords;

uniform vec3 albedo_color : source_color;
uniform float sway_amount : hint_range(0.0, 0.5, 0.01) = 0.16;
uniform float wind_speed : hint_range(0.0, 3.0, 0.05) = 1.0;
uniform float flutter_amount : hint_range(0.0, 0.1, 0.005) = 0.035;

void vertex() {
	// Shared world-space gusts travel across independently rotated trees.
	vec2 wind = vec2(-0.96, -0.28);
	vec2 across = vec2(-wind.y, wind.x);
	vec3 branch = VERTEX - MODEL_MATRIX[3].xyz;
	float t = TIME * wind_speed;
	float phase = dot(VERTEX.xz, wind) * 0.37 - t * 1.8;
	float gust = 0.7 + 0.3 * sin(phase * 0.43 + branch.y * 0.21);
	float bend = sway_amount * smoothstep(0.0, 7.0, branch.y) * gust;
	float tips = smoothstep(0.15, 2.0, length(branch.xz));
	float flutter = flutter_amount * tips * sin(dot(VERTEX, vec3(2.4, 1.7, -1.3)) + t * 5.6);
	VERTEX.xz += wind * (bend * sin(phase) + flutter)
		+ across * (0.32 * bend * sin(phase * 1.47 + branch.y));
	VERTEX.y += flutter * 0.6;
}

void fragment() {
	ALBEDO = albedo_color;
	ROUGHNESS = 1.0;
}
