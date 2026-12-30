shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	float z = y/(0.18+0.82*sqrt(x));
	vec2 p = vec2(x*6.0+t*0.5,z*2.2);
	float cloud = mist(p+mist(p*1.7+t*0.2))+0.45*mist(p*3.6);
	float stars = sparks(p*vec2(7.0,6.0),0.46,0.22);
	vec2 star = abs(fract(p*vec2(1.8,1.4))-0.5);
	float cross_star = exp(-185.0*star.x*star.y-7.5*length(star));
	float edge = 0.73-z+0.28*(cloud-0.6);
	vec3 col = mix(vec3(0.002,0.002,0.042),vec3(0.53,0.04,0.77),smoothstep(0.52,1.25,cloud));
	col += vec3(0.08,0.34,1.1)*line(edge,0.025)+vec3(1.8,1.6,2.8)*(stars+cross_star+line(y-0.03,0.012));
	return vec4(col,smoothstep(-0.06,0.03,edge));
}
#include "Ribbon.gdshaderinc"
