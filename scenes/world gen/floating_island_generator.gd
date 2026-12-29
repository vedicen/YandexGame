extends Node3D

const Geometry := preload("res://scenes/world gen/island_geometry.gd")

var radius: float
var seam := Vector2.ZERO
var seam_width := 0.0
var _biome: IslandBiom
var _seam_steps: int


func is_above_surface(point: Vector3) -> bool:
	var local := to_local(point)
	return local.y >= -_biome.surface_height and Vector2(local.x, local.z).length() <= radius


func biome_name() -> String:
	var id := _biome.resource_path.get_file().get_basename()
	var key := "BIOME_" + id.to_upper()
	var translated := tr(key)
	return translated if translated != key else id.capitalize()


func install_mesh(data: Geometry) -> void:
	position = data.position
	radius = data.radius
	seam = data.seam
	seam_width = data.seam_width
	_seam_steps = data.seam_steps
	_biome = data.biome
	var mesh := ArrayMesh.new()
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, data.top_arrays)
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, data.rock_arrays)
	mesh.surface_set_material(0, _material(_biome.surface_texture, _biome.tint, _biome.texture_scale))
	mesh.surface_set_material(1, _material(_biome.rock_texture, _biome.rock_tint, 0.12))
	var visual := MeshInstance3D.new()
	visual.name = "IslandMesh"
	visual.mesh = mesh
	add_child(visual)


func install_collision(faces: PackedVector3Array) -> void:
	var body := AnimatableBody3D.new()
	body.sync_to_physics = false
	body.name = "IslandBody"
	var collision := CollisionShape3D.new()
	var shape := ConcavePolygonShape3D.new()
	shape.set_faces(faces)
	collision.shape = shape
	body.add_child(collision)
	add_child(body)
	var structures := Node3D.new()
	structures.name = "Structures"
	add_child(structures)


func separate_pair() -> void:
	if seam_width <= 0:
		return
	_close_seam()
	for other in get_parent().get_children():
		if other != self and other.seam_width > 0 and \
				Vector2(other.position.x, other.position.z).distance_to(Vector2(position.x, position.z) + seam - other.seam) < 0.01:
			other._close_seam()


func _close_seam() -> void:
	if has_node("Fracture"):
		return
	var surface := SurfaceTool.new()
	surface.begin(Mesh.PRIMITIVE_TRIANGLES)
	var tangent := Vector2(-seam.y, seam.x).normalized()
	var prev_top := Vector3.ZERO
	var prev_bottom := Vector3.ZERO
	for i in range(-_seam_steps, _seam_steps + 1):
		var u := float(i) / _seam_steps
		var p := seam + tangent * seam_width * u
		var a := Vector3(p.x, 0, p.y)
		var b := a + Vector3.DOWN * seam_width * (1.0 - u * u)
		if i > -_seam_steps:
			if i > -_seam_steps + 1:
				surface.add_vertex(prev_top)
				surface.add_vertex(prev_bottom)
				surface.add_vertex(a)
			if i < _seam_steps:
				surface.add_vertex(a)
				surface.add_vertex(prev_bottom)
				surface.add_vertex(b)
		prev_top = a
		prev_bottom = b
	surface.generate_normals()
	surface.set_material($IslandMesh.mesh.surface_get_material(1))
	var fracture := MeshInstance3D.new()
	fracture.name = "Fracture"
	fracture.mesh = surface.commit()
	add_child(fracture)
	var collision := CollisionShape3D.new()
	collision.shape = fracture.mesh.create_trimesh_shape()
	$IslandBody.add_child(collision)


func _material(texture: Texture2D, tint: Color, tiling: float) -> StandardMaterial3D:
	var mat := StandardMaterial3D.new()
	mat.albedo_texture = texture
	mat.albedo_color = tint
	mat.uv1_triplanar = true
	mat.uv1_scale = Vector3.ONE * tiling
	mat.roughness = 1.0
	return mat
