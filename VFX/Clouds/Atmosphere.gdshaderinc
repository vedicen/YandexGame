uniform sampler3D field : repeat_enable, filter_linear;
uniform float humidity = 0.52;
uniform float ether = 0.0;
uniform vec4 cloud_mix;
uniform vec3 horizon : source_color;
uniform vec3 zenith : source_color;
uniform vec3 sun_tint : source_color;
uniform vec3 sun_dir;

float noise_at(vec3 p) {
	return textureLod(field, p, 0.0).r;
}

// A 24-second turn closes exactly at the default 3600-second shader clock rollover.
float hurricane(vec2 q, float height, float clock) {
	float r = length(q);
	float turn = clock*(TAU/24.0);
	float angle = 6.0*exp(-1.85*r)-turn;
	vec2 arm = mat2(vec2(cos(angle),sin(angle)),vec2(-sin(angle),cos(angle)))*q;
	float bands = sin(3.0*atan(arm.y,arm.x+0.00001)+1.2*sin(8.0*r));
	float n = noise_at(vec3(arm.x,height,arm.y*1.65));
	float wall = 1.0-smoothstep(0.0,0.055,abs(r-0.125));
	return (n+0.105*bands+0.17*wall)*smoothstep(0.045,0.10,r);
}

// Blend densities, not coordinates: world positions may be kilometres apart.
float weather_noise(vec3 p, vec3 wind, vec3 local, float clock) {
	float base = max(0.0,1.0-dot(cloud_mix,vec4(1.0)));
	float n = 0.0;
	if (base > 0.0) { n += base*noise_at(p+wind); }
	if (cloud_mix.x > 0.0) {
		vec3 streak = p+wind;
		streak.z += 0.044*sin(7.0*streak.x+3.0*streak.z);
		n += cloud_mix.x*noise_at(streak*vec3(0.35,1.3,2.4));
	}
	if (cloud_mix.y > 0.0) {
		vec3 cells = (p+wind)*vec3(2.6,1.2,2.6);
		cells.x += cells.z*0.55;
		n += cloud_mix.y*noise_at(cells);
	}
	// Blend into wind-driven storm clouds beyond the core. Scaling the angle
	// instead would wind up the outer bands and snap at clock rollover.
	vec2 from_eye = local.xz-vec2(0.12,-0.46);
	float spin = cloud_mix.w*(1.0-smoothstep(0.42,1.05,length(from_eye)));
	float storm = cloud_mix.z+(cloud_mix.w-spin);
	if (storm > 0.0) {
		n += storm*noise_at((p+wind)*vec3(0.68,0.82,0.68));
	}
	if (spin > 0.0) { n += spin*hurricane(from_eye,local.y,clock); }
	return n;
}

vec3 cloud_light(float light, float glare) {
	float day = smoothstep(-0.2,0.32,sun_dir.y);
	vec3 shade = mix(zenith*0.56+horizon*0.23,vec3(0.19,0.036,0.43),ether);
	vec3 bright = mix(sun_tint*1.3,vec3(1.16,0.53,1.68),ether);
	shade *= (1.0-0.55*cloud_mix.z)*(1.0-0.44*humidity);
	vec3 lit = mix(shade,bright,light)+bright*glare*light;
	return mix(mix(horizon,vec3(0.084,0.018,0.18),ether)*(0.35+light),lit,day);
}

vec3 background_sky(vec3 ray, float clock, float cloud_opacity) {
	float h = max(0.0,ray.y);
	vec3 sky_color = mix(horizon,zenith,1.0-exp(-3.35*h));
	float facing = max(dot(ray,sun_dir),0.0);
	float glow = pow(facing,14.0);
	sky_color += sun_tint*smoothstep(-0.065,0.08,sun_dir.y)
		*(0.25*glow+0.65*pow(facing,350.0)+3.0*smoothstep(0.99972,0.99983,facing));
	if (cloud_opacity > 0.0 && h > 0.01 && humidity > 0.0) {
		vec3 p = vec3(ray.x,0.0,ray.z)*0.43/(h+0.05);
		vec3 wind = vec3(clock*0.002,0.62,0.07);
		vec3 local = vec3(ray.x,0.0,ray.z)*0.36/max(h,0.05);
		float n = 0.78*weather_noise(p,wind,local,clock)+0.15*noise_at((p+wind)*2.7)+0.07*noise_at((p+wind)*6.8);
		float d = n-0.62+humidity*0.33-0.10*cloud_mix.w;
		float coverage = smoothstep(-0.055,0.055,d)*smoothstep(0.01,0.22,h)*smoothstep(0.0,0.09,humidity);
		vec3 offset = sun_dir*0.032;
		float light = clamp(0.72-d*1.6+2.6*(n-weather_noise(p+offset,wind,local+offset,clock)),0.09,1.0);
		sky_color = mix(sky_color,cloud_light(light,glow),cloud_opacity*coverage*(0.82-0.27*cloud_mix.x));
	}
	return sky_color;
}
