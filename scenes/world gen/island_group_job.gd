extends RefCounted

const Geometry := preload("res://scenes/world gen/island_geometry.gd")
const REGION_SIZE := Terrain3D.SIZE_256

var position: Vector3
var islands: Array[Geometry] = []
var task_id: int


# Biome resources and the configured continental field are read-only during generation.
func build(rng: RandomNumberGenerator, origin: Vector2i, surface: RefCounted,
		island_biomes: Array[IslandBiom], sea_level: float, island_group_height: Vector2,
		island_extra_height: float, island_fusion_chance: float, resolution: int) -> void:
	# Keep the entire footprint in its owning region, even at a streaming boundary.
	var margin := 0.0
	var depth := 0.0
	var available: Array[IslandBiom] = []
	for biome in island_biomes:
		if biome:
			available.append(biome)
			# Include the rough rock overhang below the grassy rim.
			margin = maxf(margin, biome.radius_range.y * (1.0 + biome.edge_noise) * 1.3)
			depth = maxf(depth, biome.depth_range.y)
	if margin <= 0 or margin >= REGION_SIZE * 0.5:
		return
	var x := rng.randi_range(ceili(margin), floori(REGION_SIZE - margin))
	var z := rng.randi_range(ceili(margin), floori(REGION_SIZE - margin))
	var ground: float = surface.HeightAt(origin.x + x, origin.y + z)
	# Over deep water, keep the rocky tip above sea level within the same height range.
	var minimum := maxf(island_group_height.x, sea_level + depth + 5.0 - ground)
	if minimum > island_group_height.y:
		return
	position = Vector3(x, ground + rng.randf_range(minimum, island_group_height.y), z)
	var count := rng.randi_range(1, 5)
	var spacing := 2.0 * margin + 5.0
	var offsets: Array[Vector2] = []
	for i in count:
		var offset := Vector2.ZERO
		if i > 0:
			for attempt in 96:
				var candidate := Vector2.from_angle(rng.randf() * TAU) * rng.randf_range(spacing, spacing * 1.7)
				var local := Vector2(x, z) + candidate
				if local.x < margin or local.y < margin or local.x > REGION_SIZE - margin or local.y > REGION_SIZE - margin:
					continue
				if offsets.any(func(other: Vector2) -> bool: return other.distance_to(candidate) < spacing):
					continue
				offset = candidate
				break
			if offset == Vector2.ZERO:
				break
		offsets.append(offset)
		var island := Geometry.new()
		island.position = Vector3(offset.x, rng.randf_range(0, island_extra_height), offset.y)
		island.configure(rng.randi(), available)
		islands.append(island)

	# Separate random stream: changing the chance never rerolls the rest of the group.
	var fusion := RandomNumberGenerator.new()
	fusion.seed = rng.seed ^ 0x46555345
	for i in range(0, islands.size() - 1, 2):
		if fusion.randf() * 100 < island_fusion_chance:
			_fuse_pair(i, margin)
	for island in islands:
		island.build(resolution)


func _fuse_pair(index: int, margin: float) -> void:
	var a := islands[index]
	var b := islands[index + 1]
	var delta := b.position - a.position
	var direction := Vector2(delta.x, delta.z).normalized()
	for attempt in 24:
		var axis := direction.rotated(attempt * TAU / 24)
		var shift := axis * (a.radius + b.radius) * 1.16
		var target := a.position + Vector3(shift.x, 0, shift.y)
		var local := position + target
		if local.x < margin or local.z < margin or local.x > REGION_SIZE - margin or local.z > REGION_SIZE - margin:
			continue
		var clear := true
		for other in islands:
			if other == a or other == b:
				continue
			var diff := other.position - target
			if Vector2(diff.x, diff.z).length() < margin * 2:
				clear = false
				break
		if clear:
			b.position = target
			a.seam = axis * a.radius * 1.16
			b.seam = a.seam - shift
			a.seam_width = minf(a.radius, b.radius) * 0.38
			b.seam_width = a.seam_width
			return
