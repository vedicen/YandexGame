extends SceneTree

func _initialize() -> void:
	_run.call_deferred()

func _run() -> void:
	var world = preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var wall := preload("res://entity/buildings/StoneWall.tscn")
	var initial := get_node_count()
	var start := Time.get_ticks_usec()
	for i in 10000:
		var point := Vector3((i % 100) * 3, 0, (i / 100) * 3)
		if not world.SpawnBuilding(wall, point, 0):
			quit(1)
			return
		if i + 1 in [100, 1000, 10000]:
			print("Building benchmark: ", i + 1, " walls, nodes=", get_node_count() - initial,
				", spawn ms=", (Time.get_ticks_usec() - start) / 1000.0)
			if i == 999 and "--small" in OS.get_cmdline_user_args():
				break
	quit()
