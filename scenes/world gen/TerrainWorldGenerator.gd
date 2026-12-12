extends Node

signal terrain_generated(success: bool)
signal terrain_region_requested(region_location: Vector2i)
signal remote_terrain_region_generated(peer_id: int, region_location: Vector2i, height_data: PackedByteArray, control_data: PackedByteArray)

const REGION_SIZE := Terrain3D.SIZE_256
const INITIAL_REGION_RADIUS := 1
var stream_region_radius := 10
var unload_region_radius := 11
const STREAM_CHECK_INTERVAL := 0.25
const REGION_RETRY_DELAY_MSEC := 5000
const TEMPERATURE_NOISE_SEED_OFFSET := 104729
const REGION_WORKER_COUNT := 3
const MIN_CAVE_HOLE_RADIUS := 3.0
const CAVE_HOLE_STEP := 1.0
const CAVE_TRANSITION_OVERLAP := 1.5
@export var biome_resources: Array[BiomeRes] = []
@export_group("Noise Scale")
@export_range(0.00001, 0.01, 0.00001, "or_greater") var terrain_noise_scale := 0.0005
@export_range(0.00001, 0.01, 0.00001, "or_greater") var temperature_noise_scale := 0.0005
@export_range(0.00001, 0.01, 0.00001, "or_greater") var humidity_noise_scale := 0.0005



var terrain: Terrain3D
var generated_seed: int
var _terrain_noise: FastNoiseLite
var _temperature_noise: FastNoiseLite
var _humidity_noise: FastNoiseLite
var _biome_nodes: Dictionary = {}
var _hidden_behind_regions: Dictionary = {}
var _collision_target: Node3D
var _streaming := false
var _view_distance_changed_while_streaming := false
var _view_distance_revision := 0
var _stream_check_elapsed := 0.0
var _region_retry_after: Dictionary = {}
var _host_chunk_streaming_enabled := false
var _remote_requested_regions: Dictionary = {}
@onready var loading_screen: CanvasLayer = get_node("../WorldLoading")
@onready var progress_bar: ProgressBar = get_node("../WorldLoading/Center/Panel/Content/Progress")
@onready var status_label: Label = get_node("../WorldLoading/Center/Panel/Content/Status")


func _process(delta: float) -> void:
	if terrain == null or not is_instance_valid(_collision_target):
		return

	_stream_check_elapsed += delta
	if _stream_check_elapsed < STREAM_CHECK_INTERVAL:
		return
	_stream_check_elapsed = 0.0
	_update_behind_camera_regions()

	var center := _get_target_region_location()
	_stream_around(center)


func _log(message: String) -> void:
	print("[TerrainGeneration][%d ms] %s" % [Time.get_ticks_msec(), message])


func generate_terrain(seed: int) -> void:
	_log("Requested seed=%d; existing=%s" % [seed, str(terrain != null)])
	if terrain != null:
		var same_seed := generated_seed == seed
		_log("Terrain already exists; same_seed=%s" % str(same_seed))
		if same_seed:
			_create_cave_hole()
			_generate_cave(seed)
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
	# Keep Terrain3D's region grid aligned with generated height/control maps.
	terrain.region_size = REGION_SIZE
	terrain.collision_mode = Terrain3DCollision.DYNAMIC_GAME
	terrain.collision_radius = 96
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

	_terrain_noise = create_seeded_noise(seed, terrain_noise_scale)
	_temperature_noise = create_seeded_noise(seed + TEMPERATURE_NOISE_SEED_OFFSET, temperature_noise_scale)
	_humidity_noise = create_seeded_noise(seed + TEMPERATURE_NOISE_SEED_OFFSET * 2, humidity_noise_scale)
	generated_seed = seed
	var initial_regions := _get_regions_in_radius(Vector2i.ZERO, INITIAL_REGION_RADIUS)
	var initial_failures: Array[Vector2i] = await _generate_region_batch(initial_regions)
	if not initial_failures.is_empty():
		_log("ERROR: Initial terrain region generation failed at %s." % str(initial_failures))
		_finish_generation(false)
		return

	_log("Initial terrain regions generated: count=%d, seed=%d." % [
		initial_regions.size(), seed
	])
	_create_cave_hole()
	_generate_cave(seed)
	_finish_generation(true)


func _generate_cave(seed: int) -> void:
	var cave_manager := get_parent().get_node_or_null("CaveManager")
	if cave_manager == null:
		return
	# Сид пещеры должен следовать за сидом мира, чтобы при загрузке
	# сохранения геометрия пещеры совпадала с исходным миром.
	cave_manager.set("Seed", seed)
	var entrance: Vector3 = cave_manager.global_position
	entrance.y = terrain.data.get_height(entrance)
	var hole_boundary := _get_cave_hole_boundary(entrance)
	cave_manager.call("SetTerrainHoleBoundary", hole_boundary)
	cave_manager.call("GenerateCave", entrance)


func _get_cave_hole_boundary(center: Vector3) -> Array[Vector3]:
	# Recreate the exact 1 m lattice written by _create_cave_hole and return
	# only hole samples adjacent to at least one uncut sample.
	var hole_samples: Dictionary = {}
	var hole_radius := _get_cave_hole_radius()
	var radius_cells := ceili(hole_radius / CAVE_HOLE_STEP)
	for x in range(-radius_cells, radius_cells + 1):
		for z in range(-radius_cells, radius_cells + 1):
			if Vector2(x, z).length_squared() * CAVE_HOLE_STEP * CAVE_HOLE_STEP <= hole_radius * hole_radius:
				hole_samples[Vector2i(x, z)] = true

	var boundary_corners: Dictionary = {}
	for sample: Vector2i in hole_samples:
		var x2 := sample.x * 2
		var z2 := sample.y * 2
		# Each masked sample is a 1 m square. Keep its exposed square corners,
		# not the centers of the boundary samples, to preserve the stepped edge.
		if not hole_samples.has(sample + Vector2i.UP):
			boundary_corners[Vector2i(x2 - 1, z2 - 1)] = true
			boundary_corners[Vector2i(x2 + 1, z2 - 1)] = true
		if not hole_samples.has(sample + Vector2i.RIGHT):
			boundary_corners[Vector2i(x2 + 1, z2 - 1)] = true
			boundary_corners[Vector2i(x2 + 1, z2 + 1)] = true
		if not hole_samples.has(sample + Vector2i.DOWN):
			boundary_corners[Vector2i(x2 + 1, z2 + 1)] = true
			boundary_corners[Vector2i(x2 - 1, z2 + 1)] = true
		if not hole_samples.has(sample + Vector2i.LEFT):
			boundary_corners[Vector2i(x2 - 1, z2 + 1)] = true
			boundary_corners[Vector2i(x2 - 1, z2 - 1)] = true

	var ordered_corners: Array[Vector2i] = []
	for corner: Vector2i in boundary_corners:
		ordered_corners.append(corner)
	ordered_corners.sort_custom(func(a: Vector2i, b: Vector2i) -> bool:
		return atan2(float(a.y), float(a.x)) < atan2(float(b.y), float(b.x))
	)
	var boundary: Array[Vector3] = []
	for corner: Vector2i in ordered_corners:
		var point := center + Vector3(
			float(corner.x) * CAVE_HOLE_STEP * 0.5,
			0.0,
			float(corner.y) * CAVE_HOLE_STEP * 0.5
		)
		# Terrain3D can drop neighboring clipmap triangles around hole vertices.
		# Extend the apron onto intact terrain to hide that LOD-dependent edge.
		var outward := Vector2(point.x - center.x, point.z - center.z).normalized()
		point.x += outward.x * CAVE_TRANSITION_OVERLAP
		point.z += outward.y * CAVE_TRANSITION_OVERLAP
		point.y = terrain.data.get_height(point)
		boundary.append(point)
	return boundary


func _get_cave_hole_radius() -> float:
	var cave_manager := get_parent().get_node_or_null("CaveManager")
	if cave_manager == null:
		return MIN_CAVE_HOLE_RADIUS

	var tunnel_radius := float(cave_manager.get("TunnelRadius"))
	var mouth_offset := float(cave_manager.get("HoleRadius"))
	var descent_angle := deg_to_rad(float(cave_manager.get("DescentAngle")))
	var sine := maxf(sin(descent_angle), 0.01)
	# The terrain hole must contain the tunnel's full intersection ellipse.
	var ellipse_radius := tunnel_radius / sine
	var farthest_opening_point := absf(ellipse_radius - mouth_offset) + ellipse_radius
	# Extra half-cell ensures the quantized outer edge fully clears that opening.
	var clearance_radius := ceilf(farthest_opening_point + CAVE_HOLE_STEP * 0.5)
	return maxf(MIN_CAVE_HOLE_RADIUS, clearance_radius)


func _create_cave_hole() -> void:
	if terrain == null or terrain.data == null:
		push_error("Cannot create cave hole: Terrain3D data is unavailable.")
		return

	var cave_manager := get_parent().get_node_or_null("CaveManager") as Node3D
	var center := cave_manager.global_position if cave_manager != null else Vector3.ZERO
	center.y = terrain.data.get_height(center)
	var points_set := 0
	var hole_radius := _get_cave_hole_radius()
	var radius_cells := ceili(hole_radius / CAVE_HOLE_STEP)
	for x in range(-radius_cells, radius_cells + 1):
		for z in range(-radius_cells, radius_cells + 1):
			if Vector2(x, z).length_squared() * CAVE_HOLE_STEP * CAVE_HOLE_STEP > hole_radius * hole_radius:
				continue
			var point := center + Vector3(x * CAVE_HOLE_STEP, 0.0, z * CAVE_HOLE_STEP)
			terrain.data.set_control_hole(point, true)
			points_set += 1

	terrain.data.update_maps(Terrain3DRegion.TYPE_MAX, true, false)
	_log("Cave hole applied at %s, radius=%s, points=%d, verified=%s." % [
		str(center), str(hole_radius), points_set,
		str(terrain.data.get_control_hole(center))
	])


func set_collision_target(target: Node3D) -> bool:
	if terrain == null:
		_log("ERROR: Cannot set collision target before terrain generation.")
		return false
	if target == null or not is_instance_valid(target):
		_log("ERROR: Cannot set collision target to an invalid node.")
		return false

	_collision_target = target
	terrain.clipmap_target = target
	terrain.collision_target = target
	_log("Collision target set: node=%s, position=%s, radius=%d." % [
		str(target.get_path()), str(target.global_position), terrain.collision_radius
	])
	var center := _get_target_region_location()
	_stream_around(center)
	return true


func set_view_distance_chunks(chunks: int) -> void:
	var new_radius := clampi(chunks, 1, 16)
	if new_radius == stream_region_radius:
		return
	stream_region_radius = new_radius
	unload_region_radius = stream_region_radius
	_view_distance_revision += 1
	_log("View distance applied: setting=%d, region_radius=%d." % [chunks, stream_region_radius])
	if terrain != null and is_instance_valid(_collision_target):
		var center := _get_target_region_location()
		_unload_distant_regions(center)
		if _streaming:
			_view_distance_changed_while_streaming = true
			return
		_stream_around(center)


func get_region_location_for_world_position(position: Vector3) -> Vector2i:
	return terrain.data.get_region_location(position)


func set_host_chunk_streaming_enabled(enabled: bool) -> void:
	_host_chunk_streaming_enabled = enabled
	if enabled and is_instance_valid(_collision_target):
		_stream_around(_get_target_region_location())


func generate_remote_region_for_peer(peer_id: int, region_location: Vector2i) -> void:
	if terrain == null or _terrain_noise == null:
		return
	var worker := Thread.new()
	var error := worker.start(_create_region_maps.bind(
		generated_seed, region_location * REGION_SIZE, _get_biome_climate_config(),
		terrain_noise_scale, temperature_noise_scale, humidity_noise_scale
	))
	if error != OK:
		return
	while worker.is_alive():
		await get_tree().process_frame
	var maps: Dictionary = worker.wait_to_finish()
	var heightmap: Image = maps.get("heightmap")
	var control_map: Image = maps.get("controlmap")
	if heightmap == null or control_map == null:
		return
	remote_terrain_region_generated.emit(
		peer_id, region_location,
		heightmap.get_data().compress(FileAccess.COMPRESSION_DEFLATE),
		control_map.get_data().compress(FileAccess.COMPRESSION_DEFLATE)
	)


func import_remote_region(
	region_location: Vector2i,
	height_data: PackedByteArray,
	control_data: PackedByteArray
) -> void:
	if not _remote_requested_regions.has(region_location):
		return
	_remote_requested_regions.erase(region_location)
	var expected_bytes := REGION_SIZE * REGION_SIZE * 4
	var height_bytes := height_data.decompress(expected_bytes, FileAccess.COMPRESSION_DEFLATE)
	var control_bytes := control_data.decompress(expected_bytes, FileAccess.COMPRESSION_DEFLATE)
	if height_bytes.size() != expected_bytes or control_bytes.size() != expected_bytes:
		return
	var heightmap := Image.create_from_data(REGION_SIZE, REGION_SIZE, false, Image.FORMAT_RF, height_bytes)
	var control_map := Image.create_from_data(REGION_SIZE, REGION_SIZE, false, Image.FORMAT_RF, control_bytes)
	_import_region_maps(region_location, {
		"heightmap": heightmap,
		"controlmap": control_map
	})


func reject_remote_region(region_location: Vector2i) -> void:
	_remote_requested_regions.erase(region_location)


func _get_target_region_location() -> Vector2i:
	return terrain.data.get_region_location(_collision_target.global_position)


func _generate_region(region_location: Vector2i) -> bool:
	if _has_active_region(region_location):
		return true

	if _terrain_noise == null:
		_log("ERROR: Cannot generate region before seeded noise is initialized.")
		return false

	var worker := Thread.new()
	var start_error := worker.start(_create_region_maps.bind(
		generated_seed,
		_get_region_world_origin(region_location),
		_get_biome_climate_config(),
		terrain_noise_scale, temperature_noise_scale, humidity_noise_scale
	))
	if start_error != OK:
		return false
	while worker.is_alive():
		await get_tree().process_frame
	var region_maps: Dictionary = worker.wait_to_finish()
	var heightmap: Image = region_maps.get("heightmap")
	var control_map: Image = region_maps.get("controlmap")
	if heightmap == null or control_map == null:
		return false
	var region_origin := Vector3(
		region_location.x * REGION_SIZE,
		0,
		region_location.y * REGION_SIZE
	)
	terrain.data.import_images(
		[heightmap, control_map, null],
		region_origin,
		0.0,
		150.0
	)
	await _generate_region_biome(region_location, region_origin)

	var added := _has_active_region(region_location)
	_log("Region generated: location=%s, imported=%s, loaded=%d." % [
		str(region_location), str(added), terrain.data.get_region_count()
	])
	return added


func _generate_region_batch(locations: Array[Vector2i], respect_view_distance := true) -> Array[Vector2i]:
	var failures: Array[Vector2i] = []
	var climate_config := _get_biome_climate_config()
	var request_revision := _view_distance_revision
	for batch_start in range(0, locations.size(), REGION_WORKER_COUNT):
		if respect_view_distance and request_revision != _view_distance_revision:
			break
		var jobs: Array[Dictionary] = []
		for i in range(batch_start, mini(batch_start + REGION_WORKER_COUNT, locations.size())):
			var location := locations[i]
			if _has_active_region(location) or _hidden_behind_regions.has(location):
				continue
			var thread := Thread.new()
			var error := thread.start(_create_region_maps.bind(
				generated_seed, _get_region_world_origin(location), climate_config,
				terrain_noise_scale, temperature_noise_scale, humidity_noise_scale
			))
			if error != OK:
				failures.append(location)
			else:
				jobs.append({"location": location, "thread": thread})

		var running := true
		while running:
			running = false
			for job in jobs:
				if job.thread.is_alive():
					running = true
					break
			if running:
				await get_tree().process_frame

		for job in jobs:
			var location: Vector2i = job.location
			var maps: Dictionary = job.thread.wait_to_finish()
			var current_center := _get_target_region_location() if is_instance_valid(_collision_target) else Vector2i.ZERO
			var still_in_range: bool = not respect_view_distance or (
				abs(location.x - current_center.x) <= stream_region_radius and
				abs(location.y - current_center.y) <= stream_region_radius
			)
			if still_in_range and not await _import_region_maps(location, maps):
				failures.append(location)
			await get_tree().process_frame
			_set_progress(
				25.0 + 40.0 * float(batch_start + jobs.find(job) + 1) / float(maxi(locations.size(), 1)),
				"Генерация чанков %d/%d..." % [mini(batch_start + jobs.find(job) + 1, locations.size()), locations.size()]
			)
		await get_tree().process_frame
		if respect_view_distance and is_instance_valid(_collision_target):
			_unload_distant_regions(_get_target_region_location())
	return failures


func _import_region_maps(region_location: Vector2i, maps: Dictionary) -> bool:
	var heightmap: Image = maps.get("heightmap")
	var control_map: Image = maps.get("controlmap")
	if heightmap == null or control_map == null:
		return false
	var region_origin := Vector3(region_location.x * REGION_SIZE, 0, region_location.y * REGION_SIZE)
	terrain.data.import_images([heightmap, control_map, null], region_origin, 0.0, 150.0)
	await _generate_region_biome(region_location, region_origin)
	return _has_active_region(region_location)


func _create_region_maps(
	seed: int,
	world_origin: Vector2i,
	climate_config: Array,
	height_scale: float,
	temperature_scale: float,
	humidity_scale: float
) -> Dictionary:
	var height_noise := create_seeded_noise(seed, height_scale)
	var temperature_noise := create_seeded_noise(seed + TEMPERATURE_NOISE_SEED_OFFSET, temperature_scale)
	var humidity_noise := create_seeded_noise(seed + TEMPERATURE_NOISE_SEED_OFFSET * 2, humidity_scale)
	var heightmap := Image.create(REGION_SIZE, REGION_SIZE, false, Image.FORMAT_RF)
	var control_map := Image.create(REGION_SIZE, REGION_SIZE, false, Image.FORMAT_RF)
	var control_bytes := PackedByteArray()
	control_bytes.resize(4)
	for z in range(REGION_SIZE):
		for x in range(REGION_SIZE):
			var world_x := world_origin.x + x
			var world_z := world_origin.y + z
			heightmap.set_pixel(x, z, Color(height_noise.get_noise_2d(world_x, world_z), 0.0, 0.0, 1.0))
			var temperature := (temperature_noise.get_noise_2d(world_x, world_z) + 1.0) * 0.5
			var humidity := (humidity_noise.get_noise_2d(world_x, world_z) + 1.0) * 0.5
			var texture_id := _get_configured_biome_id(temperature, humidity, climate_config)
			control_bytes.encode_u32(0, (texture_id & 0x1f) << 27)
			control_map.set_pixel(x, z, Color(control_bytes.decode_float(0), 0.0, 0.0, 1.0))
	return {"heightmap": heightmap, "controlmap": control_map}


func _get_biome_climate_config() -> Array:
	var config: Array = []
	for biome: BiomeRes in biome_resources:
		if biome == null:
			config.append(null)
		else:
			config.append({"temperature": biome.temperature_range, "humidity": biome.humidity_range})
	return config


func _get_configured_biome_id(temperature: float, humidity: float, config: Array) -> int:
	var selected := 0
	for index in range(config.size()):
		var biome: Variant = config[index]
		if biome == null:
			continue
		if temperature >= biome.temperature.x and temperature <= biome.temperature.y and \
			humidity >= biome.humidity.x and humidity <= biome.humidity.y:
			selected = index
	return selected


func _generate_region_biome(region_location: Vector2i, region_origin: Vector3) -> void:
	if _temperature_noise == null or _biome_nodes.has(region_location):
		return

	var biome_root := Node3D.new()
	biome_root.name = "Biome_%d_%d" % [region_location.x, region_location.y]
	biome_root.position = region_origin
	terrain.add_child(biome_root)
	_biome_nodes[region_location] = biome_root
	var region_seed := int(generated_seed) ^ (region_location.x * 73856093) ^ (region_location.y * 19349663)
	for biome_index in range(biome_resources.size()):
		var biome := biome_resources[biome_index]
		if biome == null:
			continue
		for structure_index in range(biome.generated_structures.size()):
			var definition := biome.generated_structures[structure_index]
			if definition == null or definition.structure == null or definition.density <= 0.0:
				continue
			var source := definition.structure.instantiate()
			if source == null:
				continue
			var mesh := _get_structure_mesh(source)
			var collision_shapes: Array[CollisionShape3D] = []
			if definition.spawn_collisions:
				_collect_collision_shapes(source, source, collision_shapes)
			source.free()
			if mesh == null:
				continue
			var structure_id := biome_index * 1000 + structure_index
			var count := _get_structure_count_for_region(definition.density, region_location, structure_id)
			if count <= 0:
				continue
			var rng := RandomNumberGenerator.new()
			rng.seed = region_seed ^ (structure_id * 83492791)
			var transforms: Array[Transform3D] = []
			for _attempt in range(count):
				if _attempt > 0 and _attempt % 128 == 0:
					await get_tree().process_frame
					if not _is_biome_root_current(region_location, biome_root):
						return
				var x := rng.randf_range(0.0, REGION_SIZE)
				var z := rng.randf_range(0.0, REGION_SIZE)
				var candidate_position := region_origin + Vector3(x, 0.0, z)
				var candidate_region := terrain.data.get_region_location(candidate_position)
				if candidate_region != region_location or \
					terrain.data.get_control_base_id(candidate_position) != biome_index:
					continue
				var ground := terrain.data.get_height(region_origin + Vector3(x, 0, z))
				var scale := rng.randf_range(0.85, 1.15)
				var transform := Transform3D(Basis(Vector3.UP, rng.randf_range(0, TAU)).scaled(Vector3.ONE * scale), Vector3(x, ground, z))
				transforms.append(transform)
			if transforms.is_empty():
				continue
			var multi_mesh := MultiMesh.new()
			multi_mesh.transform_format = MultiMesh.TRANSFORM_3D
			multi_mesh.mesh = mesh
			multi_mesh.instance_count = transforms.size()
			multi_mesh.visible_instance_count = transforms.size()
			multi_mesh.custom_aabb = AABB(Vector3(0, -150, 0), Vector3(REGION_SIZE, 450, REGION_SIZE))
			for i in range(transforms.size()):
				if i > 0 and i % 64 == 0:
					await get_tree().process_frame
					if not _is_biome_root_current(region_location, biome_root):
						return
				multi_mesh.set_instance_transform(i, transforms[i])
				if definition.spawn_collisions:
					_add_structure_collision(biome_root, collision_shapes, transforms[i], i)
			var batch := MultiMeshInstance3D.new()
			batch.name = "StructureBatch_%d_%d" % [biome_index, structure_index]
			batch.multimesh = multi_mesh
			batch.custom_aabb = multi_mesh.custom_aabb
			if _is_biome_root_current(region_location, biome_root):
				biome_root.add_child(batch)
			else:
				return


func _is_biome_root_current(region_location: Vector2i, biome_root) -> bool:
	if not is_instance_valid(biome_root) or biome_root.is_queued_for_deletion():
		return false
	if _biome_nodes.get(region_location) != biome_root or not _has_active_region(region_location):
		return false
	if is_instance_valid(_collision_target):
		var center := _get_target_region_location()
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			return false
	return true


func _get_biome_at(region_location: Vector2i, local_x: float, local_z: float) -> BiomeRes:
	var temperature := (_temperature_noise.get_noise_2d(local_x, local_z) + 1.0) * 0.5
	var humidity := (_humidity_noise.get_noise_2d(local_x, local_z) + 1.0) * 0.5
	return _get_biome_for_climate(temperature, humidity)


func _get_biome_for_climate(temperature: float, humidity: float) -> BiomeRes:
	var selected_biome: BiomeRes
	for biome: BiomeRes in biome_resources:
		if biome != null and temperature >= biome.temperature_range.x and \
			temperature <= biome.temperature_range.y and \
			humidity >= biome.humidity_range.x and humidity <= biome.humidity_range.y:
			selected_biome = biome
	return selected_biome


func _get_structure_count_for_region(
	density: float,
	world_region: Vector2i,
	structure_index: int
) -> int:
	if not is_finite(density) or density <= 0.0:
		return 0

	var count := floori(density)
	var fraction := density - float(count)
	if fraction <= 0.0:
		return count

	# The fractional part is an expected amount spread over matching regions.
	# The result is deterministic in world coordinates, so rebasing does not
	# change which regions contain the extra instance.
	var selection_rng := RandomNumberGenerator.new()
	selection_rng.seed = int(generated_seed) ^ \
		(world_region.x * 73856093) ^ \
		(world_region.y * 19349663) ^ \
		(structure_index * 83492791)
	if selection_rng.randf() < fraction:
		count += 1
	return count


func _get_structure_mesh(root: Node) -> Mesh:
	if root is MeshInstance3D:
		return root.mesh
	if root is CSGShape3D:
		var csg_meshes = root.get_meshes()
		return csg_meshes[1] if csg_meshes.size() > 1 else null
	for child in root.get_children():
		var mesh := _get_structure_mesh(child)
		if mesh != null:
			return mesh
	return null


func _collect_collision_shapes(root: Node, current: Node, output: Array[CollisionShape3D]) -> void:
	if current is CollisionShape3D and current.shape != null:
		output.append(current.duplicate() as CollisionShape3D)
	for child in current.get_children():
		_collect_collision_shapes(root, child, output)


func _add_structure_collision(parent, shapes: Array[CollisionShape3D], instance_transform: Transform3D, instance_index: int) -> void:
	if shapes.is_empty() or not is_instance_valid(parent) or parent.is_queued_for_deletion():
		return
	var body := StaticBody3D.new()
	body.name = "StructureCollision_%d" % instance_index
	body.transform = instance_transform
	parent.add_child(body)
	for source_shape in shapes:
		var shape := source_shape.duplicate() as CollisionShape3D
		body.add_child(shape)
		shape.transform = source_shape.transform


func _has_active_region(region_location: Vector2i) -> bool:
	for region: Terrain3DRegion in terrain.data.get_regions_active():
		if region.location == region_location:
			return true
	return false


func _get_region_world_origin(region_location: Vector2i) -> Vector2i:
	return region_location * REGION_SIZE


func _get_regions_in_radius(center: Vector2i, radius: int) -> Array[Vector2i]:
	var locations: Array[Vector2i] = []
	for x in range(center.x - radius, center.x + radius + 1):
		for z in range(center.y - radius, center.y + radius + 1):
			locations.append(Vector2i(x, z))
	_sort_regions_by_distance(locations, center)
	return locations


func _sort_regions_by_distance(locations: Array[Vector2i], center: Vector2i) -> void:
	locations.sort_custom(func(a: Vector2i, b: Vector2i) -> bool:
		var distance_a := a.distance_squared_to(center)
		var distance_b := b.distance_squared_to(center)
		if distance_a != distance_b:
			return distance_a < distance_b
		if a.x != b.x:
			return a.x < b.x
		return a.y < b.y
	)


func _stream_around(center: Vector2i) -> void:
	if _streaming or terrain == null or _terrain_noise == null:
		return
	_streaming = true

	var nearby_regions := _get_regions_in_radius(center, stream_region_radius)
	var pending_regions: Array[Vector2i] = []
	for region_location in nearby_regions:
		# The slider can change while a large set of regions is being generated.
		# Stop the old request as soon as its remaining locations exceed the new radius.
		if abs(region_location.x - center.x) > stream_region_radius or \
			abs(region_location.y - center.y) > stream_region_radius:
			continue
		if _has_active_region(region_location) or _hidden_behind_regions.has(region_location) or \
			_remote_requested_regions.has(region_location):
			continue
		var retry_after: int = _region_retry_after.get(region_location, 0)
		if Time.get_ticks_msec() >= retry_after:
			pending_regions.append(region_location)
	_sort_regions_by_distance(pending_regions, _get_target_region_location())
	if _host_chunk_streaming_enabled and multiplayer.has_multiplayer_peer() and not multiplayer.is_server():
		for i in range(mini(pending_regions.size(), REGION_WORKER_COUNT)):
			var requested_region := pending_regions[i]
			_remote_requested_regions[requested_region] = true
			terrain_region_requested.emit(requested_region)
		_unload_distant_regions(_get_target_region_location())
		_streaming = false
		return
	var failed_regions := await _generate_region_batch(pending_regions)
	for region_location in pending_regions:
		if failed_regions.has(region_location):
			_log("ERROR: Failed to stream terrain region at %s." % str(region_location))
			_region_retry_after[region_location] = Time.get_ticks_msec() + REGION_RETRY_DELAY_MSEC
		else:
			_region_retry_after.erase(region_location)

	var unload_center := center
	if is_instance_valid(_collision_target):
		unload_center = _get_target_region_location()
	_unload_distant_regions(unload_center)
	_streaming = false
	if _view_distance_changed_while_streaming:
		_view_distance_changed_while_streaming = false
		if is_instance_valid(_collision_target):
			_stream_around(_get_target_region_location())
			return

	if is_instance_valid(_collision_target):
		var current_center := _get_target_region_location()
		if current_center != center:
			_stream_around(current_center)


func _unload_distant_regions(center: Vector2i) -> void:
	var removed_region := false
	for region: Terrain3DRegion in terrain.data.get_regions_active():
		var location: Vector2i = region.location
		if abs(location.x - center.x) > unload_region_radius or \
			abs(location.y - center.y) > unload_region_radius:
			terrain.data.remove_region(region, false)
			removed_region = true
	for region_location in _hidden_behind_regions.keys():
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			var hidden_region: Terrain3DRegion = terrain.data.get_region(region_location)
			if hidden_region != null:
				terrain.data.remove_region(hidden_region, false)
			removed_region = true
			_hidden_behind_regions.erase(region_location)
	for region_location in _region_retry_after.keys():
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			_region_retry_after.erase(region_location)
	for region_location in _remote_requested_regions.keys():
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			_remote_requested_regions.erase(region_location)
	for region_location in _biome_nodes.keys():
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			var biome_root: Node3D = _biome_nodes[region_location]
			biome_root.queue_free()
			_biome_nodes.erase(region_location)

	if removed_region:
		terrain.data.update_maps(Terrain3DRegion.TYPE_MAX, true, false)
		_log("Distant regions unloaded around %s; loaded=%d." % [
			str(center), terrain.data.get_region_count()
		])


func _update_behind_camera_regions() -> void:
	var camera := get_viewport().get_camera_3d()
	if camera == null or terrain == null:
		return
	var camera_forward := -camera.global_transform.basis.z
	var forward := Vector2(camera_forward.x, camera_forward.z).normalized()
	var camera_position := camera.global_position
	var changed := false
	for region: Terrain3DRegion in terrain.data.get_regions_active():
		var location: Vector2i = region.location
		var center := Vector3((location.x + 0.5) * REGION_SIZE, camera_position.y, (location.y + 0.5) * REGION_SIZE)
		var to_region := Vector2(center.x - camera_position.x, center.z - camera_position.z)
		if to_region.length() <= REGION_SIZE * 2.0:
			continue
		if forward.dot(to_region.normalized()) < -0.15:
			terrain.data.set_region_deleted(location, true)
			_hidden_behind_regions[location] = true
			if _biome_nodes.has(location) and is_instance_valid(_biome_nodes[location]):
				_biome_nodes[location].hide()
			changed = true

	for location in _hidden_behind_regions.keys():
		var region_center := Vector3((location.x + 0.5) * REGION_SIZE, camera_position.y, (location.y + 0.5) * REGION_SIZE)
		var to_region := Vector2(region_center.x - camera_position.x, region_center.z - camera_position.z)
		var in_front := to_region.length() <= REGION_SIZE * 2.0 or \
			forward.dot(to_region.normalized()) >= -0.15
		if in_front:
			terrain.data.set_region_deleted(location, false)
			_hidden_behind_regions.erase(location)
			if _biome_nodes.has(location) and is_instance_valid(_biome_nodes[location]):
				_biome_nodes[location].show()
			changed = true
	if changed:
		terrain.data.update_maps(Terrain3DRegion.TYPE_MAX, true, false)


func _restore_all_hidden_regions() -> void:
	if _hidden_behind_regions.is_empty():
		return
	for location in _hidden_behind_regions.keys():
		terrain.data.set_region_deleted(location, false)
		if _biome_nodes.has(location) and is_instance_valid(_biome_nodes[location]):
			_biome_nodes[location].show()
	_hidden_behind_regions.clear()
	terrain.data.update_maps(Terrain3DRegion.TYPE_MAX, true, false)


func _configure_runtime_assets(material: Terrain3DMaterial, assets: Terrain3DAssets) -> void:
	_log("Configuring terrain material.")
	material.world_background = Terrain3DMaterial.NONE
	material.auto_shader_enabled = true
	material.set_shader_param("auto_slope", 10.0)
	material.set_shader_param("blend_sharpness", 0.975)
	_log("Terrain material configured.")
	for texture_id in range(mini(biome_resources.size(), 32)):
		var biome := biome_resources[texture_id]
		if biome != null:
			assets.set_texture_asset(texture_id, _create_texture_asset("%s Surface" % biome.resource_name, biome.surface_texture))


func _create_solid_texture_asset(asset_name: String, color: Color) -> Terrain3DTextureAsset:
	var image := Image.create(4, 4, false, Image.FORMAT_RGBA8)
	image.fill(color)
	var texture_asset := Terrain3DTextureAsset.new()
	texture_asset.name = asset_name
	texture_asset.albedo_texture = ImageTexture.create_from_image(image)
	_log("Created runtime texture asset: %s." % asset_name)
	return texture_asset


func _create_texture_asset(asset_name: String, texture: Texture2D) -> Terrain3DTextureAsset:
	if texture == null:
		return _create_solid_texture_asset(asset_name, Color(0.24, 0.36, 0.19))
	var texture_asset := Terrain3DTextureAsset.new()
	texture_asset.name = asset_name
	texture_asset.albedo_texture = texture
	return texture_asset


func create_seeded_noise(seed: int, noise_scale: float) -> FastNoiseLite:
	var noise := FastNoiseLite.new()
	noise.seed = seed
	noise.frequency = maxf(noise_scale, 0.000001)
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
