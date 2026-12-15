extends SceneTree

# Standalone CPU benchmark. No player, network peer or world save is created.
const WORLD_SEED := 1843288680


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	var manager = world.get_node("EntitySpawnerManager")
	var start := Time.get_ticks_usec()
	generator.generate_terrain(WORLD_SEED)
	var success = await generator.terrain_generated
	assert(success)
	print("Initial world (ms): ", (Time.get_ticks_usec() - start) / 1000.0)
	await process_frame
	var hits := 0
	start = Time.get_ticks_usec()
	for i in range(100):
		for location in generator._get_regions_in_radius(Vector2i.ZERO, 10):
			if generator._has_active_region(location):
				hits += 1
	print("100 region scans (ms): ", (Time.get_ticks_usec() - start) / 1000.0, " hits=", hits)
	assert(hits == 900)
	var enemies := world.get_node("Enemies")
	for i in range(100):
		var mob := preload("res://entity/entity.tscn").instantiate()
		mob.position = Vector3(30 + i % 10, 100, 30 + i / 10)
		enemies.add_child(mob)
	for i in range(20):
		manager.GroundMobs()
	start = Time.get_ticks_usec()
	for i in range(500):
		manager.GroundMobs()
	print("500 floor checks x 100 mobs (ms): ", (Time.get_ticks_usec() - start) / 1000.0)
	await process_frame
	world.queue_free()
	await process_frame
	quit()
