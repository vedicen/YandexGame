render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled, fog_disabled, blend_mix;

uniform float brightness : hint_range(0.0, 5.0) = 1.0;
uniform float flow_speed : hint_range(0.0, 4.0) = 1.0;
uniform float preview_time = -1.0;

float seed(vec2 id) {
	vec3 a = fract(id.xyx*vec3(0.1031,0.1030,0.0973));
	a += dot(a,a.yzx+33.33);
	return fract((a.x+a.y)*a.z);
}

float mist(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f*f*(3.0-2.0*f);
	return mix(mix(seed(i),seed(i+vec2(1,0)),f.x),
		mix(seed(i+vec2(0,1)),seed(i+1.0),f.x),f.y);
}

float line(float d, float width) {
	float aa = max(fwidth(d)*0.55,0.001);
	return 1.0-smoothstep(width-aa,width+aa,abs(d));
}

float sparks(vec2 grid, float chance, float size) {
	vec2 id = floor(grid);
	float h = seed(id);
	vec2 offset = vec2(h,seed(id+13.2))*0.54+0.23;
	vec2 d = abs(fract(grid)-offset);
	return step(1.0-chance,h)*(1.0-smoothstep(0.0,size,d.x+1.6*d.y));
}
