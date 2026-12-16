extends SceneTree

# Run with a graphical renderer. The far plane excludes the tunnel below the rim.

func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	var manager = world.get_node("CaveManager")
	manager.Km2PerCave = 0
	manager.DebugGraph = false
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(1538972647)
	var success: bool = await generator.terrain_generated
	assert(success)
	var base_y: float = generator.get_height_at(Vector3.ZERO)
	var data = generator.terrain.data
	var original := {}
	for x in range(-14, 15):
		for z in range(-14, 15):
			var point := Vector3(x, 0, z)
			original[point] = data.get_control_base_id(point)
	generator.loading_screen.hide()
	var cave: Node3D = manager.CreateCave(Vector2i.ZERO, Vector3.ZERO, 1538972647, 0)
	while manager.HasPendingCaves():
		await process_frame
	var rim_count := 0
	var transition_count := 0
	for point in original:
		assert(data.get_control_base_id(point) == original[point])
		if data.get_control_hole(point) or data.get_control_overlay_id(point) != generator.biome_resources.size():
			continue
		var blend: float = data.get_control_blend(point)
		if blend > 0.99:
			rim_count += 1
		elif blend > 0.05 and blend < 0.95:
			transition_count += 1
	print("Cave texture rim: ", rim_count, " blended: ", transition_count)
	assert(rim_count > 0 and transition_count > 0)
	var camera := Camera3D.new()
	world.add_child(camera)
	camera.projection = Camera3D.PROJECTION_ORTHOGONAL
	camera.size = 16
	camera.position = Vector3(0, base_y + 10, -2)
	camera.rotation.x = -PI / 2
	camera.far = 11.5
	camera.environment = Environment.new()
	camera.environment.background_mode = Environment.BG_COLOR
	camera.environment.background_color = Color.MAGENTA
	camera.make_current()
	root.debug_draw = Viewport.DEBUG_DRAW_UNSHADED
	generator.set_collision_target(camera)
	for i in 8:
		await RenderingServer.frame_post_draw
	cave.hide()
	for i in 3:
		await RenderingServer.frame_post_draw
	var surface := root.get_texture().get_image()
	generator.terrain.hide()
	cave.show()
	for i in 3:
		await RenderingServer.frame_post_draw
	var rim := root.get_texture().get_image()
	var overlap := 0
	var terrain_pixels := 0
	var rim_pixels := 0
	var gaps := 0
	for y in rim.get_height():
		for x in rim.get_width():
			var ground := _solid(surface.get_pixel(x, y))
			var rock := _solid(rim.get_pixel(x, y))
			terrain_pixels += int(ground)
			rim_pixels += int(rock)
			if ground and rock:
				overlap += 1
			elif not ground and not rock:
				# Measure in the captured texture, independent of the window stretch.
				var offset := (Vector2(x, y) - Vector2(rim.get_size()) * 0.5) * camera.size / rim.get_height()
				if absf(offset.x) > 2.8 or absf(offset.y + 1) > 4.2:
					gaps += 1
	print("Rendered overlap pixels: ", overlap, " gaps: ", gaps, " size=", rim.get_size())
	if overlap or gaps or min(terrain_pixels, rim_pixels) < rim.get_width() * rim.get_height() / 20:
		push_error("Invalid cave rim coverage.")
		quit(1)
		return
	generator.terrain.show()
	camera.projection = Camera3D.PROJECTION_PERSPECTIVE
	camera.far = 150
	camera.position = Vector3(5, base_y + 10, 5)
	camera.look_at(Vector3(0, base_y - 0.5, -2))
	for i in 4:
		await RenderingServer.frame_post_draw
	root.get_texture().get_image().save_png("user://cave-entrance.png")
	print("CaveRenderTests: all checks passed.")
	quit()


func _solid(color: Color) -> bool:
	return color.g > 0.05 or color.r < 0.7
