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
	var first_region_maps: Dictionary = generator._create_region_maps(
		12345, generator._get_region_world_origin(Vector2i(1, 2)), [],
		generator.create_surface(first_noise), generator.temperature_noise_scale,
		generator.humidity_noise_scale
	)
	var same_world_region_maps: Dictionary = generator._create_region_maps(
		12345, generator._get_region_world_origin(Vector2i(1, 2)), [],
		generator.create_surface(repeated_noise), generator.temperature_noise_scale,
		generator.humidity_noise_scale
	)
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
