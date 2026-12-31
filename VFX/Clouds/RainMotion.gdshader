shader_type particles;

#include "res://VFX/Water/WaterNoise.gdshaderinc"

void start() {
	vec2 id = vec2(float(NUMBER % 1024u), float(NUMBER / 1024u));
	vec2 offset = hash2(id);
	if (hash2(id + 19.0).x >= AMOUNT_RATIO) {
		ACTIVE = false;
	}
	vec2 variation = hash2(id + 7.0);
	float size = mix(0.65, 1.15, variation.x);
	TRANSFORM = mat4(mat3(size));
	TRANSFORM[3] = EMISSION_TRANSFORM[3];
	TRANSFORM[3].xz += (offset - 0.5) * 30.0;
	VELOCITY = vec3(-0.18, -1.0, -0.055) * mix(19.0, 24.0, variation.y);
}

void process() {
	// Recycle only beyond the visible radius. Moving the camera never drags
	// nearby drops or leaves the player waiting for a new column to arrive.
	vec2 center = EMISSION_TRANSFORM[3].xz;
	TRANSFORM[3].xz = center + mod(TRANSFORM[3].xz - center + 15.0, 30.0) - 15.0;
}
