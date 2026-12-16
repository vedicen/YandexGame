extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	var cave = world.get_node("CaveManager")
	cave.Km2PerCave = 0
	cave.DebugGraph = false
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(1538972647)
	var success: bool = await generator.terrain_generated
	assert(success)
	var base_y: float = generator.get_height_at(Vector3.ZERO)
	var instance: Node3D = cave.CreateCave(Vector2i.ZERO, Vector3.ZERO, 1538972647, 0)
	while cave.HasPendingCaves():
		await process_frame
	var camera := Camera3D.new()
	world.add_child(camera)
	camera.add_to_group("animated_entities")
	camera.position = Vector3(5, base_y + 2, 0)
	generator.set_collision_target(camera)
	for i in 6:
		await physics_frame
	var space := camera.get_world_3d().direct_space_state
	var missing := 0
	for x in range(-40, 41):
		for z in range(-40, 41):
			var point := Vector3(x * 0.2 + 0.07, base_y + 3, z * 0.2 + 0.05)
			var ray := PhysicsRayQueryParameters3D.create(point, point + Vector3.DOWN * 16, 1)
			var hit := space.intersect_ray(ray)
			if hit.is_empty():
				if missing < 5:
					print("Missing ground: ", point)
				missing += 1
	print("Missing ground samples: ", missing)
	assert(missing == 0)
	var saved := Vector3(5.269587, -48.266174, -0.14759517)
	assert(cave.IsBelowEntrance(saved))
	assert(not cave.IsBelowEntrance(Vector3(0, base_y - 3, -4)), "Preserve valid underground saves.")
	var descent := PhysicsRayQueryParameters3D.create(Vector3.UP * (base_y + 2), Vector3.UP * (base_y - 8), 1)
	var floor_hit := space.intersect_ray(descent)
	assert(not floor_hit.is_empty() and floor_hit.position.y < base_y - 1, "Entrance must stay open.")

	var player := preload("res://entity/Player/player.tscn").instantiate()
	var body := CharacterBody3D.new()
	body.add_child(player.get_node("CollisionShape3D").duplicate())
	player.free()
	body.position = Vector3(saved.x, base_y + 3, saved.z)
	world.add_child(body)
	for i in 75:
		await physics_frame
		body.velocity = Vector3.DOWN * 6
		body.move_and_slide()
	var ground: float = generator.get_height_at(body.position)
	print("Player capsule at ", body.position, " ground=", ground, " on floor=", body.is_on_floor())
	assert(body.is_on_floor() and absf(body.position.y - ground - 1) < 0.1)
	var map := camera.get_world_3d().navigation_map
	var route := NavigationServer3D.map_get_path(map, Vector3(0, base_y, 6), Vector3(0, base_y - 5, -4), true)
	print("Cave route: ", route)
	assert(not route.is_empty() and route[-1].y < base_y - 3, "Route must descend through the entrance")
	var wall := Vector3(12, 0, 10)
	wall.y = generator.get_height_at(wall)
	# Cave triangles used to exhaust the shape query before surface obstacles.
	assert(NavigationServer3D.map_get_closest_point(map, wall).distance_to(wall) < 0.4)
	var batch := StaticBody3D.new()
	batch.add_to_group("navigation_trunks")
	world.add_child(batch)
	var tree := preload("res://scenes/biomes/forest/forest_tree.tscn").instantiate()
	var trunk := tree.get_node("CollisionShape3D") as CollisionShape3D
	var bases: Array[Vector3] = []
	for x in range(4, 29, 5):
		for z in range(14, 30, 5):
			var base := Vector3(x, 0, z)
			base.y = generator.get_height_at(base)
			bases.append(base)
			var owner := batch.create_shape_owner(batch)
			batch.shape_owner_set_transform(owner, trunk.transform.translated(base))
			batch.shape_owner_add_shape(owner, trunk.shape)
	tree.free()
	assert(world.SpawnBuilding(preload("res://entity/buildings/StoneWall.tscn"), wall, 0.4))
	for i in 55:
		await physics_frame
	var closest := NavigationServer3D.map_get_closest_point(map, wall)
	print("Wall clearance: ", (closest - wall).slide(Vector3.UP).length())
	assert((closest - wall).slide(Vector3.UP).length() > 0.5)
	for base in bases:
		var distance := NavigationServer3D.map_get_closest_point(map, base).distance_to(base)
		assert(distance > 1 and distance < 4, "Missing trunk or ground at %s" % base)
	print("Trunks above cave checked: ", bases.size())
	for chunk in instance.get_children():
		if chunk is MeshInstance3D and chunk.mesh:
			assert(_count_overlaps(chunk, generator.terrain) == 0)
	world.queue_free()
	await process_frame
	print("CaveEntranceTests: all checks passed.")
	quit()


func _count_overlaps(mesh: MeshInstance3D, terrain: Terrain3D) -> int:
	var faces := mesh.mesh.get_faces()
	var spacing := terrain.vertex_spacing
	var overlaps := 0
	for i in range(0, faces.size(), 3):
		var center := mesh.to_global((faces[i] + faces[i+1] + faces[i+2]) / 3.0)
		if absf(center.x) > 8 or absf(center.z) > 8:
			continue
		var cell := (center / spacing).floor() * spacing
		var local := center - cell
		var side := Vector3.RIGHT if local.x > local.z else Vector3.BACK
		if not terrain.data.get_control_hole(cell) and not terrain.data.get_control_hole(cell + side * spacing) \
				and not terrain.data.get_control_hole(cell + Vector3(1, 0, 1) * spacing):
			# A tunnel under an intact slope is not a duplicate surface triangle.
			var height := terrain.data.get_height(center)
			if is_finite(height) and absf(center.y - height) < 0.01:
				overlaps += 1
	return overlaps
