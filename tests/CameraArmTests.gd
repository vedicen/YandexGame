extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	# Keep the real camera rig and player collider, without spawning gameplay systems.
	var source := preload("res://entity/Player/player.tscn").instantiate()
	var body := CharacterBody3D.new()
	for path in ["CameraPivot", "CollisionShape3D"]:
		body.add_child(source.get_node(path).duplicate())
	source.free()
	root.add_child(body)
	var arm := body.get_node("CameraPivot/SpringArm3D") as SpringArm3D
	var camera := arm.get_node("Camera3D") as Camera3D
	await physics_frame
	await physics_frame
	assert(is_equal_approx(camera.position.z, 3.0), "Player must not block their camera")
	arm.SetBowAiming(true)
	await create_timer(0.08, true, true).timeout
	assert(camera.position.x > 0 and camera.position.x < 0.7, "Smooth shoulder transition")
	await create_timer(0.2, true, true).timeout
	assert(camera.position.is_equal_approx(Vector3(0.7, 0, 3)), "Right shoulder view")

	var wall := StaticBody3D.new()
	var collision := CollisionShape3D.new()
	var box := BoxShape3D.new()
	box.size = Vector3(2, 2, 0.04)
	collision.shape = box
	wall.add_child(collision)
	wall.rotation.y = PI / 2
	wall.position = arm.global_position + Vector3(0.55, 0, 3)
	root.add_child(wall)
	await physics_frame
	await physics_frame
	assert(camera.position.x > 0 and camera.position.x < 0.3, "Shoulder clearance")
	arm.SetBowAiming(false)
	await create_timer(0.25, true, true).timeout
	assert(is_zero_approx(camera.position.x), "Return to center after aiming")
	wall.rotation.y = 0
	wall.position = arm.global_position + Vector3.BACK * 1.5
	await physics_frame
	await physics_frame
	assert(camera.position.z > 1.1 and camera.position.z < 1.24, "Thin wall between pivot and camera")

	# The center ray misses the edge by 15 cm, but the swept sphere should catch it.
	wall.position.x = 1.15
	await create_timer(0.4, true, true).timeout
	assert(camera.position.z > 1.2 and camera.position.z < 1.4, "Corner clearance")

	wall.position = arm.global_position + Vector3.BACK * 0.15
	await physics_frame
	await physics_frame
	assert(camera.position.z < 0.13, "Wall overlaps the sphere at the origin")
	wall.queue_free()
	await physics_frame
	await physics_frame
	assert(camera.position.z > 0 and camera.position.z < 1, "Gradual camera return")
	await create_timer(0.4, true, true).timeout
	assert(is_equal_approx(camera.position.z, 3.0))
	var pivot := arm.get_parent() as Node3D
	var sphere := arm.shape as SphereShape3D
	pivot.rotate_y(0.3)
	arm._Process(0.1)
	assert(is_equal_approx(sphere.radius, 0.475))
	pivot.rotate_y(0.15)
	arm._Process(0.05)
	assert(is_equal_approx(sphere.radius, 0.475), "Same angular speed at different frame rates")
	pivot.rotate_x(0.5)
	arm._Process(0.01)
	assert(is_equal_approx(sphere.radius, 0.7), "Fast turn radius cap")
	arm._Process(0.05)
	assert(sphere.radius > 0.25 and sphere.radius < 0.7, "Smooth radius decay")
	await create_timer(0.8, true, true).timeout
	assert(is_equal_approx(sphere.radius, 0.25))
	var ground := StaticBody3D.new()
	var surface := CollisionShape3D.new()
	surface.shape = WorldBoundaryShape3D.new()
	ground.position.y = -1.0
	ground.add_child(surface)
	root.add_child(ground)
	await physics_frame
	pivot.rotation.x = deg_to_rad(80)
	await physics_frame
	await physics_frame
	assert(camera.global_position.y - ground.position.y > 0.55, "Clearance after rapid downward sweep")
	arm.SetBowAiming(true)
	pivot.rotation = Vector3(deg_to_rad(60), 0.4, 0)
	ground.queue_free()
	await create_timer(0.5, true, true).timeout
	var bow := preload("res://entity/Player/PlayerBowController.cs").new()
	body.add_child(bow)
	var forward := camera.project_ray_normal(camera.get_viewport().get_visible_rect().get_center())
	var origin := body.global_position + Vector3.UP
	var shot: Vector3 = bow.GetBowShotDirection(camera, body, origin, forward)
	var sky_target := camera.global_position + forward * 70
	assert(shot.is_equal_approx(origin.direction_to(sky_target)), "Sky shot converges 70 m from camera")
	var target := Area3D.new()
	target.collision_layer = 2
	var shape := CollisionShape3D.new()
	shape.shape = SphereShape3D.new()
	target.add_child(shape)
	target.position = camera.global_position + forward * 10
	root.add_child(target)
	await physics_frame
	await physics_frame
	shot = bow.GetBowShotDirection(camera, body, origin, forward)
	var impact := camera.global_position + forward * 9.5
	assert(shot.distance_to(origin.direction_to(impact)) < 0.001, "Arrow converges on centered hitbox")
	print("CameraArmTests: all checks passed")
	quit()
