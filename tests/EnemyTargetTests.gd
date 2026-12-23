extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var actor = preload("res://entity/AnimatedEnemy/Enemys/Goblin/enemy_goblin.tscn").instantiate()
	actor.ApplyGravity = false
	actor.Skills.append(4) # Gathering
	world.add_child(actor)
	var ai = actor.get_node("EnemyAIComponent")
	ai.set_physics_process(false)
	var far_pickup = _pickup(world, 9.0)
	var near_pickup = _pickup(world, 4.0)
	var chest = preload("res://entity/interact/chest.tscn").instantiate()
	chest.position.x = -6
	world.add_child(chest)
	var stack = preload("res://inventory/Stack.cs").new()
	stack.Item = preload("res://inventory/items/arrow.tres")
	chest.get_node("InventoryComponent").Slots[0] = stack
	# Wait for Jolt to populate the area, then test selection without movement.
	for i in range(3):
		await physics_frame
	ai.ReleaseActiveTask(false)
	ai.CollectPriority = 30
	ai.RescanTargets()
	assert(near_pickup.GetTask() == null and far_pickup.GetTask() != null)
	assert(chest.GetTask() != null, "A lower priority task must not win.")
	ai.LootPriority = 30
	ai.RescanTargets()
	assert(near_pickup.GetTask() == null, "Equal priority must not interrupt active work.")
	ai.LootPriority = 31
	ai.RescanTargets()
	assert(chest.GetTask() == null and near_pickup.GetTask() != null)
	var hostile = preload("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn").instantiate()
	hostile.position.z = 8
	hostile.ApplyGravity = false
	world.add_child(hostile)
	hostile.get_node("EnemyAIComponent").set_physics_process(false)
	for i in range(3):
		await physics_frame
	ai.RescanTargets()
	assert(chest.GetTask() != null, "A hostile must interrupt looting and release the chest.")
	assert(actor.get_node("NavigationAgent3D").target_position.is_equal_approx(hostile.global_position))
	world.queue_free()
	await process_frame
	print("EnemyTargetTests: all checks passed.")
	quit()


func _pickup(world: Node, x: float):
	var pickup = preload("res://entity/interact/PickUp_obj.tscn").instantiate()
	pickup.position.x = x
	pickup.AIGatherable = true
	pickup.SettleOnSpawn = false
	world.add_child(pickup)
	return pickup
