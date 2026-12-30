shader_type spatial;
render_mode unshaded, fog_disabled, cull_disabled, depth_draw_never, depth_test_disabled, shadows_disabled;
#include "CloudMarch.gdshaderinc"

uniform sampler2D scene_depth : hint_depth_texture, filter_nearest, repeat_disable;
uniform float sky_energy = 1.0;
uniform bool volume_enabled;
uniform bool distance_fog;
uniform vec2 fog_range = vec2(1408.0,2304.0);
uniform float fog_energy = 1.0;

void vertex() {
	POSITION = vec4(VERTEX.xy,1.0,1.0);
}

void fragment() {
	float depth = textureLod(scene_depth,SCREEN_UV,0.0).r;
	// Reverse Z: empty pixels already have the half-resolution sky pass.
	if (depth <= 0.0) { discard; }
	vec3 ndc = vec3(SCREEN_UV*2.0-1.0,mix(CLIP_SPACE_FAR,1.0,depth));
	vec4 view = INV_PROJECTION_MATRIX*vec4(ndc,1.0);
	vec3 delta = mat3(INV_VIEW_MATRIX)*(view.xyz/view.w);
	vec3 eye = INV_VIEW_MATRIX[3].xyz;
	// Fixed horizontal radius. Keep full distance fog up to 50 m above the camera.
	float mist = distance_fog ? smoothstep(fog_range.x,fog_range.y,length(delta.xz)) : 0.0;
	float height_falloff = max(delta.y-50.0,0.0)/12.0;
	mist *= exp2(-height_falloff*height_falloff);
	vec4 deck = vec4(0.0);
	if (volume_enabled && max(eye.y,eye.y+delta.y) > CLOUD_BASE) {
		deck = march(eye,normalize(delta),TIME,length(delta));
	}
	// Composite the cloud in front of the fogged surface in a single pass.
	float fog_weight = mist*(1.0-deck.a);
	float opacity = deck.a+fog_weight;
	if (opacity <= 0.0) { discard; }
	ALBEDO = (sky_energy*deck.rgb+horizon*fog_energy*fog_weight)/opacity;
	ALPHA = opacity;
}
