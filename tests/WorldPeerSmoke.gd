extends SceneTree

# Launch with -- host or -- client in separate temporary XDG_DATA_HOME directories.
# Start the client after HOST READY. Requires the project's default port to be free.
func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1 or args[0] not in ["host", "client"] or not OS.get_user_data_dir().begins_with("/tmp/yg-peer-"):
		push_error("Use an isolated /tmp/yg-peer-* profile and pass -- host or -- client.")
		quit(1)
		return
	var host := args[0] == "host"
	var settings := ConfigFile.new()
	settings.set_value("graphics", "draw_distance_chunks", 1)
	settings.save("user://settings.cfg")
	var menu = preload("res://scenes/MainMenu.tscn").instantiate()
	root.add_child(menu)
	current_scene = menu
	menu.find_child("NicknameField", true, false).text = "TestHost" if host else "TestGuest"
	if host:
		menu.ShowSaveSelection()
		menu.find_child("EmptyButton", true, false).pressed.emit()
		menu.find_child("WorldSeed", true, false).text = "1843288680"
		menu.find_child("DayNightCycle", true, false).button_pressed = false
		menu.CreateWorld()
	else:
		menu.JoinServer("127.0.0.1")
	await scene_changed
	var world = current_scene
	var generator = world.get_node("TerrainGenerator")
	var clock = world.get_node("EnviromentManager")
	var players = world.get_node("Players")
	var enemies = world.get_node("Enemies")
	await generator.terrain_generated
	if host:
		await create_timer(0.5).timeout
		assert(clock.SetTime(2300))
		world.get_node("EntitySpawnerManager").SpawnInterval = 1
		print("HOST READY")
	var deadline := Time.get_ticks_msec() + 20000
	while players.get_child_count() < 2 or enemies.get_child_count() == 0:
		if Time.get_ticks_msec() > deadline:
			push_error("Timed out waiting for two players and a replicated enemy.")
			quit(1)
			return
		await process_frame
	await create_timer(0.5).timeout
	var local_player = players.get_node(str(world.multiplayer.get_unique_id()))
	assert(generator.terrain.collision_target == local_player.get_node("CameraPivot/SpringArm3D/Camera3D"))
	assert(clock.Seconds == 2300)
	assert(enemies.get_child(0).is_multiplayer_authority() == host)
	print("PEER OK: ", args[0])
	if host:
		await create_timer(2.0).timeout
	quit()
