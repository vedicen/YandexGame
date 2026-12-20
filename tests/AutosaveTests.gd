extends SceneTree

# Use a fresh /tmp/yg-autosave-* profile, then run again with -- reload.
const SAVE := "user://worlds/slot_1/world.json"
const FURNACE := preload("res://entity/interact/Furnace.tscn")


func _initialize() -> void:
	_run.call_deferred()


func _saved() -> Dictionary:
	return JSON.parse_string(FileAccess.get_file_as_string(SAVE))


func _wait_for_save(previous: String) -> void:
	for i in 180:
		await process_frame
		if _saved().LastSavedUtc != previous:
			return
	assert(false, "Autosave timed out")


func _run() -> void:
	if not OS.get_user_data_dir().begins_with("/tmp/yg-autosave-"):
		quit(1)
		return
	var reload_world := OS.get_cmdline_user_args().has("reload")
	if not reload_world:
		var config := ConfigFile.new()
		config.set_value("graphics", "draw_distance_chunks", 1)
		config.save("user://settings.cfg")
	var menu = preload("res://scenes/MainMenu.tscn").instantiate()
	root.add_child(menu)
	current_scene = menu
	menu.find_child("NicknameField", true, false).text = "AutoTester"
	if reload_world:
		menu.LoadWorld(1)
	else:
		menu.ShowSaveSelection()
		menu.find_child("EmptyButton", true, false).pressed.emit()
		menu.find_child("WorldSeed", true, false).text = "1843288680"
		menu.CreateWorld()
	await scene_changed
	var world = current_scene
	await world.get_node("TerrainGenerator").terrain_generated
	await create_timer(0.5).timeout
	var settings := preload("res://UI/SettingsMenu.tscn").instantiate()
	root.add_child(settings)
	var tabs := settings.get_node("Center/Panel/Margin/Content/Tabs") as TabContainer
	tabs.current_tab = 1
	var toggle := tabs.get_node("Игра/Autosave") as CheckButton
	var minutes := tabs.get_node("Игра/IntervalRow/Minutes") as SpinBox
	assert(toggle.button_pressed and minutes.is_visible_in_tree())
	if reload_world:
		assert(minutes.value == 1 and world.get_node("Buildings").get_child_count() == 2)
		# A manual save taken just after the autosave must include the last building.
		for i in 200:
			assert(world.SpawnBuilding(FURNACE, Vector3(20 + i % 20 * 3, 10, 20 + floori(i / 20.0) * 3), 0))
		await process_frame
		for i in 3:
			var last: String = _saved().LastSavedUtc
			var start_us := Time.get_ticks_usec()
			world._Process(60.0)
			print("Autosave main thread, 202 buildings (us): ", Time.get_ticks_usec() - start_us)
			await _wait_for_save(last)
			await process_frame
			assert(_saved().Buildings.size() == 202)
		world._Process(60.0)
		assert(world.SpawnBuilding(FURNACE, Vector3(9, 10, 0), 0))
		world.RequestSaveWorld()
		for i in 120:
			await process_frame
			if _saved().Buildings.size() == 203:
				break
		await create_timer(0.1).timeout
		assert(_saved().Buildings.size() == 203)
		print("AutosaveTests reload: all checks passed.")
		quit()
		return
	assert(minutes.value == 2)
	var initial: String = _saved().LastSavedUtc
	assert(world.SpawnBuilding(FURNACE, Vector3(3, 10, 0), 0))
	world._Process(118.0)
	assert(_saved().LastSavedUtc == initial)
	var start := Time.get_ticks_usec()
	world._Process(2.0)
	print("Autosave main thread (us): ", Time.get_ticks_usec() - start)
	await _wait_for_save(initial)
	assert(_saved().Buildings.size() == 1)
	var saved := _saved()
	assert(not saved.has("PlayerInventories") and not saved.has("PlayerPositions"))
	assert(not saved.Inventories.any(func(inv): return inv.Path.begins_with("Players/")))
	var path := "user://worlds/slot_1/players/%s.json" % "AUTOTESTER".sha256_text().to_upper()
	var player: Dictionary = JSON.parse_string(FileAccess.get_file_as_string(path))
	assert(player.Nickname == "AutoTester" and player.Position.has("X") and player.has("Slots"))
	var first: String = _saved().LastSavedUtc
	toggle.button_pressed = false
	assert(not minutes.is_visible_in_tree())
	assert(world.SpawnBuilding(FURNACE, Vector3(6, 10, 0), 0))
	world._Process(300.0)
	await create_timer(0.2).timeout
	assert(_saved().LastSavedUtc == first)
	toggle.button_pressed = true
	minutes.value = 1
	assert(minutes.is_visible_in_tree())
	world._Process(59.5)
	await _wait_for_save(first)
	assert(_saved().Buildings.size() == 2)
	assert(not FileAccess.file_exists(SAVE + ".tmp"))
	print("AutosaveTests: all checks passed.")
	quit()
