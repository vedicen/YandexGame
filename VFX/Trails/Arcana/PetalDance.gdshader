shader_type spatial;
#include "Blade.gdshaderinc"

vec4 slash(float x, float y, float t) {
	vec2 grid = vec2(x*13.0+t*1.7,y*4.8+0.56*sin(12.0*x+t));
	float h = seed(floor(grid));
	vec2 p = fract(grid)-0.5;
	float a = h*6.28+t*1.75;
	p = mat2(vec2(cos(a),sin(a)),vec2(-sin(a),cos(a)))*p;
	float petal = 1.0-smoothstep(0.23,0.32,length(p*vec2(1.0,1.78))+0.12*abs(p.x));
	petal *= step(0.26,h)*smoothstep(0.0,0.36,0.32+x-y);
	float silk = y-0.13-0.08*sin(x*18.0+t*2.0);
	float ribbon = exp(-abs(silk)*11.0)+exp(-abs(silk-0.12)*26.0);
	vec3 col = mix(vec3(0.94,0.035,0.26),vec3(1.8,0.79,1.05),petal*(0.6+p.x)+0.45*ribbon);
	col += vec3(1.0,0.67,0.49)*line(silk,0.016);
	return vec4(col,petal+0.86*ribbon+0.43*exp(-y*5.0));
}
#include "Ribbon.gdshaderinc"
