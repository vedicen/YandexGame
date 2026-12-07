extends NinePatchRect

signal pressed

@export var label_text: String = ""

@onready var arrow: TextureRect = $Arrow
@onready var arrow_2: TextureRect = $Arrow2

var mouse_pressed := false
var accept_pressed := false
var mouse_focused := false


func _ready() -> void:
	$Label.text = label_text
	mouse_entered.connect(_show_arrow)
	mouse_exited.connect(_update_arrow_visibility)
	focus_entered.connect(_on_focus_entered)
	focus_exited.connect(_update_arrow_visibility)
	_update_arrow_visibility()


func _gui_input(event: InputEvent) -> void:
	if event is InputEventMouseButton:
		var mouse_event := event as InputEventMouseButton
		if mouse_event.button_index == MOUSE_BUTTON_LEFT and mouse_event.pressed:
			mouse_focused = true
			mouse_pressed = true
			grab_focus()
			accept_event()
		elif mouse_event.button_index == MOUSE_BUTTON_LEFT and mouse_pressed:
			mouse_pressed = false
			if get_global_rect().has_point(get_global_mouse_position()):
				pressed.emit()
			_update_arrow_visibility()
			accept_event()
	elif event is InputEventKey and (event as InputEventKey).pressed:
		mouse_focused = false
		_update_arrow_visibility()
		if event.is_action_pressed("ui_accept") and has_focus() and not accept_pressed:
			accept_pressed = true
			accept_event()
	elif event.is_action_pressed("ui_accept") and has_focus() and not accept_pressed:
		accept_pressed = true
		accept_event()
	elif event.is_action_released("ui_accept") and accept_pressed:
		accept_pressed = false
		pressed.emit()
		accept_event()


func _show_arrow() -> void:
	arrow.show()
	arrow_2.show()


func _on_focus_entered() -> void:
	if not mouse_pressed:
		mouse_focused = false
	_show_arrow()


func _update_arrow_visibility() -> void:
	var should_show_arrow := get_global_rect().has_point(get_global_mouse_position()) or (has_focus() and not mouse_focused)
	arrow.visible = should_show_arrow
	arrow_2.visible = should_show_arrow
