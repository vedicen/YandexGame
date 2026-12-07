extends SceneTree


func _initialize() -> void:
	var base_scene := load("res://scenes/base_scene.tscn") as PackedScene
	assert(base_scene != null, "BaseScene must load.")

	var base := base_scene.instantiate()
	assert(base.get_node_or_null("TerrainGenerator") != null,
		"BaseScene must contain TerrainGenerator.")
	assert(base.get_node_or_null("WorldLoading") != null,
		"BaseScene must contain WorldLoading.")
	assert(base.get_node_or_null("MultiplayerSpawner") == null,
		"Players must not be automatically replicated before terrain generation.")

	var generator_script := load("res://scenes/TerrainWorldGenerator.gd") as GDScript
	assert(generator_script != null, "Terrain generator script must load.")
	assert(not generator_script.source_code.contains("res://demo/"),
		"Runtime terrain generation must not depend on demo resources.")
	var generator = generator_script.new()
	var first_noise: FastNoiseLite = generator.create_seeded_noise(12345)
	var repeated_noise: FastNoiseLite = generator.create_seeded_noise(12345)
	var different_noise: FastNoiseLite = generator.create_seeded_noise(54321)
	var sample := Vector2(123.0, -456.0)
	assert(is_equal_approx(
		first_noise.get_noise_2dv(sample),
		repeated_noise.get_noise_2dv(sample)),
		"The same seed must produce the same terrain noise.")
	assert(not is_equal_approx(
		first_noise.get_noise_2dv(sample),
		different_noise.get_noise_2dv(sample)),
		"Different seeds must produce different terrain noise.")

	generator.free()
	base.free()
	print("TerrainWorldGeneratorTests: all checks passed.")
	quit()
