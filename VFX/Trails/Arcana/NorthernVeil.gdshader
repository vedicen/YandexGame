shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	float z = y/(0.24+0.76*x);
	float fold = x*17.0+t*2.1+sin(x*15.0-t)*1.2;
	float d = z-0.35-0.17*sin(fold);
	float veil = exp(-abs(d)*6.0)+0.85*exp(-abs(d-0.18*cos(fold*1.3))*15.0);
	float rays = mist(vec2(x*95.0+t*2.0+y*2.0,t))*exp(-abs(d)*2.8);
	vec3 col = mix(vec3(0.04,1.55,0.78),vec3(0.48,0.09,1.2),smoothstep(0.05,0.73,z));
	col *= veil+rays;
	col += vec3(0.5,1.4,1.2)*(line(d,0.012)+0.6*line(y-0.046,0.012));
	return vec4(col,veil*0.75+rays+0.38*exp(-6.0*y));
}
#include "Ribbon.gdshaderinc"
