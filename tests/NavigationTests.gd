extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var floor_body := StaticBody3D.new()
	floor_body.add_child(_box(Vector3(32, 1, 32)))
	floor_body.position.y = -0.5
	world.add_child(floor_body)
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	world.get_node("Players").add_child(player)
	player.global_position = Vector3(0, 1, 6)
	var enemy = preload("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn").instantiate()
	# This test needs a pursuing agent even when the scene defaults to neutral.
	enemy.get_node("EnemyCombatAIComponent").Aggression = 2
	enemy.position = Vector3(0, 1, -6)
	world.get_node("Enemies").add_child(enemy)
	var map: RID = world.get_world_3d().navigation_map
	var start := Vector3(0, 0, -6)
	var end := Vector3(0, 0, 6)
	for i in 25:
		await physics_frame
	var direct := NavigationServer3D.map_get_path(map, start, end, true)
	print("Initial path: ", direct)
	assert(not direct.is_empty() and direct[-1].distance_to(end) < 0.6)
	var console := player.get_node("GameConsole/%CommandInput") as LineEdit
	var navigation := world.get_node("WorldNavigation")
	assert(not navigation.has_node("NavigationOverlay"))
	console.text_submitted.emit("shownavigation on")
	var overlay := navigation.get_node("NavigationOverlay")
	assert(overlay.get_child_count() > 1)
	var wall := CharacterBody3D.new()
	wall.add_child(_box(Vector3(6, 3, 0.5)))
	wall.position.y = 1.5
	world.get_node("Buildings").add_child(wall)
	for i in 40:
		await physics_frame
	var detour := NavigationServer3D.map_get_path(map, start, end, true)
	print("Detour: ", detour)
	await process_frame
	assert(overlay.get_node("Paths").mesh.get_surface_count() == 2)
	if "--capture" in OS.get_cmdline_user_args():
		world.get_node("WorldLoading").hide()
		var cam := Camera3D.new()
		world.add_child(cam)
		cam.position = Vector3(0, 15, 0)
		cam.rotation.x = -PI / 2
		cam.make_current()
		await RenderingServer.frame_post_draw
		await RenderingServer.frame_post_draw
		print("Agent path: ", enemy.get_node("NavigationAgent3D").get_current_navigation_path())
		root.get_texture().get_image().save_png("user://nav.png")
	console.text_submitted.emit("shownavigation off")
	assert(not navigation.has_node("NavigationOverlay"))
	assert(detour.size() > 2 and detour[-1].distance_to(end) < 0.6)
	var max_x := 0.0
	for i in 320:
		await physics_frame
		max_x = maxf(max_x, absf(enemy.global_position.x))
		if enemy.global_position.z > 4:
			break
	print("Enemy position: ", enemy.global_position, " max lateral distance: ", max_x)
	assert(max_x > 3.4 and enemy.global_position.z > 4, "Enemy must round the wall")
	wall.queue_free()
	for i in 40:
		await physics_frame
	var restored := NavigationServer3D.map_get_path(map, start, end, true)
	print("Restored path: ", restored)
	assert(restored == direct)
	var revision := NavigationServer3D.map_get_iteration_id(map)
	for i in 45:
		await physics_frame
	assert(NavigationServer3D.map_get_iteration_id(map) == revision, "Idle geometry must not rebake")
	player.queue_free()
	enemy.queue_free()
	for i in 30:
		await physics_frame
	assert(NavigationServer3D.map_get_regions(map).is_empty(), "Unused tiles must unload")
	var low := await _seam_path(world, map, 0.375)
	var high := await _seam_path(world, map, 0.875)
	assert(not low.is_empty() and low[-1].x > 1.9)
	assert(not high.is_empty() and high[-1].x > 1.9)
	for point in low:
		assert(absf(point.z + 5) < 0.2, "Unnecessary detour at tile seam")
	assert(high.size() >= 3 and high[1].z > -1, "High step must require a detour")
	print("NavigationTests: all checks passed.")
	quit()


func _seam_path(world: Node, map: RID, rise: float) -> PackedVector3Array:
	# The walkable edge slopes toward a perfectly aligned alternative crossing.
	# Godot tests the endpoints, not just the gap where the agent crosses.
	var regions: Array[NavigationRegion3D] = []
	for side in [-1, 1]:
		var region := NavigationRegion3D.new()
		var mesh := NavigationMesh.new()
		mesh.cell_size = NavigationServer3D.map_get_cell_size(map)
		mesh.cell_height = NavigationServer3D.map_get_cell_height(map)
		var h := rise if side == 1 else 0.0
		var x: float = side * 8
		mesh.vertices = PackedVector3Array([
			Vector3(0, h, -8), Vector3(x, h, -8), Vector3(x, 0, 0),
			Vector3.ZERO, Vector3(x, 0, 8), Vector3(0, 0, 8)])
		mesh.add_polygon([0, 1, 2, 3] if side == 1 else [3, 2, 1, 0])
		mesh.add_polygon([3, 2, 4, 5] if side == 1 else [5, 4, 2, 3])
		region.navigation_mesh = mesh
		world.add_child(region)
		regions.append(region)
	for i in 4:
		await physics_frame
	var path := NavigationServer3D.map_get_path(map, Vector3(-2, 0, -5), Vector3(2, rise * 0.625, -5), true)
	print("Seam path: ", path)
	for region in regions:
		region.queue_free()
	await physics_frame
	await physics_frame
	return path


func _box(size: Vector3) -> CollisionShape3D:
	var node := CollisionShape3D.new()
	var shape := BoxShape3D.new()
	shape.size = size
	node.shape = shape
	return node
