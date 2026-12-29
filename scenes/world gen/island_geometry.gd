extends RefCounted

const TOP_RINGS := 12
const ROCK_RINGS := 9

# Private to the group worker until wait_for_task_completion returns.
var position: Vector3
var top_arrays: Array
var rock_arrays: Array
var faces := PackedVector3Array()
var batches: Array[Dictionary] = []
var radius: float
var seam := Vector2.ZERO
var seam_width := 0.0
var seam_steps: int
var biome: IslandBiom
var _rng := RandomNumberGenerator.new()


func configure(island_seed: int, biomes: Array[IslandBiom]) -> void:
	_rng.seed = island_seed
	biome = biomes[_rng.randi_range(0, biomes.size() - 1)]
	radius = _rng.randf_range(biome.radius_range.x, biome.radius_range.y)


func build(sides: int) -> void:
	var rng := _rng
	var depth := rng.randf_range(biome.depth_range.x, biome.depth_range.y)
	var noise := FastNoiseLite.new()
	noise.seed = rng.randi()
	noise.frequency = 0.095
	noise.fractal_octaves = 3
	var rim := PackedVector3Array()
	var axis := seam.normalized()
	var half_arc := maxi(2, roundi(sides / 16.0))
	seam_steps = half_arc
	for i in sides:
		var dir := Vector2.from_angle(TAU * i / sides)
		if seam_width > 0:
			dir = dir.rotated(axis.angle())
		var p := dir * radius
		p *= 1.0 + biome.edge_noise * noise.get_noise_2dv(p)
		if seam_width > 0:
			# Both lobes end on the same straight cross-section in opposite winding.
			var j := i if i <= sides / 2 else i - sides
			var u := float(j) / half_arc
			var tangent := Vector2(-axis.y, axis.x)
			if absf(u) <= 1:
				p = seam + tangent * seam_width * u
			elif absf(u) < 2:
				var shoulder := seam * (1.0 - 0.25 * (absf(u) - 1.0))
				shoulder += tangent * seam_width * u
				p = shoulder.lerp(p, smoothstep(1.0, 2.0, absf(u)))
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
			if seam_width > 0:
				var along := Vector2(p.x, p.z).dot(axis) / seam.length()
				p.y *= 1.0 - smoothstep(0.55, 1.0, along)
			ring.append(p)
		_join(top, previous, ring)
		previous = ring
	top.index()
	top.generate_normals()
	top_arrays = top.commit_to_arrays()
	var vertices: PackedVector3Array = top_arrays[Mesh.ARRAY_VERTEX]
	var indices: PackedInt32Array = top_arrays[Mesh.ARRAY_INDEX]
	faces.resize(indices.size())
	for i in indices.size():
		faces[i] = vertices[indices[i]]
	var ground := TriangleMesh.new()
	ground.create_from_faces(faces)

	var rock := SurfaceTool.new()
	rock.begin(Mesh.PRIMITIVE_TRIANGLES)
	rock.set_smooth_group(-1)
	var tip := Vector3(rng.randf_range(-0.2, 0.2) * radius, -depth, rng.randf_range(-0.2, 0.2) * radius)
	# Start the cliffs below the shared strip, not at its surface. The two
	# undersides meet in a rocky arch without a vertical collision wall.
	if seam_width > 0:
		for i in range(-half_arc, half_arc + 1):
			var u := float(i) / half_arc
			previous[i].y = -seam_width * (1.0 - u * u)
	var boundary := previous
	for step in range(1, ROCK_RINGS + 1):
		var ring := PackedVector3Array()
		var t := float(step) / (ROCK_RINGS + 1)
		for edge in boundary:
			var rough := noise.get_noise_3d(edge.x * 2, t * depth, edge.z * 2)
			var scale_xz := (1.0 - pow(t, 1.45)) * (1.0 + rough * 0.27)
			var p := edge * scale_xz + tip * t
			if seam_width > 0:
				var limit := seam.length() * (1.0 - 0.65 * t)
				var excess := Vector2(p.x, p.z).dot(axis) - limit
				if excess > 0:
					p -= Vector3(axis.x, 0, axis.y) * excess
			p.y = lerpf(edge.y, tip.y, t) + rough * depth * 0.05
			ring.append(p)
		_join(rock, previous, ring)
		previous = ring
	_join(rock, previous, PackedVector3Array([tip]))
	rock.generate_normals()
	rock_arrays = rock.commit_to_arrays()
	# The flat-shaded rock surface is unindexed.
	faces.append_array(rock_arrays[Mesh.ARRAY_VERTEX])
	_scatter(ground)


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


func _scatter(ground: TriangleMesh) -> void:
	var rng := _rng
	var occupied: Array[Vector3] = []
	for index in biome.generated_structures.size():
		var rule := biome.generated_structures[index]
		if not rule or not rule.structure or rule.density <= 0:
			continue
		if rule is IslandHarvest:
			_scatter_underside(index, rule)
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
		if not points.is_empty():
			batches.append({"index": index, "points": points, "attempts": attempts, "normals": normals})


func _scatter_underside(index: int, rule: IslandHarvest) -> void:
	var rock := TriangleMesh.new()
	rock.create_from_faces(rock_arrays[Mesh.ARRAY_VERTEX])
	var count := _rng.randi_range(rule.min_count, rule.max_count)
	var angle := _rng.randf() * TAU
	var points := PackedVector3Array()
	var normals := PackedVector3Array()
	var attempts := PackedInt32Array()
	for i in count:
		var dir := Vector2.from_angle(angle + TAU * i / count)
		var distance := radius * _rng.randf_range(0.38, 0.72)
		for retry in 8:
			var p := dir * distance
			var hit := rock.intersect_ray(Vector3(p.x, -biome.depth_range.y - 5, p.y), Vector3.UP)
			if not hit.is_empty():
				points.append(hit.position)
				normals.append(hit.normal)
				attempts.append(i)
				break
			distance *= 0.8
	batches.append({"index": index, "points": points, "attempts": attempts, "normals": normals})
