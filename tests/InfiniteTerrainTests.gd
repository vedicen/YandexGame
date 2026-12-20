extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	generator.set_view_distance_chunks(1)
	var caves = world.get_node("CaveManager")
	caves.Km2PerCave = 0
	var target := Camera3D.new()
	world.add_child(target)
	target.position = Vector3(46 * 256 + 8, 120, -40)
	assert(generator.is_supported_spawn(target.position))
	generator.generate_terrain(1843288680, target.position)
	assert(await generator.terrain_generated)
	generator.set_collision_target(target)
	generator.set_process(false)
	# Approach the last slot of the translated grid and cross it by one
	# region. The overlapping maps must survive without regeneration.
	target.position = Vector3(61 * 256 - 8, 120, -40)
	await generator._stream_around(generator.get_region_location_for_world_position(target.position))
	var overlap := Vector3(61 * 256 + 10, 0, -40)
	var retained = generator._biome_nodes[Vector2i(61, -1)]
	var before: float = generator.get_height_at(overlap)
	assert(is_finite(before))
	for point: Vector3 in [overlap, Vector3(4092, 0, -40), Vector3(4100, 0, -40), Vector3(-12660, 0, 28110), overlap]:
		target.position = point + Vector3.UP * 32
		await generator._stream_around(generator.get_region_location_for_world_position(point))
		assert(generator.terrain.global_position == Vector3.ZERO)
		assert(generator._biome_nodes.size() == 9)
		var height: float = generator.get_height_at(point)
		assert(is_equal_approx(height, generator._surface.HeightAt(point.x, point.z)))
		if point == overlap:
			assert(is_equal_approx(before, height))
			if retained != null:
				assert(generator._biome_nodes[Vector2i(61, -1)] == retained)
				retained = null
		for i in 4:
			await physics_frame
		var query := PhysicsRayQueryParameters3D.create(point + Vector3.UP * 500, point - Vector3.UP * 500)
		var hit := target.get_world_3d().direct_space_state.intersect_ray(query)
		print("Surface at ", point, ": ", height, " collision: ", hit.get("position"))
		assert(not hit.is_empty() and absf(hit.position.y - height) < 0.1)
	var remote := Vector3(-30012, 0, 25640)
	var location: Vector2i = generator.get_region_location_for_world_position(remote)
	generator._peer_regions[location] = true
	assert(await generator._generate_region(location))
	assert(is_equal_approx(generator.get_height_at(remote), generator._surface.HeightAt(remote.x, remote.z)))
	generator._peer_regions.clear()
	generator._unload_distant_regions(generator.get_region_location_for_world_position(target.position))
	assert(not generator._has_active_region(location))
	caves.Km2PerCave = 0.25
	caves.MaxLevels = 1
	var nearby: Array = []
	for i in range(10, 42):
		nearby = caves.NearbyRegions(overlap + Vector3.RIGHT * i * 256)
		if not nearby.is_empty():
			break
	assert(not nearby.is_empty())
	var owner_region: Vector2i = nearby[0]
	target.position = Vector3(owner_region.x * 256 + 128, 120, owner_region.y * 256 + 128)
	await generator._stream_around(owner_region)
	while caves.HasPendingCaves():
		await process_frame
	var entrance: Vector3 = caves.LoadRegion(owner_region)
	assert(entrance.is_finite() and generator.terrain.data.get_control_hole(generator.map_point(entrance)))
	print("InfiniteTerrainTests: all checks passed.")
	quit()
