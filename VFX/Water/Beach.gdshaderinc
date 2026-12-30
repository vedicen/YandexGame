#include "res://VFX/Water/Surf.gdshaderinc"

uniform float beach_sea_level = 0.0;

// Draw the swash directly on Terrain3D so it follows the actual sand triangles.
void beach_surf(vec3 point, float meters, float seconds, inout vec3 sand,
		inout float roughness, inout vec3 emission) {
	float h = point.y-beach_sea_level;
	if (h < -0.02 || h > 0.32 || meters >= foam_distance) { return; }
	vec4 front = surf_front(point.xz,-h,seconds);
	float visible = foam_visibility(meters);
	float wet = (1.0-smoothstep(0.055,0.18+0.094*front.w,h))*visible;
	float wash = front.x*visible;
	float retreat = smoothstep(0.0,0.09,h/front.w);
	float gaps = field(point.xz*2.4+0.35*sin(point.zx*3.0+seconds*0.54));
	wash *= 1.0-retreat*smoothstep(0.53,0.84,gaps);
	sand *= 1.0-0.34*wet;
	roughness = mix(roughness,0.28,wet);
	if (wash > 0.0) {
		// On land the holes reveal wet terrain, not the turquoise ocean base.
		float film = surf_film(point.xz,seconds);
		float edge = surf_seam(point.xz,h,front.w,seconds);
		// Subpixel cell walls look like cracks when isolated on dark sand.
		float coverage = mix(smoothstep(0.21,0.9,film)*smoothstep(0.44,0.59,film)*wash,visible,edge);
		float lighting = 0.23*(1.0-edge);
		vec3 froth = surf_white(film);
		sand = mix(sand,froth*lighting,coverage);
		emission += froth*(1.0-lighting)*coverage;
	}
}
