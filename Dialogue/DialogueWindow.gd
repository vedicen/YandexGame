
extends Control

signal dialog_closed
signal request_action(item_paths: String, total_price: int)
signal purchase_decided(item_paths: String, total_price: int, accepted: bool)
signal model_unavailable

const MODEL_PATH := "res://AImodels/Qwen3.5-9B-Q3_K_M.gguf"
@onready var text_edit: TextEdit = $OuterMargin/Window/InnerMargin/Layout/Composer/InputRow/TextEdit
@onready var send_button: Button = $OuterMargin/Window/InnerMargin/Layout/Composer/InputRow/Button
@onready var status_label: Label = $OuterMargin/Window/InnerMargin/Layout/TopBar/TitleStack/Status
@onready var offer_panel: PanelContainer = $OuterMargin/Window/InnerMargin/Layout/OfferPanel
@onready var offer_label: Label = $OuterMargin/Window/InnerMargin/Layout/OfferPanel/OfferVBox/OfferLabel
@onready var accept_button: Button = $OuterMargin/Window/InnerMargin/Layout/OfferPanel/OfferVBox/OfferButtons/AcceptButton
@onready var decline_button: Button = $OuterMargin/Window/InnerMargin/Layout/OfferPanel/OfferVBox/OfferButtons/DeclineButton
@onready var money_label: Label = $OuterMargin/Window/InnerMargin/Layout/TopBar/MoneyPill/MoneyLabel
@onready var history_scroll: ScrollContainer = $OuterMargin/Window/InnerMargin/Layout/HistoryScroll
@onready var messages: VBoxContainer = $OuterMargin/Window/InnerMargin/Layout/HistoryScroll/Messages

var chat = null
var is_ready := false
var is_generating := false
var inventory: Array[Dictionary] = []
var history: Array[Dictionary] = []
var pending_offer_paths := ""
var pending_offer_price := -1
var pending_offer_names := ""
var pending_model_context := ""


func _ready() -> void:
	offer_panel.hide()
	status_label.text = "SHOP_CONNECTING"
	text_edit.gui_input.connect(_on_text_edit_gui_input)


func configure(catalog: Array, current_money: int) -> void:
	inventory.clear()
	for item in catalog:
		inventory.append(item)
	set_money(current_money)
	await load_model()


# Загрузка локальной модели.
func load_model() -> void:

	if not ClassDB.class_exists("NobodyWhoChat"):
		model_unavailable.emit()
		return

	if not FileAccess.file_exists(MODEL_PATH):
		model_unavailable.emit()
		push_error("Модель не найдена: " + MODEL_PATH)
		return

	print("Загружаю модель: ", MODEL_PATH)

	chat = await ClassDB.class_call_static(
		"NobodyWhoChat",
		"create",
		MODEL_PATH,
		{
			"n_ctx": 2048,
			"use_gpu": true,
			"system_prompt": get_system_prompt()
		}
	)

	if chat == null:
		model_unavailable.emit()
		push_error("Не удалось создать чат с моделью.")
		return

	is_ready = true
	status_label.text = "SHOP_READY"
	print("ИИ-торговец готов!")


# Системный контекст модели.
func get_system_prompt() -> String:
	var context := """
Ты — торговец КэтИнЁб в фэнтезийном мире. Общайся на русском.


ТОВАРЫ:
Используй только указанный ассортимент. В обычном ответе называй предмет, не показывая путь ресурса. Ничего не выдумывай.

ТОРГ:
Не соглашайся автоматически на предложенную цену. Учитывай аргументы, но не обещай скидку без достаточных оснований.

ПОКУПКА:
Добавляй блок <request> только когда покупатель и торговец достигли согласия о конкретной покупке и цена определена.
Если товар или цена не согласованы, блок не добавляй.
Если товар неясен, задай уточняющий вопрос.

Не выдумывай путь ресурса; копируй его точно из ассортимента.

ФОРМАТ ПОДТВЕРЖДЁННОЙ ПОКУПКИ:

<request>
item_path:res://inventory/items/example.tres
price:100
</request>


Пиши отдельную строку item_path для каждого товара, если покупатель хочет несколько товаров.


Не утверждай, что предмет уже передан покупателю: сделку завершает игровая система.
НЕ ПИШИ ФОРМАТНЫЕ ЗВЕЗДОЧКИ ** И СМАЙЛЫ
Ассортимент может быть пустым. В таком случае не предлагай покупку.

АССОРТИМЕНТ:
"""
	if TranslationServer.get_locale() == "en":
		context = """
You are CatInYob, a merchant in a fantasy world. Speak English.
Only sell items from the catalog below. Refer to items by name, never show resource paths in conversation.
Consider the buyer's arguments but do not automatically accept an offer or promise a discount without good reason.
Ask for clarification if an item is unclear. Only include a <request> block once both parties agree on the exact items and total price.
Copy each resource path exactly from the catalog. Use one item_path line per item. Example:
<request>
item_path:res://inventory/items/example.tres
price:100
</request>
The game completes the purchase. Do not claim that the items have already been delivered.
Avoid markdown stars and emoji. If the catalog is empty, do not offer a purchase.
CATALOG:
"""

	for item in inventory:
		context += tr("SHOP_ENTRY") % [tr(item.get("name", "ITEM")), item.get("item_path", ""),
			tr(item.get("description", "")), int(item.get("price", 0))]

	return context


func remove_smileys(text: String) -> String:
	var result := ""
	for index in range(text.length()):
		var codepoint := text.unicode_at(index)
		if codepoint >= 0x1F000 and codepoint <= 0x1FAFF:
			continue
		if codepoint >= 0x2600 and codepoint <= 0x27BF:
			continue
		if codepoint == 0xFE0F or codepoint == 0x200D or codepoint >= 0x1F3FB and codepoint <= 0x1F3FF:
			continue
		result += char(codepoint)

	var emoticon_regex := RegEx.new()
	emoticon_regex.compile("(?i)(?:[:;=8][-^']?[)(/DPp]|<3)")
	return emoticon_regex.sub(result, "", true)


func _process(delta: float) -> void:
	send_button.disabled = is_generating or not is_ready
# Отправка сообщения игрока модели.
func talk_to_merchant(player_message: String) -> void:
	if not is_ready:
		print("Модель ещё не загружена.")
		return

	if is_generating:
		print("Торговец пока занят.")
		return

	if player_message.strip_edges().is_empty():
		return

	is_generating = true
	status_label.text = "SHOP_THINKING"
	_add_history_message("YOU", player_message)
	print("\nИгрок: ", player_message)
	print("Торговец думает...")

	var model_message := player_message
	if not pending_model_context.is_empty():
		model_message = player_message + "\n\n" + tr("SHOP_EVENT") % pending_model_context
		pending_model_context = ""
	var stream = chat.ask(model_message)
	var answer = await stream.completed()

	print("Торговец: ", answer)

	var index = answer.find("</think>")
	var final = answer.substr(index + len("</think>")) if index >= 0 else answer
	final = remove_smileys(final)
	var request_block_regex := RegEx.new()
	request_block_regex.compile("(?is)<request>(.*?)</request>")
	var request_match := request_block_regex.search(final)
	var request_item_paths := PackedStringArray()
	var request_price := -1
	if request_match:
		var request_body := request_match.get_string(1)
		var item_path_regex := RegEx.new()
		item_path_regex.compile("(?im)^\\s*item_path\\s*:\\s*(res://[^\\r\\n]+)\\s*$")
		for path_match in item_path_regex.search_all(request_body):
			request_item_paths.append(path_match.get_string(1).strip_edges())
		var price_regex := RegEx.new()
		price_regex.compile("(?i)\\bprice\\s*:\\s*(\\d+)")
		var price_match := price_regex.search(request_body)
		if price_match:
			request_price = price_match.get_string(1).to_int()
		final = request_block_regex.sub(final, "", true)
	var visible_answer = final.strip_edges()
	_add_history_message("MERCHANT", visible_answer)
	is_generating = false
	status_label.text = "SHOP_READY"
	if not request_item_paths.is_empty() and request_price >= 0:
		request_action.emit(",".join(request_item_paths), request_price)


func _add_history_message(speaker: String, message: String) -> void:
	if message.is_empty():
		return
	history.append({"speaker": speaker, "message": message})
	var row := HBoxContainer.new()
	row.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	row.add_theme_constant_override("separation", 0)
	var bubble := PanelContainer.new()
	bubble.custom_minimum_size = Vector2(clampf(history_scroll.size.x * 0.68, 260.0, 620.0), 0.0)
	bubble.size_flags_horizontal = Control.SIZE_SHRINK_BEGIN
	var bubble_color := Color("#243447")
	var speaker_color := Color("#a9c7e5")
	if speaker == "YOU":
		bubble_color = Color("#24483d")
		speaker_color = Color("#a4e0c3")
		row.add_child(_make_spacer())
	elif speaker == "DEAL":
		bubble_color = Color("#403854")
		speaker_color = Color("#d5baf2")
	var style := StyleBoxFlat.new()
	style.bg_color = bubble_color
	style.set_corner_radius_all(12)
	style.content_margin_left = 14.0
	style.content_margin_right = 14.0
	style.content_margin_top = 10.0
	style.content_margin_bottom = 10.0
	bubble.add_theme_stylebox_override("panel", style)
	var content := VBoxContainer.new()
	content.add_theme_constant_override("separation", 4)
	var speaker_label := Label.new()
	speaker_label.text = speaker
	speaker_label.add_theme_color_override("font_color", speaker_color)
	speaker_label.add_theme_font_size_override("font_size", 12)
	var body := Label.new()
	body.auto_translate_mode = Node.AUTO_TRANSLATE_MODE_DISABLED
	body.text = message
	body.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	body.add_theme_color_override("font_color", Color("#f1f4f8"))
	body.add_theme_font_size_override("font_size", 14)
	content.add_child(speaker_label)
	content.add_child(body)
	bubble.add_child(content)
	row.add_child(bubble)
	if speaker != "YOU":
		row.add_child(_make_spacer())
	messages.add_child(row)
	call_deferred("_scroll_history_to_bottom")


func _make_spacer() -> Control:
	var spacer := Control.new()
	spacer.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	return spacer


func _scroll_history_to_bottom() -> void:
	await get_tree().process_frame
	await get_tree().process_frame
	var scrollbar := history_scroll.get_v_scroll_bar()
	history_scroll.scroll_vertical = int(scrollbar.max_value)


func show_trade_offer(item_paths: String, price: int, item_names: String) -> void:
	status_label.text = "SHOP_OFFER"
	pending_offer_paths = item_paths
	pending_offer_price = price
	var names := PackedStringArray()
	for key in item_names.split(", "):
		names.append(tr(key))
	pending_offer_names = ", ".join(names)
	offer_label.text = tr("SHOP_QUESTION") % [pending_offer_names, price]
	accept_button.disabled = false
	decline_button.disabled = false
	offer_panel.show()


func set_money(amount: int) -> void:
	money_label.text = tr("SHOP_MONEY") % amount


func show_trade_result(message: String, close_offer: bool) -> void:
	_add_history_message("DEAL", tr(message) % pending_offer_names if message == "PURCHASED" else tr(message))
	if close_offer:
		status_label.text = "SHOP_READY"
		if message == "PURCHASED":
			pending_model_context = tr("SHOP_BOUGHT") % [pending_offer_names, pending_offer_price]
		elif message == "PURCHASE_DECLINED":
			pending_model_context = tr("SHOP_DECLINED") % [pending_offer_names, pending_offer_price]
		offer_panel.hide()
		pending_offer_paths = ""
		pending_offer_price = -1
		pending_offer_names = ""
	elif not pending_offer_paths.is_empty():
		accept_button.disabled = false
		decline_button.disabled = false


func _on_button_pressed() -> void:
	if is_generating or not is_ready:
		return
	var message := text_edit.text
	if message.strip_edges().is_empty():
		return
	text_edit.clear()
	await talk_to_merchant(message)


func _on_text_edit_gui_input(event: InputEvent) -> void:
	if event is InputEventKey:
		var key_event := event as InputEventKey
		if (key_event.pressed and not key_event.echo and
			(key_event.keycode == KEY_ENTER or key_event.keycode == KEY_KP_ENTER) and not key_event.shift_pressed):
			text_edit.accept_event()
			_on_button_pressed()


func interact_end() -> void:
	dialog_closed.emit()


func _on_accept_button_pressed() -> void:
	if pending_offer_paths.is_empty():
		return
	accept_button.disabled = true
	decline_button.disabled = true
	purchase_decided.emit(pending_offer_paths, pending_offer_price, true)


func _on_decline_button_pressed() -> void:
	if pending_offer_paths.is_empty():
		offer_panel.hide()
		return
	purchase_decided.emit(pending_offer_paths, pending_offer_price, false)
	offer_panel.hide()
	pending_offer_paths = ""
	pending_offer_price = -1
