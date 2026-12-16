shader_type spatial;
render_mode cull_disabled;

uniform vec3 water_color : source_color = vec3(0.06, 0.39, 0.48);
varying vec2 world_xz;

void vertex() {
    world_xz = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
}

void fragment() {
    // World-space ripples match across tile boundaries without displacing the shoreline.
    float a = sin(dot(world_xz, vec2(0.53, 1.18)) + TIME * 0.9);
    float b = sin(dot(world_xz, vec2(-1.32, 0.54)) + a + TIME * 1.3);
    float fade = 1.0 - smoothstep(25.0, 170.0, length(VERTEX));
    NORMAL = normalize(NORMAL + mat3(VIEW_MATRIX) * vec3(a, 0.0, b) * 0.065 * fade);
    ALBEDO = water_color * (1.0 + 0.05 * b * fade);
    ROUGHNESS = 0.24;
}
