shader_type spatial;
#include "Blade.gdshaderinc"

uniform float distortion : hint_range(0.0, 2.0) = 1.0;
uniform float shimmer_speed : hint_range(0.0, 4.0) = 1.0;
uniform sampler2D local_scene : source_color, filter_linear, repeat_disable;
uniform mat4 world_to_probe;
uniform float probe_distance = 0.0;
uniform float probe_extent = 0.0;
uniform bool flames = true;
uniform float refraction : hint_range(0.0, 0.5) = 0.22;
uniform float haze_opacity : hint_range(0.0, 1.0) = 1.0;
uniform float dispersion : hint_range(0.0, 0.1) = 0.028;
uniform vec3 flame_base : source_color = vec3(0.91,0.10,0.015);
uniform vec3 flame_core : source_color = vec3(1.0,0.67,0.18);
uniform float ember_density : hint_range(0.0, 1.0) = 0.38;
varying vec3 world_point;

void vertex() {
	world_point = (MODEL_MATRIX*vec4(VERTEX,1.0)).xyz;
}

// Work in the blade ribbon's tangent coordinates. No framebuffer lookup.
vec2 heat_flow(vec2 uv, float t) {
	vec2 p = uv*vec2(12.0,3.8)+vec2(t*2.1,-t*0.94);
	p.x += uv.y*2.8;
	vec2 swirl = vec2(mist(p),mist(p+vec2(7.7,3.1)))-0.5;
	p = p*2.1+swirl*1.6;
	return swirl+0.38*(vec2(mist(p-t),mist(p+8.3+t))-0.5);
}

vec4 slash(float x, float y, float t, vec2 flow) {
	// Anchor the hot edge to the sword, let the trailing flames curl freely.
	float bend = distortion*(1.0-smoothstep(0.88,1.0,x));
	vec2 offset = flow*vec2(0.064,0.25)*bend;
	float rim = y-0.038+offset.y*0.17;
	x = clamp(x+offset.x,0.0,1.0);
	y += offset.y*(0.17+0.83*smoothstep(0.0,0.25,y));
	vec2 p = vec2(x*9.0+t*2.7,y*4.0);
	p.x += y*3.0+mist(p*0.7-t)*1.6;
	float fire = mist(p)+0.49*mist(p*2.7+t)+0.21*mist(p*5.2);
	float heat = 0.27+0.68*x-y*1.35+0.78*(fire-0.8);
	float ember = sparks(vec2(x*28.0+t*4.0,y*10.0),ember_density,0.28);
	vec3 col = mix(flame_base,flame_core*vec3(2.1,0.9,0.55),smoothstep(0.02,0.52,heat));
	col += vec3(1.4,1.6,0.58)*(smoothstep(0.43,0.84,heat)+line(rim,0.025)+ember);
	float filament = line(heat-0.19,0.023)*bend;
	float halo = exp(-abs(heat-0.04)*8.0)*bend;
	col += vec3(1.45,0.64,0.12)*filament+vec3(0.42,0.04,0.01)*halo;
	return vec4(col,min(1.0,max(ember,smoothstep(0.0,0.22,heat)+0.28*halo)));
}

void fragment() {
	float t = (preview_time < 0.0 ? TIME : preview_time)*flow_speed;
	float x = clamp(UV.y,0.0,1.0);
	float y = 1.0-UV.x;
	float life = smoothstep(0.0,0.12,x)*sqrt(max(COLOR.a,0.0));
	vec2 flow = heat_flow(vec2(x,y),t*shimmer_speed);
	vec4 fx = slash(x,max(y,0.0),t,flow);
	float aa = max(0.003,0.6*fwidth(y));
	float fire = flames ? fx.a*life*(1.0-smoothstep(0.84,1.0,y))*smoothstep(-aa,aa,y) : 0.0;
	vec3 light = fx.rgb*COLOR.rgb*brightness;
	float haze = 0.0;
	vec3 behind = vec3(0.0);
	if (probe_extent > 0.0 && distortion > 0.0) {
		vec3 local = (world_to_probe*vec4(world_point,1.0)).xyz;
		float projection = probe_distance > 0.0 ? probe_distance/max(0.01,-local.z) : 1.0;
		vec2 at = vec2(local.x,-local.y)*projection;
		// Fade the displacement itself so the original and bent lines don't overlap.
		float envelope = smoothstep(-0.24,-0.05,y)*(1.0-smoothstep(0.15,0.86,y));
		float weight = life*envelope*(1.0-smoothstep(0.86,1.0,x))*distortion;
		vec2 offset = refraction*weight*flow*projection;
		vec2 uv = (at+offset)/probe_extent+0.5;
		vec2 split = dispersion*offset/probe_extent;
		behind = vec3(texture(local_scene,uv+split).r,texture(local_scene,uv).g,
			texture(local_scene,uv-split).b);
		float border = max(abs(uv.x-0.5),abs(uv.y-0.5));
		haze = haze_opacity*smoothstep(0.0,0.09,weight)*(1.0-smoothstep(0.45,0.5,border));
	}
	float opacity = fire+haze*(1.0-fire);
	ALBEDO = (light*fire+behind*haze*(1.0-fire))/max(0.0001,opacity);
	ALPHA = opacity;
}
