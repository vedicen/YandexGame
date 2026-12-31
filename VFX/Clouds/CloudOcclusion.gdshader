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
	// At altitude the overlay takes over the sky as well. This avoids
	// switching cloud resolution and exposure at the last terrain pixel.
	bool sky_pixel = depth <= 0.0;
	vec3 eye = INV_VIEW_MATRIX[3].xyz;
	float aerial = volume_enabled && distance_fog ? cloud_handoff(eye.y) : 0.0;
	if (sky_pixel && aerial <= 0.0) { discard; }
	vec3 ndc = vec3(SCREEN_UV*2.0-1.0,mix(CLIP_SPACE_FAR,1.0,sky_pixel ? 1.0 : depth));
	vec4 view = INV_PROJECTION_MATRIX*vec4(ndc,1.0);
	vec3 delta = mat3(INV_VIEW_MATRIX)*(view.xyz/view.w);
	vec3 ray = normalize(delta);
	// At cloud altitude, merge distant terrain into the same sky ray as
	// an unloaded pixel, including the clouds behind the surface.
	float range_fade = distance_fog ? smoothstep(fog_range.x,fog_range.y,length(delta.xz)) : 0.0;
	float sky_blend = sky_pixel ? 1.0 : aerial*range_fade;
	// Retain the +50 to +140 m height fade outside the aerial transition.
	float height_fade = clamp((delta.y-50.0)/90.0,0.0,1.0);
	float mist = sky_pixel ? 1.0 : range_fade*(1.0-height_fade*(1.0-sky_blend));
	vec3 mist_color = horizon*fog_energy;
	if (sky_blend > 0.0) {
		mist_color = mix(mist_color,sky_energy*background_sky(ray,TIME,1.0-aerial),sky_blend);
	}
	vec4 deck = vec4(0.0);
	if (volume_enabled && (max(eye.y,eye.y+delta.y) > CLOUD_BASE || sky_blend > 0.0)) {
		deck = march(eye,ray,TIME,mix(length(delta),2200.0,sky_blend));
	}
	// Composite the cloud in front of the fogged surface in a single pass.
	float fog_weight = mist*(1.0-deck.a);
	float opacity = deck.a+fog_weight;
	if (opacity <= 0.0) { discard; }
	ALBEDO = (sky_energy*deck.rgb+mist_color*fog_weight)/opacity;
	ALPHA = sky_pixel ? aerial : opacity;
}
