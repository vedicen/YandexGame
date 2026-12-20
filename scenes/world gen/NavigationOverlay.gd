extends Node3D

## Debug geometry only. Read existing paths without advancing the agents.
const FILL := Color(0.05, 0.75, 1.0, 0.3)
const EDGE := Color(0.1, 0.95, 1.0, 0.85)
const PATH := Color(1.0, 0.06, 0.65)

var _paths := ImmediateMesh.new()
var _surface := StandardMaterial3D.new()
var _routes := StandardMaterial3D.new()
var _waypoints: StandardMaterial3D


func _ready() -> void:
	for material: StandardMaterial3D in [_surface, _routes]:
		material.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
		material.vertex_color_use_as_albedo = true
		material.cull_mode = BaseMaterial3D.CULL_DISABLED
		material.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	_routes.no_depth_test = true
	_routes.render_priority = 1
	_waypoints = _routes.duplicate()
	_waypoints.use_point_size = true
	_waypoints.point_size = 8.0
	_add_mesh("Paths", _paths)


func _add_mesh(label: StringName, mesh: ImmediateMesh) -> MeshInstance3D:
	var view := MeshInstance3D.new()
	view.name = label
	view.mesh = mesh
	view.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	add_child(view)
	return view


func update_tile(region: NavigationRegion3D) -> void:
	var nav := region.navigation_mesh
	var view := get_node_or_null(NodePath(region.name)) as MeshInstance3D
	if not nav or nav.get_polygon_count() == 0:
		if view:
			view.hide()
		return
	var mesh := ImmediateMesh.new()
	if not view:
		view = _add_mesh(region.name, mesh)
		region.tree_exiting.connect(view.queue_free)
	else:
		view.mesh = mesh
		view.show()
	view.global_transform = region.global_transform.translated(Vector3.UP * 0.05)
	var vertices := nav.vertices
	mesh.surface_begin(Mesh.PRIMITIVE_TRIANGLES, _surface)
	mesh.surface_set_color(FILL)
	for i in nav.get_polygon_count():
		var polygon := nav.get_polygon(i)
		for j in range(2, polygon.size()):
			mesh.surface_add_vertex(vertices[polygon[0]])
			mesh.surface_add_vertex(vertices[polygon[j - 1]])
			mesh.surface_add_vertex(vertices[polygon[j]])
	mesh.surface_end()
	mesh.surface_begin(Mesh.PRIMITIVE_LINES, _surface)
	mesh.surface_set_color(EDGE)
	for i in nav.get_polygon_count():
		var polygon := nav.get_polygon(i)
		for j in polygon.size():
			mesh.surface_add_vertex(vertices[polygon[j - 1]])
			mesh.surface_add_vertex(vertices[polygon[j]])
	mesh.surface_end()


func _process(_delta: float) -> void:
	_paths.clear_surfaces()
	var points := PackedVector3Array()
	for actor: Node3D in get_tree().get_nodes_in_group("animated_entities"):
		var agent := actor.get_node_or_null("NavigationAgent3D") as NavigationAgent3D
		if not agent or not actor.is_physics_processing():
			continue
		var path := agent.get_current_navigation_path()
		var index := agent.get_current_navigation_path_index()
		if index < 0 or index >= path.size():
			continue
		if points.is_empty():
			_paths.surface_begin(Mesh.PRIMITIVE_LINES, _routes)
			_paths.surface_set_color(PATH)
		var previous := to_local(actor.global_position)
		for i in range(index, path.size()):
			var point := to_local(path[i] + Vector3.UP * 0.15)
			points.append(point)
			_paths.surface_add_vertex(previous)
			_paths.surface_add_vertex(point)
			previous = point
	if points.is_empty():
		return
	_paths.surface_end()
	_paths.surface_begin(Mesh.PRIMITIVE_POINTS, _waypoints)
	_paths.surface_set_color(PATH)
	for point in points:
		_paths.surface_add_vertex(point)
	_paths.surface_end()
