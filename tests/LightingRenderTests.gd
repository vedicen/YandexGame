extends SceneTree

# Run with a graphical renderer. Measure the same tunnel with and without sunlight.
func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	var manager = world.get_node("CaveManager")
	manager.Km2PerCave = 0
	manager.MaxLevels = 1
	manager.DebugGraph = false
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(1538972647)
	var success: bool = await generator.terrain_generated
	assert(success)
	var cave = manager.CreateCave(Vector2i.ZERO, Vector3.ZERO, 1538972647, 0)
	while manager.HasPendingCaves():
		await process_frame
	generator.loading_screen.hide()
	var camera := Camera3D.new()
	world.add_child(camera)
	var path: PackedVector3Array = cave.GetPaths()[1]
	camera.position = path[-1]
	camera.look_at(path[-2])
	camera.make_current()
	generator.set_collision_target(camera)
	var clock = world.get_node("EnviromentManager")
	clock.SetFogDistance(256)
	var night := await _sample(clock, 0)
	var stable := true
	for hour in [625, 675, 900, 1200, 1500, 1725, 1775]:
		var brightness := await _sample(clock, hour)
		if night < 0.005 or absf(brightness - night) > 0.01:
			push_error("Tunnel brightness changed or frame was black")
			stable = false
	var lamp := OmniLight3D.new()
	lamp.omni_range = 10
	camera.add_child(lamp)
	var lit := await _sample(clock, 0)
	if lit < night + 0.03:
		push_error("Local light did not illuminate the tunnel")
		quit(1)
		return
	lamp.queue_free()
	camera.position = Vector3(0, generator.get_height_at(Vector3.ZERO) + 10, 12)
	camera.look_at(Vector3(0, camera.position.y - 7, -12))
	print("Surface:")
	var outside_night := await _sample(clock, 0)
	var outside_day := await _sample(clock, 1200)
	if not stable or outside_day <= outside_night + 0.05:
		quit(1)
		return
	print("LightingRenderTests: all checks passed.")
	quit()


func _sample(clock, time: int) -> float:
	clock.Start(time, false)
	for i in 5:
		await RenderingServer.frame_post_draw
	var image := root.get_texture().get_image()
	image.resize(32, 18, Image.INTERPOLATE_LANCZOS)
	var sum := 0.0
	for y in 18:
		for x in 32:
			sum += image.get_pixel(x, y).get_luminance()
	var mean := sum / (32 * 18)
	print("Lighting at ", time, ": ", mean)
	return mean
