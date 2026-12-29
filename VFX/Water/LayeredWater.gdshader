shader_type spatial;
render_mode unshaded, cull_disabled, fog_disabled;

uniform int style : hint_enum("Soft Voronoi","Distorted Voronoi","Tropical","Anime Ocean","Foam Islands","Liquid Marble","Deep Lagoon","Fractal Foam","Flowing Current","Painterly Ocean") = 1;
uniform float depth : hint_range(0.0, 0.6) = 0.16;
uniform float scale : hint_range(0.1, 3.0) = 1.0;
uniform float shadow_strength : hint_range(0.0, 1.0) = 0.62;
uniform vec3 foam_color : source_color = vec3(0.98, 1.0, 0.99);
uniform float preview_time = -1.0;
varying vec3 world;

void vertex() {
	world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

#include "WaterNoise.gdshaderinc"

// Signed foam field shared by the white cap and its underwater projection.
float foam(vec2 p, float t) {
	vec2 warp = vec2(field(p*0.92+t*0.17), field(p*0.84-t*0.19+7.3))-0.5;
	vec2 q = p + warp*0.48 + 0.06*sin(3.7*p.yx+t);
	float grain = field(q*4.6-t*0.23);
	float patch = field(q*0.69+t*0.12);
	if (style == 0) {
		vec2 c = cells(q*0.84,t);
		return c.y - 0.065 - 0.32*smoothstep(0.48,0.86,c.x);
	}
	if (style == 1) {
		vec2 c = cells(p+warp*1.14+0.09*sin(q.yx*6.0+t),t);
		return c.y - 0.024 - 0.19*grain*grain + 0.13*(patch-0.5);
	}
	if (style == 2) {
		vec2 c = cells(q*1.2,t);
		float lace = cells(q*3.8,-t).y;
		return min(c.y-0.045, max(lace-0.115,c.y-0.34+0.35*(patch-0.4)));
	}
	if (style == 3) {
		vec2 c = cells(q*vec2(0.52,1.08),t);
		float rim = c.y-0.15+0.36*(patch-0.4);
		return min(rim, max(abs(rim-0.14)-0.025,grain-0.38));
	}
	if (style == 4) {
		float island = 0.70-patch-0.25*grain;
		float bubble = cells(q*4.0,t).x;
		return min(max(island,0.155-bubble),max(bubble-0.105,island-0.22));
	}
	if (style == 5) {
		vec2 swirl = q + vec2(field(q*1.4+t*0.2),field(q*1.7-t*0.2));
		float vein = abs(sin(12.0*field(swirl*0.88)+swirl.y*2.7+t));
		return vein*0.4-0.035-0.12*grain*grain;
	}
	if (style == 6) {
		vec2 c = cells(q*0.66,t*0.65);
		return min(c.y-0.048-0.12*smoothstep(0.5,0.8,c.x), cells(q*2.9,t).x-0.052);
	}
	if (style == 7) {
		float trunk = cells(q*0.78,t).y;
		float branch = cells(q*2.1,-t).y;
		float tip = cells(q*5.2,t).y;
		return min(trunk-0.055,min(max(branch-0.08,trunk-0.32),
			max(tip-0.09,branch+trunk*0.5-0.21)))+0.07*(grain-0.5);
	}
	if (style == 8) {
		vec2 flow = vec2(p.x*0.34-t*0.45, q.y*1.65+0.32*sin(p.x*1.5-t));
		return cells(flow,t).y-0.09+0.26*(patch-0.44);
	}
	vec2 brush = q*vec2(1.3,6.8);
	float stroke = field(brush)+0.4*field(brush*2.3);
	return 1.09-stroke+0.46*(patch-0.46);
}

void fragment() {
	float t = (preview_time < 0.0 ? TIME : preview_time)*0.45;
	vec2 p = world.xz*scale - vec2(0.25,0.09)*t;
	vec3 view = normalize(CAMERA_POSITION_WORLD-world);
	float gap = depth*(style == 6 ? 1.85 : 1.0);
	vec2 shift = gap*scale*(vec2(0.58,0.22)+view.xz*0.86);
	float cap = foam(p,t);
	float lower = foam(p-shift,t);
	float aa = max(0.004,0.55*fwidth(cap));
	float blur = 0.024+gap*0.14+0.5*fwidth(lower);
	float shade = 1.0-smoothstep(-blur,blur,lower);
	float cover = 1.0-smoothstep(-aa,aa,cap);

	vec3 deep = vec3(0.009,0.105,0.29);
	vec3 light = vec3(0.035,0.66,0.68);
	if (style == 0) { deep = vec3(0.035,0.22,0.48); light = vec3(0.18,0.74,0.83); }
	if (style == 2) { deep = vec3(0.0,0.29,0.41); light = vec3(0.11,0.92,0.69); }
	if (style == 3) { deep = vec3(0.012,0.07,0.42); light = vec3(0.02,0.56,0.96); }
	if (style == 4) { deep = vec3(0.012,0.18,0.23); light = vec3(0.12,0.68,0.5); }
	if (style == 5) { deep = vec3(0.047,0.043,0.28); light = vec3(0.17,0.43,0.78); }
	if (style == 6) { deep = vec3(0.003,0.017,0.1); light = vec3(0.0,0.34,0.44); }
	if (style == 7) { deep = vec3(0.01,0.045,0.21); light = vec3(0.03,0.46,0.61); }
	if (style == 8) { deep = vec3(0.01,0.12,0.16); light = vec3(0.22,0.62,0.45); }
	if (style == 9) { deep = vec3(0.045,0.095,0.32); light = vec3(0.14,0.68,0.77); }
	vec2 ripple = vec2(p.x,p.y+0.14*sin(p.x*3.0+t)+0.08*sin(p.y*5.0-t));
	float glint = field(ripple*vec2(2.4,10.0)+t);
	float hue = field(p*0.31+0.24*sin(p.yx+t))*0.72+field(ripple*1.45-t*0.2)*0.28;
	hue = smoothstep(0.16,0.9,hue+0.085*(glint-0.5));
	if (style == 3 || style == 9) { hue = floor(hue*5.0)/5.0; }
	vec3 water = mix(deep,light,hue);
	water *= 1.0-shadow_strength*shade*vec3(0.96,1.0,0.73);
	water += vec3(0.32,0.62,0.72)*smoothstep(0.84,0.99,glint);
	water += vec3(0.06,0.18,0.19)*(1.0-smoothstep(0.0,0.074,cap));
	vec3 froth = mix(foam_color,vec3(0.42,0.88,0.94),0.65*smoothstep(-0.049,0.0,cap));
	ALBEDO = mix(water,froth,cover);
}
