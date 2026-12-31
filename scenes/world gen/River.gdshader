shader_type spatial;
render_mode cull_disabled, depth_prepass_alpha;

#include "res://VFX/Water/WaterNoise.gdshaderinc"

uniform vec3 deep_water : source_color = vec3(0.062,0.265,0.32);
uniform vec3 shallows : source_color = vec3(0.22,0.60,0.54);
uniform float current_speed = 2.4;

void fragment() {
	// UV.y is downstream distance, independent of the region and its orientation.
	vec2 world = (INV_VIEW_MATRIX * vec4(VERTEX,1.0)).xz;
	vec2 flow = vec2(UV.x, UV.y - TIME*current_speed);
	float swell = field(flow*vec2(1.3,0.5));
	float crest = field(flow*vec2(3.0,1.7)+swell);
	float edge = 1.0-smoothstep(0.0,1.15,UV2.x);
	float rapids = smoothstep(0.25,0.85,UV2.y);
	float broken = field(world*0.9 + vec2(0.0,TIME*0.24));
	vec2 eddy = flow*vec2(4.5,1.8) + vec2(crest,swell)*1.25;
	float streak = field(eddy*vec2(1.7,0.73));
	float bubbles = field(eddy*3.1+TIME*0.6);
	float lace = smoothstep(0.39,0.69,streak*0.62+bubbles*0.38);
	float wash = edge*0.38 + rapids*0.36 + crest*0.33 + broken*0.32 + swell*0.25;
	float foam = smoothstep(0.79,1.04,wash+0.27*lace) * (0.30+0.7*lace);
	float tint = edge*0.5 + 0.3*field(world*0.52) + 0.3*swell + 0.19*rapids;
	vec3 water = mix(deep_water,shallows,clamp(tint,0.0,1.0)) + 0.036*lace*crest;
	NORMAL = normalize(NORMAL+vec3(swell-0.5,crest-0.5,0.0)*0.24);
	ALBEDO = mix(water,vec3(0.72,0.89,0.90),foam);
	// Break up the mixing front with the current, keeping both ends exact.
	ALPHA = COLOR.a + (swell-0.5)*COLOR.a*(1.0-COLOR.a);
	SPECULAR = 0.18;
	ROUGHNESS = mix(0.4,0.78,foam);
}
