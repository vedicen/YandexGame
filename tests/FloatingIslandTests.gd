extends SceneTree

const SEED := 1843288680


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var terrain = world.get_node("TerrainGenerator")
	terrain.set_view_distance_chunks(1)
	terrain.island_groups_per_km2 = 16.0
	terrain.generate_terrain(SEED)
	assert(await terrain.terrain_generated)
	await physics_frame
	await physics_frame
	var group: Node3D
	var region: Vector2i
	var heights: Array[float] = []
	var sizes: Array[float] = []
	var pairs := 0
	assert(terrain._biome_nodes.size() == 9)
	for location: Vector2i in terrain._biome_nodes:
		var current := terrain._biome_nodes[location].get_node("IslandGroup") as Node3D
		var anchor := current.global_position
		var base: float = anchor.y - terrain._surface.HeightAt(anchor.x, anchor.z)
		assert(base >= 40 and base <= 160)
		assert(current.get_child_count() in range(1, 6))
		if not group or current.get_child(0).seam_width > group.get_child(0).seam_width:
			group = current
			region = location
		var centers: Array[Vector2] = []
		for child: Node3D in current.get_children():
			assert(child.position.y >= 0 and child.position.y <= 40)
			var local := Vector2(current.position.x + child.position.x, current.position.z + child.position.z)
			for i in centers.size():
				if child.seam_width > 0 and child.get_index() % 2 == 1 and i == child.get_index() - 1:
					_check_seam(current.get_child(i), child)
					pairs += 1
				else:
					assert(centers[i].distance_to(local) >= 50)
			centers.append(local)
			var bounds: AABB = child.get_node("IslandMesh").get_aabb()
			assert(local.x + bounds.position.x >= 0 and local.x + bounds.end.x <= terrain.REGION_SIZE)
			assert(local.y + bounds.position.z >= 0 and local.y + bounds.end.z <= terrain.REGION_SIZE)
			sizes.append(bounds.size.x)
			heights.append(child.position.y)
	assert(sizes.max() - sizes.min() > 1 and heights.max() - heights.min() > 1)
	print("Groups: 9, islands: ", sizes.size(), ", fused pairs: ", pairs, " at ", group.global_position)
	assert(pairs > 0)
	var island := group.get_child(0) as Node3D
	var center := island.global_position
	var ray := PhysicsRayQueryParameters3D.create(center + Vector3.UP * 5, center + Vector3.DOWN * 5)
	var hit := island.get_world_3d().direct_space_state.intersect_ray(ray)
	assert(hit.collider == island.get_node("IslandBody") and hit.position.distance_to(center) < 0.01)
	assert(hit.normal.y > 0.99)
	var structures := island.get_node("Structures")
	assert(structures.get_node("ForestTree").multimesh.instance_count == 5)
	assert(structures.get_node("TallTree").multimesh.instance_count == 2)
	assert(structures.get_node("FallenBranch").multimesh.instance_count == 8)
	assert(world.Harvest.HasStandingTrees(center, 18, 7))
	var faces: PackedVector3Array = island.get_node("IslandMesh").mesh.get_faces()
	assert(not faces.is_empty())
	print("Island center: ", center, ", triangles: ", faces.size() / 3)
	if OS.get_cmdline_user_args().has("capture"):
		world.get_node("WorldLoading").hide()
		world.get_node("EnviromentManager").Start(960, false)
		world.get_node("EnviromentManager").SetFogDistance(terrain.REGION_SIZE * 2)
		var camera := Camera3D.new()
		world.add_child(camera)
		camera.current = true
		camera.fov = 48
		var focus: Vector3 = (center + group.get_child(1).global_position) / 2
		var side: Vector3 = (center - group.get_child(1).global_position).normalized().cross(Vector3.UP)
		for offset in [side * 107 + Vector3.UP * 30, -side * 86 + Vector3.UP * 74]:
			camera.global_position = focus + offset
			camera.look_at(focus)
			for i in 6:
				await RenderingServer.frame_post_draw
			var path := "user://island%s.png" % offset.y
			assert(root.get_texture().get_image().save_png(path) == OK)
	var trees := structures.get_node("ForestTree/StructureCollisions") as StaticBody3D
	var trunk := trees.shape_owner_get_transform(trees.shape_find_owner(0))
	var key := "island:%d:%d:0:0" % [region.x, region.y]
	world.Harvest.ReceiveSnapshot('[{"Batch":"%s","Attempt":0,"Stage":1,"RegrowAt":7200}]' % key)
	assert(not world.Harvest.HasStandingTrees(center, 18, 7))
	var parent := group.get_parent()
	var positions := group.get_children().map(func(n): return n.position)
	group.free()
	for value in [SEED, SEED + 1]:
		terrain.generated_seed = value
		await terrain._install_island_group(region, parent, terrain._start_island_job(region))
		group = parent.get_node("IslandGroup")
		var copy := group.get_child(0) as Node3D
		assert((copy.global_position == center) == (value == SEED))
		assert((faces == copy.get_node("IslandMesh").mesh.get_faces()) == (value == SEED))
		if value == SEED:
			assert(positions == group.get_children().map(func(n): return n.position))
			var body := copy.get_node("Structures/ForestTree/StructureCollisions") as StaticBody3D
			assert(trunk == body.shape_owner_get_transform(body.shape_find_owner(0)))
			assert(not world.Harvest.HasStandingTrees(center, 18, 7))
			world.Harvest.Advance(7200)
			assert(world.Harvest.HasStandingTrees(center, 18, 7))
		group.free()
	terrain.generated_seed = SEED
	await _check_island_queue(terrain, region, parent)
	# Shutting down the world must join even a job whose installer has not run.
	terrain._start_island_job(region)
	world.free()
	print("FloatingIslandTests: all checks passed.")
	quit()


func _check_island_queue(terrain, region: Vector2i, parent: Node3D) -> void:
	# Remove an old root while its job is pending, then request the same coordinates.
	var stale := Node3D.new()
	terrain.add_child(stale)
	terrain._biome_nodes[region] = stale
	var cancelled = terrain._start_island_job(region)
	var replacement = terrain._start_island_job(region)
	stale.free()
	terrain._biome_nodes[region] = parent
	await terrain._install_island_group(region, null, cancelled)
	assert(not parent.has_node("IslandGroup"))
	# Force a yield even if the worker has already finished.
	terrain.island_install_budget_ms = 0.1
	terrain._island_frame = Engine.get_process_frames()
	terrain._island_spent_us = 100
	var start := Engine.get_process_frames()
	await terrain._install_island_group(region, parent, replacement)
	assert(Engine.get_process_frames() > start)
	assert(parent.has_node("IslandGroup/Island_0/Structures/FallenBranch"))
	assert(terrain._island_tasks.is_empty() and terrain._island_queue.is_empty())


func _check_seam(a, b) -> void:
	var space: PhysicsDirectSpaceState3D = a.get_world_3d().direct_space_state
	var axis: Vector3 = (b.global_position - a.global_position).normalized()
	var joint: Vector3 = a.global_position + Vector3(a.seam.x, 0, a.seam.y)
	assert(joint.distance_to(b.global_position + Vector3(b.seam.x, 0, b.seam.y)) < 0.001)
	var lateral := axis.cross(Vector3.UP)
	for lane in [-0.6, 0.0, 0.6]:
		var p: Vector3 = joint + lateral * lane * a.seam_width
		for i in range(-10, 11):
			var q := p + axis * (i * 0.2 + 0.01)
			var hit := space.intersect_ray(PhysicsRayQueryParameters3D.create(q + Vector3.UP, q + Vector3.DOWN))
			assert(not hit.is_empty() and hit.normal.y > 0.9, "Gap or steep slope across fused island")
		var under := space.intersect_ray(PhysicsRayQueryParameters3D.create(p - Vector3.UP * 15 + axis * 0.02, p + axis * 0.02))
		assert(not under.is_empty() and under.position.y < p.y - 1, "Missing rocky underside")
