extends SceneTree


class FlatLand extends Node:
	var sea_level := 0.0
	func get_mob_floor(_point: Vector3) -> float:
		return 5.0


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var terrain := FlatLand.new()
	world.add_child(terrain)
	world.TerrainGenerator = terrain
	var ground := StaticBody3D.new()
	var shape := CollisionShape3D.new()
	var box := BoxShape3D.new()
	box.size = Vector3(500, 2, 500)
	shape.shape = box
	ground.position.y = 4
	ground.add_child(shape)
	world.add_child(ground)
	var mob = preload("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn").instantiate()
	mob.position = Vector3(0, 6, 0)
	world.EnemiesContainer.add_child(mob)
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	player.position = Vector3(2, 6, 0)
	world.PlayersContainer.add_child(player)
	player.set_physics_process(false)
	var chest := preload("res://entity/interact/chest.tscn")
	assert(world.SpawnOwnedBuilding(chest, Vector3(-3, 5, 0), 0.0, 4))
	var store = world.BuildingsContainer.get_node("Building_1")
	var stock = store.get_node("InventoryComponent")
	var wood := preload("res://inventory/items/wood.tres")
	assert(stock.Add(wood, 30) == 0)
	assert(stock.Add(preload("res://inventory/items/stick.tres"), 2) == 0)
	for i in 12:
		await physics_frame
	var controls = player.get_node("InteractionController")
	player.Race = 1
	world.IssueOrder(1, mob.name, 0)
	assert(not mob.is_in_group("active_workers"))
	player.Race = 4
	for i in 12:
		await physics_frame
	assert(controls.Interact(), "Open the order list")
	assert(controls.Interact(), "Accept the default house order")
	assert(mob.is_in_group("active_workers"))
	world.get_node("EntitySpawnerManager").DespawnDistantEntities([], 10, 300)
	assert(not mob.is_queued_for_deletion())
	var bag = mob.get_node("EquipmentComponent")
	var placements: Array[Vector3] = []
	var previous := 0
	for i in 4800:
		await physics_frame
		var remaining := 0
		for slot in bag.Slots:
			if slot and slot.Item == wood:
				remaining += slot.ItemCount
		if previous - remaining == 1:
			placements.append(mob.global_position)
		previous = remaining
		if not mob.is_in_group("active_workers"):
			break
	print("Worker position: ", mob.position, " placements: ", placements)
	assert(not mob.is_in_group("active_workers"), "Failed to finish house")
	assert(placements.size() == 18)
	assert(placements[0].distance_to(placements[1]) > 4, "Walk around to the rear floor")
	assert(placements[13].distance_to(placements[14]) > 4, "Walk around to the rear roof")
	assert(stock.Slots[0].ItemCount == 9, "18 blocks and one hammer")
	assert(bag.Add(wood, 47) == 0)
	# The only wood is past the default simulation radius. Craft an axe first.
	_batch(world, preload("res://scenes/harvest/FallenBranch.tscn"), Vector3(-5, 5, -3))
	_batch(world, preload("res://scenes/harvest/Flint.tscn"), Vector3(-8, 5, -3))
	_batch(world, preload("res://scenes/biomes/forest/forest_tree.tscn"), Vector3(-100, 5, -3), true)
	player.position = mob.position + Vector3.RIGHT * 2
	world.IssueOrder(1, mob.name, 1)
	assert(mob.is_in_group("active_workers"))
	var travelled := false
	for i in 5100:
		await physics_frame
		if mob.position.x < -90:
			travelled = true
		if not mob.is_in_group("active_workers"):
			break
	print("After delivery: ", mob.position, " stock: ", stock.Slots[0].ItemCount)
	assert(travelled)
	assert(stock.Slots[0].ItemCount == 59)
	player.get_node("GameConsole/%CommandInput").text_submitted.emit("skeleton ready")
	assert(world.EnemiesContainer.get_child_count() == 2)
	var helper = world.EnemiesContainer.get_child(-1)
	assert(helper.get_node("EquipmentComponent").Slots.any(func(s): return s and s.Item == wood and s.ItemCount == 21))
	print("WorkerOrdersTests: all checks passed.")
	world.queue_free()
	await process_frame
	quit()


func _batch(world: Node, scene: PackedScene, point: Vector3, tree := false) -> void:
	var source := scene.instantiate()
	var batch := MultiMeshInstance3D.new()
	batch.position = point
	batch.multimesh = MultiMesh.new()
	batch.multimesh.transform_format = MultiMesh.TRANSFORM_3D
	batch.multimesh.mesh = source.mesh
	batch.multimesh.instance_count = 1
	var poses: Array[Transform3D] = [Transform3D.IDENTITY]
	source.MinDrop = 3
	source.MaxDrop = 3
	if tree:
		var body = preload("res://scenes/harvest/TreeHarvestBatch.cs").new()
		body.Configure(world.Harvest, scene.resource_path, source, PackedInt32Array([0]), poses, 1)
		body.add_child(source.get_node("CollisionShape3D").duplicate())
		batch.add_child(body)
	else:
		var pickup = preload("res://scenes/harvest/PickupHarvestBatch.cs").new()
		pickup.Configure(world.Harvest, scene.resource_path, source, PackedInt32Array([0]), poses)
		batch.add_child(pickup)
	source.free()
	world.add_child(batch)
