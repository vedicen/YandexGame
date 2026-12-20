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
	assert(player.EquippedHandItem == null)
	skeleton.global_position = player.global_position + Vector3.FORWARD * 1.1
	skeleton.velocity = Vector3.ZERO
	skeleton.set_physics_process(false)
	skeleton.get_node("EnemyAIComponent").process_mode = Node.PROCESS_MODE_DISABLED
	player.PlayAttack1()
	for i in 80:
		await physics_frame
		if health.CurrentHealth < initial:
			break
	print("Skeleton HP: ", initial, " -> ", health.CurrentHealth)
	await create_timer(0.4).timeout
	assert(health.CurrentHealth == initial - 5, "One unarmed hit must deal exactly 5 damage")
	health.TakeDamage(initial, 0)
	var animation := skeleton.get_node("Model").find_child("AnimationPlayer", true, false) as AnimationPlayer
	assert(animation.current_animation == "entity_runtime/Death")
	await create_timer(skeleton.DeathDissolveDuration + 0.2).timeout
	assert(not is_instance_valid(skeleton))
	var equipment = player.get_node("EquipmentComponent")
	var sword = preload("res://inventory/items/equips/iron_sword.tres").duplicate()
	assert(sword.AttackTime == 1.0)
	sword.AttackTime = 1.5
	equipment.EquipWeapon(sword)
	player.PlayAttack1()
	assert(player.ReplicatedAttack == "Attack1")
	player.PlayAttack2()
	assert(player.ReplicatedAttack == "Attack1", "Both attacks share a cooldown")
	await create_timer(1.1).timeout
	equipment.EquipWeapon(preload("res://inventory/items/equips/axe.tres"))
	player.PlayAttack2()
	assert(player.ReplicatedAttack != "Attack2", "Switching weapons must not reset AttackTime")
	await create_timer(0.5).timeout
	player.PlayAttack2()
	assert(player.ReplicatedAttack == "Attack2", "Attack must be available after AttackTime")
	print("SkeletonCombatTests: all checks passed.")
	quit()
