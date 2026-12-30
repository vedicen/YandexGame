shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	float z = y/(0.55+0.45*x);
	float u = x*14.0+t*1.3;
	vec2 p = vec2(fract(u)-0.5,(z-0.35)*2.7);
	float h = seed(vec2(floor(u),3.7));
	p.x *= h > 0.5 ? 1.0 : -1.0;
	float rune = line(p.x+0.11,0.036)+line(p.y-0.8*p.x,0.045)*step(-0.12,p.x);
	rune += line(p.y+0.7*p.x+0.11,0.042)*step(0.33,h);
	rune *= 1.0-smoothstep(0.28,0.36,max(abs(p.x),abs(p.y)));
	float rings = line(z-0.16,0.009)+line(z-0.54,0.011)+line(z-0.068,0.023);
	float band = 1.0-smoothstep(0.18,0.24,abs(z-0.35));
	vec3 col = vec3(0.095,0.023,0.004)+vec3(2.2,1.15,0.22)*(rings+rune);
	col += vec3(1.0,0.55,0.07)*(exp(-z*9.0)+0.32*band);
	return vec4(col,band*0.86+rings+rune+0.76*exp(-z*5.0));
}
#include "Ribbon.gdshaderinc"
