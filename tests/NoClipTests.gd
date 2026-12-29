extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var floor_body := StaticBody3D.new()
	var collider := CollisionShape3D.new()
	var box := BoxShape3D.new()
	box.size = Vector3(20, 0.2, 20)
	collider.shape = box
	floor_body.add_child(collider)
	root.add_child(floor_body)
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	player.position.y = 1.1
	root.add_child(player)
	var arm := player.get_node("CameraPivot/SpringArm3D") as SpringArm3D
	var original := [player.collision_layer, player.collision_mask, arm.collision_mask]
	var console = player.get_node("GameConsole")
	var command := console.get_node("%CommandInput") as LineEdit
	var output := console.get_node("%Output") as RichTextLabel
	TranslationServer.set_locale("ru")
	console.Open()
	command.text_submitted.emit("noclip on")
	assert("Полёт включён" in output.get_parsed_text())
	command.text_submitted.emit("noclip on")
	assert(player.NoClip and not player.ApplyGravity and arm.collision_mask == 0)
	Input.action_press("crouch")
	for i in 5:
		await physics_frame
	assert(is_equal_approx(player.position.y, 1.1), "Typing must not move the player")
	console.Close()
	for i in 45:
		await physics_frame
	Input.action_release("crouch")
	assert(player.position.y < -1, "Crouch must descend through the floor")
	Input.action_press("jump")
	for i in 65:
		await physics_frame
	Input.action_release("jump")
	await physics_frame
	var height: float = player.position.y
	assert(height > 2, "Holding jump must fly up through the floor")
	for i in 15:
		await physics_frame
	assert(is_equal_approx(height, player.position.y))
	console.Open()
	TranslationServer.set_locale("en")
	command.text_submitted.emit("noclip off")
	assert("Noclip disabled" in output.get_parsed_text())
	assert(not player.NoClip and player.ApplyGravity)
	assert(original == [player.collision_layer, player.collision_mask, arm.collision_mask])
	command.text_submitted.emit("noclip on")
	command.text_submitted.emit("noclip of")
	console.Close()
	for i in 90:
		await physics_frame
	assert(player.is_on_floor() and player.position.y > 1)
	print("NoClipTests: all checks passed.")
	quit()
