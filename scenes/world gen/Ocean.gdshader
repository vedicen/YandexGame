shader_type spatial;
render_mode cull_disabled, diffuse_lambert, depth_prepass_alpha;

#include "res://VFX/Water/Surf.gdshaderinc"

uniform sampler2D terrain_depth : repeat_disable, filter_linear;
uniform sampler2D offshore_distance : repeat_disable, filter_linear;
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
uniform float swell_strength : hint_range(0.0, 1.5) = 1.0;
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
uniform float distant_ripples : hint_range(0.0, 2.0) = 1.0;
uniform float distant_foam : hint_range(0.0, 1.0) = 0.48;
uniform float distant_roughness : hint_range(0.12, 0.5) = 0.23;
varying vec3 world;
varying vec3 relief;
varying vec3 swell;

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

// A steep shore-facing front and a longer trailing slope. Vary the peak
// position per wave; both height and slope match at the troughs.
vec3 wave_train(float travel, vec2 gradient, float spacing, float amplitude) {
	float cycle = travel/spacing;
	vec2 variation = hash2(vec2(floor(cycle),spacing));
	float peak = mix(0.24,0.42,variation.x);
	float x = fract(cycle);
	float rate = x < peak ? 1.0/peak : -1.0/(1.0-peak);
	float u = 1.0+(x-peak)*rate;
	float slope = 12.0*u*(1.0-u)*rate/spacing;
	float height = 2.0*smoothstep(0.0,1.0,u)-1.0;
	// Modulate continuously so neighbouring waves share the same trough.
	float group = mix(0.62,1.0,field(vec2(cycle*0.68,spacing)));
	return amplitude*group*vec3(gradient*slope,height);
}

// Quadratic B-spline over the coast grid. Differentiate the same surface
// for lighting so crest direction changes smoothly across cell boundaries.
vec3 smooth_coast(vec2 pos) {
	float side = float(textureSize(offshore_distance,0).x);
	float cell = region_size/(side-3.0);
	vec2 grid = (pos-region_origin)/cell+1.0;
	ivec2 center = ivec2(floor(grid+0.5));
	vec2 f = grid-vec2(center);
	vec2 lo = 0.5*(0.5-f)*(0.5-f);
	vec2 hi = 0.5*(0.5+f)*(0.5+f);
	vec3 wx = vec3(lo.x,0.75-f.x*f.x,hi.x);
	vec3 wy = vec3(lo.y,0.75-f.y*f.y,hi.y);
	vec3 dx = vec3(f.x-0.5,-2.0*f.x,f.x+0.5);
	vec3 dy = vec3(f.y-0.5,-2.0*f.y,f.y+0.5);
	vec3 coast = vec3(0.0);
	for (int j = 0; j < 3; j++) {
		ivec2 p = center+ivec2(0,j-1);
		vec3 row = vec3(texelFetch(offshore_distance,p-ivec2(1,0),0).r,
			texelFetch(offshore_distance,p,0).r,texelFetch(offshore_distance,p+ivec2(1,0),0).r);
		float d = dot(row,wx);
		coast += vec3(dot(row,dx)*wy[j],d*dy[j],d*wy[j]);
	}
	return vec3(coast.xy/cell,coast.z);
}

vec3 ocean_swell(vec2 pos, float seconds) {
	vec2 wind = vec2(-0.88,-0.47);
	vec2 gradient = wind;
	float offshore = dot(pos,wind);
	float open_sea = 1.0;
	if (region_size > 0.0) {
		vec3 coast = smooth_coast(pos);
		offshore = coast.z;
		gradient = coast.xy;
		open_sea = smoothstep(220.0,400.0,offshore);
	}
	// Increasing phase moves each crest towards smaller distances to land.
	float bend = 3.6*(field(pos*0.054)-0.5);
	float chop = 1.7*(field(pos*0.105+7.0)-0.5);
	vec3 profile = vec3(0.0);
	if (open_sea < 1.0) {
		float irregularity = mix(0.08,1.0,smoothstep(10.0,65.0,offshore));
		profile = wave_train(offshore+bend*irregularity+3.1*seconds,gradient,16.0,0.24)
			+wave_train(offshore+chop*irregularity+2.2*seconds,gradient,9.3,0.11);
	}
	if (open_sea > 0.0) {
		vec2 crosswind = vec2(-0.95,0.31);
		vec3 ocean = wave_train(dot(pos,wind)+bend+3.1*seconds,wind,16.0,0.24)
			+wave_train(dot(pos,crosswind)+chop+2.2*seconds,crosswind,9.3,0.11);
		profile = mix(profile,ocean,open_sea);
	}
	// The submerged river bed extends inland, but offshore swells should
	// break at the natural coast rather than poke through the river surface.
	return region_size > 0.0 ? profile*smoothstep(0.0,9.0,offshore) : profile;
}

void vertex() {
	world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	swell = vec3(0.0);
	float distance_xz = distance(world.xz,CAMERA_POSITION_WORLD.xz);
	if (distance_xz < 160.0 && swell_strength > 0.0) {
		float weight = swell_strength*(1.0-smoothstep(95.0,160.0,distance_xz));
		if (region_size > 0.0) {
			vec2 uv = (world.xz-region_origin+0.5)/(region_size+1.0);
			weight *= smoothstep(0.12,1.1,textureLod(terrain_depth,uv,0.0).r);
		}
		swell = weight*ocean_swell(world.xz,TIME*speed);
	}
	relief = vec3(0.0);
	if (wake_extent > 0.0) {
		relief = wave_profile(world.xz,TIME*speed*0.45,16).xyz;
	}
	VERTEX.y += swell.z+relief.z;
	world.y += swell.z+relief.z;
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

// Monotone cubic Hermite knots: percent and slope per 10 m.
// Interior slopes use the harmonic mean of adjacent drops; both ends are flat.
const vec2 DETAIL_CURVE[10] = {
	vec2(100.0, 0.0), vec2(75.0, -18.75), vec2(60.0, -15.0),
	vec2(45.0, -15.0), vec2(30.0, -15.0), vec2(15.0, -60.0/7.0),
	vec2(9.0, -4.8), vec2(5.0, -24.0/7.0), vec2(2.0, -2.4), vec2(0.0, 0.0)
};

float surface_detail(float meters) {
	float x = clamp((meters-10.0)/10.0,0.0,9.0);
	int i = min(int(x),8);
	float u = x-float(i);
	vec2 a = DETAIL_CURVE[i];
	vec2 b = DETAIL_CURVE[i+1];
	float value = mix(a.x,b.x,smoothstep(0.0,1.0,u));
	return 0.01*(value+u*(1.0-u)*mix(a.y,-b.y,u));
}

// Anisotropic height noise in metres. Compute both partial derivatives
// analytically so lighting and foam follow the same moving crests.
vec3 ripple_layer(vec2 pos, vec2 axis, float span, float height, float footprint) {
	float weight = 1.0-smoothstep(0.3,1.15,footprint/span);
	vec2 along = vec2(-axis.y,axis.x)*0.22;
	vec2 uv = vec2(dot(pos,along),dot(pos,axis))/span;
	vec2 i = floor(uv);
	vec2 f = fract(uv);
	vec2 u = f*f*(3.0-2.0*f);
	float a = hash2(i).x;
	float b = hash2(i+vec2(1,0)).x;
	float c = hash2(i+vec2(0,1)).x;
	float d = hash2(i+1.0).x;
	vec2 rows = mix(vec2(a,c),vec2(b,d),u.x);
	vec2 grad = 6.0*f*(1.0-f)*vec2(mix(b-a,d-c,u.y),rows.y-rows.x);
	return weight*height*vec3((grad.x*along+grad.y*axis)/span,mix(rows.x,rows.y,u.y)-0.5);
}

vec3 distant_surface(float footprint, out vec2 slope, out float foam) {
	float seconds = TIME*speed;
	vec2 p = world.xz;
	vec3 waves_far = ripple_layer(p+vec2(0.52,1.65)*seconds,vec2(0.28,0.96),6.8,0.42,footprint)
		+ripple_layer(p+vec2(-0.19,1.13)*seconds,vec2(-0.18,0.984),2.3,0.21,footprint)
		+ripple_layer(p+vec2(0.36,0.67)*seconds,vec2(0.48,0.877),0.85,0.085,footprint);
	slope = waves_far.xy*distant_ripples;
	float crest = smoothstep(0.19,0.29,waves_far.z);
	float patches = field(p*vec2(0.17,0.38)+seconds*0.23);
	foam = distant_foam*crest*smoothstep(0.46,0.8,patches)*min(distant_ripples,1.0);
	float shallows = 0.0;
	if (region_size > 0.0) {
		vec2 uv = (p-region_origin+0.5)/(region_size+1.0);
		float depth = textureLod(terrain_depth,uv,0.0).r;
		shallows = 1.0-smoothstep(0.0,3.0,depth);
		float width = 0.24+0.32*patches+0.09*sin(seconds*1.6+patches*5.0);
		float wash = 1.0-smoothstep(0.0,width,abs(depth));
		foam = max(foam,distant_foam*wash*(0.85+patches));
	}
	foam = min(foam,1.0);
	vec3 sea = mix(deep_color,light_color,0.34+0.21*shallows+0.36*waves_far.z*distant_ripples);
	return mix(sea,foam_color,foam);
}

vec3 near_surface(float meters, float footprint, vec3 eye, out vec2 slope, out float cover) {
	float t = TIME*speed*0.45;
	vec2 p = world.xz-vec2(0.25,0.09)*t;
	float fade = foam_visibility(meters);
	float contrast = surface_detail(meters);
	// At grazing angles a pixel can cover several metres even near the camera.
	float resolved = 1.0-smoothstep(0.055,0.48,footprint);
	// Stretch only the surface foam's fade range beyond 10 m.
	float foam_detail = surface_detail(10.0+(meters-10.0)/1.725)*resolved;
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
		// Contact ripples are narrower than the one-metre swell grid.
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
	float crest_mask = smoothstep(0.13,0.29,swell.z);
	p += swell.xy*0.42;
	vec2 shift = shadow_depth*(vec2(0.58,0.22)+eye.xz*0.86);
	vec2 cap = surface_field(p,t,proximity);
	vec2 lower = surface_field(p-shift,t,proximity+min(proximity,shadow_depth*0.75));
	cap.x -= 0.16*crest_mask;
	lower.x -= 0.16*crest_mask;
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
	float shadow = foam_detail*(1.0-smoothstep(-blur,blur,lower.x));
	float shade = max(shadow,0.72*density*(1.0-smoothstep(-1.6,1.6,lower.y)));
	float strokes = foam_detail*(1.0-smoothstep(-aa,aa,cap.x));
	cover = max(strokes,foam);
	p += shape.xy*0.057;
	vec2 ripple = vec2(p.x,p.y+0.14*sin(p.x*3.0+t)+0.08*sin(p.y*5.0-t));
	float glint = field(ripple*vec2(2.4,10.0)+t);
	float hue = field(p*0.31+0.24*sin(p.yx+t))*0.72+mix(0.5,field(ripple*1.45-t*0.2),resolved)*0.28;
	hue = smoothstep(0.16,0.9,hue+0.085*(glint-0.5)*resolved);
	hue = mix(hue,floor(hue*5.0)/5.0,resolved);
	hue = mix(0.43,hue,contrast);
	vec3 water = mix(deep_color,light_color,hue);
	water *= 1.0+0.24*surf.z*fade;
	slope = shape.xy+swell.xy;
	water *= 1.0+0.42*swell.z;
	water *= 1.0+max(7.0*min(shape.z,0.0),-0.57);
	float shine = 8.0*max(shape.z,0.0);
	water = mix(water,vec3(0.68,1.0,0.95),min(shine,0.88));
	water *= 1.0-shadow_strength*shade*vec3(0.96,1.0,0.73);
	water += vec3(0.32,0.62,0.72)*smoothstep(0.84,0.99,glint)*contrast*resolved;
	water += vec3(0.06,0.18,0.19)*max(foam,foam_detail*(1.0-smoothstep(0.0,0.074,cap.x)));
	vec3 froth = mix(foam_color,vec3(0.42,0.94,0.85),0.65*foam_detail*min(1.0-foam,smoothstep(-0.049,0.0,cap.x)));
	froth = mix(froth,vec3(0.36,0.76,0.71),film*foam);
	vec3 color = mix(water,froth,cover);
	if (shoreline > 0.0) {
		float film_mask = surf_film(world.xz,TIME);
		color = mix(color,surf_white(film_mask),fade*max(seam,shoreline*film_mask));
	}
	return color;
}

void fragment() {
	float meters = length(VERTEX);
	float footprint = length(fwidth(world.xz));
	float blend = smoothstep(80.0,160.0,meters)*step(0.0,CAMERA_POSITION_WORLD.y-world.y);
	vec2 slope = vec2(0.0);
	float cover = 0.0;
	vec3 color = vec3(0.0);
	if (blend < 1.0) {
		color = near_surface(meters,footprint,normalize(CAMERA_POSITION_WORLD-world),slope,cover);
	}
	if (blend > 0.0) {
		vec2 far_slope;
		float far_foam;
		vec3 sea = distant_surface(footprint,far_slope,far_foam);
		color = mix(color,sea,blend);
		slope = mix(slope,far_slope,blend);
		cover = mix(cover,far_foam,blend);
	}
	ALBEDO = color;
	ALPHA = mix(0.8,1.0,smoothstep(10.0,20.0,meters));
	NORMAL = mat3(VIEW_MATRIX)*normalize(vec3(-slope.x,1.0,-slope.y));
	// Broaden the sun reflection as subpixel waves disappear.
	float roughness = distant_roughness+0.09*smoothstep(0.6,6.0,footprint);
	ROUGHNESS = mix(mix(0.42,roughness,blend),0.85,cover);
	SPECULAR = mix(0.18,0.42,blend);
}
