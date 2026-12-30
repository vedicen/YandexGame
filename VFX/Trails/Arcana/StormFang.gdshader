shader_type spatial;
#include "Blade.gdshaderinc"

float bolt(float x, float t) {
	float v = x*20.0;
	float k = floor(v);
	return mix(mist(vec2(k,t)),mist(vec2(k+1.0,t)),fract(v))-0.5;
}

vec4 slash(float x, float y, float t) {
	float z = y/(0.28+0.72*x);
	float spine = 0.34+0.4*bolt(x,t*5.0)+0.15*bolt(x*3.5,t*7.0);
	float d = abs(z-spine);
	float fork = abs(z-spine-0.32*sin(x*17.0+t*5.0)-0.25*bolt(x*2.0,t*6.0));
	float arc = line(d,0.026)+0.8*line(fork,0.012)+line(y-0.028,0.009);
	float glow = exp(-8.0*d)+0.57*exp(-14.0*fork)+0.5*exp(-12.0*y);
	vec3 col = vec3(0.16,0.015,0.66)+glow*vec3(0.27,0.23,1.3)+arc*vec3(1.6,2.4,3.0);
	return vec4(col,arc+glow*1.35+0.22*(1.0-smoothstep(0.3,0.78,z)));
}
#include "Ribbon.gdshaderinc"
