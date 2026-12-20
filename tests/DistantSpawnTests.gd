extends SceneTree

# Run against a temporary copy of a world, never the active player profile.
func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	if not OS.get_user_data_dir().begins_with("/tmp/yg-distant-"):
		quit(1)
		return
	var folder := "user://worlds/slot_1/players/"
	var saved: Dictionary
	for file in DirAccess.get_files_at(folder):
		var data: Dictionary = JSON.parse_string(FileAccess.get_file_as_string(folder + file))
		if data.Nickname != "NearHost":
			saved = data
			break
	assert(not saved.is_empty())
	var menu = preload("res://scenes/MainMenu.tscn").instantiate()
	root.add_child(menu)
	current_scene = menu
	var server := "server" in OS.get_cmdline_user_args()
	var client := "client" in OS.get_cmdline_user_args()
	menu.find_child("NicknameField", true, false).text = "NearHost" if server else saved.Nickname
	if client:
		menu.JoinServer("127.0.0.1")
	else:
		menu.LoadWorld(1)
	await scene_changed
	var world := current_scene
	var generator = world.get_node("TerrainGenerator")
	await generator.terrain_generated
	var players := world.get_node("Players")
	var local_id := str(world.multiplayer.get_unique_id())
	while not players.has_node(local_id):
		await physics_frame
	if server:
		print("NEAR HOST READY")
		while players.get_child_count() < 2:
			await process_frame
		await create_timer(6).timeout
		quit()
		return
	var player := players.get_node(local_id) as CharacterBody3D
	var start := player.global_position
	assert(not generator.terrain.data.has_region(Vector2i.ZERO))
	var manager = world.get_node("CaveManager")
	for cave in manager.get_children():
		assert(generator.terrain.data.has_regionp(cave.global_position))
	var ground: float = generator.get_height_at(start)
	print("Spawn: ", start, " terrain: ", ground)
	for i in 150:
		await physics_frame
	print("Settled: ", player.global_position, " floor: ", player.is_on_floor())
	assert(is_finite(ground) and start.y > ground)
	assert(Vector2(start.x, start.z).distance_to(Vector2(saved.Position.X, saved.Position.Z)) < 0.01)
	assert(player.is_on_floor() and absf(player.global_position.y - ground - 1.0) < 0.3)
	assert(not world.get_node("WorldLoading").visible)
	if client:
		print("Distant client: all checks passed.")
		quit()
		return
	# Return to the entrance, then stream it out and back in.
	player.set_physics_process(false)
	var entrance: Vector3 = manager.GetEntrances()[0]
	var region: Vector2i = generator.terrain.data.get_region_location(entrance)
	player.global_position = entrance + Vector3.UP * 3
	for i in 2:
		while generator._streaming:
			await process_frame
		await generator._stream_around(region)
		while manager.HasPendingCaves():
			await process_frame
		assert(manager.get_children().any(func(c): return c.global_position == entrance))
		assert(generator.terrain.data.get_control_hole(entrance))
		if i == 0:
			generator._unload_distant_regions(Vector2i(15, -1))
			assert(not generator.terrain.data.has_region(region))
	print("DistantSpawnTests: all checks passed.")
	quit()
