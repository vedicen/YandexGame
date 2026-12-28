extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	TranslationServer.set_locale("ru")
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	world.get_node("Players").add_child(player)
	player.set_physics_process(false)
	await process_frame
	world.get_node("WorldLoading").hide()
	var bag = player.get_node("EquipmentComponent")
	var arrows := preload("res://inventory/items/arrow.tres")
	var bow := preload("res://inventory/items/equips/bow.tres")
	for i in range(1, bag.GetArmorSlotIndex(0)):
		bag.Slots[i] = null
	for item in [bow, arrows, preload("res://inventory/items/equips/iron_sword.tres"),
		preload("res://inventory/items/equips/bronze_helmet.tres"), preload("res://inventory/items/wood.tres"),
		preload("res://inventory/items/speed_potion.tres"), preload("res://inventory/items/stone.tres")]:
		bag.Add(item, 35 if item == arrows else 1)
	var ui = player.get_node("InventoryUI")
	ui.Open(null)
	await create_timer(0.3).timeout
	var content = ui.get_node("Root/Panel/Margin/VBox/Tabs/Инвентарь/MainArea/Scroll/Content")
	var grid = content.get_node("Grids").get_child(0)
	var cells = grid.get_node("Slots")
	var click := InputEventMouseButton.new()
	click.button_index = MOUSE_BUTTON_LEFT
	click.pressed = true
	cells.get_child(0)._GuiInput(click)
	await create_timer(0.2).timeout
	print("Inventory layout: ", content.size, " in ", content.get_parent().size)
	assert(content.size.x <= content.get_parent().size.x and content.size.y <= content.get_parent().size.y)
	assert(cells.columns == 5 and cells.get_child_count() == 20)
	var activate = content.find_child("Activate", true, false)
	assert(activate.is_visible_in_tree())
	activate.pressed.emit()
	assert(bag.Slots[0].Item == bow)
	var service = world.get_node("InventoryService")
	service.Send("split", player, str(bag.get_path()), 2, str(bag.get_path()), 10, -1)
	assert(bag.Slots[2].ItemCount == 18 and bag.Slots[10].ItemCount == 17)
	var preview = content.get_node("EquipmentColumn/Preview/Character")
	var drag := {"source": str(bag.get_path()), "index": 2, "revision": service.Revision}
	assert(not preview._can_drop_data(Vector2.ZERO, drag))
	drag.index = 4
	assert(preview._can_drop_data(Vector2.ZERO, drag))
	preview._drop_data(Vector2.ZERO, drag)
	var helmet_slot: int = bag.GetArmorSlotIndex(0)
	assert(bag.Slots[helmet_slot].Item == preload("res://inventory/items/equips/bronze_helmet.tres"))
	await create_timer(0.15).timeout
	var camera := preview.find_children("*", "Camera3D", true, false)[0] as Camera3D
	var head = preview.find_children("*", "BoneAttachment3D", true, false).filter(
		func(n): return n.bone_name.to_lower().ends_with("head"))[0]
	var helmet := head.get_child(0) as MeshInstance3D
	var center := helmet.to_global(helmet.get_aabb().get_center())
	var pixels_per_meter: float = preview.size.y / camera.size
	var point: Vector2 = camera.unproject_position(center) * preview.size / Vector2(camera.get_viewport().size)
	assert(preview.Pick(point + Vector2.RIGHT * 0.31 * pixels_per_meter) == -1)
	point += Vector2.RIGHT * 0.27 * pixels_per_meter
	assert(preview.Pick(point) == helmet_slot, "Hover just outside the visible helmet should select it")
	print("Helmet at ", point, " in ", preview.size)
	var mouse := InputEventMouseMotion.new()
	mouse.position = preview.global_position + point
	root.push_input(mouse, true)
	await process_frame
	await process_frame
	if OS.get_cmdline_user_args().has("capture"):
		await RenderingServer.frame_post_draw
		root.get_texture().get_image().save_png("user://inventory.png")
	assert(point != Vector2.ZERO)
	assert(root.gui_get_hovered_control() == preview)
	assert(preview.find_children("*", "MeshInstance3D", true, false).any(func(m): return m.material_overlay is ShaderMaterial))
	var remove := InputEventMouseButton.new()
	remove.button_index = MOUSE_BUTTON_RIGHT
	remove.pressed = true
	remove.position = point
	preview._gui_input(remove)
	assert(not bag.Slots[helmet_slot] and bag.Slots[0].Item == bow)
	await create_timer(0.1).timeout
	var bow_point := Vector2.ZERO
	for y in range(int(preview.size.y / 3), int(preview.size.y), 3):
		for x in range(0, int(preview.size.x), 3):
			if preview.Pick(Vector2(x, y)) == 0:
				bow_point = Vector2(x, y)
				break
		if bow_point != Vector2.ZERO: break
	assert(bow_point != Vector2.ZERO)
	var start: Vector2 = preview.global_position + bow_point
	mouse.position = start
	root.push_input(mouse, true)
	click.position = start
	root.push_input(click, true)
	mouse.button_mask = MOUSE_BUTTON_MASK_LEFT
	mouse.position = cells.get_child(8).get_global_rect().get_center()
	mouse.relative = mouse.position - start
	root.push_input(mouse, true)
	assert(root.gui_is_dragging())
	click.pressed = false
	click.position = mouse.position
	root.push_input(click, true)
	assert(not bag.Slots[0] and bag.Slots[9].Item == bow)
	# A world-space slash trail must not shift the inventory target away from the sword.
	player.global_position = Vector3(250, 12, -180)
	var sword := preload("res://inventory/items/equips/iron_sword.tres")
	drag.index = 3
	drag.revision = service.Revision
	preview._drop_data(Vector2.ZERO, drag)
	assert(bag.Slots[0].Item == sword)
	await create_timer(0.15).timeout
	click.pressed = true
	cells.get_child(1)._GuiInput(click)
	var hand = preview.find_children("*", "BoneAttachment3D", true, false).filter(
		func(n): return n.bone_name.to_lower().ends_with("righthand"))[0]
	var blade = player.get_node("Model").find_child("IronSwordScene", true, false)
	for location in [Vector3.ZERO, blade.get_node("BladeBase").position, blade.get_node("BladeTip").position]:
		var pixel := camera.unproject_position(hand.to_global(location))
		point = pixel * preview.size / Vector2(camera.get_viewport().size)
		assert(Rect2(Vector2.ZERO, preview.size).has_point(point))
		assert(preview.Pick(point) == 0, "Sword must be selectable at both the hand and blade")
	click.position = preview.global_position + point
	root.push_input(click, true)
	click.pressed = false
	root.push_input(click, true)
	assert(bag.Slots[0].Item == sword, "Inspecting must not unequip the sword")
	var description = content.get_node("Inspector").find_children("*", "Label", true, false).filter(
		func(n): return n.text == tr(sword.Description))
	assert(description.size() == 1 and description[0].is_visible_in_tree() and activate.text == "INV_REMOVE")
	remove.position = point
	preview._gui_input(remove)
	assert(not bag.Slots[0] and player.CountInInventory(sword) == 1)
	await process_frame
	await process_frame
	assert(description[0].text == tr(sword.Description) and activate.text == "INV_EQUIP")
	var pickaxe := preload("res://inventory/items/equips/pickaxe.tres")
	bag.Add(pickaxe, 1)
	drag.index = bag.Slots.find_custom(func(s): return s and s.Item == pickaxe)
	drag.revision = service.Revision
	preview._drop_data(Vector2.ZERO, drag)
	await create_timer(0.15).timeout
	assert(bag.Slots[0].Item == pickaxe)
	hand = preview.find_children("*", "BoneAttachment3D", true, false).filter(
		func(n): return n.bone_name.to_lower().ends_with("righthand"))[0]
	assert(hand.get_child_count() == 4, "Missing pickaxe geometry in preview")
	var head_pixel := camera.unproject_position(hand.get_child(1).global_position)
	remove.position = head_pixel * preview.size / Vector2(camera.get_viewport().size)
	assert(preview.Pick(remove.position) == 0)
	preview._gui_input(remove)
	assert(not bag.Slots[0] and player.CountInInventory(pickaxe) == 1)
	drag.index = 9
	drag.revision = service.Revision
	preview._drop_data(Vector2.ZERO, drag)
	assert(bag.Slots[0].Item == bow)
	click.pressed = true
	ui.Close()
	var chest := preload("res://entity/interact/chest.tscn").instantiate()
	world.add_child(chest)
	chest.global_position = player.global_position
	service.Send("open", player, str(chest.get_path()), -1, "", -1, -1)
	ui.Open(chest)
	await process_frame
	await process_frame
	assert(not content.get_node("Inspector").visible)
	assert(content.get_node("Grids").get_child_count() == 2)
	var sword_slot: int = bag.Slots.find_custom(func(s): return s and s.Item == sword)
	assert(sword_slot > 0)
	click.shift_pressed = true
	content.get_node("Grids").get_child(0).get_node("Slots").get_child(sword_slot - 1)._GuiInput(click)
	assert(chest.get_node("InventoryComponent").Slots[0].Item == sword)
	assert(bag.Slots[0].Item == bow)
	ui.Close()
	print("InventoryLayoutTests: all checks passed")
	quit()
