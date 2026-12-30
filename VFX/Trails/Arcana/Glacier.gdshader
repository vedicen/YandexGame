shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	float z = y/(0.2+0.8*x);
	float u = x*17.0+z*2.85+t*0.84;
	float h = seed(vec2(floor(u),7.4));
	float facet = fract(u);
	float d = z-(0.26+0.68*h)*(1.0-abs(facet-0.38)*1.72);
	float ice = 1.0-smoothstep(-0.02,0.02,d);
	float fleck = sparks(vec2(x*21.0+t,y*8.0),0.42,0.32);
	vec3 col = mix(vec3(0.025,0.2,0.65),vec3(0.42,1.2,1.65),step(facet,0.38)*0.52+0.46*h);
	col += vec3(1.15,1.6,2.0)*(line(d,0.016)+line(y-0.026,0.025)+fleck);
	return vec4(col,max(fleck,ice*0.91+0.84*exp(-12.0*z)));
}
#include "Ribbon.gdshaderinc"
