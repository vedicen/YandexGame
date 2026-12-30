extends SubViewport

## Local snapshot of the world around the swing. Only the
## refracting ribbon reads this texture. The world materials are untouched.
const EXTENT := 4.2
const EXCLUDED := 1 << 19
var lens := Camera3D.new()
var captures := 0


func _ready() -> void:
	size = Vector2i(512,512)
	render_target_update_mode = UPDATE_DISABLED
	gui_disable_input = true
	positional_shadow_atlas_size = 0
	# Snapshot and shader transform must use exactly the same camera pose.
	lens.physics_interpolation_mode = Node.PHYSICS_INTERPOLATION_MODE_OFF
	lens.projection = Camera3D.PROJECTION_ORTHOGONAL
	lens.size = EXTENT
	lens.near = 0.02
	lens.far = 18.0
	lens.cull_mask &= ~EXCLUDED
	add_child(lens)


func bind_trail(trail: MeshInstance3D, sword: Node3D) -> void:
	trail.layers = EXCLUDED
	for mesh in sword.find_children("*","MeshInstance3D",true,false):
		mesh.layers = EXCLUDED
	trail.material_override.set_shader_parameter("local_scene",get_texture())


func capture(center: Vector3, axes: Basis, material: ShaderMaterial, viewer: Camera3D = null) -> void:
	# Focus a square frustum on the swing. Its world-space mapping remains
	# valid between captures, even when the main camera changes its FOV.
	var distance := 0.0
	if viewer:
		lens.cull_mask = viewer.cull_mask & ~EXCLUDED
		lens.environment = viewer.environment
	if viewer and viewer.projection == Camera3D.PROJECTION_PERSPECTIVE:
		distance = viewer.global_position.distance_to(center)
		lens.projection = Camera3D.PROJECTION_PERSPECTIVE
		lens.fov = rad_to_deg(2.0*atan2(EXTENT*0.5,distance))
		lens.near = maxf(0.05,distance-2.0)
		lens.far = minf(viewer.far,distance+80.0)
		lens.global_position = viewer.global_position
		lens.look_at(center,axes.y)
	else:
		lens.projection = Camera3D.PROJECTION_ORTHOGONAL
		lens.near = 0.02
		lens.far = 82.0
		lens.global_transform = Transform3D(axes,center+axes.z*2.15)
	material.set_shader_parameter("world_to_probe",lens.global_transform.affine_inverse())
	material.set_shader_parameter("probe_distance",distance)
	material.set_shader_parameter("probe_extent",EXTENT)
	render_target_update_mode = UPDATE_ONCE
	captures += 1
