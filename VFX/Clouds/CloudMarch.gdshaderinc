#include "Atmosphere.gdshaderinc"

const float CLOUD_BASE = 110.0;
uniform float cloud_radius = 33750.0;

float cloud_handoff(float altitude) {
	return smoothstep(CLOUD_BASE-30.0,CLOUD_BASE,altitude);
}

// Geometric grid anchored at the eye. Starting a fresh grid at the cloud
// boundary would align samples with the top/bottom when seen from outside.
float next_boundary(float dist) {
	const float scale = 7.0/0.03;
	float index = floor(log(1.0+dist/scale)/log(1.03))+1.0;
	return scale*(pow(1.03,index)-1.0);
}

// Intersect the ray with a spherical shell below the local horizon.
// The centre follows the camera in XZ; weather stays in world coordinates.
vec4 march(vec3 eye, vec3 ray, float clock, float surface_distance) {
	if (humidity <= 0.0) { return vec4(0.0); }
	float thickness = mix(27.0,89.0,humidity);
	thickness *= 1.0-0.64*cloud_mix.x+0.8*cloud_mix.z;
	float altitude = eye.y-CLOUD_BASE;
	float b = (cloud_radius+altitude)*ray.y;
	float c = altitude*(2.0*cloud_radius+altitude);
	float inner = b*b-c;
	float outer = inner+thickness*(2.0*cloud_radius+thickness);
	if (outer <= 0.0) { return vec4(0.0); }
	float half_chord = sqrt(outer);
	float start = max(-b-half_chord,0.0);
	// At short draw distances fade out before seeing the far side of the shell.
	float limit = min(2200.0,cloud_radius);
	float stop = min(-b+half_chord,min(surface_distance,limit));
	if (stop <= start) { return vec4(0.0); }
	// A grazing ray can pass through the deck twice.
	float gap_radius = sqrt(max(inner,0.0));
	float gap_start = clamp(-b-gap_radius,start,stop);
	float gap_end = clamp(-b+gap_radius,start,stop);
	bool split = gap_end > gap_start;
	float cursor = start;
	if (split && gap_start == start) {
		cursor = gap_end;
		split = false;
	}
	if (cursor >= stop) { return vec4(0.0); }
	float boundary = next_boundary(cursor);
	float glare = pow(max(dot(ray,sun_dir),0.0),9.0);
	vec3 wind = vec3(clock*0.0038,0.0,clock*0.0011);
	float threshold = 0.665-0.38*humidity-0.065*cloud_mix.z+0.10*cloud_mix.w;
	vec4 sum = vec4(0.0);
	float transmission = 1.0;
	// Sample by distance, not by a fraction of the cloud thickness. Adjacent
	// rays no longer hit the same horizontal slices at grazing angles.
	// 84 steps cover 2200 m including partial cells on either side of the gap.
	for (int i = 0; i < 84; i++) {
		if (split && cursor >= gap_start) {
			cursor = gap_end;
			split = false;
			boundary = next_boundary(cursor);
		}
		if (cursor >= stop) { break; }
		float end = min(boundary,split ? gap_start : stop);
		boundary = boundary*1.03+7.0;
		float step_size = end-cursor;
		float dist = cursor+0.5*step_size;
		cursor = end;
		vec3 pos = eye+ray*dist;
		// Radial height, expressed relative to the inner sphere for precision.
		float radial = c+dist*(2.0*b+dist);
		float above_base = radial/(sqrt(cloud_radius*cloud_radius+radial)+cloud_radius);
		float h = clamp(above_base/thickness,0.0,1.0);
		pos.y = CLOUD_BASE+above_base;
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
			// Haze fades the entire distant bank, not each sample's density.
			// Otherwise long tangent rays build up an opaque bright rim.
			float weight = transmission*alpha*(1.0-smoothstep(480.0,limit-100.0,dist));
			sum += vec4(cloud_light(light,glare),1.0)*weight;
			transmission *= 1.0-alpha;
			if (transmission < 0.01) { break; }
		}
	}
	return sum*smoothstep(0.0,0.09,humidity);
}
