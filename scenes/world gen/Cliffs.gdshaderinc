// Shale strata follow world height rather than the terrain's stretched XZ UV.
// The terrain shader already includes the shared field() noise via Beach.
uniform sampler2D cliff_grain : repeat_enable, filter_linear_mipmap;

void cliff_surface(vec3 p, vec3 n, inout vec3 albedo) {
	float elevation = smoothstep(13.0, 40.0, p.y - beach_sea_level);
	if (elevation == 0.0 || n.y > 0.88) { return; }
	vec2 q = p.xz + p.y * vec2(0.39, -0.46);
	float mass = field(q * 0.079);
	float grain = field(q * 0.65 + p.y * 0.33);
	float exposure = elevation * (1.0 - smoothstep(0.46, 0.73, n.y + 0.33*(mass-0.5) + 0.24*(grain-0.5)));
	float bed = p.y * 0.26 + dot(p.xz, vec2(0.064, 0.037)) + 1.10*mass + 0.25*grain;
	float layer = field(vec2(floor(bed), 0.0));
	float cleft = smoothstep(0.0, 0.15, fract(bed));
	float vein = field(q*0.25 + vec2(bed*0.18, 0.0));
	float axis = smoothstep(0.28, 0.72, abs(n.x));
	float grit = mix(texture(cliff_grain,p.xy*0.36).g,texture(cliff_grain,p.zy*0.36).g,axis);
	vec3 shale = mix(vec3(0.075,0.091,0.11), vec3(0.36,0.30,0.235), 0.58*mass+0.42*vein);
	shale *= max(0.28, 0.29 + 0.14*layer + 0.11*cleft + 0.33*grain + 2.45*(grit-0.45));
	albedo = mix(albedo, shale, exposure * 0.94);
}
