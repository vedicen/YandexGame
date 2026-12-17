extends SceneTree

const SEED := 1538972647

func _initialize() -> void:
	_run.call_deferred()

func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var manager = world.get_node("CaveManager")
	manager.Km2PerCave = 0
	manager.NextLevelChance = 1.0
	manager.DebugGraph = false
	manager.LargeCaves = true
	manager.LoopChance = 1.0
	manager.RoomChance = 1.0
	var generator = world.get_node("TerrainGenerator")
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(SEED)
	assert(await generator.terrain_generated)
	var cave = manager.CreateCave(Vector2i.ZERO, Vector3.ZERO, SEED, 0)
	while manager.HasPendingCaves():
		await process_frame
	var starts: PackedInt32Array = cave.GetLevelStarts()
	assert(starts.size() == 3)
	var paths: Array = cave.GetPaths()
	var player := preload("res://entity/Player/player.tscn").instantiate()
	var body := CharacterBody3D.new()
	body.add_child(player.get_node("CollisionShape3D").duplicate())
	player.free()
	world.add_child(body)
	for index in starts:
		var path: PackedVector3Array = paths[index]
		var foot := path[-2]
		assert(is_equal_approx(foot.y, path[-1].y) and foot.distance_to(path[-1]) >= 6)
		body.position = foot.move_toward(path[-1], 5) + Vector3.UP * (1.1 - manager.TunnelRadius)
		body.velocity = Vector3.ZERO
		# Walk from the landing back up the final metres without jumping.
		var target := foot
		for i in range(path.size() - 3, -1, -1):
			target = path[i]
			if target.y >= foot.y + 4:
				break
		target = foot.move_toward(target, 7)
		for frame in 340:
			await physics_frame
			var offset := (target - body.position).slide(Vector3.UP)
			if offset.length() < 0.3:
				break
			body.velocity = offset.normalized() * 4 + Vector3.UP * (body.velocity.y - 0.16)
			body.move_and_slide()
		print("Ascent ", index, ": ", body.position, " target ", target)
		assert((target - body.position).slide(Vector3.UP).length() < 0.3)
		assert(body.position.y > foot.y + 0.5)
		if index == 0:
			continue
		var length := 0.0
		for i in range(1, path.size()):
			length += path[i].distance_to(path[i - 1])
		var chord := path[1].distance_to(foot)
		var slope_length := length - path[0].distance_to(path[1]) - foot.distance_to(path[-1])
		print("Connector length: ", length, " m, curved slope: ", slope_length, " m, chord: ", chord)
		assert(slope_length > chord + 0.5)
		assert(slope_length <= (path[1].y - foot.y) / sin(deg_to_rad(32.0)) + 0.01)
		# Follow the bends all the way to the upper landing with the player capsule.
		var next := path.size() - 3
		while next > 1 and path[next].y < foot.y + 4:
			next -= 1
		for frame in 1300:
			await physics_frame
			var offset := (path[next] - body.position).slide(Vector3.UP)
			if offset.length() < 0.55:
				next -= 1
				if next == 0:
					break
				continue
			body.velocity = offset.normalized() * 4 + Vector3.UP * (body.velocity.y - 0.16)
			body.move_and_slide()
		print("Upper landing ", index, ": ", body.position, " target ", path[1])
		assert(next == 0 and body.position.y > path[1].y - manager.TunnelRadius)
	print("CaveAscentTests: all checks passed.")
	quit()
