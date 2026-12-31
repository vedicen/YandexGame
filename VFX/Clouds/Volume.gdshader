shader_type sky;
render_mode use_half_res_pass;
#include "CloudMarch.gdshaderinc"

uniform bool distance_fog;

void sky() {
	if (AT_CUBEMAP_PASS) {
		COLOR = background_sky(EYEDIR,TIME,0.0);
	} else if (distance_fog && cloud_handoff(POSITION.y) >= 1.0) {
		// CloudOcclusion now covers every pixel at full resolution.
		COLOR = vec3(0.0);
	} else if (AT_HALF_RES_PASS) {
		vec4 deck = march(POSITION,EYEDIR,TIME,2200.0);
		COLOR = deck.rgb;
		ALPHA = deck.a;
	} else {
		float flat_clouds = 1.0-cloud_handoff(POSITION.y);
		COLOR = background_sky(EYEDIR,TIME,flat_clouds)*(1.0-HALF_RES_COLOR.a)+HALF_RES_COLOR.rgb;
	}
}
