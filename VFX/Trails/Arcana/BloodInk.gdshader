shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	float brush = mist(vec2(x*4.8+t,y*39.0))+0.32*mist(vec2(x*17.0,y*96.0));
	float d = y-0.62*x-0.37*(brush-0.6);
	float cut = line(d,0.021)+line(y-0.034,0.029);
	float spray = sparks(vec2(x*21.0+t*2.0,y*14.0),0.38,0.34);
	float scratch = smoothstep(0.8,1.0,brush)*smoothstep(0.12,0.4,y);
	vec3 col = mix(vec3(0.006,0.001,0.012),vec3(0.57,0.0,0.015),scratch);
	col += vec3(1.8,0.012,0.032)*(cut+spray)+vec3(1.0,0.48,0.28)*line(y-0.022,0.006);
	return vec4(col,max(spray,1.0-smoothstep(0.01,0.04,d)));
}
#include "Ribbon.gdshaderinc"
