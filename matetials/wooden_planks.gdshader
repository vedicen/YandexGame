shader_type spatial;

varying vec2 board_uv;

void vertex() {
	// Project in local metres so the same boards fit box and imported meshes.
	vec3 n = abs(NORMAL);
	board_uv = n.y > max(n.x, n.z) ? VERTEX.xz :
		(n.x > n.z ? VERTEX.zy : VERTEX.xy);
}

void fragment() {
	float row = board_uv.y * 4.0;
	float seed = fract(sin(floor(row) * 73.1 + 4.0) * 1957.2);
	float x = board_uv.x + seed * 12.0;
	float v = fract(row);
	float edge = min(v, 1.0 - v);
	float aa = max(fwidth(row), 0.001);
	float joint = smoothstep(0.0, 0.032 + aa, edge);
	float grain = row * 53.0 + 1.7 * sin(x * 3.2 + row) + 0.45 * sin(x * 11.0);
	float rings = sin(grain + 0.7 * sin(grain * 0.42)) * (1.0 - smoothstep(0.01, 0.06, aa));
	vec3 wood = mix(vec3(0.24, 0.088, 0.028), vec3(0.48, 0.23, 0.085), seed);
	ALBEDO = wood * (1.0 + 0.095 * rings) * mix(0.32, 1.0, joint);
	ROUGHNESS = 0.82;
}
