extends SceneTree

# Launch with -- host or -- client in separate temporary XDG_DATA_HOME directories.
# Start the client after HOST READY. Requires the project's default port to be free.
func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1 or args[0] not in ["host", "client", "reload"] or not OS.get_user_data_dir().begins_with("/tmp/yg-peer-"):
		push_error("Use an isolated /tmp/yg-peer-* profile and pass -- host, -- client or -- reload.")
		quit(1)
		return
	var host := args[0] != "client"
	var settings := ConfigFile.new()
	settings.set_value("graphics", "draw_distance_chunks", 1)
	settings.save("user://settings.cfg")
	var menu = preload("res://scenes/MainMenu.tscn").instantiate()
	root.add_child(menu)
	current_scene = menu
	menu.find_child("NicknameField", true, false).text = "TestHost" if host else "TestGuest"
	if args[0] == "reload":
		menu.LoadWorld(1)
	elif host:
		menu.ShowSaveSelection()
		menu.find_child("EmptyButton", true, false).pressed.emit()
		menu.find_child("WorldSeed", true, false).text = "1843288680"
		var size := menu.find_child("CaveSize", true, false) as OptionButton
		assert(size.selected == 0 and size.get_item_text(1) == "Большие")
		size.select(1)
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
	assert(world.get_node("CaveManager").LargeCaves, "Cave size must survive join and reload")
	if args[0] == "reload":
		await create_timer(0.5).timeout
		var saved_tree := _tree_body(world)
		assert(saved_tree.is_shape_owner_disabled(saved_tree.shape_find_owner(0)))
		assert(get_nodes_in_group("pickups").any(func(n): return n.Slot and n.Slot.Item == preload("res://inventory/items/wood.tres") and n.Slot.ItemCount in [3, 4]))
		var slots = players.get_node("1/EquipmentComponent").Slots
		assert(slots.filter(func(s): return s and s.Item == preload("res://inventory/items/equips/axe.tres")).size() == 1)
		print("PEER OK: reload")
		quit()
		return
	if host:
		await create_timer(0.5).timeout
		assert(clock.SetTime(2300))
		world.get_node("EntitySpawnerManager").SpawnInterval = 1
		await _chop(world)
		assert(_tree_body(world).is_shape_owner_disabled(_tree_body(world).shape_find_owner(0)))
		world.RequestSaveWorld()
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
	var regions := world.get_node("WorldNavigation").find_children("*", "NavigationRegion3D", false, false)
	assert(regions.is_empty() != host, "Only the server should build navigation tiles.")
	var inventory = local_player.get_node("EquipmentComponent")
	assert(inventory.Slots.any(func(slot): return slot and slot.Item == preload("res://inventory/items/equips/axe.tres")))
	var body := _tree_body(world)
	assert(body.is_shape_owner_disabled(body.shape_find_owner(0)))
	assert(body.get_children().any(func(n): return n is StaticBody3D))
	assert(get_nodes_in_group("pickups").any(func(n): return n.Slot and n.Slot.Item == preload("res://inventory/items/wood.tres") and n.Slot.ItemCount in [3, 4]))
	var guest = players.get_node(str(world.multiplayer.get_peers()[0])) if host else local_player
	var arrows := preload("res://inventory/items/arrow.tres")
	var wood := preload("res://inventory/items/wood.tres")
	var granite := preload("res://inventory/items/stone.tres")
	if not host:
		world.get_node("InventoryService").Send("craft", guest, "res://inventory/recipes/arrows.tres", 3, "", -1, -1)
	if host:
		await create_timer(1.0).timeout
		await _chop(world, 1)
	else:
		await create_timer(2.0).timeout
	assert(guest.CountInInventory(arrows) == 69 and guest.CountInInventory(wood) == 67 and guest.CountInInventory(granite) == 61)
	print("PEER CRAFT OK: ", args[0])
	assert(not body.get_children().any(func(n): return n is StaticBody3D))
	print("PEER OK: ", args[0])
	if host:
		await create_timer(2.0).timeout
	quit()


func _tree_body(world: Node) -> StaticBody3D:
	return world.get_node("TerrainGenerator/Terrain3D/Biome_0_0/StructureBatch_2_0/StructureCollisions")


func _chop(world: Node, hits := 4) -> void:
	var body := _tree_body(world)
	var tree := body.shape_owner_get_transform(body.shape_find_owner(0))
	var tool = preload("res://inventory/items/equips/axe.tres")
	var axe = tool.HandItemScene.instantiate()
	axe.position = body.to_global(tree.origin - tree.basis.y * 2.98)
	world.add_child(axe)
	axe.ConfigureCombat(world.get_node("Players/1"), tool)
	for i in hits:
		axe.BeginSwing()
		await create_timer(0.18).timeout
		axe.EndSwing()
		await create_timer(0.12).timeout
	axe.queue_free()
