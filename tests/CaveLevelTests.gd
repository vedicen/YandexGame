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
	manager.DebugGraph = false
	var generator = world.get_node("TerrainGenerator")
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(SEED)
	assert(await generator.terrain_generated)
	assert(manager.MaxLevels == 3 and is_equal_approx(manager.NextLevelChance, 0.8))
	manager.NextLevelChance = 1.0
	var cave = manager.CreateCave(Vector2i.ZERO, Vector3.ZERO, SEED, 0)
	while manager.HasPendingCaves():
		await process_frame
	var starts: PackedInt32Array = cave.GetLevelStarts()
	var paths: Array = cave.GetPaths()
	print("Level starts: ", starts, " edges: ", paths.size())
	assert(starts.size() == 3 and starts[0] == 0)
	var sample: Vector3 = paths[starts[2]][-1]
	var locale := TranslationServer.get_locale()
	TranslationServer.set_locale("en")
	assert(generator.debug_biome_name(sample) in ["Cave · Earth", "Cave · Iron", "Cave · Deep"])
	TranslationServer.set_locale(locale)
	for level in 3:
		var first := starts[level]
		var last := starts[level + 1] if level < 2 else paths.size()
		assert(last > first + 1)
		var center_y: float = paths[first][-1].y
		if level > 0:
			assert(paths.slice(starts[level - 1], first).any(func(path): return path[-1] == paths[first][0]))
			assert(is_equal_approx(paths[starts[level - 1]][-1].y - center_y, manager.LevelDepth))
			for point in paths[first]:
				assert(manager.ContainsTunnel(point))
		for i in range(first + 1, last):
			for point in paths[i]:
				assert(absf(point.y - center_y) < manager.LevelDepth * 0.3)
	var mixed := 0
	var deep := 0
	for node in cave.get_children():
		if not node is MeshInstance3D or not node.mesh:
			continue
		var arrays: Array = node.mesh.surface_get_arrays(0)
		var positions: PackedVector3Array = arrays[Mesh.ARRAY_VERTEX]
		var colors: PackedColorArray = arrays[Mesh.ARRAY_COLOR]
		for i in positions.size():
			var color := colors[i]
			var y := positions[i].y
			if absf(y - paths[0][-1].y) < 3 and color.r > 0.1 and color.g > 0.1:
				mixed += 1
			if color.b > 0.1:
				assert(y < paths[starts[1]][-1].y - manager.LevelDepth * 0.35)
				deep += 1
	print("Mixed first-level vertices: ", mixed, " deep vertices: ", deep)
	assert(mixed > 0 and deep > 0)
	assert(cave.has_node("IronOre/StructureCollisions"))
	assert(preload("res://inventory/items/iron_ore.tres").Model.can_instantiate())
	manager.UnloadRegion(Vector2i.ZERO)
	manager.NextLevelChance = 0
	# Only the test cave gets ceiling flint. Keep the saved biome assets intact.
	var ceiling := CaveHarvest.new()
	ceiling.Structure = preload("res://scenes/harvest/Flint.tscn")
	ceiling.Surface = 2 # Placement.Ceiling
	ceiling.Chance = 1.0
	for i in manager.CaveBiomes.size():
		var biome: CaveBiom = manager.CaveBiomes[i].duplicate()
		biome.generated_structures = [ceiling]
		manager.CaveBiomes[i] = biome
	var single = manager.CreateCave(Vector2i.ZERO, Vector3.ZERO, SEED, 0)
	while manager.HasPendingCaves():
		await process_frame
	assert(single.GetLevelStarts().size() == 1)
	assert(single.GetPaths() == paths.slice(0, starts[1]))
	await physics_frame
	await RenderingServer.frame_post_draw
	var flint := single.get_node("Flint") as MultiMeshInstance3D
	assert(flint.multimesh.instance_count > 0)
	for i in flint.multimesh.instance_count:
		var pose := flint.multimesh.get_instance_transform(i)
		assert(pose.basis.y.normalized().y < -0.55)
		var p := flint.to_global(pose.origin)
		var ray := PhysicsRayQueryParameters3D.create(p + Vector3.DOWN * 0.3, p + Vector3.UP * 0.3, 1)
		var hit: Dictionary = world.get_world_3d().direct_space_state.intersect_ray(ray)
		assert(not hit.is_empty() and hit.collider.name == "CaveCollision")
	print("Ceiling harvests: ", flint.multimesh.instance_count)
	print("CaveLevelTests: all checks passed.")
	quit()
