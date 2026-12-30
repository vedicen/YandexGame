shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	float z = y/(0.32+0.68*x);
	float phase = x*28.0+t*5.0;
	float d = abs(z-0.38)-0.23*abs(sin(phase));
	float spine = line(d,0.026)+0.72*exp(-abs(d)*17.0);
	float rungs = line(sin(phase*4.0),0.16)*(1.0-smoothstep(0.0,0.05,d));
	float smoke = mist(vec2(x*12.0+t*3.0,z*4.0+sin(phase)))*(1.0-smoothstep(0.3,0.9,z));
	vec3 col = vec3(0.025,0.34,0.09)*smoke+vec3(0.41,1.3,0.01)*spine+vec3(0.02,0.92,0.33)*rungs;
	col += vec3(0.88,1.12,0.27)*line(y-0.045,0.014);
	return vec4(col,spine+smoke+0.8*rungs+0.68*exp(-y*7.0));
}
#include "Ribbon.gdshaderinc"
