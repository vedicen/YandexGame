extends Node

signal terrain_generated(success: bool)
signal terrain_region_requested(region_location: Vector2i)
signal remote_terrain_region_generated(peer_id: int, region_location: Vector2i, height_data: PackedByteArray, control_data: PackedByteArray)

const REGION_SIZE := Terrain3D.SIZE_256
const HALF_GRID := 16
const HEIGHT_SCALE := 150.0
const ContinentalMap := preload("res://scenes/world gen/ContinentalMap.cs")
const BiomeMap := preload("res://scenes/world gen/BiomeMap.cs")
const OceanManager := preload("res://scenes/world gen/OceanManager.cs")
const HarvestSource := preload("res://scenes/harvest/HarvestSource.cs")
const InstanceTemplate := preload("res://scenes/InstanceSource.cs")
const StructureBatch := preload("res://scenes/PhysicalInstanceBatch.cs")
const HarvestTemplate := preload("res://scenes/harvest/BaseHarvest.cs")
const PickupTemplate := preload("res://scenes/harvest/PickupHarvest.cs")
const PickupBatch := preload("res://scenes/harvest/PickupHarvestBatch.cs")
const FloatingIslandGenerator := preload("res://scenes/world gen/floating_island_generator.gd")
const IslandGroupJob := preload("res://scenes/world gen/island_group_job.gd")
const INITIAL_REGION_RADIUS := 1
var stream_region_radius := 10
var unload_region_radius := 11
const STREAM_CHECK_INTERVAL := 0.25
const REGION_RETRY_DELAY_MSEC := 5000
const TEMPERATURE_NOISE_SEED_OFFSET := 104729
const REGION_WORKER_COUNT := 3
@export var biome_resources: Array[TerrainBiome] = []
## Texture transition distance on each side of a biome border (metres).
@export_range(0, 16, 1) var biome_blend_radius := 6
## Merge smaller land patches into the biome sharing the longest border. 0 disables filtering.
@export_range(0, 10000, 1, "suffix:m²") var min_biome_area := 500
@export_group("Noise Scale")
@export_range(0.00001, 0.01, 0.00001, "or_greater") var terrain_noise_scale := 0.0005
@export_range(0.0001, 0.02, 0.0001) var hill_noise_scale := 0.0028
@export_range(0.0, 60.0, 0.5) var hill_height := 18.0
@export_range(0.00001, 0.01, 0.00001, "or_greater") var temperature_noise_scale := 0.0005
@export_range(0.00001, 0.01, 0.00001, "or_greater") var humidity_noise_scale := 0.0005
@export_group("Mountains")
@export_range(0.00001, 0.005, 0.00001) var erosion_noise_scale := 0.00042
@export_range(0.0, 0.99, 0.01) var mountain_threshold := 0.55
@export_range(0.0, 600.0, 1.0, "suffix:m") var mountain_height := 350.0
@export_range(0.0001, 0.01, 0.0001) var ridge_noise_scale := 0.0016
@export_range(0.0, 250.0, 1.0, "suffix:m") var ridge_warp := 85.0
@export_group("Continental Generation")
@export_range(0.00001, 0.005, 0.00001) var continental_noise_scale := 0.00036
@export_range(0.01, 0.99, 0.01) var land_ratio := 0.6
@export_range(0.1, 150.0, 0.1) var land_height_offset := 10.0
@export_range(-150.0, -0.1, 0.1) var ocean_height_offset := -20.0
@export_range(0.001, 0.5, 0.001) var coast_transition := 0.085
## Horizontal metres per metre of elevation above the beach or below the shallows.
@export_range(1.0, 10.0, 0.25) var coast_run_per_meter := 5.0
@export var sea_level := 0.0
@export_group("Floating Islands")
@export var island_biomes: Array[IslandBiom] = [preload("res://scenes/biomes/islands/forest_island.tres")]
## At most one group per 256 m region. Zero disables floating islands.
@export_range(0, 16, 0.1) var island_groups_per_km2 := 1.0
@export var island_group_height := Vector2(40, 160)
@export_range(0, 100, 1, "suffix:m") var island_extra_height := 40.0
@export_range(0, 100, 1, "suffix:%") var island_fusion_chance := 25.0
@export_range(16, 128, 1) var island_resolution := 64
## Shared soft budget; a single mesh upload or physics shape cannot be preempted.
@export_range(0.1, 10, 0.1, "suffix:ms") var island_install_budget_ms := 2.0

var _surface: ContinentalMap
var _ocean := OceanManager.new()
var _river_material := preload("res://scenes/world gen/River.tres")
var _trail_texture := -1
var _foam_regions: Array[Vector2i] = []
var _wave_time := 0.0
var _wave_sources: Dictionary[int, Vector3] = {}
var _wave_events := PackedVector4Array()

var terrain: Terrain3D
# Only map addresses are local. Clipmap vertices, scene nodes and saves stay in world space.
var _window := Vector2i.ZERO
var _collision_anchor: Node3D
var _peer_pages: Dictionary[Vector2i, Terrain3D] = {}
var generated_seed: int
var _biomes: BiomeMap
var _biome_nodes: Dictionary = {}
var _hidden_behind_regions: Dictionary = {}
var _hide_out_of_view := false
var _collision_target: Node3D
var _spawn_anchor: Node3D
@onready var _caves := get_node_or_null("../CaveManager")
@onready var _dungeons := get_node_or_null("../DungeonManager")
var _streaming := false
var _view_distance_changed_while_streaming := false
var _view_distance_revision := 0
var _stream_check_elapsed := 0.0
var _region_retry_after: Dictionary = {}
var _host_chunk_streaming_enabled := false
var _remote_requested_regions: Dictionary = {}
var _region_workers: Array[Thread] = []
var _island_tasks: Array[IslandGroupJob] = []
var _island_queue: Array[IslandGroupJob] = []
var _island_frame := -1
var _island_spent_us := 0
var _region_offsets: Dictionary = {}
var _peer_regions: Dictionary[Vector2i, bool] = {}
@onready var loading_screen: CanvasLayer = get_node("../WorldLoading")
@onready var progress_bar: ProgressBar = get_node("../WorldLoading/Center/Panel/Content/Progress")
@onready var status_label: Label = get_node("../WorldLoading/Center/Panel/Content/Status")


func _process(delta: float) -> void:
	if terrain == null or not is_instance_valid(_collision_target):
		return

	_update_water_contacts(delta)
	_stream_check_elapsed += delta
	if _stream_check_elapsed < STREAM_CHECK_INTERVAL:
		return
	_stream_check_elapsed = 0.0
	_refresh_peer_regions()
	_update_behind_camera_regions()

	var center := _get_target_region_location()
	_center_window(center)
	_stream_around(center)


# Only the part of an upright body capsule cut by sea level displaces water.
func _update_water_contacts(delta: float) -> void:
	_wave_time += delta
	while not _wave_events.is_empty() and _wave_time - _wave_events[0].z > 3.0:
		_wave_events.remove_at(0)
	var sources: Dictionary[int, Vector3] = {}
	var center := _collision_target.global_position
	var contacts := PackedVector4Array()
	for body: Node3D in get_tree().get_nodes_in_group(&"animated_entities"):
		if not body.is_visible_in_tree() or body.global_position.distance_squared_to(center) > 64.0*64.0:
			continue
		var collider := body.get_node_or_null(^"CollisionShape3D") as CollisionShape3D
		if not collider or collider.disabled or not collider.shape is CapsuleShape3D:
			continue
		var capsule := collider.shape as CapsuleShape3D
		var pos := collider.global_position
		var scale_y := collider.global_basis.y.length()
		var offset := absf(pos.y-sea_level) / maxf(scale_y, 0.001)
		if offset >= capsule.height*0.5:
			continue
		var cap := maxf(0.0, offset - capsule.height*0.5 + capsule.radius)
		var radius := sqrt(maxf(0.0, capsule.radius*capsule.radius-cap*cap)) * collider.global_basis.x.length()
		if radius > 0.01:
			contacts.append(Vector4(pos.x, pos.z, radius, radius))
			var id := body.get_instance_id()
			var source := Vector3(pos.x, pos.z, _wave_time)
			var last: Vector3 = _wave_sources.get(id, source)
			var elapsed := _wave_time - last.z
			var travel := Vector2(pos.x-last.x, pos.z-last.y).length()
			if not _wave_sources.has(id) or travel > 6.0:
				# Entering water or teleporting: start a single local ripple.
				_wave_events.append(Vector4(pos.x, pos.z, _wave_time, 0.55))
			elif elapsed >= 0.14 and travel >= 0.075:
				var strength := lerpf(0.35, 1.0, smoothstep(0.15, 3.2, travel/elapsed))
				_wave_events.append(Vector4(pos.x, pos.z, _wave_time, strength))
			elif elapsed < 0.42:
				source = last
			sources[id] = source
		if contacts.size() == 16:
			break

	_wave_sources = sources
	while _wave_events.size() > 16:
		_wave_events.remove_at(0)
	var count := contacts.size()
	var waves := _wave_events.duplicate()
	if count == 0 and waves.is_empty() and _foam_regions.is_empty():
		return
	var active: Array[Vector2i] = []
	if count > 0 or not waves.is_empty():
		contacts.resize(16)
		waves.resize(16)
		# Send the same footprints to both sides of any nearby tile boundary.
		for x in [-68.0, 68.0]:
			for z in [-68.0, 68.0]:
				var region := terrain.data.get_region_location(center + Vector3(x, 0, z))
				if not active.has(region):
					active.append(region)
	for region in _foam_regions:
		if not active.has(region) and _biome_nodes.has(region):
			var old := _biome_nodes[region].get_node_or_null(^"Ocean") as MultiMeshInstance3D
			if old:
				old.material_override.set_shader_parameter("footprint_count", 0)
				old.material_override.set_shader_parameter("wave_count", 0)
	for region in active:
		if _biome_nodes.has(region):
			var ocean := _biome_nodes[region].get_node_or_null(^"Ocean") as MultiMeshInstance3D
			if ocean:
				ocean.material_override.set_shader_parameter("footprints", contacts)
				ocean.material_override.set_shader_parameter("footprint_count", count)
				ocean.material_override.set_shader_parameter("waves", waves)
				ocean.material_override.set_shader_parameter("wave_count", _wave_events.size())
				ocean.material_override.set_shader_parameter("wake_time", _wave_time)
	_foam_regions = active


# The server needs trunk colliders around remote players even beyond its camera.
func _refresh_peer_regions() -> void:
	_peer_regions.clear()
	if _caves and is_instance_valid(_collision_target):
		var point := _collision_target.global_position
		if point.y < _surface.HeightAt(point.x, point.z) - 2.0:
			for region in _caves.NearbyRegions(point):
				_peer_regions[region] = true
	if not multiplayer.is_server():
		return
	# Workers keep only the terrain pages they actually cross, even in solo play.
	for worker: Node3D in get_tree().get_nodes_in_group(&"active_workers"):
		if worker.has_meta(&"work_destination"):
			_peer_regions[terrain.data.get_region_location(worker.get_meta(&"work_destination"))] = true
		for corner: Vector3 in [Vector3(-16, 0, -16), Vector3(16, 0, -16), Vector3(-16, 0, 16), Vector3(16, 0, 16)]:
			_peer_regions[terrain.data.get_region_location(worker.global_position + corner)] = true
	if multiplayer.get_peers().is_empty():
		return
	for player: Node3D in get_node("../Players").get_children():
		if player.name == &"1":
			continue
		if _caves:
			for region in _caves.NearbyRegions(player.global_position):
				_peer_regions[region] = true
		for corner in [Vector3(-6, 0, -6), Vector3(6, 0, -6), Vector3(-6, 0, 6), Vector3(6, 0, 6)]:
			var location := terrain.data.get_region_location(player.global_position + corner)
			_peer_regions[location] = true


func _log(message: String) -> void:
	print("[TerrainGeneration][%d ms] %s" % [Time.get_ticks_msec(), message])


func generate_terrain(seed: int, spawn_position := Vector3.ZERO) -> void:
	_log("Requested seed=%d; existing=%s" % [seed, str(terrain != null)])
	if terrain != null:
		var same_seed := generated_seed == seed
		_log("Terrain already exists; same_seed=%s" % str(same_seed))
		await get_tree().process_frame
		terrain_generated.emit(same_seed)
		return

	loading_screen.show()
	_set_progress(0, "TERRAIN_START")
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
	terrain.collision_radius = 160
	# CaveManager clips the rim against the two triangles per control-map cell.
	# Subdividing them changes which triangles Terrain3D removes at hole vertices.
	terrain.tessellation_level = 0
	terrain.mesh_size = 96
	terrain.cull_margin = 450.0
	# The player camera is created only after the initial regions are ready.
	terrain.clipmap_target = get_parent() as Node3D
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
	# Terrain3D 1.1 generates the shader from the configured material. Translate
	# its two map lookups, keeping material coordinates and LOD morphing global.
	terrain_material.shader_override_enabled = true
	var shader := terrain_material.shader_override
	var lookup := "+ (_region_map_size / 2);"
	if shader.code.count(lookup) != 2:
		push_error("Unsupported Terrain3D region lookup shader.")
		_finish_generation(false)
		return
	shader.code = shader.code.replace("uniform int _region_map_size", "uniform ivec2 grid_origin;\nuniform int _region_map_size") \
		.replace(lookup, "- grid_origin + (_region_map_size / 2);") \
		.replace("uv2 - _region_locations", "uv2 - vec2(grid_origin) - _region_locations") \
		.replace("fma(_region_locations[index.z]", "fma(_region_locations[index.z] + vec2(grid_origin)") \
		.replace("void fragment() {", "#include \"res://VFX/Water/Beach.gdshaderinc\"\n#include \"res://scenes/world gen/Cliffs.gdshaderinc\"\nvoid fragment() {") \
		.replace("ROUGHNESS = roughness;", """ROUGHNESS = roughness;
	EMISSION = vec3(0.0);
	vec3 terrain_point = (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	cliff_surface(terrain_point, (INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz, ALBEDO);
	beach_surf(terrain_point, length(VERTEX), TIME, ALBEDO, ROUGHNESS);""")
	terrain_material.set_shader_param("beach_sea_level", sea_level)
	terrain_material.set_shader_param("cliff_grain", preload("res://textures/dirt.jpeg"))
	_collision_anchor = Node3D.new()
	add_child(_collision_anchor)
	_log("Runtime texture assets configured.")

	_surface = create_surface(create_seeded_noise(seed, terrain_noise_scale))
	generated_seed = seed
	_set_progress(5, "TERRAIN_BIOMES")
	var map := BiomeMap.new()
	var build := _biome_builder(map, seed, _surface)
	var started := Time.get_ticks_msec()
	var worker := Thread.new()
	if worker.start(build) != OK:
		_finish_generation(false)
		return
	_region_workers.append(worker)
	if _caves:
		_caves.PlanCaves(seed, REGION_SIZE, _surface)
	while worker.is_alive():
		await get_tree().process_frame
	var merged: int = worker.wait_to_finish()
	_region_workers.erase(worker)
	_biomes = map
	_log("Biome map ready in %d ms; merged %d patches." % [Time.get_ticks_msec() - started, merged])
	var spawn_region := terrain.data.get_region_location(spawn_position)
	_center_window(spawn_region)
	var initial_regions := _get_regions_in_radius(spawn_region, INITIAL_REGION_RADIUS)
	# A deep save can be more than one terrain region from its cave's mouth.
	if _caves and spawn_position != Vector3.ZERO and spawn_position.y < _surface.HeightAt(spawn_position.x, spawn_position.z) - 2.0:
		for owner_region in _caves.NearbyRegions(spawn_position):
			if not initial_regions.has(owner_region):
				initial_regions.append(owner_region)
	_log("Preparing spawn region %s." % spawn_region)
	var initial_failures: Array[Vector2i] = await _generate_region_batch(initial_regions, false)
	# Only startup must wait for underground saves. Streaming continues while
	# the mesh is built; the terrain stays solid until the last collider is in.
	while _caves and _caves.HasPendingCaves():
		await get_tree().process_frame
	if not initial_failures.is_empty():
		_log("ERROR: Initial terrain region generation failed at %s." % str(initial_failures))
		_finish_generation(false)
		return

	_log("Initial terrain regions generated: count=%d, seed=%d." % [
		initial_regions.size(), seed
	])
	if spawn_position != Vector3.ZERO:
		_spawn_anchor = Node3D.new()
		add_child(_spawn_anchor)
		_spawn_anchor.global_position = spawn_position
		terrain.clipmap_target = _spawn_anchor
		_bind_collision(_spawn_anchor)
		rebuild_collision()
		await get_tree().physics_frame
	_finish_generation(true)


func set_collision_target(target: Node3D) -> bool:
	if terrain == null:
		_log("ERROR: Cannot set collision target before terrain generation.")
		return false
	if target == null or not is_instance_valid(target):
		_log("ERROR: Cannot set collision target to an invalid node.")
		return false

	_collision_target = target
	terrain.clipmap_target = target
	_bind_collision(target)
	if is_instance_valid(_spawn_anchor):
		_spawn_anchor.queue_free()
		_spawn_anchor = null
	_log("Collision target set: node=%s, position=%s, radius=%d." % [
		str(target.get_path()), str(target.global_position), terrain.collision_radius
	])
	var center := _get_target_region_location()
	_center_window(center)
	_stream_around(center)
	return true


func set_view_distance_chunks(chunks: int) -> void:
	# A symmetric radius of 16 needs 33 slots on each 32-slot axis.
	var new_radius := clampi(chunks, 1, HALF_GRID - 1)
	if new_radius == stream_region_radius:
		return
	stream_region_radius = new_radius
	unload_region_radius = stream_region_radius
	_view_distance_revision += 1
	_log("View distance applied: setting=%d, region_radius=%d." % [chunks, stream_region_radius])
	if terrain != null and is_instance_valid(_collision_target):
		var center := _get_target_region_location()
		_center_window(center)
		_unload_distant_regions(center)
		if _streaming:
			_view_distance_changed_while_streaming = true
			return
		_stream_around(center)


func get_region_location_for_world_position(position: Vector3) -> Vector2i:
	return terrain.data.get_region_location(position)


func is_supported_spawn(point: Vector3) -> bool:
	return point.is_finite() and maxf(absf(point.x), absf(point.z)) < 2147483648.0


func _bind_collision(target: Node3D) -> void:
	if _window == Vector2i.ZERO:
		terrain.collision_target = target
	else:
		_collision_anchor.global_position = map_point(target.global_position)
		terrain.collision_target = _collision_anchor


func _physics_process(_delta: float) -> void:
	if _window != Vector2i.ZERO and is_instance_valid(_collision_target):
		_collision_anchor.global_position = map_point(_collision_target.global_position)


func rebuild_collision() -> void:
	terrain.collision.build()
	_sync_collision_origin()


func _sync_collision_origin() -> void:
	# Terrain3D replaces the static body on map imports and explicit builds.
	PhysicsServer3D.body_set_state(terrain.collision.get_rid(), PhysicsServer3D.BODY_STATE_TRANSFORM,
		Transform3D(Basis.IDENTITY, -map_point(Vector3.ZERO)))


func map_point(point: Vector3) -> Vector3:
	return point - Vector3(_window.x * REGION_SIZE, 0, _window.y * REGION_SIZE)


func _fits(location: Vector2i) -> bool:
	var slot := location - _window
	return slot.x >= -HALF_GRID and slot.y >= -HALF_GRID and slot.x < HALF_GRID and slot.y < HALF_GRID


func _center_window(center: Vector2i) -> void:
	var radius := Vector2i.ONE * stream_region_radius
	if _fits(center - radius) and _fits(center + radius):
		return
	_view_distance_revision += 1
	_unload_distant_regions(center)
	var old := _window
	_window = center
	terrain.material.set_shader_param("grid_origin", _window)
	# Readdress the retained resources in one pass so height, holes, and
	# control edits survive the shift, including temporarily hidden regions.
	var retained: Dictionary[Vector2i, Terrain3DRegion] = {}
	for region: Terrain3DRegion in terrain.data.get_regions_all().values():
		var location := region.location + old
		if _biome_nodes.has(location) and not _peer_pages.has(location):
			retained[location] = region
	for location in _peer_pages.keys():
		if _fits(location):
			retained[location] = _peer_pages[location].data.get_region(Vector2i.ZERO)
			_peer_pages[location].queue_free()
			_peer_pages.erase(location)
	terrain.data.get_regions_all().clear()
	for location in retained:
		var region := retained[location]
		var page := _page_for(location)
		region.location = location - _window if page == terrain else Vector2i.ZERO
		page.data.add_region(region, page != terrain)
		if _hidden_behind_regions.has(location):
			page.data.set_region_deleted(region.location, true)
	terrain.data.update_maps(Terrain3DRegion.TYPE_MAX, true, false)
	if is_instance_valid(_collision_target):
		_bind_collision(_collision_target)
		rebuild_collision()


# Remote players can be farther apart than the entire render grid. Keep
# their few server-side maps out of the local player's slots.
func _page_for(location: Vector2i) -> Terrain3D:
	if _fits(location):
		return terrain
	if not _peer_pages.has(location):
		var page := Terrain3D.new()
		page.visible = false
		page.free_editor_textures = false
		page.region_size = REGION_SIZE
		page.collision_mode = Terrain3DCollision.DISABLED
		page.clipmap_target = terrain.clipmap_target
		add_child(page)
		_peer_pages[location] = page
	return _peer_pages[location]


func data_at(point: Vector3) -> Terrain3DData:
	var location := terrain.data.get_region_location(point)
	return _peer_pages[location].data if _peer_pages.has(location) else terrain.data


func data_point(point: Vector3) -> Vector3:
	var location := terrain.data.get_region_location(point)
	if _peer_pages.has(location):
		return point - Vector3(location.x * REGION_SIZE, 0, location.y * REGION_SIZE)
	return map_point(point)


func set_host_chunk_streaming_enabled(enabled: bool) -> void:
	_host_chunk_streaming_enabled = enabled
	if enabled and is_instance_valid(_collision_target):
		_stream_around(_get_target_region_location())


func create_surface(noise: FastNoiseLite) -> ContinentalMap:
	var surface := ContinentalMap.new()
	surface.Configure(noise, HEIGHT_SCALE, REGION_SIZE * 16, continental_noise_scale,
		land_ratio, land_height_offset, ocean_height_offset, coast_transition, sea_level,
		hill_noise_scale, hill_height, coast_run_per_meter,
		erosion_noise_scale, mountain_threshold, mountain_height, ridge_noise_scale, ridge_warp)
	return surface


func _biome_builder(map: BiomeMap, seed: int, surface: ContinentalMap) -> Callable:
	for index in biome_resources.size():
		var biome := biome_resources[index]
		if biome != null:
			map.AddBiome(index, biome.zone, biome.temperature_range, biome.humidity_range, biome.erosion_range)
	return map.Build.bind(surface,
		create_seeded_noise(seed + TEMPERATURE_NOISE_SEED_OFFSET, temperature_noise_scale),
		create_seeded_noise(seed + TEMPERATURE_NOISE_SEED_OFFSET * 2, humidity_noise_scale),
		REGION_SIZE * 16, min_biome_area)


func _start_region_worker(origin: Vector2i) -> Thread:
	var worker := Thread.new()
	if worker.start(_create_region_maps.bind(origin, _surface, _biomes, biome_blend_radius)) != OK:
		return null
	_region_workers.append(worker)
	return worker


func _finish_region_worker(worker: Thread) -> Dictionary:
	_region_workers.erase(worker)
	return worker.wait_to_finish()


func _exit_tree() -> void:
	for job in _island_tasks:
		WorkerThreadPool.wait_for_task_completion(job.task_id)
	_island_tasks.clear()
	_island_queue.clear()
	# Workers call methods on this generator. Join them before freeing the node.
	for worker in _region_workers:
		worker.wait_to_finish()
	_region_workers.clear()


func generate_remote_region_for_peer(peer_id: int, region_location: Vector2i) -> void:
	if terrain == null or _biomes == null:
		return
	var worker := _start_region_worker(_get_region_world_origin(region_location))
	if worker == null:
		return
	while worker.is_alive():
		await get_tree().process_frame
	var maps := _finish_region_worker(worker)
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

	if _biomes == null:
		_log("ERROR: Cannot generate region before the biome map is ready.")
		return false

	var worker := _start_region_worker(_get_region_world_origin(region_location))
	if worker == null:
		return false
	while worker.is_alive():
		await get_tree().process_frame
	var region_maps := _finish_region_worker(worker)
	return await _import_region_maps(region_location, region_maps)


func _generate_region_batch(locations: Array[Vector2i], respect_view_distance := true) -> Array[Vector2i]:
	var failures: Array[Vector2i] = []
	var request_revision := _view_distance_revision
	for batch_start in range(0, locations.size(), REGION_WORKER_COUNT):
		if respect_view_distance and request_revision != _view_distance_revision:
			break
		var jobs: Array[Dictionary] = []
		for i in range(batch_start, mini(batch_start + REGION_WORKER_COUNT, locations.size())):
			var location := locations[i]
			if _has_active_region(location) or _hidden_behind_regions.has(location):
				continue
			var thread := _start_region_worker(_get_region_world_origin(location))
			if thread == null:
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
			var maps := _finish_region_worker(job.thread)
			var current_center := _get_target_region_location() if is_instance_valid(_collision_target) else Vector2i.ZERO
			var still_in_range: bool = not respect_view_distance or _peer_regions.has(location) or (
				abs(location.x - current_center.x) <= stream_region_radius and
				abs(location.y - current_center.y) <= stream_region_radius
			)
			if still_in_range and not await _import_region_maps(location, maps):
				failures.append(location)
			await get_tree().process_frame
			_set_progress(
				25.0 + 40.0 * float(batch_start + jobs.find(job) + 1) / float(maxi(locations.size(), 1)),
				tr("TERRAIN_CHUNKS") % [mini(batch_start + jobs.find(job) + 1, locations.size()), locations.size()]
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
	var origin := _get_region_world_origin(region_location)
	var region_origin := Vector3(origin.x, 0, origin.y)
	var page := _page_for(region_location)
	if page == terrain:
		terrain.data.import_images([heightmap, control_map, null], map_point(region_origin), 0.0, HEIGHT_SCALE)
		_sync_collision_origin()
	else:
		page.data.import_images([heightmap, control_map, null], Vector3.ZERO, 0.0, HEIGHT_SCALE)
	var entrance: Vector3 = _caves.LoadRegion(region_location) if _caves else Vector3.INF
	await _generate_region_biome(region_location, region_origin, heightmap, entrance)
	return _has_active_region(region_location) or _hidden_behind_regions.has(region_location)


func _create_region_maps(
	world_origin: Vector2i,
	surface: ContinentalMap,
	biomes: BiomeMap,
	blend_radius: int = 6
) -> Dictionary:
	var heights: PackedFloat32Array = surface.RegionHeights(world_origin, REGION_SIZE)
	# Sample the neighbouring strips too: a region can be generated before its neighbours.
	var stride := REGION_SIZE + 2 * blend_radius
	var zones: PackedByteArray = surface.RegionZones(world_origin, REGION_SIZE, heights, blend_radius)
	var ids: PackedByteArray = biomes.RegionIds(world_origin - Vector2i.ONE * blend_radius, stride, zones)
	var control_bytes: PackedByteArray = surface.BlendBiomes(ids, REGION_SIZE, blend_radius, world_origin, _trail_texture)
	var heightmap := Image.create_from_data(REGION_SIZE, REGION_SIZE, false, Image.FORMAT_RF, heights.to_byte_array())
	var control_map := Image.create_from_data(REGION_SIZE, REGION_SIZE, false, Image.FORMAT_RF, control_bytes)
	return {"heightmap": heightmap, "controlmap": control_map}


func _generate_region_biome(region_location: Vector2i, region_origin: Vector3, heightmap: Image, entrance := Vector3.INF) -> void:
	if _biomes == null or _biome_nodes.has(region_location):
		return

	var biome_root := Node3D.new()
	biome_root.name = "Biome_%d_%d" % [region_location.x, region_location.y]
	biome_root.position = region_origin
	terrain.add_child(biome_root)
	_biome_nodes[region_location] = biome_root
	var job := _start_island_job(region_location)
	await _populate_biome(region_location, region_origin, biome_root, heightmap, entrance)
	if job:
		await _install_island_group(region_location, biome_root if is_instance_valid(biome_root) else null, job)


func _populate_biome(region_location: Vector2i, region_origin: Vector3, biome_root: Node3D,
		heightmap: Image, entrance: Vector3) -> void:
	var clearing := Vector3.INF
	var clearing_radius := 0.0
	if _dungeons:
		clearing = _dungeons.LoadRegion(region_location, generated_seed, REGION_SIZE, _surface, entrance)
		if clearing.is_finite():
			clearing_radius = _dungeons.ClearingRadius(region_location)
	_ocean.AddRegion(biome_root, heightmap, _surface, HEIGHT_SCALE)
	_surface.AddRouteRegion(biome_root, REGION_SIZE, _river_material,
			preload("res://inventory/models/granite.obj"), preload("res://scenes/world gen/RouteStone.tres"))
	var region_seed := int(generated_seed) ^ (region_location.x * 73856093) ^ (region_location.y * 19349663)
	for biome_index in range(biome_resources.size()):
		var biome := biome_resources[biome_index]
		if biome == null:
			continue
		for structure_index in range(biome.generated_structures.size()):
			var definition := biome.generated_structures[structure_index]
			if definition == null or definition.structure == null or definition.density <= 0.0:
				continue
			var structure_id := biome_index * 1000 + structure_index
			var count := _get_structure_count_for_region(definition.density, region_location, structure_id)
			if count <= 0:
				continue
			var rng := RandomNumberGenerator.new()
			rng.seed = region_seed ^ (structure_id * 83492791)
			var transforms: Array[Transform3D] = []
			var attempts := PackedInt32Array()
			for _attempt in range(count):
				if _attempt > 0 and _attempt % 128 == 0:
					await get_tree().process_frame
					if not _is_biome_root_current(region_location, biome_root):
						return
				var x := rng.randf_range(0.0, REGION_SIZE)
				var z := rng.randf_range(0.0, REGION_SIZE)
				var candidate_position := region_origin + Vector3(x, 0.0, z)
				var candidate_region := terrain.data.get_region_location(candidate_position)
				var data := data_at(candidate_position)
				var sample := data_point(candidate_position)
				if candidate_region != region_location or data.get_control_base_id(sample) != biome_index:
					continue
				var ground := data.get_height(sample)
				if not is_finite(ground):
					continue
				var scale := rng.randf_range(0.85, 1.15)
				var transform := Transform3D(Basis(Vector3.UP, rng.randf_range(0, TAU)).scaled(Vector3.ONE * scale), Vector3(x, ground, z))
				if ((biome.zone == TerrainBiome.Zone.LAND or definition.dry_land_only) and ground <= sea_level) or \
						(biome.zone == TerrainBiome.Zone.OCEAN and ground > sea_level):
					continue
				if _surface.OnRoute(candidate_position.x, candidate_position.z, 3.0):
					continue
				if ground > sea_level + 24 and data.get_normal(sample).y < 0.72:
					continue
				if entrance.is_finite() and candidate_position.distance_squared_to(entrance) < 121.0:
					continue
				if clearing.is_finite() and Vector2(candidate_position.x - clearing.x, candidate_position.z - clearing.z).length_squared() < clearing_radius * clearing_radius:
					continue
				transforms.append(transform)
				attempts.append(_attempt)
			if transforms.is_empty():
				continue
			var multi_mesh := MultiMesh.new()
			multi_mesh.transform_format = MultiMesh.TRANSFORM_3D
			multi_mesh.instance_count = transforms.size()
			multi_mesh.visible_instance_count = transforms.size()
			multi_mesh.custom_aabb = AABB(Vector3(0, -150, 0), Vector3(REGION_SIZE, 450, REGION_SIZE))
			for i in transforms.size():
				if i > 0 and i % 64 == 0:
					await get_tree().process_frame
					if not _is_biome_root_current(region_location, biome_root):
						return
				multi_mesh.set_instance_transform(i, transforms[i])
			# Instantiate only after the last yield so cancellation cannot leak a template.
			var source := definition.structure.instantiate()
			if source == null:
				continue
			multi_mesh.mesh = _get_structure_mesh(source)
			if multi_mesh.mesh == null:
				source.free()
				continue
			var batch := MultiMeshInstance3D.new()
			# The editor may not know C# inheritance while reloading the .NET assembly.
			var is_pickup := is_instance_of(source, PickupTemplate)
			if is_instance_of(source, InstanceTemplate):
				batch.material_override = source.material_override
				if source.AlignToTerrain or source.transform != Transform3D.IDENTITY:
					_apply_harvest_pose(multi_mesh, transforms, region_origin, source.transform, source.AlignToTerrain)
			var collision_shapes: Array[StructureShape] = []
			if definition.spawn_collisions and not is_pickup:
				_collect_collision_shapes(source, Transform3D.IDENTITY, collision_shapes)
			batch.name = "StructureBatch_%d_%d" % [biome_index, structure_index]
			batch.multimesh = multi_mesh
			batch.custom_aabb = multi_mesh.custom_aabb
			if _is_biome_root_current(region_location, biome_root):
				var key := "%d:%d:%d:%d" % [region_location.x, region_location.y, biome_index, structure_index]
				if is_pickup:
					var pickups := PickupBatch.new()
					pickups.name = "PickupHarvestBatch"
					pickups.Configure(get_node("../HarvestSystem"), key, source, attempts, transforms)
					batch.add_child(pickups)
				elif not collision_shapes.is_empty():
					_add_structure_collisions(batch, collision_shapes, transforms, source, key, attempts)
				source.free()
				biome_root.add_child(batch)
			else:
				source.free()
				batch.free()
				return


func _start_island_job(region: Vector2i) -> IslandGroupJob:
	if island_groups_per_km2 <= 0 or island_biomes.is_empty() or not has_node("../HarvestSystem"):
		return null
	# Cheap rejection avoids scheduling an empty job for most terrain regions.
	var rng := RandomNumberGenerator.new()
	rng.seed = hash(Vector3i(region.x, generated_seed, region.y)) ^ 0x49534c44
	if rng.randf() >= island_groups_per_km2 * REGION_SIZE * REGION_SIZE / 1000000.0:
		return null
	var job := IslandGroupJob.new()
	var build := job.build.bind(rng, _get_region_world_origin(region), _surface,
		island_biomes.duplicate(), sea_level, island_group_height, island_extra_height,
		island_fusion_chance, island_resolution)
	job.task_id = WorkerThreadPool.add_task(build, false, "Island group %s" % region)
	_island_tasks.append(job)
	return job


func _install_island_group(region: Vector2i, biome_root: Node3D, job: IslandGroupJob) -> void:
	if not _island_tasks.has(job):
		return
	while not WorkerThreadPool.is_task_completed(job.task_id):
		await get_tree().process_frame
		if not _island_tasks.has(job):
			return
	WorkerThreadPool.wait_for_task_completion(job.task_id)
	_island_tasks.erase(job)
	if job.islands.is_empty():
		return
	_island_queue.append(job)
	var group: Node3D
	var island: FloatingIslandGenerator
	var dungeon_radius := 0.0
	var index := 0
	var stage := 0
	while index < job.islands.size():
		# A region can be unloaded and recreated at the same coordinates during a job.
		if not is_instance_valid(biome_root) or biome_root.is_queued_for_deletion() or \
				_biome_nodes.get(region) != biome_root or not _island_queue.has(job):
			_island_queue.erase(job)
			return
		var frame := Engine.get_process_frames()
		if _island_frame != frame:
			_island_frame = frame
			_island_spent_us = 0
		if _island_queue.front() != job or _island_spent_us >= island_install_budget_ms * 1000:
			await get_tree().process_frame
			continue
		var start := Time.get_ticks_usec()
		var data := job.islands[index]
		if stage == 0:
			if not group:
				group = Node3D.new()
				group.name = "IslandGroup"
				group.position = job.position
				biome_root.add_child(group)
			island = FloatingIslandGenerator.new()
			island.name = "Island_%d" % index
			island.install_mesh(data)
			group.add_child(island)
		elif stage == 1:
			island.install_collision(data.faces)
			if get_parent().has_method("RegisterIsland"):
				dungeon_radius = get_parent().RegisterIsland(island, region, index, generated_seed, data.biome, data.radius)
		else:
			var batch := data.batches[stage - 2]
			var key := "island:%d:%d:%d:%d" % [region.x, region.y, index, batch.index]
			var rule := data.biome.generated_structures[batch.index]
			if dungeon_radius > 0 and not rule is IslandHarvest:
				# Keep the original attempt IDs for saves and leave the rock underside intact.
				for i in range(batch.points.size() - 1, -1, -1):
					var p: Vector3 = batch.points[i]
					if Vector2(p.x, p.z).length() < dungeon_radius + 2.0:
						batch.points.remove_at(i)
						batch.attempts.remove_at(i)
						batch.normals.remove_at(i)
			spawn_harvest_batch(island.get_node("Structures"), rule.structure,
				key, batch.points, batch.attempts, batch.normals)
		_island_spent_us += Time.get_ticks_usec() - start
		stage += 1
		if stage == 2 + data.batches.size():
			stage = 0
			index += 1
	for member in group.get_children():
		if member.has_node("Fracture"):
			member.separate_pair()
	_island_queue.pop_front()


func _apply_harvest_pose(multi_mesh: MultiMesh, transforms: Array[Transform3D],
		region_origin: Vector3, local_pose: Transform3D, align_to_terrain: bool) -> void:
	for i in transforms.size():
		var pose := transforms[i]
		if align_to_terrain:
			var point := region_origin + pose.origin
			var normal := data_at(point).get_normal(data_point(point))
			if normal.is_finite() and normal.y > 0.0:
				# Tilt the spawn frame before applying the mesh's authored rotation and offset.
				pose.basis = Basis(Quaternion(Vector3.UP, normal.normalized())) * pose.basis
		transforms[i] = pose * local_pose
		multi_mesh.set_instance_transform(i, transforms[i])


func _is_biome_root_current(region_location: Vector2i, biome_root) -> bool:
	if not is_instance_valid(biome_root) or biome_root.is_queued_for_deletion():
		return false
	if _biome_nodes.get(region_location) != biome_root or not _has_active_region(region_location):
		return false
	if is_instance_valid(_collision_target) and not _peer_regions.has(region_location):
		var center := _get_target_region_location()
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			return false
	return true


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


class StructureShape:
	var shape: Shape3D
	var transform: Transform3D


func _collect_collision_shapes(current: Node, local: Transform3D, output: Array[StructureShape]) -> void:
	if current is CollisionShape3D and current.shape != null and not current.disabled:
		var part := StructureShape.new()
		part.shape = current.shape
		part.transform = local
		output.append(part)
	for child in current.get_children():
		_collect_collision_shapes(child, local * child.transform if child is Node3D else local, output)


func spawn_harvest_batch(parent: Node3D, scene: PackedScene, key: String,
		placements: PackedVector3Array, attempts: PackedInt32Array, normals: PackedVector3Array) -> void:
	if placements.is_empty():
		return
	var source := scene.instantiate()
	if not is_instance_of(source, HarvestSource) or not source.mesh:
		push_warning("Invalid harvest: " + scene.resource_path)
		source.free()
		return
	var is_pickup := is_instance_of(source, PickupTemplate)
	var shapes: Array[StructureShape] = []
	_collect_collision_shapes(source, Transform3D.IDENTITY, shapes)
	var batch := MultiMeshInstance3D.new()
	batch.name = source.name
	batch.material_override = source.material_override
	var multi := MultiMesh.new()
	multi.transform_format = MultiMesh.TRANSFORM_3D
	multi.mesh = source.mesh
	multi.instance_count = placements.size()
	var transforms: Array[Transform3D] = []
	for i in placements.size():
		var pose := Transform3D(Basis(Vector3.UP, attempts[i] * 2.399963), placements[i])
		if source.AlignToTerrain:
			pose.basis = Basis(Quaternion(Vector3.UP, normals[i])) * pose.basis
		if is_pickup:
			pose = pose * source.transform
		else:
			pose.basis = pose.basis * source.transform.basis
		multi.set_instance_transform(i, pose)
		transforms.append(pose)
	batch.multimesh = multi
	if is_pickup:
		var pickups := PickupBatch.new()
		pickups.name = "PickupHarvestBatch"
		pickups.Configure(get_node("../HarvestSystem"), key, source, attempts, transforms)
		batch.add_child(pickups)
	elif is_instance_of(source, HarvestTemplate):
		_add_structure_collisions(batch, shapes, transforms, source, key, attempts)
	source.free()
	parent.add_child(batch)


func _add_structure_collisions(batch: MultiMeshInstance3D, shapes: Array[StructureShape],
		transforms: Array[Transform3D], source: Node, key: String, attempts: PackedInt32Array) -> void:
	# One static body per region batch, not one Jolt body per tree.
	var body: StaticBody3D
	if is_instance_of(source, HarvestTemplate):
		body = source.BatchScript.new()
		body.call("Configure", get_node("../HarvestSystem"), key, source, attempts, transforms, shapes.size())
	else:
		body = StructureBatch.new()
	body.name = "StructureCollisions"
	for instance_transform in transforms:
		for part in shapes:
			var owner_id := body.create_shape_owner(body)
			body.shape_owner_set_transform(owner_id, instance_transform * part.transform)
			body.shape_owner_add_shape(owner_id, part.shape)
	batch.add_child(body)


func _has_active_region(region_location: Vector2i) -> bool:
	if _peer_pages.has(region_location):
		return _peer_pages[region_location].data.has_region(Vector2i.ZERO)
	return _fits(region_location) and terrain.data.has_region(region_location - _window) and not _hidden_behind_regions.has(region_location)


func _get_region_world_origin(region_location: Vector2i) -> Vector2i:
	return region_location * REGION_SIZE


func _get_regions_in_radius(center: Vector2i, radius: int) -> Array[Vector2i]:
	# Translating the grid preserves distance and the x/z tie-break order.
	if not _region_offsets.has(radius):
		var offsets: Array[Vector2i] = []
		for x in range(-radius, radius + 1):
			for z in range(-radius, radius + 1):
				offsets.append(Vector2i(x, z))
		_sort_regions_by_distance(offsets, Vector2i.ZERO)
		_region_offsets[radius] = offsets
	var locations: Array[Vector2i] = []
	for offset: Vector2i in _region_offsets[radius]:
		locations.append(center + offset)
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
	if _streaming or terrain == null or _biomes == null:
		return
	_center_window(center)
	_streaming = true

	var nearby_regions := _get_regions_in_radius(center, stream_region_radius)
	for location in _peer_regions:
		if abs(location.x - center.x) > stream_region_radius or abs(location.y - center.y) > stream_region_radius:
			nearby_regions.push_front(location)
	var pending_regions: Array[Vector2i] = []
	var now := Time.get_ticks_msec()
	for region_location in nearby_regions:
		if _has_active_region(region_location) or _hidden_behind_regions.has(region_location) or \
			_remote_requested_regions.has(region_location):
			continue
		var retry_after: int = _region_retry_after.get(region_location, 0)
		if now >= retry_after:
			pending_regions.append(region_location)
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
	for location in _peer_pages.keys():
		if not _peer_regions.has(location) and \
				(abs(location.x - center.x) > unload_region_radius or abs(location.y - center.y) > unload_region_radius):
			_peer_pages[location].queue_free()
			_peer_pages.erase(location)
			if _caves:
				_caves.UnloadRegion(location)
	for region: Terrain3DRegion in terrain.data.get_regions_active():
		var location: Vector2i = region.location + _window
		if _peer_regions.has(location):
			continue
		if abs(location.x - center.x) > unload_region_radius or \
			abs(location.y - center.y) > unload_region_radius:
			terrain.data.remove_region(region, false)
			if _caves:
				_caves.UnloadRegion(location)
			removed_region = true
	for region_location in _hidden_behind_regions.keys():
		if _peer_regions.has(region_location):
			continue
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			# set_region_deleted already removed this location from the active map.
			# Forget it so streaming can generate it again instead of unhiding it.
			_hidden_behind_regions.erase(region_location)
			if _caves:
				_caves.UnloadRegion(region_location)
	for region_location in _region_retry_after.keys():
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			_region_retry_after.erase(region_location)
	for region_location in _remote_requested_regions.keys():
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			_remote_requested_regions.erase(region_location)
	for region_location in _biome_nodes.keys():
		if _peer_regions.has(region_location):
			continue
		if abs(region_location.x - center.x) > unload_region_radius or \
			abs(region_location.y - center.y) > unload_region_radius:
			var biome_root: Node3D = _biome_nodes[region_location]
			biome_root.queue_free()
			_biome_nodes.erase(region_location)
			if _dungeons:
				_dungeons.UnloadRegion(region_location)

	if removed_region:
		terrain.data.update_maps(Terrain3DRegion.TYPE_MAX, true, false)
		_sync_collision_origin()
		_log("Distant regions unloaded around %s; loaded=%d." % [
			str(center), terrain.data.get_region_count()
		])


func set_hide_out_of_view(enabled: bool) -> void:
	if _hide_out_of_view == enabled:
		return
	_hide_out_of_view = enabled
	if terrain != null:
		_update_behind_camera_regions()


func _update_behind_camera_regions() -> void:
	var camera := get_viewport().get_camera_3d()
	if camera == null or terrain == null:
		return
	var camera_forward := -camera.global_transform.basis.z
	var forward := Vector2(camera_forward.x, camera_forward.z).normalized()
	var camera_position := camera.global_position
	var changed := false
	for region: Terrain3DRegion in terrain.data.get_regions_active():
		var location: Vector2i = region.location + _window
		var center := Vector3((location.x + 0.5) * REGION_SIZE, camera_position.y, (location.y + 0.5) * REGION_SIZE)
		var to_region := Vector2(center.x - camera_position.x, center.z - camera_position.z)
		if _biome_nodes.has(location):
			_ocean.UpdateDetail(_biome_nodes[location], to_region, REGION_SIZE * 0.5)
		if not _hide_out_of_view or to_region.length() <= REGION_SIZE * 2.0 or _peer_regions.has(location):
			continue
		if forward.dot(to_region.normalized()) < -0.15:
			terrain.data.set_region_deleted(region.location, true)
			_hidden_behind_regions[location] = true
			if _biome_nodes.has(location) and is_instance_valid(_biome_nodes[location]):
				_biome_nodes[location].hide()
			changed = true

	for location in _hidden_behind_regions.keys():
		var region_center := Vector3((location.x + 0.5) * REGION_SIZE, camera_position.y, (location.y + 0.5) * REGION_SIZE)
		var to_region := Vector2(region_center.x - camera_position.x, region_center.z - camera_position.z)
		var in_front := to_region.length() <= REGION_SIZE * 2.0 or \
			forward.dot(to_region.normalized()) >= -0.15
		if not _hide_out_of_view or in_front or _peer_regions.has(location):
			terrain.data.set_region_deleted(location - _window, false)
			_hidden_behind_regions.erase(location)
			if _biome_nodes.has(location) and is_instance_valid(_biome_nodes[location]):
				_biome_nodes[location].show()
			changed = true
	if changed:
		terrain.data.update_maps(Terrain3DRegion.TYPE_MAX, true, false)
		_sync_collision_origin()


func _configure_runtime_assets(material: Terrain3DMaterial, assets: Terrain3DAssets) -> void:
	_log("Configuring terrain material.")
	material.world_background = Terrain3DMaterial.NONE
	material.auto_shader_enabled = true
	material.set_shader_param("auto_slope", 10.0)
	material.set_shader_param("blend_sharpness", 0.12)
	_log("Terrain material configured.")
	for texture_id in range(mini(biome_resources.size(), 32)):
		var biome := biome_resources[texture_id]
		if biome != null:
			var surface := _create_texture_asset("%s Surface" % biome.resource_name, biome.surface_texture)
			surface.albedo_color = biome.tint
			surface.uv_scale *= biome.texture_scale
			# Terrain3D hashes the tile position, so variation stays stable across reloads.
			surface.detiling_rotation = 0.5
			surface.detiling_shift = 0.08
			assets.set_texture_asset(texture_id, surface)
	_configure_cave_texture(assets)
	_trail_texture = -1
	if assets.get_texture_count() <= 30 and mountain_height > 0:
		_trail_texture = assets.get_texture_count()
		var trail := _create_texture_asset("Mountain path", preload("res://textures/dirt.jpeg"))
		trail.uv_scale = 0.58
		trail.albedo_color = Color(0.96, 0.95, 0.90)
		var bank := _create_texture_asset("River gravel", preload("res://textures/dirt.jpeg"))
		bank.uv_scale = 0.46
		bank.albedo_color = Color(0.48, 0.63, 0.82)
		assets.set_texture_asset(_trail_texture, trail)
		assets.set_texture_asset(_trail_texture + 1, bank)


func _configure_cave_texture(assets: Terrain3DAssets) -> void:
	if _caves and not _caves.CaveBiomes.is_empty() and _caves.EntranceBlendRadius > 0:
		var mouth: CaveBiom
		for candidate: CaveBiom in _caves.CaveBiomes:
			if candidate and candidate.surface_texture and candidate.allowed_levels & 1:
				mouth = candidate
				break
		if not mouth:
			return
		if biome_resources.size() >= 32:
			push_warning("No free Terrain3D texture slot for cave entrances.")
			return
		var rock := _create_texture_asset("Cave Entrance", mouth.surface_texture)
		rock.albedo_color = mouth.tint
		# Terrain3D decodes the default control scale (bits 7..9 = 0) as 0.5.
		rock.uv_scale = mouth.texture_scale * 2.0
		rock.detiling_rotation = 0.0
		rock.detiling_shift = 0.0
		_caves.EntranceTextureId = biome_resources.size()
		assets.set_texture_asset(_caves.EntranceTextureId, rock)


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
		status_label.text = "WORLD_READY"
	else:
		status_label.text = "WORLD_ERROR"
	terrain_generated.emit(success)
	await get_tree().create_timer(0.6).timeout
	loading_screen.hide()


func get_mob_floor(point: Vector3) -> float:
	var data := data_at(point)
	var sample := data_point(point)
	var height := data.get_height(sample)
	if is_finite(height) or data.has_regionp(sample):
		return height
	return _surface.HeightAt(point.x, point.z)


func debug_biome_name(point: Vector3) -> String:
	if terrain == null or terrain.data == null:
		return "—"
	if _caves:
		var cave: String = _caves.BiomeNameAt(point)
		if not cave.is_empty():
			return tr("DEBUG_CAVE") + " · " + cave
	var region: Node3D = _biome_nodes.get(get_region_location_for_world_position(point))
	if is_instance_valid(region):
		var islands := region.get_node_or_null("IslandGroup")
		if islands:
			for island: FloatingIslandGenerator in islands.get_children():
				if island.is_above_surface(point):
					return tr("DEBUG_ISLAND") + " · " + island.biome_name()
	var data := data_at(point)
	var sample := data_point(point)
	var index := -1
	if data.has_regionp(sample):
		index = data.get_control_base_id(sample)
	if (index < 0 or index >= biome_resources.size()) and _biomes and _surface:
		var x := roundi(point.x)
		var z := roundi(point.z)
		index = _biomes.BiomeAt(x, z, _surface.ZoneAt(x, z))
	if index < 0 or index >= biome_resources.size() or not biome_resources[index]:
		return "—"
	var biome := biome_resources[index]
	return tr("BIOME_" + str(TerrainBiome.Biome.find_key(biome.biome)))


func dungeon_biome(x: int, z: int) -> int:
	var index: int = _biomes.BiomeAt(x, z, _surface.ZoneAt(x, z))
	if index >= 0 and index < biome_resources.size() and biome_resources[index] != null:
		return biome_resources[index].biome
	return TerrainBiome.Biome.NONE


var _work_biomes: Dictionary[Resource, int] = {}


func work_biomes(item: Resource) -> int:
	if _work_biomes.is_empty():
		for biome: TerrainBiome in biome_resources:
			if not biome:
				continue
			for rule: BiomeStructureRes in biome.generated_structures:
				if not rule or not rule.structure or rule.density <= 0:
					continue
				var template := rule.structure.instantiate()
				if is_instance_of(template, PickupTemplate) or is_instance_of(template, HarvestTemplate):
					var drop: Resource = template.get("Drop")
					if drop:
						_work_biomes[drop] = _work_biomes.get(drop, 0) | biome.biome
				template.free()
	return _work_biomes.get(item, 0)


func work_frontier(point: Vector3, mask: int) -> bool:
	if _biome_nodes.has(terrain.data.get_region_location(point)):
		return false
	var x := roundi(point.x)
	var z := roundi(point.z)
	var index: int = _biomes.BiomeAt(x, z, _surface.ZoneAt(x, z))
	return index >= 0 and index < biome_resources.size() and biome_resources[index] != null and \
			(biome_resources[index].biome & mask) != 0


func get_spawn_surface(point: Vector3) -> Vector2:
	var data := data_at(point)
	var sample := data_point(point)
	var height := data.get_height(sample)
	var index: int
	if is_finite(height):
		index = data.get_control_base_id(sample)
	elif not data.has_regionp(sample):
		# Remote players can be beyond the host's streamed Terrain3D regions.
		# Sample the same grid vertices and climate as _create_region_maps.
		height = _surface.HeightAt(point.x, point.z)
		var x := roundi(point.x)
		var z := roundi(point.z)
		index = _biomes.BiomeAt(x, z, _surface.ZoneAt(x, z))
	else:
		return Vector2(NAN, TerrainBiome.Biome.NONE) # Terrain hole
	if height <= sea_level or _surface.OnRoute(point.x, point.z, 1.0):
		return Vector2(NAN, TerrainBiome.Biome.NONE)
	var biome := TerrainBiome.Biome.NONE
	if index >= 0 and index < biome_resources.size() and biome_resources[index] != null:
		biome = biome_resources[index].biome
	return Vector2(height, biome)


func get_height_at(position: Vector3) -> float:
	if terrain == null:
		push_error("Terrain has not been generated yet.")
		return 0.0
	return data_at(position).get_height(data_point(position))
