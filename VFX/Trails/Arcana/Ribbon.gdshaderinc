// SwordTrail.cs: UV.x goes from guard to tip, UV.y from oldest to newest.
void fragment() {
	float t = (preview_time < 0.0 ? TIME : preview_time)*flow_speed;
	float x = clamp(UV.y,0.0,1.0);
	float y = 1.0-clamp(UV.x,0.0,1.0);
	vec4 fx = slash(x,y,t);
	float fade = smoothstep(0.0,0.12,x)*(1.0-smoothstep(0.84,1.0,y));
	ALBEDO = max(fx.rgb,vec3(0.0))*COLOR.rgb*brightness;
	ALPHA = clamp(fx.a,0.0,1.0)*fade*sqrt(max(COLOR.a,0.0));
}
