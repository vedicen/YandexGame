extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var floor_body := StaticBody3D.new()
	floor_body.add_child(_box(Vector3(32, 1, 32)))
	floor_body.position.y = -0.5
	world.add_child(floor_body)
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	world.get_node("Players").add_child(player)
	player.global_position = Vector3(0, 1, 6)
	var enemy = preload("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn").instantiate()
	enemy.position = Vector3(0, 1, -6)
	world.get_node("Enemies").add_child(enemy)
	var map: RID = world.get_world_3d().navigation_map
	var start := Vector3(0, 0, -6)
	var end := Vector3(0, 0, 6)
	for i in 25:
		await physics_frame
	var direct := NavigationServer3D.map_get_path(map, start, end, true)
	print("Initial path: ", direct)
	assert(not direct.is_empty() and direct[-1].distance_to(end) < 0.6)
	var wall := CharacterBody3D.new()
	wall.add_child(_box(Vector3(6, 3, 0.5)))
	wall.position.y = 1.5
	world.get_node("Buildings").add_child(wall)
	for i in 40:
		await physics_frame
	var detour := NavigationServer3D.map_get_path(map, start, end, true)
	print("Detour: ", detour)
	assert(detour.size() > 2 and detour[-1].distance_to(end) < 0.6)
	var max_x := 0.0
	for i in 320:
		await physics_frame
		max_x = maxf(max_x, absf(enemy.global_position.x))
		if enemy.global_position.z > 4:
			break
	print("Enemy position: ", enemy.global_position, " max lateral distance: ", max_x)
	assert(max_x > 3.4 and enemy.global_position.z > 4, "Enemy must round the wall")
	wall.queue_free()
	for i in 40:
		await physics_frame
	var restored := NavigationServer3D.map_get_path(map, start, end, true)
	print("Restored path: ", restored)
	assert(restored == direct)
	print("NavigationTests: all checks passed.")
	quit()


func _box(size: Vector3) -> CollisionShape3D:
	var node := CollisionShape3D.new()
	var shape := BoxShape3D.new()
	shape.size = size
	node.shape = shape
	return node
