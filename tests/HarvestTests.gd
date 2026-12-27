extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	generator.generate_terrain(1843288680)
	var ok: bool = await generator.terrain_generated
	assert(ok)
	var body := generator.find_child("StructureCollisions", true, false) as StaticBody3D
	assert(body != null)
	var batch := body.get_parent() as MultiMeshInstance3D
	var tree := body.shape_owner_get_transform(body.shape_find_owner(0))
	assert(tree.basis.y.normalized().is_equal_approx(Vector3.UP))
	tree.origin.y -= tree.basis.y.length() * 2.98
	var actor = preload("res://entity/AnimatedEnemy/Enemys/Goblin/enemy_goblin.tscn").instantiate()
	actor.ApplyGravity = false
	actor.position = batch.to_global(tree.origin) + Vector3.RIGHT * 2
	world.add_child(actor)
	actor.set_physics_process(false)
	var tool = preload("res://inventory/items/equips/axe.tres")
	var axe = tool.HandItemScene.instantiate()
	axe.position = batch.to_global(tree.origin)
	world.add_child(axe)
	var map := batch.get_world_3d().navigation_map
	for i in 45:
		await physics_frame
	var blocked := NavigationServer3D.map_get_closest_point(map, axe.position)
	var checked := 0
	var missed := 0
	for id in body.get_shape_owners():
		var pose := body.global_transform * body.shape_owner_get_transform(id)
		var base := pose.origin - pose.basis.y * 2.98
		if base.distance_to(axe.position) > 17:
			continue
		checked += 1
		var closest := NavigationServer3D.map_get_closest_point(map, base)
		if closest.distance_to(base) < 1:
			missed += 1
			print("Missed tree: ", base, " closest: ", closest)
	print("Trees missed: ", missed, "/", checked)
	assert(missed == 0)
	print("Nearest walkable point before chopping: ", blocked, " trunk: ", axe.position)
	assert(blocked.distance_to(axe.position) > 1.0 and blocked.distance_to(axe.position) < 4.0)
	axe.ConfigureCombat(actor, preload("res://inventory/items/equips/pickaxe.tres"))
	await _swing(axe)
	axe.ConfigureCombat(actor, tool)
	var zone := axe.get_node("DamageZone") as Area3D
	axe.BeginSwing()
	await create_timer(tool.WindupTime * 0.5, true, true).timeout
	assert(not zone.monitoring, "Damage zone opened during windup")
	axe.EndSwing()
	await create_timer(tool.WindupTime, true, true).timeout
	assert(not zone.monitoring, "Cancelled swing reopened the damage zone")
	var source = preload("res://scenes/biomes/forest/forest_tree.tscn").instantiate()
	var hits := ceili(source.Health / float(tool.Damage))
	source.free()
	for i in hits - 1:
		await _swing(axe)
	assert(not body.get_children().any(func(n): return n is StaticBody3D))
	await _swing(axe)
	assert(body.is_shape_owner_disabled(body.shape_find_owner(0)))
	if DisplayServer.get_name() != "headless":
		assert(batch.multimesh.get_instance_transform(0).basis.determinant() == 0)
	var drops := get_nodes_in_group("pickups")
	assert(drops.size() == 1 and drops[0].Slot.Item == preload("res://inventory/items/wood.tres"))
	assert(drops[0].Slot.ItemCount in [3, 4])
	print("Wood drop: ", drops[0].Slot.ItemCount)
	for i in 45:
		await physics_frame
	var cleared := NavigationServer3D.map_get_closest_point(map, axe.position)
	print("Nearest walkable point after chopping: ", cleared)
	assert(cleared.distance_to(axe.position) < 0.8)
	await _swing(axe)
	await process_frame
	assert(not body.get_children().any(func(n): return n is StaticBody3D))
	assert(get_nodes_in_group("pickups").size() == 1)
	var clock = world.get_node("EnviromentManager")
	clock.Start(0, true)
	clock._Process(7201)
	assert(body.is_shape_owner_disabled(body.shape_find_owner(0)))
	var second := body.shape_owner_get_transform(body.shape_find_owner(1))
	second.origin.y -= second.basis.y.length() * 2.98
	axe.position = batch.to_global(second.origin)
	actor.position = axe.position + Vector3.RIGHT * 2
	for i in hits:
		await _swing(axe)
	assert(body.is_shape_owner_disabled(body.shape_find_owner(1)))
	clock._Process(7201)
	assert(not body.is_shape_owner_disabled(body.shape_find_owner(1)))
	if DisplayServer.get_name() != "headless":
		await RenderingServer.frame_post_draw
		await RenderingServer.frame_post_draw
		assert(batch.multimesh.get_instance_transform(1).basis.determinant() > 0.1)
	# Exercise the equipped hand and attack animation, not just a stationary tool.
	axe.queue_free()
	actor.queue_free()
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	player.position = batch.to_global(second.origin) + Vector3(0, 1, 1.95)
	world.get_node("Players").add_child(player)
	player.set_physics_process(false)
	await process_frame
	var equipment = player.get_node("EquipmentComponent")
	equipment.EquipWeapon(tool)
	player.FaceMoveDirection(Vector3.FORWARD)
	await create_timer(0.3).timeout
	for i in hits:
		player.PlayAttack1()
		await create_timer(1.3).timeout
	assert(body.is_shape_owner_disabled(body.shape_find_owner(1)), "Equipped axe missed the trunk")
	await _check_charge(world, player)
	if DisplayServer.get_name() != "headless":
		await _check_branch_capacity(generator, player, equipment)
	print("HarvestTests: all checks passed.")
	quit()


func _check_charge(world, target: CharacterBody3D) -> void:
	# Keep the approach clear of other generated trees and terrain.
	var center := Vector3(100, 500, 100)
	var source = preload("res://scenes/biomes/forest/forest_tree.tscn").instantiate()
	var batch := MultiMeshInstance3D.new()
	batch.position = center
	batch.multimesh = MultiMesh.new()
	batch.multimesh.transform_format = MultiMesh.TRANSFORM_3D
	batch.multimesh.mesh = source.mesh
	batch.multimesh.instance_count = 1
	var body = preload("res://scenes/harvest/TreeHarvestBatch.cs").new()
	var poses: Array[Transform3D] = [Transform3D.IDENTITY]
	body.Configure(world.Harvest, "charge_test", source, PackedInt32Array([0]), poses, 1)
	body.add_child(source.get_node("CollisionShape3D").duplicate())
	source.free()
	batch.add_child(body)
	world.add_child(batch)
	var mob = preload("res://entity/AnimatedEnemy/Enemys/Buvol/buvol.tscn").instantiate()
	mob.position = center + Vector3.RIGHT * 6
	world.add_child(mob)
	mob.set_physics_process(false)
	mob.get_node("EnemyAIComponent").set_physics_process(false)
	var combat = mob.get_node("EnemyCombatAIComponent")
	# The target dodges during windup, exposing the tree behind it.
	target.global_position = center + Vector3.RIGHT * 2
	await physics_frame
	var before := get_nodes_in_group("pickups").size()
	combat.ProcessTarget(target, 0.016)
	target.global_position += Vector3.FORWARD * 5
	for tick in 55:
		await physics_frame
		mob.move_and_slide()
		combat.ProcessTarget(target, 1.0 / 60)
	assert(body.is_shape_owner_disabled(body.shape_find_owner(0)), "Charge missed the tree")
	assert(get_nodes_in_group("pickups").size() == before + 1, "Expected one wood drop")
	assert(mob.position.x < center.x + 1, "Charge stopped at the fallen tree")
	mob.queue_free()
	batch.queue_free()


func _check_branch_capacity(generator, player, inventory) -> void:
	var batch := generator.get_node("Terrain3D/Biome_0_0/StructureBatch_2_1") as MultiMeshInstance3D
	var branch := preload("res://scenes/harvest/FallenBranch.tscn").instantiate()
	var inverse: Transform3D = branch.transform.affine_inverse()
	branch.free()
	var tilted := 0
	for i in batch.multimesh.instance_count:
		var frame := batch.multimesh.get_instance_transform(i) * inverse
		var normal: Vector3 = generator.terrain.data.get_normal(batch.to_global(frame.origin))
		if normal.is_finite() and normal.y < 0.995:
			assert(frame.basis.y.normalized().dot(normal.normalized()) > 0.9999)
			tilted += 1
	assert(tilted > 0)
	print("Branches aligned to a slope: ", tilted)
	var pose := batch.multimesh.get_instance_transform(0)
	var stick := preload("res://inventory/items/stick.tres")
	var position := batch.to_global(pose.origin) + Vector3.UP
	player.global_position = position
	inventory.Add(stick, 100000)
	var count: int = player.CountInInventory(stick)
	var controller = player.get_node("InteractionController")
	await create_timer(0.3).timeout
	assert(player.get_node("UI/InteractKeys").visible)
	controller.Interact()
	await RenderingServer.frame_post_draw
	assert(player.CountInInventory(stick) == count)
	assert(batch.multimesh.get_instance_transform(0).is_equal_approx(pose))
	inventory.Slots[inventory.FirstItemSlot].ItemCount -= 1
	# Stale prompt: the player moved away before the interaction was processed.
	player.global_position += Vector3.RIGHT * 10
	controller.Interact()
	assert(player.CountInInventory(stick) == count - 1)
	player.global_position = position
	controller.Interact()
	assert(player.CountInInventory(stick) == count)
	print("Branch capacity and distance checks passed.")


func _swing(axe: Node3D) -> void:
	axe.call("BeginSwing")
	var zone := axe.get_node("DamageZone") as Area3D
	for i in Engine.physics_ticks_per_second:
		if zone.monitoring:
			break
		await physics_frame
	assert(zone.monitoring, "Damage zone did not open after windup")
	for i in 5:
		await physics_frame
	await process_frame
	axe.call("EndSwing")
	for i in 3:
		await physics_frame
	await process_frame
