extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var manager = world.get_node("CaveManager")
	manager.DebugGraph = false
	var generator = world.get_node("TerrainGenerator")
	# This cave fixture was selected with the original continental map settings.
	generator.continental_noise_scale = 0.00036
	generator.land_ratio = 0.66
	generator.set_view_distance_chunks(1)
	var entrance := Vector3(-429, 0, -595)
	generator.generate_terrain(1825654350, entrance)
	var ok: bool = await generator.terrain_generated
	assert(ok)
	var cave = manager.get_child(0)
	var batch := cave.get_node("Granite") as MultiMeshInstance3D
	var body := batch.get_node("StructureCollisions") as StaticBody3D
	var count := batch.multimesh.instance_count
	print("Granite deposits: ", count)
	assert(count > 1 and body.get_shape_owners().size() == count)
	var poses: Array[Transform3D] = []
	for id in body.get_shape_owners():
		poses.append(body.shape_owner_get_transform(id))
	var center := body.to_global(poses[0].origin)
	var closest := entrance
	for path in cave.GetPaths():
		for p in path:
			if p.distance_squared_to(center) < closest.distance_squared_to(center):
				closest = p
	var outward := (closest - center).slide(Vector3.UP).normalized()
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	await physics_frame
	var start := center + outward * 1.15
	var query := PhysicsRayQueryParameters3D.create(start, start + Vector3.DOWN * 4, 1)
	var floor_hit := body.get_world_3d().direct_space_state.intersect_ray(query)
	assert(not floor_hit.is_empty())
	player.position = floor_hit.position
	world.get_node("Players").add_child(player)
	player.set_physics_process(false)
	await process_frame
	var equipment = player.get_node("EquipmentComponent")
	player.FaceMoveDirection(-outward)
	equipment.EquipWeapon(preload("res://inventory/items/equips/axe.tres"))
	await create_timer(0.3).timeout
	player.PlayAttack1()
	await create_timer(1.3).timeout
	equipment.EquipWeapon(preload("res://inventory/items/equips/pickaxe.tres"))
	await create_timer(0.3).timeout
	for i in 4:
		player.PlayAttack1()
		await create_timer(1.3).timeout
		assert(body.is_shape_owner_disabled(body.shape_find_owner(0)) == (i == 3))
	assert(not body.get_children().any(func(n): return n is StaticBody3D or n is MeshInstance3D))
	var drops := get_nodes_in_group("pickups")
	var granite := preload("res://inventory/items/stone.tres")
	assert(granite.DisplayName == "ITEM_STONE")
	assert(drops.size() == 1 and drops[0].Slot.Item == granite and drops[0].Slot.ItemCount in [3, 4])
	var drop: Vector3 = drops[0].global_position
	assert(drop.distance_to(center) < 2.0)
	var below := PhysicsRayQueryParameters3D.create(drop + Vector3.UP * 0.1, drop + Vector3.DOWN * 0.2, 1)
	var ground := body.get_world_3d().direct_space_state.intersect_ray(below)
	assert(not ground.is_empty() and ground.collider.name == "CaveCollision")
	assert(absf(drop.y - ground.position.y - 0.08) < 0.01)
	print("Granite drop: ", drops[0].Slot.ItemCount, " at ", drop, " cave floor: ", ground.position.y)
	player.queue_free()
	generator._unload_distant_regions(Vector2i(12, 12))
	await process_frame
	var regions: Array[Vector2i] = [generator.terrain.data.get_region_location(entrance)]
	await generator._generate_region_batch(regions, false)
	while manager.HasPendingCaves():
		await process_frame
	var restored := manager.get_child(0).get_node("Granite/StructureCollisions") as StaticBody3D
	assert(restored.get_shape_owners().size() == count)
	for i in count:
		var id := restored.shape_find_owner(i)
		assert(restored.shape_owner_get_transform(id) == poses[i])
		assert(restored.is_shape_owner_disabled(id) == (i == 0))
	print("GraniteTests: all checks passed.")
	quit()
