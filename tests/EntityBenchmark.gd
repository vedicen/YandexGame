extends SceneTree

# CPU benchmark with a populated detection area and no live network or saves.
func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var world = preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var actor = preload("res://entity/AnimatedEnemy/Enemys/EnemyGolem.tscn").instantiate()
	actor.ApplyGravity = false
	world.add_child(actor)
	var ai = actor.get_node("EnemyAIComponent")
	ai.set_physics_process(false)
	for i in range(100):
		var body = preload("res://entity/entity.tscn").instantiate()
		body.ApplyGravity = false
		body.position = Vector3(i % 10 - 5, 0, i / 10 - 5)
		world.add_child(body)
	for i in range(1000):
		world.add_child(Node3D.new())
	for i in range(4):
		await physics_frame
	var count: int = ai.DetectionArea.get_overlapping_bodies().size()
	assert(count >= 100)
	var start := Time.get_ticks_usec()
	for i in range(1000):
		ai.RescanTargets()
	print("1000 AI scans (ms): ", (Time.get_ticks_usec() - start) / 1000.0, " bodies=", count)
	start = Time.get_ticks_usec()
	for i in range(50):
		world.RegisterExistingEntities()
	print("50 entity registration passes (ms): ", (Time.get_ticks_usec() - start) / 1000.0)
	world.queue_free()
	await process_frame
	quit()
