shader_type spatial;

varying vec3 crystal;

void vertex() {
	crystal = VERTEX;
}

void fragment() {
	float phase = dot(crystal, vec3(2.7, 3.9, -1.6)) + TIME * 0.65;
	vec3 glow = 0.52 + 0.48 * cos(phase + vec3(0.0, 2.094, 4.189));
	float rim = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 3.0);
	ALBEDO = glow * glow;
	ROUGHNESS = 0.19;
	METALLIC = 0.35;
	EMISSION = glow * (0.32 + rim * 0.65);
}
