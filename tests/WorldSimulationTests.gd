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
	clock.Start(2399.5, true)
	clock._Process(1.0)
	assert(is_equal_approx(clock.Seconds, 0.5))
	assert(sun.light_energy < 0.1)
	assert(clock.SetTime(1200) and sun.light_energy > 0.9)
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
	assert(night.Matches(BiomeRes.Biome.FOREST, 2300))
	assert(night.Matches(BiomeRes.Biome.DESERT, 200))
	assert(not night.Matches(BiomeRes.Biome.FIELD, 1200))
	var filtered = night.duplicate()
	filtered.AllBiomes = false
	filtered.Biomes = BiomeRes.Biome.FIELD | BiomeRes.Biome.DESERT
	assert(filtered.Matches(BiomeRes.Biome.FIELD, 0))
	assert(not filtered.Matches(BiomeRes.Biome.FOREST, 0))
	var registered := []
	for i in spawner.get_spawnable_scene_count():
		registered.append(spawner.get_spawnable_scene(i))
	for rule in manager.SpawnTable.Rules:
		if rule != null and rule.Scene != null:
			assert(rule.Scene.resource_path in registered)
	_check_surface(world.get_node("TerrainGenerator"))
	await _check_spawn(world, manager)
	world.free()
	print("WorldSimulationTests: all checks passed.")
	quit()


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


func _check_surface(generator) -> void:
	var terrain := Terrain3D.new()
	terrain.free_editor_textures = false
	terrain.region_size = Terrain3D.SIZE_256
	generator.terrain = terrain
	generator.add_child(terrain)
	var seed_value := 1843288680
	var offset: int = generator.TEMPERATURE_NOISE_SEED_OFFSET
	generator._terrain_noise = generator.create_seeded_noise(seed_value, generator.terrain_noise_scale)
	generator._surface = generator.create_surface(generator._terrain_noise)
	generator._temperature_noise = generator.create_seeded_noise(seed_value + offset, generator.temperature_noise_scale)
	generator._humidity_noise = generator.create_seeded_noise(seed_value + 2 * offset, generator.humidity_noise_scale)
	var point := Vector3(75, 0, 80)
	var remote: Vector2 = generator.get_spawn_surface(point)
	var maps: Dictionary = generator._create_region_maps(
		seed_value, Vector2i.ZERO, generator._get_biome_climate_config(),
		generator._surface, generator.temperature_noise_scale, generator.humidity_noise_scale)
	terrain.data.import_images([maps.heightmap, maps.controlmap, null], Vector3.ZERO, 0.0, 150.0)
	var local: Vector2 = generator.get_spawn_surface(point)
	assert(local.y != BiomeRes.Biome.NONE)
	assert(is_equal_approx(local.x, terrain.data.get_height(point)))
	assert(local.is_equal_approx(remote), "Remote sampling must match imported Terrain3D data.")
