extends Node3D

const TOP_RINGS := 12
const ROCK_RINGS := 9


func generate(island_seed: int, biomes: Array[IslandBiom], sides: int, spawn_batch: Callable,
		harvest_key: String) -> void:
	var rng := RandomNumberGenerator.new()
	rng.seed = island_seed
	var biome := biomes[rng.randi_range(0, biomes.size() - 1)]
	if not biome:
		return
	var radius := rng.randf_range(biome.radius_range.x, biome.radius_range.y)
	var depth := rng.randf_range(biome.depth_range.x, biome.depth_range.y)
	var noise := FastNoiseLite.new()
	noise.seed = rng.randi()
	noise.frequency = 0.095
	noise.fractal_octaves = 3
	var mesh := ArrayMesh.new()
	var rim := PackedVector3Array()
	for i in sides:
		var dir := Vector2.from_angle(TAU * i / sides)
		var p := dir * radius
		p *= 1.0 + biome.edge_noise * noise.get_noise_2dv(p)
		rim.append(Vector3(p.x, 0, p.y))

	var top := SurfaceTool.new()
	top.begin(Mesh.PRIMITIVE_TRIANGLES)
	var previous := PackedVector3Array([Vector3.ZERO])
	for step in range(1, TOP_RINGS + 1):
		var ring := PackedVector3Array()
		var t := float(step) / TOP_RINGS
		for edge in rim:
			var p := edge * t
			p.y = biome.surface_height * smoothstep(0.18, 0.85, t) * noise.get_noise_2d(p.x + 50, p.z)
			ring.append(p)
		_join(top, previous, ring)
		previous = ring
	top.index()
	top.generate_normals()
	top.set_material(_material(biome.surface_texture, biome.tint, biome.texture_scale))
	top.commit(mesh)
	# Sample the actual triangles, including the flat central clearing, before adding the cliffs.
	var ground := mesh.generate_triangle_mesh()

	var rock := SurfaceTool.new()
	rock.begin(Mesh.PRIMITIVE_TRIANGLES)
	rock.set_smooth_group(-1)
	var tip := Vector3(rng.randf_range(-0.2, 0.2) * radius, -depth, rng.randf_range(-0.2, 0.2) * radius)
	var boundary := previous
	for step in range(1, ROCK_RINGS + 1):
		var ring := PackedVector3Array()
		var t := float(step) / (ROCK_RINGS + 1)
		for edge in boundary:
			var rough := noise.get_noise_3d(edge.x * 2, t * depth, edge.z * 2)
			var scale_xz := (1.0 - pow(t, 1.45)) * (1.0 + rough * 0.27)
			var p := edge * scale_xz + tip * t
			p.y = lerpf(edge.y, tip.y, t) + rough * depth * 0.05
			ring.append(p)
		_join(rock, previous, ring)
		previous = ring
	_join(rock, previous, PackedVector3Array([tip]))
	rock.generate_normals()
	rock.set_material(_material(biome.rock_texture, biome.rock_tint, 0.12))
	rock.commit(mesh)

	var visual := MeshInstance3D.new()
	visual.name = "IslandMesh"
	visual.mesh = mesh
	add_child(visual)
	var body := StaticBody3D.new()
	body.name = "IslandBody"
	var collision := CollisionShape3D.new()
	collision.shape = mesh.create_trimesh_shape()
	body.add_child(collision)
	add_child(body)
	_scatter(biome, rng, radius, ground, spawn_batch, harvest_key)


func _material(texture: Texture2D, tint: Color, tiling: float) -> StandardMaterial3D:
	var mat := StandardMaterial3D.new()
	mat.albedo_texture = texture
	mat.albedo_color = tint
	mat.uv1_triplanar = true
	mat.uv1_scale = Vector3.ONE * tiling
	mat.roughness = 1.0
	return mat


# A one-point ring closes a pole without duplicate or zero-area triangles.
func _join(surface: SurfaceTool, a: PackedVector3Array, b: PackedVector3Array) -> void:
	for i in maxi(a.size(), b.size()):
		var j := i + 1
		if b.size() > 1:
			surface.add_vertex(a[i % a.size()])
			surface.add_vertex(b[i])
			surface.add_vertex(b[j % b.size()])
		if a.size() > 1:
			surface.add_vertex(a[i])
			surface.add_vertex(b[j % b.size()])
			surface.add_vertex(a[j % a.size()])


func _scatter(biome: IslandBiom, rng: RandomNumberGenerator, radius: float,
		ground: TriangleMesh, spawn_batch: Callable, harvest_key: String) -> void:
	var structures := Node3D.new()
	structures.name = "Structures"
	add_child(structures)
	var occupied: Array[Vector3] = []
	for index in biome.generated_structures.size():
		var rule := biome.generated_structures[index]
		if not rule or not rule.structure or rule.density <= 0:
			continue
		var count := floori(rule.density + rng.randf())
		var clearance := 2.4 if rule.spawn_collisions else 0.45
		var points := PackedVector3Array()
		var normals := PackedVector3Array()
		var attempts := PackedInt32Array()
		for attempt in count * 40:
			var p := Vector2.from_angle(rng.randf() * TAU) * radius * sqrt(rng.randf_range(0.1, 0.64))
			var crowded := false
			for other in occupied:
				if p.distance_to(Vector2(other.x, other.z)) < clearance + other.y:
					crowded = true
					break
			if crowded:
				continue
			var hit := ground.intersect_ray(Vector3(p.x, 8, p.y), Vector3.DOWN)
			if hit.is_empty() or hit.normal.y < 0.85:
				continue
			occupied.append(Vector3(p.x, clearance, p.y))
			points.append(hit.position)
			normals.append(hit.normal)
			attempts.append(attempt)
			if points.size() == count:
				break
		spawn_batch.call(structures, rule.structure, "%s:%d" % [harvest_key, index], points, attempts, normals)
