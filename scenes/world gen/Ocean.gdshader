shader_type spatial;
render_mode unshaded, cull_disabled;

#include "res://VFX/Water/Surf.gdshaderinc"

uniform sampler2D terrain_depth : repeat_disable, filter_linear;
uniform vec2 region_origin;
uniform float region_size = 0.0;
// Waterline ellipses: world XZ center and radii, independent of the camera.
uniform vec4 footprints[16];
uniform int footprint_count = 0;
uniform vec3 deep_color : source_color = vec3(0.112, 0.461, 0.517);
uniform vec3 light_color : source_color = vec3(0.381, 0.844, 0.735);
uniform vec3 foam_color : source_color = vec3(0.98, 1.0, 0.99);
uniform float foam_width : hint_range(0.05, 2.0) = 1.0;
uniform float foam_softness : hint_range(0.01, 0.35) = 0.16;
uniform float shallow_depth : hint_range(0.01, 1.0) = 0.32;
uniform float bubble_scale : hint_range(1.0, 10.0) = 4.0;
uniform float shadow_depth : hint_range(0.0, 0.5) = 0.13;
uniform float shadow_strength : hint_range(0.0, 1.0) = 0.62;
uniform float speed : hint_range(0.0, 2.0) = 1.0;
// Optional wake map: expiry and effective birth time in seconds.
uniform sampler2D wake_map : filter_linear, repeat_disable, hint_default_black;
uniform float foam_rise_time : hint_range(0.05, 1.0) = 0.4;
uniform vec2 post_strength = vec2(1.0);
uniform float wake_time = 0.0;
uniform float wake_lifetime = 3.0;
uniform float wake_extent = 0.0;
// World XZ, emission time, strength.
uniform vec4 waves[16];
uniform int wave_count = 0;
uniform float wave_speed : hint_range(0.5, 3.0) = 1.45;
uniform float wave_amplitude : hint_range(0.0, 0.12) = 0.055;
uniform float crest_foam : hint_range(0.0, 1.0) = 0.88;
varying vec3 world;
varying vec3 relief;

vec4 wave_profile(vec2 pos, float t, int count) {
	vec4 profile = vec4(0.0);
	vec2 point = pos+0.026*sin(pos.yx*5.0+t);
	// Broader crests keep the wake legible at third-person camera distance.
	float width = region_size > 0.0 ? 1.45 : 1.0;
	for (int i = 0; i < count; i++) {
		vec4 wave = waves[i];
		float age = wake_time-wave.z;
		if (wave.w <= 0.0 || age > wake_lifetime) { continue; }
		vec2 radial = point-wave.xy;
		float radius = length(radial);
		float remaining = min(age/foam_rise_time,1.0-age/wake_lifetime);
		float trail = sqrt(max(remaining,0.0))*(1.0-smoothstep(0.12,0.85,radius));
		profile.w = max(profile.w,trail*wave.w);
		if (age > 1.7) { continue; }
		float d = (radius-0.24-age*wave_speed*width)/width;
		if (abs(d) > 0.46) { continue; }
		float envelope = wave.w*smoothstep(0.0,0.12,age)*(1.0-smoothstep(0.32,1.7,age));
		float crest = exp(-115.0*d*d);
		float trough = 0.52*exp(-78.0*(d+0.14)*(d+0.14));
		float slope = -230.0*d*crest+156.0*(d+0.14)*trough;
		profile.xyz += envelope*vec3(slope*radial/max(radius,0.001),crest-trough);
	}
	profile.xyz *= wave_amplitude;
	return profile;
}

void vertex() {
	world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	relief = vec3(0.0);
	if (wake_extent > 0.0) {
		relief = wave_profile(world.xz,TIME*speed*0.45,16).xyz;
		VERTEX.y += relief.z;
		world.y += relief.z;
	}
}

float contact(vec2 point) {
	float amount = 0.0;
	for (int i = 0; i < footprint_count; i++) {
		vec4 shape = footprints[i];
		float d = (length((point-shape.xy)/shape.zw)-1.0)*min(shape.z,shape.w);
		float strength = 1.0;
		if (wake_extent > 0.0 && i < 2) {
			strength = 0.28+0.72*smoothstep(0.0,1.0,post_strength[i]);
		}
		amount = max(amount,strength*(1.0-smoothstep(0.0,foam_width,d)));
	}
	return amount;
}

// Keep the painted highlights crisp while the contact foam fades into water.
vec2 surface_field(vec2 p, float t, float proximity) {
	vec2 warp = vec2(field(p*0.92+t*0.17), field(p*0.84-t*0.19+7.3))-0.5;
	vec2 q = p+warp*0.48+0.06*sin(3.7*p.yx+t);
	float patch = field(q*0.69+t*0.12);
	vec2 brush = q*vec2(1.3,6.8);
	float strokes = 1.09-field(brush)-0.4*field(brush*2.3)+0.46*(patch-0.46);
	if (proximity <= 0.0) { return vec2(strokes,1.0); }
	float grain = field(q*4.6-t*0.23);
	float edge = cells(p+warp*1.14+0.09*sin(q.yx*6.0+t),t).y;
	float flecks = field(q*16.0+t*0.32);
	float island = 0.64-proximity+0.39*(0.5-patch)+0.46*(0.5-grain)
		+0.20*(edge-0.3)+0.21*(0.5-flecks);
	// Thin films collect between adjacent bubbles; exposed edges break into spray.
	vec2 bubble = cells((q+0.022*sin(q.yx*19.0+t))*bubble_scale,t);
	float radius = 0.035+0.38*smoothstep(0.18,0.87,grain)+0.08*(flecks-0.5);
	float openings = min(radius-bubble.x,bubble.y-0.055);
	float holes = max(island/foam_softness,openings/0.065);
	float spray = max((bubble.x-0.05-0.12*flecks)/0.05,(island-0.23)/foam_softness);
	return vec2(strokes,min(holes,spray));
}

void fragment() {
	float t = TIME*speed*0.45;
	vec2 p = world.xz-vec2(0.25,0.09)*t;
	vec3 eye = normalize(CAMERA_POSITION_WORLD-world);
	float meters = length(VERTEX);
	float fade = foam_visibility(meters);
	// 1 / log10(distance), saturated at full opacity within ten metres.
	float stroke_opacity = log(3)/log(max(3,meters));
	// At grazing angles a pixel can cover several metres even near the camera.
	float footprint = length(fwidth(world.xz));
	float stroke_fade = fade*(1.0-smoothstep(0.055,0.48,footprint));
	float distance_blend = smoothstep(40.0,150.0,meters);
	float contrast = mix(1.0,0.09,distance_blend);
	float proximity = 0.0;
	vec3 shape = relief;
	vec4 surf = vec4(0.0);
	float shoreline = 0.0;
	float seam = 0.0;
	if (fade > 0.0 && eye.y > 0.0) {
		proximity = contact(world.xz);
		if (region_size > 0.0) {
			vec2 uv = (world.xz-region_origin+0.5)/(region_size+1.0);
			float depth = textureLod(terrain_depth,uv,0.0).r;
			if (depth < max(0.95,shallow_depth*1.48)) {
				surf = surf_front(world.xz,depth,TIME);
				float wash_depth = depth/surf.w;
				shoreline = 1.0-smoothstep(0.0,0.105,wash_depth);
				seam = surf_seam(world.xz,depth,surf.w,TIME);
				float wash = 1.0-smoothstep(0.0,shallow_depth,wash_depth);
				proximity = max(proximity,max(wash*(0.73+0.27*surf.x),0.94*surf.y));
			}
		}
		// Game tiles have only four vertices. Evaluate the same crest, normal
		// and trough per pixel instead of subdividing the whole ocean.
		if (wave_count > 0 && meters < 70.0) {
			vec4 profile = wave_profile(world.xz,t,wave_count);
			shape = profile.xyz;
			proximity = max(proximity,profile.w);
		}
		if (wake_extent > 0.0) {
			vec2 times = textureLod(wake_map,world.xz/wake_extent+0.5,0.0).rg;
			float remaining = (times.r-wake_time)/wake_lifetime;
			float rising = (wake_time-times.g)/foam_rise_time;
			float level = clamp(min(rising,remaining),0.0,1.0);
			proximity = max(proximity,0.95*sqrt(level));
		}
		if (wave_count > 0 || wake_extent > 0.0) {
			p += shape.xy*0.018;
			// Only the raised parts of energetic waves carry broken whitecaps.
			float crest = smoothstep(0.004,0.036,shape.z);
			float breaking = smoothstep(0.21,0.77,field(p*3.2+t*0.26));
			proximity = max(proximity,crest_foam*crest*mix(0.32,1.12,breaking));
		}
	}
	vec2 shift = shadow_depth*(vec2(0.58,0.22)+eye.xz*0.86);
	vec2 cap = surface_field(p,t,proximity);
	vec2 lower = surface_field(p-shift,t,proximity+min(proximity,shadow_depth*0.75));
	float aa = max(0.004,0.55*fwidth(cap.x));
	float blur = 0.024+shadow_depth*0.14+0.5*fwidth(lower.x);
	float edge = 1.0+0.5*fwidth(cap.y);
	float density = smoothstep(0.02,0.82,proximity)*fade;
	float foam = density*(1.0-smoothstep(-edge,edge,cap.y));
	float film = 0.0;
	float detail = 1.0-smoothstep(0.012,0.04,footprint);
	if (proximity > 0.0 && detail > 0.0) {
		vec2 drift = p+0.035*sin(p.yx*8.0+t)+0.012*sin(p.yx*23.0-t);
		vec2 pores = cells(drift*bubble_scale*3.7,-t*0.68);
		float clump = field(drift*7.8+t*0.21);
		float mist = field(drift*48.0-t*0.4);
		float voids = 1.0-smoothstep(0.04,0.28,pores.x-0.22*(clump-0.5));
		float lace = 1.0-smoothstep(0.03,0.18,pores.y);
		film = detail*(0.34*voids+0.24*(1.0-mist)+0.22*(1.0-clump));
		foam *= 1.0-detail*voids*(0.38+0.48*(1.0-density));
		foam = max(foam,detail*density*lace*clump*0.8*(1.0-smoothstep(0.1,1.15,cap.y)));
	}
	float shade = max(stroke_opacity*(1.0-smoothstep(-blur,blur,lower.x)),
		0.72*density*(1.0-smoothstep(-1.6,1.6,lower.y)));
	float cover = max(stroke_opacity*(1.0-smoothstep(-aa,aa,cap.x)),foam);
	p += shape.xy*0.057;
	vec2 ripple = vec2(p.x,p.y+0.14*sin(p.x*3.0+t)+0.08*sin(p.y*5.0-t));
	float glint = field(ripple*vec2(2.4,10.0)+t);
	float hue = field(p*0.31+0.24*sin(p.yx+t))*0.72+mix(0.5,field(ripple*1.45-t*0.2),stroke_fade)*0.28;
	hue = smoothstep(0.16,0.9,hue+0.085*(glint-0.5)*stroke_fade);
	hue = mix(hue,floor(hue*5.0)/5.0,stroke_fade);
	// Replace small colour patches with broad, low-contrast swells near the horizon.
	float swell = field(p*vec2(0.027,0.054)+vec2(0.0,t*0.04));
	float broad_hue = 0.43+0.18*(swell-0.5)*(1.0-smoothstep(2.0,20.0,footprint));
	hue = mix(hue,broad_hue,distance_blend);
	vec3 water = mix(deep_color,light_color,hue);
	water *= 1.0+0.24*surf.z*fade;
	vec3 normal = normalize(vec3(-shape.x,1.0,-shape.y));
	vec3 sun = normalize(vec3(-0.74,0.86,0.52));
	float slope_light = dot(normal,sun)-sun.y;
	float highlight = pow(max(dot(normal,normalize(sun+eye)),0.0),42.0);
	water *= 1.0+clamp(1.2*slope_light+7.0*min(shape.z,0.0),-0.57,0.45);
	float shine = 8.0*max(shape.z,0.0)+0.65*highlight*smoothstep(0.0,0.24,length(shape.xy));
	water = mix(water,vec3(0.68,1.0,0.95),min(shine,0.88));
	water *= 1.0-shadow_strength*shade*contrast*vec3(0.96,1.0,0.73);
	water += vec3(0.32,0.62,0.72)*smoothstep(0.84,0.99,glint)*stroke_fade*contrast;
	water += vec3(0.06,0.18,0.19)*max(foam,stroke_opacity*contrast*(1.0-smoothstep(0.0,0.074,cap.x)));
	vec3 froth = mix(foam_color,vec3(0.42,0.94,0.85),0.65*min(1.0-foam,smoothstep(-0.049,0.0,cap.x)));
	froth = mix(froth,vec3(0.36,0.76,0.71),film*foam);
	froth = mix(water,froth,max(contrast,foam));
	vec3 color = mix(water,froth*(1.0+0.33*slope_light),cover);
	if (shoreline > 0.0) {
		float film_mask = surf_film(world.xz,TIME);
		color = mix(color,surf_white(film_mask),fade*max(seam,shoreline*film_mask));
	}
	ALBEDO = color;
}
