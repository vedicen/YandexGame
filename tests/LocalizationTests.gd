extends SceneTree

# Use an isolated /tmp/yg-locale-* profile. Run again with -- reload.
func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	if not OS.get_user_data_dir().begins_with("/tmp/yg-locale-"):
		quit(1)
		return
	if OS.get_cmdline_user_args().has("reload"):
		assert(TranslationServer.get_locale() == "en" and tr("SETTINGS") == "Settings")
		print("LocalizationTests reload: all checks passed.")
		quit()
		return
	var world := preload("res://scenes/base_scene.tscn").instantiate()
	root.add_child(world)
	current_scene = world
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	world.get_node("Players").add_child(player)
	player.set_physics_process(false)
	var console = player.get_node("GameConsole")
	var inventory = player.get_node("InventoryUI")
	var settings := preload("res://UI/SettingsMenu.tscn").instantiate()
	world.add_child(settings)
	var tabs := settings.get_node("Center/Panel/Margin/Content/Tabs") as TabContainer
	tabs.current_tab = 1
	var language := tabs.get_node("Игра/LanguageRow/Language") as OptionButton
	var merchant := preload("res://Dialogue/DialogueWindow.tscn").instantiate()
	world.add_child(merchant)
	for index in [0, 1]:
		language.select(index)
		language.item_selected.emit(index)
		await process_frame
		var ru: bool = index == 0
		assert(TranslationServer.get_locale() == ("ru" if ru else "en"))
		assert(tr("SETTINGS") == ("Настройки" if ru else "Settings"))
		assert(tr("ITEM_TIP").contains("\n"))
		assert(tr("BUILD_FURNACE") == ("Печь" if ru else "Furnace"))
		assert(tabs.get_node("Графика/RendererStatus").text.begins_with("Сейчас:" if ru else "Current:"))
		assert(inventory.find_child("MoneyLabel", true, false).text.begins_with("Деньги:" if ru else "Gold:"))
		console.Open()
		console.get_node("%CommandInput").text_submitted.emit("give")
		assert(console.get_node("%Output").get_parsed_text().contains("Использование:" if ru else "Usage:"))
		console.Close()
		merchant.show_trade_offer("test", 42, "ITEM_AXE, ITEM_WOOD")
		assert(merchant.offer_label.text.contains("Топор, Бревно" if ru else "Axe, Log"))
		merchant.show_trade_result("PURCHASED", true)
		assert(merchant.history.back().message == ("Куплено: Топор, Бревно." if ru else "Purchased: Axe, Log."))
		inventory.Open(null)
		await process_frame
		inventory.Close()
	print("LocalizationTests: all checks passed.")
	quit()
