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

	var generator_script := load("res://scenes/TerrainWorldGenerator.gd") as GDScript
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
	assert(generator_script.source_code.contains("func _rebase_region_window("),
		"Terrain generator must rebase the finite Terrain3D region window.")
	assert(generator_script.source_code.contains("signal world_rebased("),
		"Terrain region rebases must be synchronized across multiplayer peers.")
	assert(generator_script.source_code.contains("func set_world_region_offset("),
		"Terrain generator must restore the world-space seed offset from saves.")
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
	assert(generator_script.source_code.contains("region_location.x * REGION_SIZE"),
		"Imported heightmaps must be placed at their corresponding Terrain3D region origins.")
	assert(generator_script.source_code.contains("\t\t150.0\n\t)"),
		"Every streamed region must use the same height scale.")
	var first_noise: FastNoiseLite = generator.create_seeded_noise(12345)
	var repeated_noise: FastNoiseLite = generator.create_seeded_noise(12345)
	var different_noise: FastNoiseLite = generator.create_seeded_noise(54321)
	generator._world_region_offset = Vector2i(12, -7)
	assert(generator._get_world_region_location(Vector2i(-12, 7)) == Vector2i.ZERO,
		"Rebased local coordinates must map back to their original world region.")
	assert(generator._get_region_noise_offset(Vector2i(-12, 7)) == Vector3(256, 256, 0),
		"Rebased regions must preserve the world-space noise offset.")
	generator._world_region_offset = Vector2i.ZERO
	var sample := Vector2(123.0, -456.0)
	assert(is_equal_approx(
		first_noise.get_noise_2dv(sample),
		repeated_noise.get_noise_2dv(sample)),
		"The same seed must produce the same terrain noise.")
	var adjacent_offset_a: Vector3 = generator._get_region_noise_offset(Vector2i(-1, 0))
	var adjacent_offset_b: Vector3 = generator._get_region_noise_offset(Vector2i(0, 0))
	first_noise.offset = adjacent_offset_a
	var continuous_sample_a := first_noise.get_noise_2d(256.0, 50.0)
	first_noise.offset = adjacent_offset_b
	var continuous_sample_b := first_noise.get_noise_2d(0.0, 50.0)
	assert(is_equal_approx(continuous_sample_a, continuous_sample_b),
		"Adjacent terrain regions must use continuous seeded noise coordinates.")
	var adjacent_offset_z_a: Vector3 = generator._get_region_noise_offset(Vector2i(0, -1))
	var adjacent_offset_z_b: Vector3 = generator._get_region_noise_offset(Vector2i(0, 0))
	first_noise.offset = adjacent_offset_z_a
	continuous_sample_a = first_noise.get_noise_2d(50.0, 256.0)
	first_noise.offset = adjacent_offset_z_b
	continuous_sample_b = first_noise.get_noise_2d(50.0, 0.0)
	assert(is_equal_approx(continuous_sample_a, continuous_sample_b),
		"Adjacent terrain regions must use continuous seeded noise coordinates on both axes.")
	first_noise.offset = Vector3.ZERO
	assert(not is_equal_approx(
		first_noise.get_noise_2dv(sample),
		different_noise.get_noise_2dv(sample)),
		"Different seeds must produce different terrain noise.")

	generator.free()
	base.free()
	print("TerrainWorldGeneratorTests: all checks passed.")
	quit()
