extends SceneTree

# Launch with -- host or -- client in separate temporary XDG_DATA_HOME directories.
# Start the client after HOST READY. Requires the project's default port to be free.
func _check_orders(world, host: bool) -> void:
	var players: Node = world.PlayersContainer
	var enemies: Node = world.EnemiesContainer
	if host:
		await create_timer(0.6).timeout
		var point: Vector3 = players.get_node("1").global_position + Vector3.RIGHT * 4
		assert(world.SpawnOwnedBuilding(preload("res://entity/interact/chest.tscn"), point, 0.0, 4))
		print("HOST READY")
	var deadline := Time.get_ticks_msec() + 45000
	while players.get_child_count() < 2:
		assert(Time.get_ticks_msec() < deadline)
		await process_frame
	if host:
		var guest: Node3D
		for p: Node3D in players.get_children():
			if p.name != &"1":
				guest = p
		await create_timer(0.5).timeout
		var point := guest.global_position + Vector3.RIGHT * 1.8
		var manager := world.get_node("EntitySpawnerManager") as Node
		assert(manager.SpawnMob(preload("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn"), point - Vector3.UP))
		while get_nodes_in_group("active_workers").is_empty():
			assert(Time.get_ticks_msec() < deadline)
			await process_frame
		await create_timer(1.0).timeout
	else:
		var guest := players.get_node(str(world.multiplayer.get_unique_id())) as Node3D
		var target: Node3D
		while not target:
			assert(Time.get_ticks_msec() < deadline)
			for mob: Node3D in enemies.get_children():
				if mob.Race == guest.Race and mob.global_position.distance_to(guest.global_position) < 3:
					target = mob
			await process_frame
		assert(world.get_node("Buildings/Building_1").OwnerRace == 4)
		world.Order(target, 1)
		await create_timer(0.5).timeout
		assert(guest.get_node("UI").get_children().any(func(n): return n is Label and n.text.contains("50")))
	print("ORDERS OK: ", "host" if host else "client")
	quit()


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1 or args[0] not in ["host", "client", "reload"] or not OS.get_user_data_dir().begins_with("/tmp/yg-peer-"):
		push_error("Use an isolated /tmp/yg-peer-* profile and pass -- host, -- client or -- reload.")
		quit(1)
		return
	var host := args[0] != "client"
	TranslationServer.set_locale("ru" if host else "en")
	var settings := ConfigFile.new()
	settings.set_value("graphics", "draw_distance_chunks", 1)
	settings.save("user://settings.cfg")
	var menu = preload("res://scenes/MainMenu.tscn").instantiate()
	root.add_child(menu)
	current_scene = menu
	var nickname_field := menu.find_child("NicknameField", true, false) as LineEdit
	nickname_field.text = "TestHost" if host else "TestGuest"
	nickname_field.text_changed.emit(nickname_field.text)
	if args[0] == "reload":
		menu.LoadWorld(1)
	elif host:
		menu.ShowSaveSelection()
		menu.find_child("EmptyButton", true, false).pressed.emit()
		menu.find_child("WorldSeed", true, false).text = "1843288680"
		var size := menu.find_child("CaveSize", true, false) as OptionButton
		assert(size.selected == 0 and size.get_item_text(1) == "CAVE_LARGE")
		size.select(1)
		menu.find_child("DayNightCycle", true, false).button_pressed = false
		menu.CreateWorld()
	else:
		menu.JoinServer("127.0.0.1")
	await scene_changed
	var world = current_scene
	var generator = world.get_node("TerrainGenerator")
	if OS.get_environment("YG_TEST_ISLAND") == "1":
		generator.island_groups_per_km2 = 16.0
	var clock = world.get_node("EnviromentManager")
	var players = world.get_node("Players")
	var enemies = world.get_node("Enemies")
	var despawned: Array[StringName] = []
	if not host and OS.get_environment("YG_TEST_LOOT") == "1":
		# Finish the visual effect before the server removes the replicated mob.
		for mob in enemies.get_children():
			mob.DeathDissolveDuration = 0.1
		enemies.child_entered_tree.connect(func(mob): mob.DeathDissolveDuration = 0.1)
		world.get_node("EnemySpawner").despawned.connect(func(mob): despawned.append(mob.name))
	await generator.terrain_generated
	if OS.get_environment("YG_TEST_ORDERS") == "1":
		await _check_orders(world, host)
		return
	if OS.get_environment("YG_TEST_ISLAND") == "1":
		await _check_island(world, args[0])
		return
	if OS.get_environment("YG_TEST_FEEDBACK") == "1":
		await _check_feedback(world, players, host)
		return
	if OS.get_environment("YG_TEST_BOW") == "1":
		await create_timer(0.5).timeout
		await _check_bow(world, players.get_node("1"))
		return
	if OS.get_environment("YG_TEST_GIVE") == "1":
		await _check_give(world, players, host)
		return
	if OS.get_environment("YG_TEST_DASH") == "1":
		await _check_dash(world, players, host)
		return
	assert(world.get_node("CaveManager").LargeCaves, "Cave size must survive join and reload")
	if OS.get_environment("YG_TEST_BLOCKS") == "1":
		await _check_blocks(world, args[0])
		return
	if OS.get_environment("YG_TEST_RESPAWN") == "1":
		await _check_respawn(world, players, host)
		return
	if args[0] == "reload":
		await create_timer(0.5).timeout
		var saved_tree := _tree_body(world)
		assert(saved_tree.is_shape_owner_disabled(saved_tree.shape_find_owner(0)))
		assert(get_nodes_in_group("pickups").any(func(n): return n.Slot and n.Slot.Item == preload("res://inventory/items/wood.tres") and n.Slot.ItemCount in [3, 4]))
		var slots = players.get_node("1/EquipmentComponent").Slots
		assert(slots.filter(func(s): return s and s.Item == preload("res://inventory/items/equips/axe.tres")).size() == 1)
		assert(world.get_node("Buildings/Building_1").is_processing(), "Saved furnace should resume")
		var saved_world = JSON.parse_string(FileAccess.get_file_as_string("user://worlds/slot_1/world.json"))
		assert(saved_world.Buildings[0].Furnace.Collected == 1)
		print("PEER OK: reload")
		quit()
		return
	if host:
		await create_timer(0.5).timeout
		assert(clock.SetTime(2300))
		_give_tools(players.get_node("1"))
		world.get_node("EntitySpawnerManager").SpawnInterval = 1
		await _chop(world)
		assert(_tree_body(world).is_shape_owner_disabled(_tree_body(world).shape_find_owner(0)))
		var owner_player = players.get_node("1")
		assert(world.SpawnBuilding(preload("res://entity/interact/Furnace.tscn"), owner_player.global_position + Vector3.RIGHT * 2, 0))
		var bag = owner_player.get_node("EquipmentComponent")
		assert(bag.Add(preload("res://inventory/items/iron_ore.tres"), 12) == 0)
		assert(bag.Add(preload("res://inventory/items/wood.tres"), 2) == 0)
		var furnace = world.get_node("Buildings/Building_1")
		world.get_node("InventoryService").Send("craft", owner_player, "res://inventory/recipes/smelting/iron_ingot.tres", 6, str(furnace.get_path()), -1, -1)
		assert(furnace.is_processing())
		furnace._Process(10.0)
		world.get_node("InventoryService").Send("collect_smelt", owner_player, "res://inventory/recipes/smelting/iron_ingot.tres", 1, str(furnace.get_path()), -1, -1)
		assert(owner_player.CountInInventory(preload("res://inventory/items/iron_ingot.tres")) == 1)
		world.RequestSaveWorld()
		owner_player.get_node("GameConsole/%CommandInput").text_submitted.emit("attribute add me defense 5")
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
	if not host:
		_give_tools(local_player)
		while local_player.CountInInventory(preload("res://inventory/items/wood.tres")) < 6 and Time.get_ticks_msec() < deadline:
			await process_frame
	assert(local_player.CountInInventory(preload("res://inventory/items/equips/axe.tres")) == 1)
	assert(local_player.CountInInventory(preload("res://inventory/items/equips/pickaxe.tres")) == 1)
	assert(local_player.CountInInventory(preload("res://inventory/items/equips/iron_sword.tres")) == 1)
	assert(local_player.CountInInventory(preload("res://inventory/items/wood.tres")) == 6)
	var output := local_player.get_node("GameConsole/%Output") as RichTextLabel
	assert(output.get_parsed_text().contains("Получено: Топор × 1." if host else "Received: Axe × 1."))
	local_player.get_node("GameConsole").Close()
	var body := _tree_body(world)
	assert(body.is_shape_owner_disabled(body.shape_find_owner(0)))
	assert(body.get_children().any(func(n): return n is StaticBody3D))
	assert(get_nodes_in_group("pickups").any(func(n): return n.Slot and n.Slot.Item == preload("res://inventory/items/wood.tres") and n.Slot.ItemCount in [3, 4]))
	var guest = players.get_node(str(world.multiplayer.get_peers()[0])) if host else local_player
	assert(players.get_node("1/AttributesComponent").Defense == 5)
	var arrows := preload("res://inventory/items/arrow.tres")
	var wood := preload("res://inventory/items/wood.tres")
	var stick := preload("res://inventory/items/stick.tres")
	var flint := preload("res://inventory/items/flint.tres")
	if host:
		local_player.get_node("GameConsole/%CommandInput").text_submitted.emit("effect give TestGuest strength 30")
		assert(guest.get_node("EquipmentComponent").Add(stick, 12) == 0)
		assert(guest.get_node("EquipmentComponent").Add(flint, 6) == 0)
		world.get_node("InventoryService").Publish(true)
	else:
		while guest.CountInInventory(flint) < 6 and Time.get_ticks_msec() < deadline:
			await process_frame
		assert(guest.CountInInventory(flint) == 6 and guest.CountInInventory(stick) == 12)
		world.get_node("InventoryService").Send("craft", guest, "res://inventory/recipes/pocket/arrows.tres", 3, "", -1, -1)
	if host:
		await create_timer(1.0).timeout
		await _chop(world, 1)
	else:
		await create_timer(2.0).timeout
	assert(guest.CountInInventory(arrows) == 24 and guest.CountInInventory(wood) == 6)
	assert(guest.get_node("AttributesComponent").Strength == 20)
	assert(guest.CountInInventory(stick) == 0 and guest.CountInInventory(flint) == 0)
	print("PEER CRAFT OK: ", args[0])
	assert(world.get_node("Buildings/Building_1").is_processing(), "Late join should replicate active smelting")
	assert(players.get_node("1").CountInInventory(preload("res://inventory/items/iron_ingot.tres")) == 1)
	assert(not body.get_children().any(func(n): return n is StaticBody3D))
	if OS.get_environment("YG_TEST_BRANCH") == "1":
		await _check_branch(world, guest, host)
	if OS.get_environment("YG_TEST_LOOT") == "1":
		if host:
			var skeleton = enemies.get_child(0)
			skeleton.get_node("EquipmentComponent").LootTable.entries[0].chance = 100.0
			skeleton.get_node("HealthComponent").TakeDamage(10000, 0)
		await create_timer(2.5).timeout
		var potions := get_nodes_in_group("pickups").filter(func(n): return n.Slot and n.Slot.Item == preload("res://inventory/items/regeneration_potion.tres"))
		assert(potions.size() == 1 and potions[0].Slot.ItemCount == 1)
		if not host:
			assert(despawned.size() == 1, "EnemySpawner must remove the dead mob exactly once")
			assert(not enemies.has_node(NodePath(despawned[0])))
		print("PEER LOOT OK: ", args[0])
	print("PEER OK: ", args[0])
	if host:
		await create_timer(2.0).timeout
	quit()


func _check_branch(world, guest, host: bool) -> void:
	var stick = preload("res://inventory/items/stick.tres")
	var deadline := Time.get_ticks_msec() + 5000
	if not host:
		# Requires a rendering client: the dummy renderer discards MultiMesh poses.
		var batch := world.get_node("TerrainGenerator/Terrain3D/Biome_0_0/StructureBatch_2_1") as MultiMeshInstance3D
		assert(not batch.has_node("StructureCollisions"))
		var index := -1
		for i in batch.multimesh.instance_count:
			var position := batch.to_global(batch.multimesh.get_instance_transform(i).origin)
			if world.Harvest.HasStandingTrees(position, 10.0, 1):
				index = i
				break
		assert(index >= 0, "Expected a branch near a standing tree")
		var pose := batch.multimesh.get_instance_transform(index)
		assert(pose.basis.determinant() > 0)
		guest.global_position = batch.to_global(pose.origin) + Vector3.UP
		await create_timer(0.5).timeout
		var buttons = guest.get_node("UI/InteractKeys")
		assert(buttons.visible and buttons.get_child(0).text == tr(stick.DisplayName) + "  [E]")
		var controller = guest.get_node("InteractionController")
		controller.Interact()
		controller.Interact()
		while (guest.CountInInventory(stick) == 0 or batch.multimesh.get_instance_transform(index).basis.determinant() != 0) and Time.get_ticks_msec() < deadline:
			await RenderingServer.frame_post_draw
		assert(batch.multimesh.get_instance_transform(index).basis.determinant() == 0)
		await create_timer(0.25).timeout
		assert(guest.CountInInventory(stick) == 1)
		deadline = Time.get_ticks_msec() + 4000
		while not batch.multimesh.get_instance_transform(index).is_equal_approx(pose) and Time.get_ticks_msec() < deadline:
			await RenderingServer.frame_post_draw
		assert(batch.multimesh.get_instance_transform(index).is_equal_approx(pose))
	else:
		while guest.CountInInventory(stick) == 0 and Time.get_ticks_msec() < deadline:
			await process_frame
		assert(guest.CountInInventory(stick) == 1)
		world.RequestSaveWorld()
		await create_timer(1.0).timeout
		var save = JSON.parse_string(FileAccess.get_file_as_string("user://worlds/slot_1/world.json"))
		assert(save.Harvest.any(func(c): return c.Batch == "0:0:2:1" and c.RegrowAt > 0))
		var clock = world.get_node("EnviromentManager")
		clock.Start(0, true)
		clock._Process(2401)
	print("BRANCH OK: ", host)


func _give_tools(player) -> void:
	assert(player.CountInInventory(preload("res://inventory/items/equips/axe.tres")) == 0)
	player.get_node("GameConsole").Open()
	var input := player.get_node("GameConsole").find_children("*", "LineEdit", true, false)[0] as LineEdit
	input.text_submitted.emit("give axe")
	input.text_submitted.emit("give pickaxe")
	input.text_submitted.emit("give sword")
	for i in 6:
		input.text_submitted.emit("give wood")


func _check_feedback(world, players, host: bool) -> void:
	if host:
		print("HOST READY")
	var deadline := Time.get_ticks_msec() + 15000
	while players.get_child_count() < 2 and Time.get_ticks_msec() < deadline:
		await process_frame
	assert(players.get_child_count() == 2)
	var guest = players.get_node(str(world.multiplayer.get_peers()[0] if host else world.multiplayer.get_unique_id()))
	var hp = guest.get_node("HealthComponent")
	var camera = players.get_node(str(world.multiplayer.get_unique_id())).get_node("CameraPivot/SpringArm3D/Camera3D")
	var numbers := []
	world.child_entered_tree.connect(func(n):
		if n is Label3D: numbers.append(n))
	if host:
		await create_timer(2.0).timeout
		var head = guest.find_children("HitboxAttachment_*", "BoneAttachment3D", true, false).filter(
			func(n): return n.bone_name.to_lower().ends_with("head"))[0]
		assert(hp.TakeDamageFrom(null, 10, 0, head.get_child(0)))
	while numbers.is_empty() and Time.get_ticks_msec() < deadline:
		await process_frame
	assert(numbers.size() == 1 and numbers[0].text == "20" and numbers[0].font_size == 54)
	assert(numbers[0].modulate.r > numbers[0].modulate.g)
	assert(guest.find_children("*", "MeshInstance3D", true, false).any(func(n): return n.material_overlay is ShaderMaterial))
	await create_timer(0.05).timeout
	assert(Vector2(camera.h_offset, camera.v_offset).is_zero_approx() == host)
	await create_timer(0.3).timeout
	assert(Vector2(camera.h_offset, camera.v_offset).is_zero_approx())
	if host:
		hp.TakeDamage(5, 0)
		hp.Heal(100)
	while numbers.size() < 3 and Time.get_ticks_msec() < deadline:
		await process_frame
	assert(numbers[1].text == "5" and numbers[1].font_size == 36)
	assert(numbers[2].text == "+25" and numbers[2].modulate.g > numbers[2].modulate.r)
	await create_timer(1.0).timeout
	assert(not is_instance_valid(numbers[2]))
	print("FEEDBACK OK: ", "host" if host else "client")
	if host:
		await create_timer(0.5).timeout
	quit()


func _check_bow(world, player) -> void:
	var bow := preload("res://inventory/items/equips/bow.tres")
	var arrow := preload("res://inventory/items/arrow.tres")
	var bag = player.get_node("EquipmentComponent")
	assert(bag.Add(arrow, 2) == 0)
	bag.EquipWeapon(bow)
	var attack := InputEventAction.new()
	attack.action = "attack1"
	attack.pressed = true
	Input.parse_input_event(attack)
	await create_timer(0.65, true, true).timeout
	assert(player.get_node("CameraPivot/SpringArm3D/Camera3D").position.x > 0, "Bow draw started")
	attack.pressed = false
	Input.parse_input_event(attack)
	await physics_frame
	await physics_frame
	assert(player.CountInInventory(arrow) == 1, "Release consumes one arrow")
	assert(world.has_node("1_Arrow_1"), "Release spawns a projectile")
	print("BOW SHOT OK")
	quit()


func _check_give(world, players, host: bool) -> void:
	var deadline := Time.get_ticks_msec() + 20000
	if host:
		print("HOST READY")
	while players.get_child_count() < 2 and Time.get_ticks_msec() < deadline:
		await process_frame
	assert(players.get_child_count() == 2)
	await create_timer(0.5).timeout
	var player = players.get_node(str(world.multiplayer.get_unique_id()))
	var console = player.get_node("GameConsole")
	console.Open()
	var input := console.get_node("%CommandInput") as LineEdit
	var output := console.get_node("%Output") as RichTextLabel
	var arrows := preload("res://inventory/items/arrow.tres")
	input.text_submitted.emit("give bow")
	input.text_submitted.emit("give arrow 0")
	input.text_submitted.emit("give arrow 100")
	while player.CountInInventory(arrows) < 100 and Time.get_ticks_msec() < deadline:
		await process_frame
	assert(player.CountInInventory(preload("res://inventory/items/equips/bow.tres")) == 1)
	assert(player.CountInInventory(arrows) == 100)
	assert(output.get_parsed_text().contains("× 100."))
	assert(output.get_parsed_text().contains("Использование:" if host else "Usage:"))
	print("PEER GIVE OK: ", "host" if host else "client")
	if not host:
		console.Close()
		var bag = player.get_node("EquipmentComponent")
		var service = world.get_node("InventoryService")
		var path := str(bag.get_path())
		var full := -1
		var empty := -1
		for i in range(1, bag.GetArmorSlotIndex(0)):
			if not bag.Slots[i]:
				empty = i
			elif bag.Slots[i].Item == arrows and bag.Slots[i].ItemCount == 81:
				full = i
		assert(full > 0 and empty > 0)
		service.Send("split", player, path, full, path, empty, -1)
		await create_timer(0.35).timeout
		assert(bag.Slots[empty] and bag.Slots[empty].ItemCount == 40)
		service.Send("move", player, path, empty, path, full, -1)
		await create_timer(0.35).timeout
		assert(bag.Slots.filter(func(s): return s and s.Item == arrows).size() == 2)
		assert(player.CountInInventory(arrows) == 100)
		print("PEER INVENTORY OK")
	if host:
		await create_timer(4.0).timeout
	quit()


func _tap_shift() -> void:
	var key := InputEventKey.new()
	key.physical_keycode = KEY_SHIFT
	key.keycode = KEY_SHIFT
	key.pressed = true
	root.push_input(key)
	key.echo = true
	root.push_input(key)
	key.echo = false
	key.pressed = false
	root.push_input(key)


func _check_dash_damage(actor) -> void:
	var stamina = actor.get_node("StaminaComponent")
	var hp = actor.get_node("HealthComponent")
	while stamina.Charges == 3:
		await physics_frame
	var before: float = hp.CurrentHealth
	assert(not hp.TakeDamage(10, 0) and hp.CurrentHealth == before)
	await create_timer(0.24).timeout
	assert(hp.TakeDamage(10, 0) and hp.CurrentHealth < before)
	print("DASH DAMAGE OK: ", actor.name)


func _check_dash(world, players, host: bool) -> void:
	if host:
		print("HOST READY")
	while players.get_child_count() < 2:
		await process_frame
	await create_timer(1).timeout
	var local = players.get_node(str(world.multiplayer.get_unique_id()))
	var stamina = local.get_node("StaminaComponent")
	if host:
		for actor in players.get_children():
			_check_dash_damage(actor)
	var bar = local.get_node("UI/PlayerHUD/TopRight/StaminaBar")
	assert(bar.FillColor == "stamina" and bar.get_theme_color("stamina", "ResourceBar").b < 0.4)
	_tap_shift()
	await create_timer(0.4).timeout
	assert(stamina.Charges == 3)
	var start: Vector3 = local.global_position
	for remaining in [2, 1, 0, 0]:
		_tap_shift()
		_tap_shift()
		await create_timer(0.45).timeout
		assert(stamina.Charges == remaining)
		if remaining == 2:
			var moved: Vector3 = local.global_position - start
			assert(absf(Vector2(moved.x, moved.z).length() - 4.0) < 0.25)
	assert(stamina.Progress > 0.4 and stamina.Progress < 0.55)
	await create_timer(2.6).timeout
	assert(stamina.Charges == 1)
	if host:
		assert(players.get_node(str(world.multiplayer.get_peers()[0])).get_node("StaminaComponent").Charges == 1)
	print("DASH OK: ", "host" if host else "client")
	await create_timer(1.5 if host else 1).timeout
	quit()


func _check_respawn(world, players, host: bool) -> void:
	if host:
		print("HOST READY")
	while players.get_child_count() < 2:
		await process_frame
	var local = players.get_node(str(world.multiplayer.get_unique_id()))
	var other = players.get_node(str(world.multiplayer.get_peers()[0]))
	var camera = local.get_node("CameraPivot/SpringArm3D/Camera3D")
	var hp = local.get_node("HealthComponent")
	var model: Node3D = local.get_node("Model")
	var rest_y := model.position.y
	if host:
		await create_timer(1).timeout
		for actor in [local, other]:
			assert(actor.get_node("EquipmentComponent").Add(preload("res://inventory/items/wood.tres"), 1) == 0)
		world.get_node("InventoryService").Publish(true)
		var generator = world.get_node("TerrainGenerator")
		var sea: float = generator.sea_level
		var ocean := Vector3.ZERO
		for x in range(-3800, 3800, 32):
			var sample := Vector3(x, sea, 0)
			if generator.get_mob_floor(sample) < sea - 3.0:
				ocean = sample
				break
		assert(ocean != Vector3.ZERO)
		# The capsule bottom is 1 m below the origin. Test the remote body on the host.
		other.global_position = ocean + Vector3.UP * 0.01
		world._PhysicsProcess(0.016)
		assert(not other.AwaitingRespawn)
		other.global_position.y = generator.get_mob_floor(ocean) - 5.0
		world._PhysicsProcess(0.016)
		assert(not other.AwaitingRespawn, "Below the seabed is not water")
		other.global_position = ocean
		world._PhysicsProcess(0.016)
		await create_timer(0.6).timeout
		assert(not local.AwaitingRespawn and other.AwaitingRespawn)
		assert(not camera.top_level and not other.has_node("DeathScreen"))
		var save = JSON.parse_string(FileAccess.get_file_as_string("user://worlds/slot_1/world.json"))
		assert(save.Entities.any(func(e): return e.ParentPath == "LootChests"))
		for nickname in ["TestHost", "TestGuest"]:
			var path := "user://worlds/slot_1/players/%s.json" % nickname.to_upper().sha256_text().to_upper()
			var data: Dictionary = JSON.parse_string(FileAccess.get_file_as_string(path))
			assert(data.Nickname == nickname and data.Position.has("X"))
		local.global_position.y = -249.99
		world._PhysicsProcess(0.016)
		assert(not local.AwaitingRespawn)
		local.global_position.y = -250.0
	while not local.AwaitingRespawn:
		await process_frame
	var veil = local.get_node("DeathScreen/Veil")
	var counter = veil.get_node("Countdown")
	assert(camera.top_level and not counter.visible and not local.is_physics_processing())
	assert(veil.get_node("Title").text == "DEATH")
	assert(absf(veil.get_node("Title").get_rect().get_center().y / veil.size.y - 0.46) < 0.02)
	var initial_fade := _dissolve(model)
	var instant = veil.get_node("Instant")
	assert(not instant.visible)
	if OS.get_environment("YG_TEST_INSTANT") == "1":
		var key := InputEventKey.new()
		key.pressed = true
		key.keycode = KEY_A if host else KEY_SPACE
		root.push_input(key)
		assert(instant.visible and local.AwaitingRespawn)
		key.keycode = KEY_SPACE
		key.echo = true
		root.push_input(key)
		await create_timer(0.9).timeout
		var preview: float = instant.get_node("Bar").value
		assert(local.AwaitingRespawn and preview > 36 and preview < 44)
		key.echo = false
		root.push_input(key)
		await create_timer(0.5).timeout
		assert(not local.AwaitingRespawn and not camera.top_level and not instant.visible)
		assert(absf(hp.CurrentHealth / hp.MaxHealth * 100 - preview) < 6)
		assert(model.visible and is_equal_approx(model.position.y, rest_y))
		await create_timer(8.7).timeout
		for actor in [local, other]:
			var health = actor.get_node("HealthComponent")
			assert(not actor.AwaitingRespawn and health.CurrentHealth < health.MaxHealth)
		print("INSTANT RESPAWN OK: ", "host" if host else "client", " ", preview, "% -> ", hp.CurrentHealth, "/", hp.MaxHealth)
		await create_timer(2 if host else 1.5).timeout
		quit()
		return
	await create_timer(0.65).timeout
	assert(model.visible and model.position.y < rest_y and _dissolve(model) > initial_fade)
	await create_timer(1.55).timeout
	assert(not model.visible)
	assert(counter.visible and counter.text.ends_with("7"))
	var early_color: Color = veil.get_node("Title").modulate
	var early_opacity: float = veil.color.a
	await create_timer(0.35).timeout
	assert(counter.text.ends_with("7") and veil.color.a > early_opacity)
	assert(veil.get_node("Title").modulate.g < early_color.g)
	await create_timer(4.75).timeout
	assert(counter.text.ends_with("2") and veil.color == Color.BLACK)
	assert(veil.get_node("Title").modulate.is_equal_approx(Color("ad65ff")))
	# Only the server ends the countdown. Allow for frame and delivery latency.
	var deadline := Time.get_ticks_msec() + 3500
	while local.AwaitingRespawn and Time.get_ticks_msec() < deadline:
		await process_frame
	await process_frame
	assert(not local.AwaitingRespawn and hp.CurrentHealth == hp.MaxHealth)
	assert(not camera.top_level and local.is_physics_processing() and not local.get_node("DeathScreen").visible)
	assert(local.get_node("EquipmentComponent").Slots.all(func(s): return s == null))
	assert(model.visible and is_equal_approx(model.position.y, rest_y))
	var respawn_fade := _dissolve(model)
	await create_timer(0.7).timeout
	assert(_dissolve(model) > 0 and _dissolve(model) < respawn_fade)
	await create_timer(1.0).timeout
	assert(_dissolve(model) == -1 and is_instance_valid(other) and other.get_node("Model").visible)
	assert(not other.AwaitingRespawn and players.get_child_count() == 2)
	assert(world.get_node("LootChests").get_child_count() == 2)
	for chest in world.get_node("LootChests").get_children():
		assert(chest.get_node("InventoryComponent").Slots.any(func(s): return s != null))
	print("RESPAWN OK: ", "host" if host else "client")
	# Guest dies first. Keep both peers alive until the host checks its later respawn.
	await create_timer(3 if host else 1.5).timeout
	quit()


func _dissolve(model: Node3D) -> float:
	for mesh: MeshInstance3D in model.find_children("*", "MeshInstance3D", true, false):
		if mesh.mesh == null or mesh.mesh.get_surface_count() == 0:
			continue
		var material := mesh.get_surface_override_material(0) as ShaderMaterial
		if material and material.shader == preload("res://entity/AnimatedEnemy/Enemys/Skeleton/skeleton_part_fade.gdshader"):
			return material.get_shader_parameter("dissolve_amount")
	return -1


func _check_island(world: Node, role: String) -> void:
	var players := world.get_node("Players")
	var island := world.get_node("TerrainGenerator/Terrain3D/Biome_0_0/IslandGroup/Island_0") as Node3D
	var ore := island.get_node("Structures/Graviton/StructureCollisions") as StaticBody3D
	var deadline := Time.get_ticks_msec() + 55000
	while not players.has_node(str(world.multiplayer.get_unique_id())) and Time.get_ticks_msec() < deadline:
		await process_frame
	assert(players.has_node(str(world.multiplayer.get_unique_id())))
	var last := ore.get_shape_owners().size() - 1
	if role == "host":
		for i in last:
			assert(ore.HitStanding(i, 2, 100, island.global_position))
		await create_timer(1.5).timeout
		print("HOST READY")
		while players.get_child_count() < 2 and Time.get_ticks_msec() < deadline:
			await process_frame
		assert(players.get_child_count() == 2)
		await create_timer(1).timeout
	if role != "reload":
		while island.global_basis.y.is_equal_approx(Vector3.UP) and Time.get_ticks_msec() < deadline:
			await physics_frame
		assert(absf(rad_to_deg(island.global_basis.y.angle_to(Vector3.UP)) - 8.0) < 0.1)
		assert(ore.is_shape_owner_disabled(ore.shape_find_owner(0)))
		if role == "host":
			assert(ore.HitStanding(last, 2, 100, island.global_position))
		while not ore.is_shape_owner_disabled(ore.shape_find_owner(last)) and Time.get_ticks_msec() < deadline:
			await physics_frame
		await create_timer(15).timeout
	assert(ore.is_shape_owner_disabled(ore.shape_find_owner(last)))
	assert(island.global_position.y < 55.0)
	if role == "host":
		world.RequestSaveWorld()
		await create_timer(3).timeout
	print("ISLAND OK: ", role, " ", island.global_transform)
	quit()


func _check_blocks(world: Node, role: String) -> void:
	var system := world.get_node("BuildingSystem")
	var bursts: Array[Vector3] = []
	system.child_entered_tree.connect(func(node: Node):
		if node is CPUParticles3D:
			bursts.append(node.global_position))
	var wall := preload("res://entity/buildings/StoneWall.tscn")
	var point := Vector3(5, 120, 5)
	var players := world.get_node("Players")
	var deadline := Time.get_ticks_msec() + 45000
	while not players.has_node(str(world.multiplayer.get_unique_id())) and Time.get_ticks_msec() < deadline:
		await process_frame
	assert(players.has_node(str(world.multiplayer.get_unique_id())))
	if role == "host":
		assert(world.SpawnBuilding(wall, point, 0))
		print("HOST READY")
		while players.get_child_count() < 2 and Time.get_ticks_msec() < deadline:
			await process_frame
		assert(players.get_child_count() == 2)
		await create_timer(1).timeout
		assert(world.SpawnBuilding(wall, point + Vector3.RIGHT * 4, 0))
		var tool = preload("res://inventory/items/equips/pickaxe.tres")
		var pickaxe = tool.HandItemScene.instantiate()
		pickaxe.position = point + Vector3.UP * 0.5
		world.add_child(pickaxe)
		pickaxe.ConfigureCombat(players.get_node("1"), tool)
		for i in 8:
			pickaxe.BeginSwing()
			await create_timer(tool.WindupTime + 0.08).timeout
			pickaxe.EndSwing()
			await create_timer(0.12).timeout
		pickaxe.queue_free()
		world.RequestSaveWorld()
		await create_timer(2).timeout
	elif role == "client":
		while system.get_child_count() == 0 and Time.get_ticks_msec() < deadline:
			await process_frame
		assert(system.get_child(0).multimesh.visible_instance_count == 1, "Late join")
		while system.get_child(0).multimesh.visible_instance_count == 1 and Time.get_ticks_msec() < deadline:
			await process_frame
		assert(system.get_child(0).multimesh.visible_instance_count == 2, "Live spawn")
		while system.get_child(0).multimesh.visible_instance_count == 2 and Time.get_ticks_msec() < deadline:
			await process_frame
	if role != "reload":
		assert(bursts.size() == 8 and bursts.all(func(p: Vector3): return is_equal_approx(p.x, point.x)))
		await create_timer(0.8).timeout
	assert(system.get_child_count() == 1)
	var batch := system.get_child(0) as MultiMeshInstance3D
	assert(batch.multimesh.visible_instance_count == 1)
	var body := batch.get_child(0) as StaticBody3D
	var pose := body.shape_owner_get_transform(body.shape_find_owner(0))
	assert(is_equal_approx(body.to_global(pose.origin).x, 9.0))
	# Dummy rendering has no instance buffer to read back.
	if DisplayServer.get_name() != "headless":
		var visual := batch.to_global(batch.multimesh.get_instance_transform(0).origin)
		assert(is_equal_approx(visual.x, 9.0), "Misplaced mesh: %s" % visual)
	print("PEER BLOCKS OK: ", role)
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
		await create_timer(tool.WindupTime + 0.08).timeout
		axe.EndSwing()
		await create_timer(0.12).timeout
	axe.queue_free()
