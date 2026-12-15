extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	generator.generate_terrain(1538972647)
	var success: bool = await generator.terrain_generated
	assert(success)
	var camera := Camera3D.new()
	world.add_child(camera)
	camera.position = Vector3(5, 2, 0)
	generator.set_collision_target(camera)
	for i in 6:
		await physics_frame
	var space := camera.get_world_3d().direct_space_state
	var missing := 0
	for x in range(-40, 41):
		for z in range(-40, 41):
			var point := Vector3(x * 0.2 + 0.07, 3, z * 0.2 + 0.05)
			var ray := PhysicsRayQueryParameters3D.create(point, point + Vector3.DOWN * 16, 1)
			var hit := space.intersect_ray(ray)
			if hit.is_empty():
				if missing < 5:
					print("Missing ground: ", point)
				missing += 1
	print("Missing ground samples: ", missing)
	assert(missing == 0)
	var cave = world.get_node("CaveManager")
	var saved := Vector3(5.269587, -48.266174, -0.14759517)
	assert(cave.IsBelowEntrance(saved))
	assert(not cave.IsBelowEntrance(Vector3(0, -3, -4)), "Preserve valid underground saves.")
	var descent := PhysicsRayQueryParameters3D.create(Vector3.UP * 2, Vector3.DOWN * 8, 1)
	var floor_hit := space.intersect_ray(descent)
	assert(not floor_hit.is_empty() and floor_hit.position.y < -1, "Entrance must stay open.")

	var player := preload("res://entity/Player/player.tscn").instantiate()
	var body := CharacterBody3D.new()
	body.add_child(player.get_node("CollisionShape3D").duplicate())
	player.free()
	body.position = Vector3(saved.x, 3, saved.z)
	world.add_child(body)
	for i in 75:
		await physics_frame
		body.velocity = Vector3.DOWN * 6
		body.move_and_slide()
	var ground: float = generator.get_height_at(body.position)
	print("Player capsule at ", body.position, " ground=", ground, " on floor=", body.is_on_floor())
	assert(body.is_on_floor() and absf(body.position.y - ground - 1) < 0.1)
	assert(_count_overlaps(cave.get_node("Cave"), generator.terrain) == 0)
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
		if center.y < -0.5 or absf(center.x) > 8 or absf(center.z) > 8:
			continue
		var cell := (center / spacing).floor() * spacing
		var local := center - cell
		var side := Vector3.RIGHT if local.x > local.z else Vector3.BACK
		if not terrain.data.get_control_hole(cell) and not terrain.data.get_control_hole(cell + side * spacing) \
				and not terrain.data.get_control_hole(cell + Vector3(1, 0, 1) * spacing):
			overlaps += 1
	print("Cave faces over intact terrain: ", overlaps)
	return overlaps
