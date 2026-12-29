extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _toggle() -> void:
	for pressed in [true, false]:
		var key := InputEventKey.new()
		key.keycode = KEY_F1
		key.pressed = pressed
		root.push_input(key)


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var terrain = world.get_node("TerrainGenerator")
	terrain.set_view_distance_chunks(1)
	terrain.island_groups_per_km2 = 16.0
	terrain.generate_terrain(1843288680)
	assert(await terrain.terrain_generated)
	var island := terrain._biome_nodes[Vector2i.ZERO].get_node("IslandGroup/Island_0") as Node3D
	var player := preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	player.position = island.global_position + Vector3.UP * 1.2
	world.get_node("Players").add_child(player)
	var overlay := player.get_node("DebugOverlay") as CanvasLayer
	assert(not overlay.visible and not overlay.is_processing())
	for i in 45:
		await physics_frame
	var mouse := Input.mouse_mode
	TranslationServer.set_locale("ru")
	_toggle()
	assert(overlay.visible and not paused and mouse == Input.mouse_mode)
	await create_timer(1.2).timeout
	var physics := overlay.get_node("%Physics") as Label
	var hardware := overlay.get_node("%Hardware") as Label
	print(physics.text, "\n", hardware.text)
	assert("…" not in hardware.text)
	assert("Остров · Лесной остров" in physics.text and "IslandBody" in physics.text)
	TranslationServer.set_locale("en")
	await process_frame
	await process_frame
	assert("Island · Forest island" in physics.text and "Game RAM" in hardware.text)
	assert(overlay.get_node("%Transform").text.begins_with("Position"))
	assert(terrain.debug_biome_name(Vector3.ZERO) not in ["—", ""])
	var panel := overlay.get_node("Panel") as Control
	assert(root.get_visible_rect().encloses(panel.get_global_rect()))
	assert(panel.size.x < 450)
	_toggle()
	assert(not overlay.visible and not overlay.is_processing())
	print("DebugOverlayTests: all checks passed.")
	quit()
