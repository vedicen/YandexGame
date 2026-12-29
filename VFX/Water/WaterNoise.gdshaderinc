vec2 hash2(vec2 p) {
	vec3 a = fract(p.xyx * vec3(0.1031, 0.1030, 0.0973));
	a += dot(a, a.yzx + 33.33);
	return fract((a.xx + a.yz) * a.zy);
}

float field(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f*f*(3.0-2.0*f);
	return mix(mix(hash2(i).x, hash2(i+vec2(1,0)).x, f.x),
		mix(hash2(i+vec2(0,1)).x, hash2(i+1.0).x, f.x), f.y);
}

// Nearest seed and distance gap. The latter traces the cell boundaries.
vec2 cells(vec2 p, float t) {
	vec2 d = vec2(8.0);
	for (int y = -1; y <= 1; y++) {
		for (int x = -1; x <= 1; x++) {
			vec2 i = vec2(float(x), float(y));
			vec2 h = hash2(floor(p)+i);
			vec2 v = i + 0.5 + 0.32*sin(TAU*h+t) - fract(p);
			float r = dot(v,v);
			d = vec2(min(d.x,r), min(d.y,max(d.x,r)));
		}
	}
	d = sqrt(d);
	return vec2(d.x, d.y-d.x);
}
