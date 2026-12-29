extends SceneTree

const WOOD := preload("res://inventory/items/wood.tres")
const STICK := preload("res://inventory/items/stick.tres")
const FLINT := preload("res://inventory/items/flint.tres")
const GRANITE := preload("res://inventory/items/stone.tres")
const PICK := preload("res://inventory/items/equips/pickaxe.tres")
const HAMMER := preload("res://inventory/items/equips/hammer.tres")


func _initialize() -> void:
	_run.call_deferred()


func _click(control: Control, button := MOUSE_BUTTON_LEFT) -> void:
	var mouse := InputEventMouseMotion.new()
	mouse.position = control.get_global_rect().get_center()
	root.push_input(mouse, true)
	assert(root.gui_get_hovered_control() == control)
	for pressed in [true, false]:
		var event := InputEventMouseButton.new()
		event.button_index = button
		event.position = mouse.position
		event.pressed = pressed
		root.push_input(event, true)


func _run() -> void:
	assert(HAMMER.Blueprints.size() == 10)
	for blueprint in HAMMER.Blueprints:
		assert(blueprint.BuildingScene and not blueprint.Costs.is_empty())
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
	var end: int = bag.GetArmorSlotIndex(0)
	for i in range(1, end):
		bag.Slots[i] = null
	bag.Add(STICK, 6)
	bag.Add(FLINT, 9)
	var ui = player.find_child("InventoryUI", true, false)
	ui.Open(null)
	var layout := ui.get_node("Root/Panel/Margin/VBox") as VBoxContainer
	var tabs := layout.get_node("Tabs") as TabContainer
	var grid := tabs.get_node("Крафт/CraftScroll/Body/Recipes") as GridContainer
	var panel := tabs.get_node("Крафт/CraftScroll/Body/Details/Info") as VBoxContainer
	var create := panel.get_node("Create") as Button
	var amount := panel.get_node("Amount") as HSlider
	assert(tabs.current_tab == 0 and tabs.get_node("Инвентарь/MainArea").is_visible_in_tree())
	tabs.current_tab = 1
	await process_frame
	await process_frame
	assert(grid.is_visible_in_tree() and grid.get_child_count() == 4)
	var first := grid.get_children().filter(func(cell): return cell.get_node("Content/NameLabel").text == tr(PICK.DisplayName)).front() as Control
	assert(first.tooltip_text.is_empty())
	var locked := grid.get_children().filter(func(cell): return cell.get_node("Content/NameLabel").text == tr(HAMMER.DisplayName)).front() as Control
	assert(locked.modulate.r < first.modulate.r and locked.tooltip_text.is_empty())
	_click(locked)
	assert(create.disabled and panel.visible and player.CountInInventory(STICK) == 6)
	_click(first, MOUSE_BUTTON_RIGHT)
	assert(not create.disabled and amount.max_value == 3 and amount.value == 1)
	assert(panel.get_node("Preview/View/Pivot").get_child_count() == 1)
	assert(player.CountInInventory(FLINT) == 9)
	amount.value = 3
	assert(panel.get_node("Costs").get_parsed_text().contains("6/6"))
	assert(panel.get_node("Costs").get_parsed_text().contains("9/9"))
	await process_frame
	await process_frame
	_click(create)
	await process_frame
	await process_frame
	assert(player.CountInInventory(STICK) == 0 and player.CountInInventory(FLINT) == 0 and player.CountInInventory(PICK) == 3)
	assert(create.disabled and not amount.editable)
	assert(panel.get_node("Costs").get_parsed_text().contains("0/3") and first.modulate.r < 1)
	var service = world.get_node("InventoryService")
	bag.Add(WOOD, 3)
	bag.Add(STICK, 4)
	bag.Add(FLINT, 2)
	service.Send("craft", player, "res://inventory/recipes/pocket/axe.tres", 1, "", -1, -1)
	assert(player.CountInInventory(preload("res://inventory/items/equips/axe.tres")) == 1)
	assert(player.CountInInventory(STICK) == 2 and player.CountInInventory(FLINT) == 0)
	service.Send("craft", player, "res://inventory/recipes/pocket/hammer.tres", 1, "", -1, -1)
	assert(player.CountInInventory(HAMMER) == 1 and player.CountInInventory(WOOD) == 0 and player.CountInInventory(STICK) == 0)
	# A full backpack must allow exactly the craft that empties a stack.
	for i in range(1, end):
		bag.Slots[i] = preload("res://inventory/Stack.cs").new()
		bag.Slots[i].Item = GRANITE
	bag.Slots[1].Item = STICK
	bag.Slots[1].ItemCount = 3
	bag.Slots[3].Item = FLINT
	bag.Slots[3].ItemCount = 24
	bag.NotifyChanged()
	await process_frame
	await process_frame
	assert(panel.get_node("Reason").text == tr("BACKPACK_FULL"))
	service.Send("craft", player, "res://inventory/recipes/pocket/pickaxe.tres", 1, "", -1, -1)
	assert(player.CountInInventory(STICK) == 3 and player.CountInInventory(PICK) == 0)
	bag.Slots[1].ItemCount = 2
	service.Send("craft", player, "res://inventory/recipes/pocket/pickaxe.tres", 1, "", -1, -1)
	assert(bag.Slots[1].Item == PICK and player.CountInInventory(STICK) == 0)
	bag.Slots[1].Item = STICK
	bag.Slots[1].ItemCount = 21
	bag.Slots[3].ItemCount = 20
	# Only two more picks fit in the existing stack.
	bag.Slots[2].Item = PICK
	bag.Slots[2].ItemCount = PICK.MaxStackSize - 2
	bag.NotifyChanged()
	await process_frame
	await process_frame
	assert(amount.max_value == 2 and amount.editable)
	service.Send("craft", player, "res://inventory/recipes/pocket/pickaxe.tres", 3, "", -1, -1)
	assert(player.CountInInventory(STICK) == 21 and player.CountInInventory(PICK) == PICK.MaxStackSize - 2)
	ui.Close()
	ui.Open(null)
	assert(tabs.current_tab == 0 and not grid.is_visible_in_tree())
	ui.Close()
	for i in range(1, end):
		bag.Slots[i] = null
	const ORE := preload("res://inventory/items/iron_ore.tres")
	const INGOT := preload("res://inventory/items/iron_ingot.tres")
	const SWORD := preload("res://inventory/items/equips/iron_sword.tres")
	const SMELT := "res://inventory/recipes/smelting/iron_ingot.tres"
	const FORGE := "res://inventory/recipes/advanced/iron_sword.tres"
	bag.Add(ORE, 6)
	bag.Add(WOOD, 1)
	bag.Add(STICK, 2)
	assert(world.SpawnBuilding(HAMMER.Blueprints[5].BuildingScene, Vector3.RIGHT, 0))
	var oven = world.get_node("Buildings").get_child(0)
	assert(oven.zone_using and oven.interaction_name == "BUILD_FURNACE")
	oven.interact(player)
	await process_frame
	await process_frame
	assert(grid.is_visible_in_tree() and grid.get_child_count() == 1)
	_click(grid.get_child(0))
	assert(amount.max_value == 3)
	amount.value = 2
	await process_frame
	await process_frame
	_click(create)
	await process_frame
	await process_frame
	assert(create.disabled and panel.get_node("Progress").visible)
	service.Send("craft", player, SMELT, 1, str(oven.get_path()), -1, -1)
	assert(player.CountInInventory(ORE) == 2 and player.CountInInventory(WOOD) == 0)
	oven._Process(10.0)
	await process_frame
	await process_frame
	assert(create.text == tr("COLLECT").format([1]) and not create.disabled)
	_click(create)
	await process_frame
	await process_frame
	assert(player.CountInInventory(INGOT) == 1 and create.disabled and oven.is_processing())
	service.Send("collect_smelt", player, SMELT, 1, str(oven.get_path()), -1, -1)
	service.Send("craft", player, SMELT, 1, str(oven.get_path()), -1, -1)
	assert(player.CountInInventory(INGOT) == 1 and player.CountInInventory(ORE) == 2)
	player.CloseInventory()
	player.position = Vector3.RIGHT * 10
	oven._Process(10.0)
	service.Send("collect_smelt", player, SMELT, 1, str(oven.get_path()), -1, -1)
	assert(player.CountInInventory(INGOT) == 1)
	player.position = Vector3.ZERO
	oven.interact(player)
	await process_frame
	await process_frame
	assert(create.text.begins_with(tr("COLLECT").get_slice("{", 0)) and not create.disabled)
	_click(create)
	await process_frame
	await process_frame
	assert(player.CountInInventory(INGOT) == 2 and amount.max_value == 1)
	service.Send("craft", player, SMELT, 1, str(oven.get_path()), -1, -1)
	oven._Process(10.0)
	service.Send("collect_smelt", player, SMELT, 1, str(oven.get_path()), -1, -1)
	assert(player.CountInInventory(INGOT) == 3)
	player.CloseInventory()
	service.Send("craft", player, FORGE, 1, "", -1, -1)
	assert(player.CountInInventory(INGOT) == 3)
	assert(world.SpawnBuilding(HAMMER.Blueprints[4].BuildingScene, Vector3.LEFT, 0))
	var bench = world.get_node("Buildings").get_child(1)
	bench.interact(player)
	await process_frame
	await process_frame
	assert(grid.get_child_count() == 5)
	_click(grid.get_child(0))
	await process_frame
	await process_frame
	_click(create)
	assert(player.CountInInventory(SWORD) == 1 and player.CountInInventory(INGOT) == 0)
	player.CloseInventory()
	print("CraftingTests: all checks passed.")
	quit()
