extends SceneTree


func _initialize() -> void:
	var base_scene := load("res://scenes/base_scene.tscn") as PackedScene
	assert(base_scene != null, "BaseScene must load.")

	var base := base_scene.instantiate()
	assert(base.get_node_or_null("TerrainGenerator") != null,
		"BaseScene must contain TerrainGenerator.")
	assert(base.get_node_or_null("WorldLoading") != null,
		"BaseScene must contain WorldLoading.")
	assert(base.get_node_or_null("PlayerSpawner") is MultiplayerSpawner,
		"Players must use MultiplayerSpawner for consistent property synchronization.")

	var generator_script := load("res://scenes/world gen/TerrainWorldGenerator.gd") as GDScript
	assert(generator_script != null, "Terrain generator script must load.")
	assert(not generator_script.source_code.contains("res://demo/"),
		"Runtime terrain generation must not depend on demo resources.")
	assert(not generator_script.source_code.contains('get_node_or_null("../Players")'),
		"Terrain collision must not target the stationary Players container.")
	assert(generator_script.source_code.contains("func set_collision_target("),
		"Terrain generator must expose dynamic collision target binding.")
	assert(generator_script.source_code.contains("func _generate_region("),
		"Terrain generator must create individual terrain regions.")
	assert(generator_script.source_code.contains("func _stream_around("),
		"Terrain generator must stream regions around the local player.")
	assert(generator_script.source_code.contains("func _unload_distant_regions("),
		"Terrain generator must unload distant regions to bound memory use.")
	assert(generator_script.source_code.contains("REGION_RETRY_DELAY_MSEC"),
		"Failed region generation must be rate-limited instead of retried every frame.")
	var generator = generator_script.new()
	assert(generator._get_structure_count_for_region(1.0, Vector2i.ZERO, 0) == 1,
		"Density 1 must create one structure in each matching region.")
	assert(generator._get_structure_count_for_region(10.0, Vector2i.ZERO, 0) == 10,
		"Integer density must create that many structures in a matching region.")
	assert(generator._get_structure_count_for_region(1.25, Vector2i.ZERO, 0) >= 1 and \
		generator._get_structure_count_for_region(1.25, Vector2i.ZERO, 0) <= 2,
		"Arbitrary fractional density must create its integer part plus an optional instance.")
	assert(generator._get_structure_count_for_region(6000.0, Vector2i.ZERO, 0) == 6000,
		"Large arbitrary density must not collapse to the same count as density 1.")
	var sparse_region_count := 0
	for region_x in range(1000):
		sparse_region_count += generator._get_structure_count_for_region(
			0.1, Vector2i(region_x, 0), 0
		)
	assert(sparse_region_count > 50 and sparse_region_count < 150,
		"Fractional density must distribute structures across regions at the requested rate.")
	assert(generator_script.source_code.contains("terrain.data.import_images("),
		"Regions must use Terrain3D's native image import and region-map generation.")
	assert(generator._get_region_world_origin(Vector2i(-2, 1)) == Vector2i(-512, 256))
	for center in [Vector2i.ZERO, Vector2i(-4, 9)]:
		var locations: Array[Vector2i] = generator._get_regions_in_radius(center, 2)
		assert(locations.size() == 25 and locations[0] == center)
		assert(locations[1] == center + Vector2i.LEFT)
		for i in range(1, locations.size()):
			assert(locations[i].distance_squared_to(center) >= locations[i - 1].distance_squared_to(center))
	var first_noise: FastNoiseLite = generator.create_seeded_noise(12345, generator.terrain_noise_scale)
	var repeated_noise: FastNoiseLite = generator.create_seeded_noise(12345, generator.terrain_noise_scale)
	var different_noise: FastNoiseLite = generator.create_seeded_noise(54321, generator.terrain_noise_scale)
	var sample := Vector2(123.0, -456.0)
	assert(is_equal_approx(
		first_noise.get_noise_2dv(sample),
		repeated_noise.get_noise_2dv(sample)),
		"The same seed must produce the same terrain noise.")
	var adjacent_origin_a: Vector2i = generator._get_region_world_origin(Vector2i(-1, 0))
	var adjacent_origin_b: Vector2i = generator._get_region_world_origin(Vector2i.ZERO)
	var continuous_sample_a := first_noise.get_noise_2d(adjacent_origin_a.x + 256, 50.0)
	var continuous_sample_b := first_noise.get_noise_2d(adjacent_origin_b.x, 50.0)
	assert(is_equal_approx(continuous_sample_a, continuous_sample_b),
		"Adjacent terrain regions must use continuous seeded noise coordinates.")
	# The same local region and seed must produce the same maps on every generation.
	var origin: Vector2i = generator._get_region_world_origin(Vector2i(1, 2))
	var first_surface = generator.create_surface(first_noise)
	_check_mountains(generator, first_noise, first_surface)
	_check_merge(generator, first_surface)
	var second_surface = generator.create_surface(repeated_noise)
	var first_map = generator.BiomeMap.new()
	var second_map = generator.BiomeMap.new()
	generator.biome_resources = base.get_node("TerrainGenerator").biome_resources
	var merged: int = generator._biome_builder(first_map, 12345, first_surface).call()
	assert(merged > 0 and generator._biome_builder(second_map, 12345, second_surface).call() == merged)
	# Padded maps on opposite sides of x=0 must agree on every overlapping sample.
	var zones := PackedByteArray()
	zones.resize(268 * 268)
	var west: PackedByteArray = first_map.RegionIds(Vector2i(-262, -6), 268, zones)
	var east: PackedByteArray = second_map.RegionIds(Vector2i(-6, -6), 268, zones)
	for z in 268:
		assert(west.slice(z * 268 + 256, (z + 1) * 268) == east.slice(z * 268, z * 268 + 12))
	var first_region_maps: Dictionary = generator._create_region_maps(origin, first_surface, first_map)
	var same_world_region_maps: Dictionary = generator._create_region_maps(origin, second_surface, second_map)
	assert(first_region_maps.controlmap.get_data() == same_world_region_maps.controlmap.get_data())
	assert(first_region_maps.heightmap.get_data() == same_world_region_maps.heightmap.get_data(),
		"The same seed and world region must generate identical terrain maps.")
	var adjacent_origin_z_a: Vector2i = generator._get_region_world_origin(Vector2i(0, -1))
	var adjacent_origin_z_b: Vector2i = generator._get_region_world_origin(Vector2i.ZERO)
	continuous_sample_a = first_noise.get_noise_2d(50.0, adjacent_origin_z_a.y + 256)
	continuous_sample_b = first_noise.get_noise_2d(50.0, adjacent_origin_z_b.y)
	assert(is_equal_approx(continuous_sample_a, continuous_sample_b),
		"Adjacent terrain regions must use continuous seeded noise coordinates on both axes.")
	assert(not is_equal_approx(
		first_noise.get_noise_2dv(sample),
		different_noise.get_noise_2dv(sample)),
		"Different seeds must produce different terrain noise.")

	generator.free()
	base.free()
	print("TerrainWorldGeneratorTests: all checks passed.")
	quit()


func _check_mountains(generator, noise: FastNoiseLite, surface) -> void:
	var height: float = generator.mountain_height
	generator.mountain_height = 0
	var baseline = generator.create_surface(noise)
	generator.mountain_height = height
	var any := Vector2(0, 1)
	var map = generator.BiomeMap.new()
	map.AddBiome(0, 0, any, any, any)
	map.AddBiome(1, 0, any, any, Vector2(0.7, 1))
	map.Build(surface, noise, noise, 16, 0)
	var peak := 0.0
	var point := Vector2i.ZERO
	for z in range(-4096, 4096, 128):
		for x in range(-4096, 4096, 128):
			var erosion: float = surface.ErosionAt(x, z)
			var original: float = baseline.HeightAt(x, z)
			var added: float = surface.HeightAt(x, z) - original
			assert(erosion >= 0 and erosion <= 1)
			assert(map.BiomeAt(x, z, 0) == int(erosion >= 0.7))
			# The outer slopes of river valleys blend back over 14 metres.
			if original <= generator.sea_level or (erosion <= generator.mountain_threshold and not surface.OnRoute(x, z, 14)):
				assert(added == 0.0)
			if added > peak:
				peak = added
				point = Vector2i(x, z)
	assert(peak > 150 and peak <= height)
	var left: PackedFloat32Array = surface.RegionHeights(point - Vector2i(16, 0), 17)
	var right: PackedFloat32Array = surface.RegionHeights(point, 17)
	for z in 17:
		assert(left[z * 17 + 16] == right[z * 17])
	print("Mountain uplift: ", peak, " m at ", point)


func _check_merge(generator, surface) -> void:
	# Two neighbouring 4x4 cells in the protected inland spawn area. Each
	# touches biome 2 on three sides and the other small patch on just one.
	var noise: FastNoiseLite = generator.create_seeded_noise(12345, 0.013)
	var map = generator.BiomeMap.new()
	var any := Vector2(0, 1)
	map.AddBiome(2, 0, any, any, any)
	for id in 2:
		var t := (noise.get_noise_2d(6 - 4 * id, 2) + 1.0) * 0.5
		map.AddBiome(id, 0, Vector2(t - 0.00001, t + 0.00001), any, any)
	map.AddBiome(3, 1, any, any, any)
	map.AddBiome(4, 2, any, any, any)
	for area in [0, 16, 17]:
		map.Build(surface, noise, noise, 16, area)
		assert(map.BiomeAt(2, 2, 0) == (1 if area <= 16 else 2))
		assert(map.BiomeAt(6, 2, 0) == (0 if area <= 16 else 2))
		assert(map.BiomeAt(2, 2, 1) == 3 and map.BiomeAt(2, 2, 2) == 4)
