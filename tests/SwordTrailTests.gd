extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var pivot := Node3D.new()
	pivot.position = Vector3(3, 1, 4)
	root.add_child(pivot)
	var tip := Marker3D.new()
	tip.position = Vector3.RIGHT
	pivot.add_child(tip)
	var trail = preload("res://VFX/Trails/SwordTrail.cs").new()
	trail.TrailShader = preload("res://VFX/Trails/SimpleAirTrail.gdshader")
	pivot.add_child(trail)
	trail.set_process(false)
	trail.Configure(pivot, tip)
	var start := tip.global_position
	trail.BeginTrail()
	pivot.rotate_y(0.3)
	trail._Process(0.01)
	var points: PackedVector3Array = trail.mesh.surface_get_arrays(0)[Mesh.ARRAY_VERTEX]
	pivot.rotate_y(PI / 2)
	pivot.position += Vector3.FORWARD
	assert(trail.to_global(points[1]).is_equal_approx(start))
	trail._Process(0.01)
	points = trail.mesh.surface_get_arrays(0)[Mesh.ARRAY_VERTEX]
	assert(trail.to_global(points[1]).is_equal_approx(start))
	assert(trail.to_global(points[-1]).is_equal_approx(tip.global_position))
	trail.EndTrail()
	pivot.rotate_y(PI / 2)
	assert(trail.to_global(points[1]).is_equal_approx(start))
	trail._Process(1.0)
	assert(trail.mesh.get_surface_count() == 0)
	print("SwordTrailTests: all checks passed.")
	quit()
