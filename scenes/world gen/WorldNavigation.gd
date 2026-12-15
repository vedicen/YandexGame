extends Node3D

## Server-side navigation tiles. Terrain3D physics follows the camera, so read
## the height map directly and query Jolt only for the other solid geometry.
const TILE := 32
const BORDER := 2
const WIDTH := TILE + 2 * BORDER
const REACH := 18 # Enemy detection radius plus room to turn a corner.
const REFRESH := 0.35
const PARSE_LAYER := 1 << 31

class Tile:
	var region: NavigationRegion3D
	var signature: Dictionary
	var baking := false
	var next_check := 0.0

var _tiles: Dictionary[Vector2i, Tile] = {}
var _time := 0.0
var _next_refresh := 0.0
var _pending := 0
var _query := PhysicsShapeQueryParameters3D.new()
var _geometry := StaticBody3D.new()
@onready var _generator = get_node("../TerrainGenerator")
@onready var _buildings := get_node("../Buildings")


func _ready() -> void:
	var box := BoxShape3D.new()
	box.size = Vector3(WIDTH, 512, WIDTH)
	_query.shape = box
	_query.collision_mask = 1
	# Reuse Godot's native static shape parser for building bodies, convex
	# stairs and individual MultiMesh colliders. Never put this body in Jolt.
	_geometry.process_mode = Node.PROCESS_MODE_DISABLED
	_geometry.collision_layer = PARSE_LAYER
	_geometry.collision_mask = 0
	add_child(_geometry)


func _physics_process(delta: float) -> void:
	if not multiplayer.is_server():
		return
	_time += delta
	if _time >= _next_refresh:
		_next_refresh = _time + REFRESH
		_refresh_tiles()
	if _pending >= 2:
		return
	# Stagger shape queries. At most one new geometry snapshot per physics tick.
	var oldest: Tile
	var key := Vector2i.ZERO
	for coord in _tiles:
		var tile := _tiles[coord]
		if not tile.baking and tile.next_check <= _time and (not oldest or tile.next_check < oldest.next_check):
			oldest = tile
			key = coord
	if oldest:
		oldest.next_check = _time + REFRESH
		_check_tile(key, oldest)


func _refresh_tiles() -> void:
	var wanted := {}
	for actor: Node3D in get_tree().get_nodes_in_group("animated_entities"):
		var p := Vector2(actor.global_position.x, actor.global_position.z)
		var lo := Vector2i(((p - Vector2.ONE * REACH) / TILE).floor())
		var hi := Vector2i(((p + Vector2.ONE * REACH) / TILE).floor())
		for x in range(lo.x, hi.x + 1):
			for z in range(lo.y, hi.y + 1):
				var key := Vector2i(x, z)
				wanted[key] = true
				if not _tiles.has(key):
					var tile := Tile.new()
					tile.region = NavigationRegion3D.new()
					tile.region.name = "Nav_%d_%d" % [x, z]
					add_child(tile.region)
					_tiles[key] = tile
	for key in _tiles.keys():
		if not wanted.has(key):
			_tiles[key].region.queue_free()
			_tiles.erase(key)


func _check_tile(key: Vector2i, tile: Tile) -> void:
	var corner := key * TILE - Vector2i.ONE * BORDER
	var center := Vector3(corner.x + WIDTH / 2, 0, corner.y + WIDTH / 2)
	_query.transform = Transform3D(Basis.IDENTITY, center)
	var signature := {}
	var shapes: Array[Shape3D] = []
	var poses: Array[Transform3D] = []
	var terrain: Terrain3D = _generator.terrain
	if terrain:
		for offset: Vector3 in [Vector3.ZERO, Vector3.RIGHT, Vector3.BACK, Vector3(1, 0, 1)]:
			var point := Vector3(corner.x, 0, corner.y) + offset * WIDTH
			signature[point] = terrain.data.has_regionp(point)
		signature["cave"] = _generator._cave_ready
	for hit in get_world_3d().direct_space_state.intersect_shape(_query, 1024):
		var body := hit.collider as PhysicsBody3D
		if not body or body == _geometry or body.is_queued_for_deletion():
			continue
		if not (body is StaticBody3D or _buildings.is_ancestor_of(body) or body.is_in_group("navigation_solids")):
			continue
		var owner_id := body.shape_find_owner(hit.shape)
		if body.is_shape_owner_disabled(owner_id):
			continue
		var pose := body.global_transform * body.shape_owner_get_transform(owner_id)
		for i in body.shape_owner_get_shape_count(owner_id):
			if body.shape_owner_get_shape_index(owner_id, i) != hit.shape:
				continue
			var shape := body.shape_owner_get_shape(owner_id, i)
			signature[[body.get_instance_id(), hit.shape]] = [shape.get_instance_id(), pose]
			shapes.append(shape)
			poses.append(pose)
	if signature == tile.signature:
		return
	if key == Vector2i(1, 1):
		print("Nav geometry ", key, " shapes=", shapes.size(), " poses=", poses.slice(0, 3))
	tile.signature = signature
	var mesh := NavigationMesh.new()
	var map := get_world_3d().navigation_map
	mesh.cell_size = NavigationServer3D.map_get_cell_size(map)
	mesh.cell_height = NavigationServer3D.map_get_cell_height(map)
	mesh.agent_height = 2.0
	mesh.agent_radius = 0.5
	mesh.agent_max_climb = 0.5
	mesh.agent_max_slope = 45
	mesh.edge_max_error = 1.0
	mesh.border_size = BORDER
	mesh.filter_baking_aabb = AABB(center - Vector3(WIDTH / 2, 256, WIDTH / 2), Vector3(WIDTH, 512, WIDTH))
	mesh.geometry_parsed_geometry_type = NavigationMesh.PARSED_GEOMETRY_STATIC_COLLIDERS
	mesh.geometry_collision_mask = PARSE_LAYER
	var source := NavigationMeshSourceGeometryData3D.new()
	for i in shapes.size():
		var id := _geometry.create_shape_owner(_geometry)
		_geometry.shape_owner_set_transform(id, poses[i])
		_geometry.shape_owner_add_shape(id, shapes[i])
	if not shapes.is_empty():
		NavigationServer3D.parse_source_geometry_data(mesh, source, self)
		if key == Vector2i(1, 1):
			print("Parsed: ", source.get_vertices().size())
		for id in _geometry.get_shape_owners():
			_geometry.remove_shape_owner(id)
	if terrain:
		_add_ground(source, terrain.data, corner)
	if not source.has_data():
		tile.region.navigation_mesh = null
		return
	tile.baking = true
	_pending += 1
	NavigationServer3D.bake_from_source_geometry_data_async(mesh, source, _baked.bind(key, tile, mesh))


func _baked(key: Vector2i, tile: Tile, mesh: NavigationMesh) -> void:
	_pending -= 1
	tile.baking = false
	if _tiles.get(key) == tile:
		tile.region.navigation_mesh = mesh


func _add_ground(source: NavigationMeshSourceGeometryData3D, data: Terrain3DData, corner: Vector2i) -> void:
	# Same LOD0 diagonal as Terrain3D and CaveManager. A hole invalidates only
	# triangles sharing that vertex, leaving room for the cave collision mesh.
	var points := PackedVector3Array()
	var faces := PackedVector3Array()
	var stride := WIDTH + 1
	points.resize(stride * stride)
	for z in stride:
		for x in stride:
			var p := Vector3(corner.x + x, 0, corner.y + z)
			p.y = data.get_height(p)
			points[z * stride + x] = p
	for z in WIDTH:
		for x in WIDTH:
			var i := z * stride + x
			var a := points[i]
			var d := points[i + stride + 1]
			if not a.is_finite() or not d.is_finite():
				continue
			var b := points[i + 1]
			var c := points[i + stride]
			if b.is_finite():
				faces.append(a)
				faces.append(b)
				faces.append(d)
			if c.is_finite():
				faces.append(a)
				faces.append(d)
				faces.append(c)
	if not faces.is_empty():
		source.add_faces(faces, Transform3D.IDENTITY)
