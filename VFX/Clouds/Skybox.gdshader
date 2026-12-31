shader_type sky;
#include "Atmosphere.gdshaderinc"

void sky() {
	COLOR = background_sky(EYEDIR,TIME,AT_CUBEMAP_PASS ? 0.0 : 1.0);
}
