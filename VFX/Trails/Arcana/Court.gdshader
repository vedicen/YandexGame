shader_type spatial;
render_mode world_vertex_coords, unshaded, cull_disabled;

instance uniform vec4 stone : source_color = vec4(1.0);
instance uniform int kind = 0;
varying vec3 rest;
varying vec3 normal_world;

void vertex() {
	rest = VERTEX;
	normal_world = NORMAL;
}

float dust(vec2 p) {
	vec3 a = fract(p.xyx*vec3(0.1031,0.1030,0.0973));
	a += dot(a,a.yzx+33.33);
	return fract((a.x+a.y)*a.z);
}

void fragment() {
	vec2 p = rest.xy;
	float light = max(dot(normalize(normal_world),normalize(vec3(-0.65,0.8,0.32))),0.0);
	vec3 color = stone.rgb*(0.6+light*1.1);
	if (kind == 1) {
		// Distant sky, separated from the nearby architecture by several metres.
		color = mix(vec3(0.14,0.38,0.56),vec3(0.008,0.012,0.07),smoothstep(-1.6,2.1,p.y));
		float moon = distance(p,vec2(-0.43,1.22));
		color += vec3(0.36,0.61,0.93)*exp(-4.3*moon);
		color += vec3(0.68,0.95,1.1)*(1.0-smoothstep(0.27,0.277,moon));
		vec2 grid = p*16.0;
		color += vec3(0.68,0.83,1.0)*step(0.91,dust(floor(grid)))
			*(1.0-smoothstep(0.0,0.14,length(fract(grid)-0.5)));
		for (int i = 0; i < 3; i++) {
			float x = p.x+float(i)*7.2;
			float ridge = 0.18*sin(3.1*x)+0.13*sin(6.7*x)+0.046*sin(18.5*x)+0.02*sin(45.0*x);
			float h = ridge-0.18-0.24*float(i);
			color = mix(color,vec3(0.044,0.13,0.24)*(1.0-float(i)*0.32),1.0-smoothstep(h,h+0.009,p.y));
		}
	} else if (kind == 2) {
		color = stone.rgb*1.8;
	} else {
		float edge = min(UV.x,1.0-UV.x);
		color *= 0.72+0.28*smoothstep(0.0,0.08,edge);
		color += vec3(0.012,0.024,0.056)*exp(-abs(p.y-0.4));
	}
	ALBEDO = color;
}
