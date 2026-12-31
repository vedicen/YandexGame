extends SceneTree

const SEED := 1843288680


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	var generator := world.get_node("TerrainGenerator")
	var surface = generator.create_surface(generator.create_seeded_noise(SEED, generator.terrain_noise_scale))
	var steepest := 0.0
	for cell: Vector2i in [Vector2i(-7,-4), Vector2i(-1,-4), Vector2i(0,-2), Vector2i(4,-1), Vector2i(-1,3)]:
		var trail: PackedVector3Array = surface.RouteInCell(cell, false)
		assert(trail.size() > 2 and trail[0].y > 150 and trail[-1].y <= 48)
		for i in range(1, trail.size()):
			var a := trail[i-1]
			var b := trail[i]
			var lateral := (b-a).cross(Vector3.UP).normalized()
			for j in 24:
				for side: int in [-1, 0, 1]:
					var p := a.lerp(b, j / 24.0) + lateral * side
					var x := floori(p.x)
					var z := floori(p.z)
					var h: float = surface.HeightAt(x, z)
					var east: float = surface.HeightAt(x+1, z)
					var south: float = surface.HeightAt(x, z+1)
					var corner: float = surface.HeightAt(x+1, z+1)
					# Worst of both triangle diagonals across a two-metre corridor.
					var dx := maxf(absf(east-h), absf(corner-south))
					var dz := maxf(absf(south-h), absf(corner-east))
					steepest = maxf(steepest, Vector2(dx,dz).length())
					assert(steepest < 1.0, "Too steep at %s: %s" % [p, steepest])
		var river: PackedVector3Array = surface.RouteInCell(cell, true)
		assert(river.size() >= 8 and river[-1].y == surface.SeaLevel)
		for i in range(1, river.size()):
			assert(river[i].y <= river[i-1].y)
			var last: float = INF
			for j in 10:
				var p := river[i-1].lerp(river[i], j / 10.0)
				var level: float = surface.RiverLevelAt(p.x, p.z)
				assert(is_finite(level) and level <= last + 0.001)
				assert(surface.HeightAt(p.x, p.z) < level, "Dry river bed at %s" % p)
				last = level
	print("Maximum trail angle: ", rad_to_deg(atan(steepest)))
	if "walk" in OS.get_cmdline_user_args():
		root.add_child(world)
		current_scene = world
		await _walk(generator, surface.RouteInCell(Vector2i(-7,-4), false))
	world.free()
	print("MountainRoutesTests: all checks passed.")
	quit()


func _walk(generator: Node, path: PackedVector3Array) -> void:
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(SEED, path[-1] + Vector3.UP * 2)
	assert(await generator.terrain_generated)
	var walker := CharacterBody3D.new()
	var shape := CollisionShape3D.new()
	var capsule := CapsuleShape3D.new()
	capsule.radius = 0.44921875
	capsule.height = 1.75
	shape.shape = capsule
	walker.add_child(shape)
	walker.floor_max_angle = deg_to_rad(45)
	walker.position = path[-1] + Vector3.UP * 1.2
	current_scene.add_child(walker)
	assert(generator.set_collision_target(walker))
	for frame in 5: await physics_frame
	for index in range(path.size()-2, -1, -1):
		var budget := Engine.physics_ticks_per_second * 6
		while true:
			await physics_frame
			var delta := path[index] - walker.position
			delta.y = 0
			if delta.length() < 0.4: break
			budget -= 1
			assert(budget > 0, "Climb blocked at %s, target %s" % [walker.position,path[index]])
			walker.velocity = delta.normalized() * 6 + Vector3.DOWN * 0.5
			walker.move_and_slide()
	assert(absf(walker.position.y - path[0].y) < 1.5)
	print("Summit reached without jumping: ", walker.position)
