shader_type sky;
render_mode use_half_res_pass;
#include "CloudMarch.gdshaderinc"

void sky() {
	if (AT_CUBEMAP_PASS) {
		COLOR = background_sky(EYEDIR,TIME,false);
	} else if (AT_HALF_RES_PASS) {
		vec4 deck = march(POSITION,EYEDIR,TIME,2200.0);
		COLOR = deck.rgb;
		ALPHA = deck.a;
	} else {
		COLOR = background_sky(EYEDIR,TIME,true)*(1.0-HALF_RES_COLOR.a)+HALF_RES_COLOR.rgb;
	}
}
