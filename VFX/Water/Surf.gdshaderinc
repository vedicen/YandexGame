#include "res://VFX/Water/WaterNoise.gdshaderinc"

uniform float foam_distance : hint_range(20.0, 400.0) = 150.0;

float foam_visibility(float meters) {
	return 1.0-smoothstep(foam_distance*0.55,foam_distance,meters);
}

// Signed depth is positive at sea and negative on the beach. The same
// moving front crosses zero in both materials, irrespective of camera angle.
vec4 surf_front(vec2 point, float depth, float seconds) {
	// Broad, slow variations steer the front; small-scale detail lives in the film.
	float drift = field(point*0.075+seconds*0.025);
	float phase = seconds*1.65 + drift*0.85 + 0.15*sin(dot(point,vec2(0.16,0.12)));
	float bank = field(point*0.055+vec2(4.2,1.8));
	float spread = smoothstep(0.10,0.90,0.55*bank+0.45*drift);
	float width = mix(0.40,1.28,spread)*(0.79+0.21*sin(phase));
	float runup = 0.106+0.048*sin(phase);
	float wash = smoothstep(-0.09,0.09,depth/width+runup);
	float wave = phase+depth*9.0;
	float breaker = (0.5+0.5*sin(wave))*(1.0-smoothstep(0.06,0.84,depth))
		*mix(0.48,1.0,spread);
	float slope = cos(wave)*(1.0-smoothstep(0.12,0.94,depth));
	return vec4(wash,breaker,slope,width);
}

// Fine bubbles and a broken leading edge across the water/sand seam.
float surf_film(vec2 point, float seconds) {
	vec2 p = point-vec2(0.1125,0.0405)*seconds;
	vec2 q = p+0.04*sin(p.yx*6.0+seconds*0.53)+0.085*sin(p.yx*2.7-seconds*0.4);
	float cluster = field(q*1.65+0.24*sin(q.yx*3.1+seconds*0.31));
	float grain = field(q*7.0+seconds*0.13);
	vec2 bubbles = cells(q*4.4,seconds*0.45);
	float pores = cells(q*14.5,-seconds*0.32).x;
	float rim = smoothstep(0.04,0.23,bubbles.x+0.38*(grain-0.5)+0.58*(cluster-0.5));
	float lace = 1.0-smoothstep(0.01,0.095,bubbles.y);
	float density = smoothstep(0.13,0.57,cluster+0.24*(grain-0.5));
	return max(lace*grain*0.56,rim*density)*(0.67+0.21*field(q*28.0)+0.12*smoothstep(0.03,0.24,pores));
}

// Keep a narrow, irregular white ridge across the material boundary.
float surf_seam(vec2 point, float height, float width, float seconds) {
	float band = 0.018+0.052*field(point*3.1+seconds*0.15);
	return 1.0-smoothstep(0.002,band*max(0.45,width),abs(height));
}

vec3 surf_white(float film) {
	return mix(vec3(0.58,0.68,0.65),vec3(0.98,1.0,0.99),film);
}
