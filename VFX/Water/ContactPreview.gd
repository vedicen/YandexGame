extends Node3D

const SIZE := 256
const EXTENT := 16.0
const PIXELS_PER_METER := SIZE / EXTENT

@export_range(0.5, 10.0, 0.1) var wake_lifetime := 3.0
@export_range(0.05, 1.0, 0.05) var foam_rise_time := 0.4
@onready var camera: Camera3D = $Camera3D
@onready var posts: Array[MeshInstance3D] = [$Post, $Post2]

var wake := Image.create_empty(SIZE, SIZE, false, Image.FORMAT_RGF)
var texture_map: ImageTexture
var material: ShaderMaterial
var clock := 0.0
var dragged: MeshInstance3D
var grab_plane: Plane
var grab_offset: Vector3
var previous: Array[Vector2] = []
var speeds: Array[float] = []
var next_wave: Array[float] = []
var waves := PackedVector4Array()
var wave_index := 0
var post_strength := Vector2.ONE
var footprints := PackedVector4Array()


func _ready() -> void:
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
	material = $Water.mesh.material.duplicate()
	$Water.material_override = material
	texture_map = ImageTexture.create_from_image(wake)
	material.set_shader_parameter("wake_map", texture_map)
	material.set_shader_parameter("wake_extent", EXTENT)
	material.set_shader_parameter("wake_lifetime", wake_lifetime)
	material.set_shader_parameter("foam_rise_time", foam_rise_time)
	waves.resize(16)
	footprints.resize(16)
	material.set_shader_parameter("footprint_count", 4)
	for i in 2:
		var rock: MeshInstance3D = [$Rock, $Pebble][i]
		var radius := rock.get_aabb().size * rock.scale * 0.5
		var cut := sqrt(maxf(0.0, 1.0 - pow(rock.position.y/radius.y, 2)))
		footprints[i+2] = Vector4(rock.position.x, rock.position.z, radius.x*cut, radius.z*cut)
	for post in posts:
		previous.append(Vector2(post.position.x, post.position.z))
		speeds.append(0.0)
		next_wave.append(0.0)


func _process(delta: float) -> void:
	clock += delta
	material.set_shader_parameter("wake_time", clock)
	# Measure once per frame, independently of the number of mouse events.
	var moved := false
	for i in posts.size():
		var pos := Vector2(posts[i].position.x, posts[i].position.z)
		var distance := previous[i].distance_to(pos)
		var speed := distance / maxf(delta, 0.0001)
		speeds[i] = lerpf(speeds[i], speed, 1.0-exp(-delta*14.0))
		# A fast post reaches fresh water before its contact foam can build up.
		var buildup := minf(1.0, post_strength[i] + delta / foam_rise_time)
		post_strength[i] = buildup * exp(-distance * 3.0)
		var radius := posts[i].get_aabb().size.x * 0.5
		footprints[i] = Vector4(pos.x, pos.y, radius, radius)
		if distance > 0.0:
			var strength := smoothstep(0.15, 3.2, speeds[i])
			_stamp_path(previous[i], pos, strength)
			if clock >= next_wave[i]:
				waves[wave_index] = Vector4(pos.x, pos.y, clock, lerpf(0.3, 1.0, strength))
				wave_index = (wave_index+1) % waves.size()
				next_wave[i] = clock + lerpf(0.42, 0.16, strength)
				material.set_shader_parameter("waves", waves)
			previous[i] = pos
			moved = true
	material.set_shader_parameter("footprints", footprints)
	material.set_shader_parameter("post_strength", post_strength)
	if moved:
		texture_map.update(wake)


func _unhandled_input(event: InputEvent) -> void:
	if event is InputEventKey and event.pressed and not event.echo and event.physical_keycode == KEY_V:
		dragged = null
		camera.position = Vector3(0, 3.4, 4.2) if camera.position.y > 4.0 else Vector3(0, 4.7, 3.2)
		camera.look_at(Vector3.ZERO)
		return
	if event is InputEventKey and event.pressed and event.physical_keycode == KEY_R:
		get_tree().reload_current_scene()
		return
	if event is InputEventMouseButton and event.button_index == MOUSE_BUTTON_LEFT:
		dragged = null
		if event.pressed:
			var origin := camera.project_ray_origin(event.position)
			var ray := camera.project_ray_normal(event.position)
			var nearest := INF
			for post in posts:
				var box := post.get_aabb()
				var hit: Variant = box.intersects_ray(post.to_local(origin), ray)
				if hit != null:
					var point := post.to_global(hit)
					if point.distance_to(origin) < nearest:
						nearest = point.distance_to(origin)
						dragged = post
						grab_plane = Plane(Vector3.UP, point.y)
						grab_offset = post.global_position - point
	if event is InputEventMouseMotion and dragged:
		if not (event.button_mask & MOUSE_BUTTON_MASK_LEFT):
			dragged = null
			return
		var point: Variant = grab_plane.intersects_ray(
			camera.project_ray_origin(event.position), camera.project_ray_normal(event.position))
		if point != null:
			var target: Vector3 = point + grab_offset
			target.x = clampf(target.x, -6.5, 6.5)
			target.z = clampf(target.z, -6.5, 6.5)
			dragged.global_position = target


func _stamp_path(start: Vector2, end: Vector2, strength: float) -> void:
	# Stamp between mouse events too, so fast drags leave an unbroken wake.
	var steps := ceili(start.distance_to(end) * PIXELS_PER_METER * 0.5)
	var radius := lerpf(0.35, 0.82, strength) * PIXELS_PER_METER
	var lifetime := wake_lifetime * lerpf(0.36, 1.0, strength)
	for i in steps:
		var center := start.lerp(end, float(i)/steps) * PIXELS_PER_METER + Vector2.ONE * SIZE/2
		for y in range(floori(center.y-radius), ceili(center.y+radius)):
			for x in range(floori(center.x-radius), ceili(center.x+radius)):
				var dist := center.distance_to(Vector2(x+0.5, y+0.5))
				if dist < radius:
					var expiry := clock + lifetime * (1.0-smoothstep(radius*0.2, radius, dist))
					var old := wake.get_pixel(x, y)
					if expiry <= old.r:
						continue
					# Resume from the lesser of the old rise and decay envelopes.
					var level := minf((clock-old.g)/foam_rise_time, (old.r-clock)/wake_lifetime)
					var birth := clock-clampf(level, 0.0, 1.0)*foam_rise_time
					wake.set_pixel(x, y, Color(expiry, birth, 0, 0))
