extends Node

signal terrain_generated(success: bool)

var terrain: Terrain3D
var generated_seed: int
@onready var loading_screen: CanvasLayer = get_node("../WorldLoading")
@onready var progress_bar: ProgressBar = get_node("../WorldLoading/Center/Panel/Content/Progress")
@onready var status_label: Label = get_node("../WorldLoading/Center/Panel/Content/Status")

func _log(message: String) -> void:
	print("[TerrainGeneration][%d ms] %s" % [Time.get_ticks_msec(), message])


func generate_terrain(seed: int) -> void:
	_log("Requested seed=%d; existing=%s" % [seed, str(terrain != null)])
	if terrain != null:
		var same_seed := generated_seed == seed
		_log("Terrain already exists; same_seed=%s" % str(same_seed))
		await get_tree().process_frame
		terrain_generated.emit(same_seed)
		return

	loading_screen.show()
	_set_progress(0, "Создание Terrain3D...")
	_log("Creating a runtime Terrain3D instance; no demo scenes/resources are loaded.")
	await get_tree().process_frame
	terrain = Terrain3D.new()
	if terrain == null:
		_log("ERROR: Terrain3D.new() returned null.")
		_finish_generation(false)
		return
	_log("Terrain3D.new() succeeded.")
	terrain.name = "Terrain3D"
	terrain.data_directory = ""
	terrain.free_editor_textures = false
	terrain.region_size = Terrain3D.SIZE_1024
	terrain.collision_mode = Terrain3DCollision.DYNAMIC_GAME
	terrain.collision_target = get_node_or_null("../Players")
	terrain.tessellation_level = 3
	terrain.mesh_size = 96
	terrain.cull_margin = 450.0
	add_child(terrain)
	_log("Terrain3D node added to the active BaseScene.")
	_log("Reading Terrain3D material.")
	var terrain_material := terrain.material
	_log("Reading Terrain3D assets.")
	var terrain_assets := terrain.assets
	if terrain_material == null or terrain_assets == null:
		_log("ERROR: Terrain3D default material/assets are unavailable.")
		terrain.free()
		terrain = null
		_finish_generation(false)
		return
	_log("Terrain3D default material/assets are available.")
	_configure_runtime_assets(terrain_material, terrain_assets)
	_log("Runtime texture assets configured.")

	var noise := create_seeded_noise(seed)
	_set_progress(25, "Генерация карты высот...")
	await get_tree().process_frame
	_log("Generating heightmap: seed=%d, size=2048x2048." % seed)
	var heightmap := noise.get_image(2048, 2048, false, false, false)
	heightmap.convert(Image.FORMAT_RF)
	_log("Heightmap generated: size=%dx%d, format=%s." % [
		heightmap.get_width(), heightmap.get_height(), str(heightmap.get_format())
	])
	_set_progress(65, "Применение рельефа...")
	await get_tree().process_frame
	_log("Importing heightmap into Terrain3D.")
	terrain.data.import_images([heightmap, null, null], Vector3(-1024, 0, -1024), 0.0, 150.0)
	_log("Heightmap imported into Terrain3D.")

	generated_seed = seed
	_log("Generation complete: seed=%d." % seed)
	_finish_generation(true)


func _configure_runtime_assets(material: Terrain3DMaterial, assets: Terrain3DAssets) -> void:
	_log("Configuring terrain material.")
	material.world_background = Terrain3DMaterial.NONE
	material.auto_shader_enabled = true
	material.set_shader_param("auto_slope", 10.0)
	material.set_shader_param("blend_sharpness", 0.975)
	_log("Terrain material configured.")
	assets.set_texture_asset(0, _create_solid_texture_asset("Grass", Color(0.24, 0.36, 0.19)))
	_log("Grass terrain texture registered.")
	assets.set_texture_asset(1, _create_solid_texture_asset("Dirt", Color(0.38, 0.29, 0.19)))
	_log("Dirt terrain texture registered.")


func _create_solid_texture_asset(asset_name: String, color: Color) -> Terrain3DTextureAsset:
	var image := Image.create(4, 4, false, Image.FORMAT_RGBA8)
	image.fill(color)
	var texture_asset := Terrain3DTextureAsset.new()
	texture_asset.name = asset_name
	texture_asset.albedo_texture = ImageTexture.create_from_image(image)
	_log("Created runtime texture asset: %s." % asset_name)
	return texture_asset


func create_seeded_noise(seed: int) -> FastNoiseLite:
	var noise := FastNoiseLite.new()
	noise.seed = seed
	noise.frequency = 0.0005
	return noise


func _set_progress(value: float, message: String) -> void:
	progress_bar.value = value
	status_label.text = message


func _finish_generation(success: bool) -> void:
	_log("Finishing generation: success=%s." % str(success))
	if success:
		progress_bar.value = 100
		status_label.text = "Мир готов"
	else:
		status_label.text = "Не удалось создать мир. Подробности в журнале."
	terrain_generated.emit(success)
	await get_tree().create_timer(0.6).timeout
	loading_screen.hide()


func get_height_at(position: Vector3) -> float:
	if terrain == null:
		push_error("Terrain has not been generated yet.")
		return 0.0
	return terrain.data.get_height(position)
