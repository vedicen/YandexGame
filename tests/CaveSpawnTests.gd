extends SceneTree

const SEED := 2031471633


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var manager = world.get_node("CaveManager")
	var generator = world.get_node("TerrainGenerator")
	# Exercise the serialized scene defaults without overriding CaveManager settings.
	assert(manager.MaxLevels == 3 and manager.ChunkSize > 0 and not manager.DebugGraph)
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(SEED)
	assert(await generator.terrain_generated)
	var sites: PackedVector3Array = manager.GetEntrances()
	assert(sites.size() == 84)
	var nearest := sites[0]
	for site in sites:
		if site.length_squared() < nearest.length_squared():
			nearest = site
	var region: Vector2i = generator.terrain.data.get_region_location(nearest)
	await generator._stream_around(region)
	while manager.HasPendingCaves():
		await process_frame
	assert(generator.terrain.data.get_control_hole(nearest))
	assert(manager.get_children().any(func(c): return c.global_position == nearest and c.GetPaths().size() > 1))
	print("Seed ", SEED, ": ", sites.size(), " entrances, nearest to origin: ", nearest)
	print("CaveSpawnTests: all checks passed.")
	quit()
