extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var generator = world.get_node("TerrainGenerator")
	var coast := Vector3.ZERO
	for seed_value in [1538972647, 1825654350, 1843288680]:
		var surface = generator.create_surface(generator.create_seeded_noise(seed_value, generator.terrain_noise_scale))
		assert(is_equal_approx(surface.HeightAt(0, 0), 10.0))
		var wet := 0
		for x in range(-4096, 4096, 64):
			for z in range(-4096, 4096, 64):
				if surface.HeightAt(x, z) < 0:
					wet += 1
					if abs(x) < 3500 and abs(z) < 3500 and surface.HeightAt(x + 32, z) > 0:
						coast = Vector3(x, 0, z)
		var ratio := float(wet) / (128 * 128)
		print("Ocean fraction: ", seed_value, " = ", ratio)
		assert(absf(ratio - (1.0 - generator.land_ratio)) < 0.01)
	assert(coast != Vector3.ZERO)
	_check_high_shore(generator)
	generator.set_view_distance_chunks(1)
	generator.generate_terrain(1843288680, coast)
	assert(await generator.terrain_generated)
	for entrance in world.get_node("CaveManager").GetEntrances():
		assert(generator._surface.HeightAt(entrance.x, entrance.z) > 0)
	assert(is_nan(generator.get_spawn_surface(coast).x))
	_check_biomes(generator, coast)
	var count := 0
	var flint_count := 0
	# The dummy renderer keeps the instance count but not MultiMesh transforms.
	var rendered := RenderingServer.get_current_rendering_method() != "dummy" and DisplayServer.get_name() != "headless"
	for region in generator._biome_nodes.values():
		var flint := region.get_node_or_null("StructureBatch_4_0") as MultiMeshInstance3D
		if flint:
			assert(flint.has_node("PickupHarvestBatch"))
			assert(flint.material_override == preload("res://matetials/FlintMaterial.tres"))
			flint_count += flint.multimesh.instance_count
			for i in flint.multimesh.instance_count if rendered else 0:
				var p := flint.to_global(flint.multimesh.get_instance_transform(i).origin)
				assert(generator.terrain.data.get_height(p) > generator.sea_level)
				assert(generator.terrain.data.get_control_base_id(p) == 4)
		var water := region.get_node_or_null("Ocean") as MultiMeshInstance3D
		var tiles := {}
		var expected := 0
		var instances: int = water.multimesh.instance_count if water else 0
		count += instances
		if water:
			assert(water.multimesh.mesh.size == Vector2(16, 16))
			for i in instances if rendered else 0:
				var pos := water.multimesh.get_instance_transform(i).origin
				assert(pos.y == 0)
				var tile := Vector2i(int(pos.x - 8), int(pos.z - 8))
				assert(not tiles.has(tile))
				tiles[tile] = true
		for x in range(0, 256, 16):
			for z in range(0, 256, 16):
				var below := false
				for dx in 17:
					for dz in 17:
						if generator._surface.HeightAt(region.position.x + x + dx, region.position.z + z + dz) < 0:
							below = true
							break
					if below:
						break
				if below:
					expected += 1
				if rendered:
					assert(tiles.has(Vector2i(x, z)) == below)
		assert(expected == instances)
	assert(count > 0 and count < 9 * 256)
	assert(flint_count > 0)
	print("Beach flint: ", flint_count)
	print("Ocean tiles: ", count)
	generator._unload_distant_regions(Vector2i(32, 32))
	await process_frame
	assert(generator.terrain.find_children("Ocean", "MultiMeshInstance3D", true, false).is_empty())
	print("OceanTests: all checks passed.")
	quit()


func _check_high_shore(generator) -> void:
	# Isolate the coast profile from hills and compare the same shoreline at
	# two elevations. Both must reach full height away from the water.
	var noise: FastNoiseLite = generator.create_seeded_noise(1843288680, 0.0005)
	noise.frequency = 0.0
	var hills: float = generator.hill_height
	var mountains: float = generator.mountain_height
	var offset: float = generator.land_height_offset
	generator.hill_height = 0
	generator.mountain_height = 0
	generator.land_height_offset = 10
	var low = generator.create_surface(noise)
	generator.land_height_offset = 100
	var high = generator.create_surface(noise)
	generator.hill_height = hills
	generator.mountain_height = mountains
	generator.land_height_offset = offset
	var compared := 0
	var steepest := 0.0
	for z in range(-4000, 4000, 128):
		var previous: float = high.HeightAt(-4000, z)
		for x in range(-3999, 4000):
			var h: float = high.HeightAt(x, z)
			steepest = maxf(steepest, absf(h - previous))
			previous = h
			if x % 32 != 0:
				continue
			var l: float = low.HeightAt(x, z)
			assert((l < 0) == (h < 0))
			if l > 9.99 and h > 10 and h < 50:
				compared += 1
	assert(compared > 0 and steepest < 1.0)
	print("High coast: ", compared, " extended samples, steepest 1 m step: ", steepest)


func _check_biomes(generator, coast: Vector3) -> void:
	var data: Terrain3DData = generator.terrain.data
	var reference: Image = generator.biome_resources[0].surface_texture.get_image()
	for biome: TerrainBiome in generator.biome_resources:
		var image := biome.surface_texture.get_image()
		assert(image.get_size() == reference.get_size())
		assert(image.get_format() == reference.get_format())
		assert(image.has_mipmaps() == reference.has_mipmaps(), biome.resource_name)
	var crossing := coast
	while data.get_height(crossing) < 0:
		crossing.x += 1
		assert(crossing.x <= coast.x + 32)
	for dx in range(-15, 15):
		var id := data.get_control_base_id(crossing + Vector3.RIGHT * dx)
		assert(generator.biome_resources[id].biome == TerrainBiome.Biome.BEACH)
	var totals := [0, 0, 0]
	var blended := 0
	for region in generator._biome_nodes.values():
		for x in range(0, 256, 8):
			for z in range(0, 256, 8):
				var p: Vector3 = region.position + Vector3(x, 0, z)
				var biome: TerrainBiome = generator.biome_resources[data.get_control_base_id(p)]
				var blend := data.get_control_blend(p)
				if blend > 0.0:
					var overlay := data.get_control_overlay_id(p)
					assert(overlay != data.get_control_base_id(p))
					if overlay == generator._caves.EntranceTextureId:
						# Cave rims can fully cover the underlying terrain.
						assert(blend <= 1.0 and biome.zone != TerrainBiome.Zone.OCEAN)
					else:
						assert(blend <= 0.5)
						blended += 1
				totals[biome.zone] += 1
				if biome.zone != TerrainBiome.Zone.BEACH:
					assert((data.get_height(p) < 0) == (biome.zone == TerrainBiome.Zone.OCEAN))
				if x == 0 and z % 64 == 0:
					assert(generator._surface.ZoneAt(p.x, p.z) == biome.zone)
	assert(not totals.has(0))
	assert(blended > 0 and blended < 9 * 32 * 32)
	print("Blended samples: ", blended)
	print("Land / ocean / beach samples: ", totals)
