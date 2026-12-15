extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var floor_body := StaticBody3D.new()
	var collider := CollisionShape3D.new()
	var box := BoxShape3D.new()
	box.size = Vector3(20, 1, 20)
	collider.shape = box
	collider.position.y = -0.5
	floor_body.add_child(collider)
	world.add_child(floor_body)
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	player.position = Vector3.UP
	world.get_node("Players").add_child(player)
	var skeleton = preload("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn").instantiate()
	skeleton.position = Vector3(0, 1, -4)
	world.get_node("Enemies").add_child(skeleton)
	var health = skeleton.get_node("HealthComponent")
	var initial: float = health.CurrentHealth
	assert(initial > 0, "Skeleton spawned dead")
	var player_health = player.get_node("HealthComponent")
	var before: float = player_health.CurrentHealth
	player.FaceMoveDirection(Vector3.FORWARD)
	for i in 180:
		await physics_frame
		if player_health.CurrentHealth < before:
			break
	print("Distance: ", player.position.distance_to(skeleton.position), " player HP: ", player_health.CurrentHealth)
	assert(player_health.CurrentHealth < before, "Skeleton must pursue and hit the player")
	player.PlayAttack1()
	for i in 80:
		await physics_frame
		if health.CurrentHealth < initial:
			break
	print("Skeleton HP: ", initial, " -> ", health.CurrentHealth)
	assert(health.CurrentHealth < initial, "Player attack must damage the skeleton")
	print("SkeletonCombatTests: all checks passed.")
	quit()
