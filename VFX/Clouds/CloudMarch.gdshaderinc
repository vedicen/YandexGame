#include "Atmosphere.gdshaderinc"

const float CLOUD_BASE = 110.0;

float cloud_handoff(float altitude) {
	return smoothstep(CLOUD_BASE-30.0,CLOUD_BASE,altitude);
}

// Integrate extinction front-to-back through a world-space cloud deck.
vec4 march(vec3 eye, vec3 ray, float clock, float surface_distance) {
	float thickness = mix(27.0,89.0,humidity);
	thickness *= 1.0-0.64*cloud_mix.x+0.8*cloud_mix.z;
	float bottom = CLOUD_BASE;
	float slope = abs(ray.y) < 0.00001 ? 0.00001 : ray.y;
	float a = (bottom-eye.y)/slope;
	float b = (bottom+thickness-eye.y)/slope;
	float start = max(min(a,b),0.0);
	float stop = min(max(a,b),min(surface_distance,2200.0));
	if (stop <= start || humidity <= 0.0) { return vec4(0.0); }
	float span = stop-start;
	// Bias long grazing rays towards the camera to resolve nearby fog.
	float bias = smoothstep(120.0,600.0,span);
	float glare = pow(max(dot(ray,sun_dir),0.0),9.0);
	vec3 wind = vec3(clock*0.0038,0.0,clock*0.0011);
	float threshold = 0.665-0.38*humidity-0.065*cloud_mix.z+0.10*cloud_mix.w;
	vec4 sum = vec4(0.0);
	for (int i = 0; i < 20; i++) {
		float u = (float(i)+0.5)/20.0;
		float dist = start+span*mix(u,u*u,bias);
		float step_size = span*mix(1.0,2.0*u,bias)/20.0;
		vec3 pos = eye+ray*dist;
		float h = (pos.y-bottom)/thickness;
		vec3 p = pos/680.0;
		vec3 local = (pos-vec3(eye.x,0.0,eye.z))/680.0;
		float n = weather_noise(p,wind,local,clock);
		float density = n-threshold-0.36*pow(abs(2.0*h-1.0),3.0);
		if (density > -0.1) {
			density += 0.26*(noise_at(p*3.4+wind)-0.5);
			float alpha = 1.0-exp(-max(0.0,density)*step_size*0.43);
			vec3 offset = sun_dir*0.057;
			float shadow = weather_noise(p+offset,wind,local+offset,clock);
			float light = clamp(0.38+0.62*h+2.5*(n-shadow)-density*1.55,0.025,1.0);
			float weight = (1.0-sum.a)*alpha;
			sum += vec4(cloud_light(light,glare),1.0)*weight;
			if (sum.a > 0.99) { break; }
		}
	}
	return sum*(1.0-smoothstep(480.0,2100.0,start))*smoothstep(0.0,0.09,humidity);
}
