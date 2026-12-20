extends SceneTree

const SEED := 1538972647


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var manager = world.get_node("CaveManager")
	assert(manager.Km2PerCave > 0 and manager.MaxLevels > 0 and manager.TunnelRadius > 0,
		"CaveManager defaults were overridden with zero or null in base_scene.tscn")
	# This suite compares the original single-level graph and its expansion.
	manager.MaxLevels = 1
	var generator = world.get_node("TerrainGenerator")
	generator.set_view_distance_chunks(1)
	var noise: FastNoiseLite = generator.create_seeded_noise(SEED, generator.terrain_noise_scale)
	var surface = generator.create_surface(noise)
	assert(not manager.DebugGraph)
	var default_density: float = manager.Km2PerCave
	manager.PlanCaves(SEED, 256, surface)
	var sites: PackedVector3Array = manager.GetEntrances()
	print("Sites: ", sites)
	assert(sites.size() == 84 and not sites.has(Vector3.ZERO))
	manager.Km2PerCave = 2
	manager.PlanCaves(SEED, 256, surface)
	assert(manager.GetEntrances().size() == 34)
	manager.Km2PerCave = default_density
	manager.PlanCaves(SEED + 1, 256, surface)
	assert(manager.GetEntrances() != sites)
	manager.RoomChance = 1
	generator.generate_terrain(SEED, sites[0])
	var success: bool = await generator.terrain_generated
	assert(success and manager.GetEntrances() == sites)
	var first := Vector2i((Vector2(sites[0].x, sites[0].z) / 256).floor())
	var second := Vector2i((Vector2(sites[1].x, sites[1].z) / 256).floor())
	var cave = manager.get_child(0)
	assert(cave.global_position == sites[0] and cave.get_child_count() > 1)
	assert(generator.terrain.data.get_control_hole(sites[0]))
	var paths: Array = cave.GetPaths()
	var rooms: PackedVector3Array = cave.GetRoomCenters()
	assert(not rooms.is_empty())
	for i in range(1, paths.size()):
		for j in range(1, paths[i].size()):
			var segment: Vector3 = paths[i][j] - paths[i][j - 1]
			assert(absf(segment.y) <= segment.slide(Vector3.UP).length() * manager.MaxGrade + 0.001)
	await physics_frame
	await physics_frame
	var space: PhysicsDirectSpaceState3D = world.get_world_3d().direct_space_state
	var widths: Array[float] = []
	for i in range(1, paths.size()):
		var path: PackedVector3Array = paths[i]
		for fraction in [0.3, 0.5, 0.7]:
			var mid := roundi((path.size() - 1) * fraction)
			var point := path[mid]
			var side := (path[mid + 1] - path[mid - 1]).cross(Vector3.UP).normalized()
			var left := space.intersect_ray(PhysicsRayQueryParameters3D.create(point, point - side * 4.5))
			var right := space.intersect_ray(PhysicsRayQueryParameters3D.create(point, point + side * 4.5))
			# Skip junctions where a side ray continues into another passage.
			if not left.is_empty() and not right.is_empty():
				widths.append(left.position.distance_to(right.position))
	print("Tunnel widths: ", widths)
	assert(not widths.is_empty() and widths.min() < 4.5 and widths.max() > 5.5)
	for room in rooms:
		assert(manager.ContainsTunnel(room))
		var floor_hit := space.intersect_ray(PhysicsRayQueryParameters3D.create(room, room + Vector3.DOWN * 5))
		var ceiling := space.intersect_ray(PhysicsRayQueryParameters3D.create(room, room + Vector3.UP * 5))
		assert(not floor_hit.is_empty() and not ceiling.is_empty())
		var height: float = ceiling.position.y - floor_hit.position.y
		assert(absf(height - 5) < 0.6)
	print("Room floor and ceiling checks: ", rooms.size(), " chunks: ", cave.get_child_count())
	generator._unload_distant_regions(second)
	assert(manager.get_child_count() == 0)
	manager.RoomChance = 0
	var batch: Array[Vector2i] = [second]
	await generator._generate_region_batch(batch, false)
	while manager.HasPendingCaves():
		await process_frame
	var other = manager.get_child(0)
	assert(other.GetRoomCenters().is_empty())
	assert(other.GetPaths()[1][-1] - sites[1] != paths[1][-1] - sites[0])
	manager.RoomChance = 1
	batch[0] = first
	await generator._generate_region_batch(batch, false)
	while manager.HasPendingCaves():
		await process_frame
	assert(manager.get_child_count() == 2)
	assert(manager.get_child(1).GetPaths() == paths and manager.get_child(1).GetRoomCenters() == rooms)
	assert(generator.terrain.data.get_control_hole(sites[0]))
	var outside := Vector2i(32, 32)
	generator._unload_distant_regions(outside)
	manager.LargeCaves = true
	await generator._generate_region_batch(batch, false)
	while manager.HasPendingCaves():
		await process_frame
	var expanded: Array = manager.get_child(0).GetPaths()
	print("Normal / large: ", paths.size(), " / ", expanded.size())
	assert(expanded.size() == paths.size() * 3 and expanded.slice(0, paths.size()) == paths)
	var variation := 0.0
	for i in range(1, expanded.size()):
		var path: PackedVector3Array = expanded[i]
		for j in range(1, path.size()):
			var segment := path[j] - path[j - 1]
			assert(absf(segment.y) <= segment.slide(Vector3.UP).length() * manager.MaxGrade + 0.001)
			var linear := lerpf(path[0].y, path[-1].y, float(j) / (path.size() - 1))
			variation = maxf(variation, absf(path[j].y - linear))
			for offset in [Vector3.LEFT, Vector3.RIGHT, Vector3.FORWARD, Vector3.BACK]:
				var p: Vector3 = path[j] + offset * manager.TunnelRadius
				assert(surface.HeightAt(p.x, p.z) > p.y + manager.TunnelRadius)
	print("Maximum vertical bend: ", variation)
	assert(variation > 0.5 and variation <= 1.251)
	if "all" in OS.get_cmdline_user_args():
		manager.RoomChance = 0.3
		generator._unload_distant_regions(outside)
		var loops := 0
		var total_rooms := 0
		for point in sites:
			batch[0] = generator.terrain.data.get_region_location(point)
			await generator._generate_region_batch(batch, false)
			while manager.HasPendingCaves():
				await process_frame
			var current = manager.get_child(0)
			assert(generator.terrain.data.get_control_hole(point))
			var ends := {}
			var graph: Array = current.GetPaths()
			assert(graph.size() > 1)
			for edge in graph:
				if ends.has(edge[-1]):
					loops += 1
				ends[edge[-1]] = true
			total_rooms += current.GetRoomCenters().size()
			generator._unload_distant_regions(outside)
			await process_frame
		print("Full map: ", sites.size(), " caves, ", loops, " loops, ", total_rooms, " rooms")
		assert(loops > 0 and total_rooms > 0)
	print("CaveGenerationTests: all checks passed.")
	quit()
