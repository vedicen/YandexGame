extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var cave = world.get_node("CaveManager")
	assert(cave.TunnelCellSize > 0 and cave.EntranceCellSize > 0,
		"Scene overrides must not zero out cave voxel sizes during world loading.")
	var clock = world.get_node("EnviromentManager")
	var sun: DirectionalLight3D = world.get_node("DirectionalLight3D")
	clock.SetWorldSeed(1843288680)
	clock.Start(2399.5, true)
	var before_midnight: float = clock.Humidity
	clock._Process(1.0)
	assert(is_equal_approx(clock.Seconds, 0.5))
	assert(absf(clock.Humidity - before_midnight) < 0.02)
	var next_day: float = clock.Humidity
	clock.Start(0.5, false)
	assert(not is_equal_approx(clock.Humidity, next_day))
	clock.Start(2400.5, true)
	assert(is_equal_approx(clock.Humidity, next_day))
	assert(sun.light_energy < 0.1)
	assert(clock.SetTime(1200) and sun.light_energy > 0.9)
	assert(clock.TotalSeconds == 3600)
	assert(not clock.SetTime(2401))
	assert(clock.SetTime(2400) and clock.Seconds == 0)
	clock.Start(1200, false)
	clock._Process(5.0)
	assert(clock.Seconds == 1200)
	assert(clock.SetTime(200))
	clock._Process(5.0)
	assert(clock.Seconds == 200 and sun.light_energy < 0.1)

	var manager = world.get_node("EntitySpawnerManager")
	var spawner: MultiplayerSpawner = world.get_node("EnemySpawner")
	assert(manager.SpawnTable == load("res://scenes/EntitySpawns.tres"))
	var night = load("res://scenes/EntitySpawnRule.cs").new()
	night.Scene = world.EnemyScene
	night.AllBiomes = true
	night.StartTime = 1800
	night.EndTime = 599
	assert(night.Matches(TerrainBiome.Biome.FOREST, 2300))
	assert(night.Matches(TerrainBiome.Biome.DESERT, 200))
	assert(not night.Matches(TerrainBiome.Biome.FIELD, 1200))
	var filtered = night.duplicate()
	filtered.AllBiomes = false
	filtered.TerrainBiomes = TerrainBiome.Biome.FIELD | TerrainBiome.Biome.DESERT
	assert(filtered.Matches(TerrainBiome.Biome.FIELD, 0))
	assert(not filtered.Matches(TerrainBiome.Biome.FOREST, 0))
	filtered.CaveBiomes = 1
	assert(filtered.MatchesIn(1, 1, 0))
	assert(not filtered.MatchesIn(2, 1, 0))
	assert(not filtered.MatchesIn(1, 2, 0))
	filtered.IslandBiomes = 1
	assert(filtered.MatchesIn(2, 1, 0))
	var registered := []
	for i in spawner.get_spawnable_scene_count():
		registered.append(spawner.get_spawnable_scene(i))
	for rule in manager.SpawnTable.Rules:
		if rule != null and rule.Scene != null:
			assert(rule.Scene.resource_path in registered)
	_check_surface(world.get_node("TerrainGenerator"))
	_check_buvol_spawn(world)
	await _check_spawn(world, manager)
	world.free()
	print("WorldSimulationTests: all checks passed.")
	quit()


func _check_buvol_spawn(world) -> void:
	var mob = preload("res://entity/AnimatedEnemy/Enemys/Buvol/buvol.tscn").instantiate()
	var point := Vector3(1000, 500, 1000)
	assert(not mob.can_spawn(world, point))
	var source = preload("res://scenes/biomes/forest/forest_tree.tscn").instantiate()
	var batches: Array[MultiMeshInstance3D] = []
	for i in 2:
		var batch := MultiMeshInstance3D.new()
		batch.position = point + Vector3.RIGHT * (1 if i == 0 else 7)
		batch.multimesh = MultiMesh.new()
		batch.multimesh.transform_format = MultiMesh.TRANSFORM_3D
		batch.multimesh.instance_count = 1
		var trees = preload("res://scenes/harvest/TreeHarvestBatch.cs").new()
		var poses: Array[Transform3D] = [Transform3D.IDENTITY]
		trees.Configure(world.Harvest, "fixture:%d" % i, source, PackedInt32Array([0]), poses, 0)
		batch.add_child(trees)
		world.add_child(batch)
		batches.append(batch)
		assert(mob.can_spawn(world, point) == (i == 1))
	assert(not mob.can_spawn(world, point - Vector3.RIGHT * 0.1))
	world.Harvest.ReceiveSnapshot('[{"Batch":"fixture:1","Attempt":0,"Stage":1}]')
	assert(not mob.can_spawn(world, point), "A stump must not count as a tree")
	_check_branch_regrowth(world, batches[1].position)
	for batch in batches:
		batch.free()
	source.free()
	mob.free()


func _check_branch_regrowth(world, stump: Vector3) -> void:
	var batch := MultiMeshInstance3D.new()
	batch.position = stump + Vector3.RIGHT * 10
	batch.multimesh = MultiMesh.new()
	batch.multimesh.transform_format = MultiMesh.TRANSFORM_3D
	batch.multimesh.instance_count = 2
	var source = preload("res://scenes/harvest/FallenBranch.tscn").instantiate()
	var branches = preload("res://scenes/harvest/PickupHarvestBatch.cs").new()
	var poses: Array[Transform3D] = [Transform3D.IDENTITY, Transform3D(Basis.IDENTITY, Vector3.RIGHT * 0.1)]
	branches.Configure(world.Harvest, "branches", source, PackedInt32Array([3, 5]), poses)
	source.free()
	batch.add_child(branches)
	world.add_child(batch)
	assert(branches.CanCollect(3, batch.position), "First generation does not require trees")
	world.Harvest.ReceiveSnapshot(JSON.stringify([
		{"Batch": "branches", "Attempt": 3, "Stage": 2, "RegrowAt": 2400},
		{"Batch": "branches", "Attempt": 5, "Stage": 2, "RegrowAt": 2400},
		{"Batch": "fixture:1", "Attempt": 0, "Stage": 1, "RegrowAt": 7200}
	]))
	world.remove_child(batch)
	world.Harvest.Advance(2400)
	branches.request_ready()
	world.add_child(batch)
	world.Harvest.Advance(0)
	assert(not branches.CanCollect(3, batch.position), "A stump cannot restore a branch after reload")
	world.Harvest.Advance(4800)
	assert(branches.CanCollect(3, batch.position), "A standing tree exactly 10 m away qualifies after reload")
	assert(not branches.CanCollect(5, batch.position), "A tree 10.1 m away is too far")
	batch.free()


func _check_spawn(world, manager) -> void:
	var terrain: Terrain3D = world.get_node("TerrainGenerator").terrain
	var center := Vector3(128, 0, 128)
	center.y = terrain.data.get_height(center) + 1.0
	assert(center.y > world.get_node("TerrainGenerator").sea_level + 1.0, "Spawn fixture must be on land")
	var target := Camera3D.new()
	world.add_child(target)
	target.position = center
	terrain.collision_target = target
	terrain.collision_mode = Terrain3DCollision.DYNAMIC_GAME
	terrain.collision_radius = 64
	var rule = load("res://scenes/EntitySpawnRule.cs").new()
	rule.Scene = load("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn")
	rule.AllBiomes = true
	manager.SpawnTable = load("res://scenes/EntitySpawnTable.cs").new()
	manager.SpawnTable.Rules.append(rule)
	await physics_frame
	var enemies := world.get_node("Enemies") as Node3D
	seed(42)
	for i in range(8):
		manager.TrySpawn(PackedVector3Array([center]), 0, 30)
		if enemies.get_child_count() > 0:
			break
	assert(enemies.get_child_count() == 1)
	var mob := enemies.get_child(0) as CharacterBody3D
	var floor_y := terrain.data.get_height(mob.position)
	var capsule := mob.get_node("CollisionShape3D").shape as CapsuleShape3D
	assert(mob.position.y - capsule.height / 2.0 >= floor_y,
		"Skeleton must spawn with its capsule above the terrain.")
	for i in range(45):
		await physics_frame
	assert(mob.is_on_floor(), "Skeleton must land on Terrain3D instead of falling through it.")
	assert(absf(mob.position.y - capsule.height / 2.0 - floor_y) < 0.15)

	# Simulate a missing collision tile while height data is still available.
	manager.LocalLimit = 10
	for i in range(30):
		manager.TrySpawn(PackedVector3Array([center]), 0, 80)
		if enemies.get_child_count() == 10:
			break
	assert(enemies.get_child_count() == 10)
	for body in enemies.get_children():
		body.collision_mask = 0
		body.collision_layer = 0
	for i in range(90):
		await physics_frame
		# This test scene runs without starting an ENet host.
		manager.GroundMobs()
	for body in enemies.get_children():
		var ground := terrain.data.get_height(body.global_position)
		assert(not body.is_on_floor())
		assert(absf(body.global_position.y - capsule.height / 2.0 - ground) < 0.01,
			"Every skeleton must stay on the heightmap without a collider.")
		assert(is_zero_approx(body.velocity.y))
	_check_despawn(manager, enemies)


func _check_despawn(manager, enemies: Node3D) -> void:
	var mobs := enemies.get_children()
	var far := PackedVector3Array([Vector3(5000, 0, 5000)])
	mobs[0].dispawn = 0 # Cant
	mobs[1].dispawn = 1 # TimeAndDistance
	var helmet = preload("res://inventory/items/equips/bronze_helmet.tres")
	for i in [1, 2, 3]:
		var bag = mobs[i].get_node("EquipmentComponent")
		assert(bag.AddCollected(helmet, 1) == 0)
		if i == 3:
			var slot: int = bag.Slots.find_custom(func(stack): return stack != null and stack.Item == helmet)
			assert(slot >= 1)
			bag.Slots[bag.GetArmorSlotIndex(0)] = bag.Slots[slot]
			bag.Slots[slot] = null
	manager.DespawnDistantEntities(far, 200, 179)
	manager.DespawnDistantEntities(PackedVector3Array([far[0], mobs[1].global_position]), 200, 1)
	manager.DespawnDistantEntities(far, 200, 179)
	assert(not mobs.any(func(mob): return mob.is_queued_for_deletion()), "Nearby player must reset timer")
	manager.DespawnDistantEntities(far, 200, 1)
	assert(not mobs[0].is_queued_for_deletion())
	assert(mobs[1].is_queued_for_deletion(), "TimeAndDistance ignores loot")
	assert(not mobs[2].is_queued_for_deletion(), "Collected inventory must protect mob")
	assert(not mobs[3].is_queued_for_deletion(), "Equipped loot must protect mob")
	assert(mobs[4].is_queued_for_deletion(), "Starting gear must not protect mob")


func _check_surface(generator) -> void:
	var terrain := Terrain3D.new()
	terrain.free_editor_textures = false
	terrain.region_size = Terrain3D.SIZE_256
	generator.terrain = terrain
	generator.add_child(terrain)
	var seed_value := 1843288680
	generator._surface = generator.create_surface(generator.create_seeded_noise(seed_value, generator.terrain_noise_scale))
	generator._biomes = generator.BiomeMap.new()
	generator._biome_builder(generator._biomes, seed_value, generator._surface).call()
	var point := Vector3(75, 0, 80)
	var remote: Vector2 = generator.get_spawn_surface(point)
	assert(generator.work_biomes(preload("res://inventory/items/flint.tres")) & TerrainBiome.Biome.BEACH)
	assert(generator.work_biomes(preload("res://inventory/items/wood.tres")) & TerrainBiome.Biome.FOREST)
	assert(generator.work_frontier(point, int(remote.y)))
	var maps: Dictionary = generator._create_region_maps(Vector2i.ZERO, generator._surface, generator._biomes)
	terrain.data.import_images([maps.heightmap, maps.controlmap, null], Vector3.ZERO, 0.0, 150.0)
	var local: Vector2 = generator.get_spawn_surface(point)
	assert(local.y != TerrainBiome.Biome.NONE)
	assert(is_equal_approx(local.x, terrain.data.get_height(point)))
	assert(local.is_equal_approx(remote), "Remote sampling must match imported Terrain3D data.")
