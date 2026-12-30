shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	float row = floor(y*21.0);
	float u = x*5.0+t*(1.3+seed(vec2(row,1.0)))+seed(vec2(row,6.7))*11.0;
	float h = seed(vec2(floor(u),row));
	float dash = step(0.34,h)*step(fract(u),0.42+0.4*h)*step(fract(y*21.0),0.7);
	float mask = 1.0-smoothstep(0.0,0.23,y-0.67*x);
	float tick = step(fract(x*65.0+t*4.0),0.48)*line(y-0.143,0.03);
	vec3 col = mix(vec3(0.0,1.45,1.55),vec3(1.8,0.012,0.33),step(0.62,h));
	float rail = line(y-0.036,0.015)+line(y-0.205,0.009);
	col = col*dash+vec3(0.1,0.87,1.54)*tick+vec3(1.5,1.7,1.8)*rail;
	return vec4(col,mask*(0.27+0.72*dash+rail+tick));
}
#include "Ribbon.gdshaderinc"
