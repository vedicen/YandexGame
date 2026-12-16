extends NinePatchRect

signal pressed
enum arrows {NONE, LEFT, RIGHT, BOTH}

@export var label_text: String = ""
@export var ars: arrows = arrows.BOTH:
	set(value):
		ars = value
		if is_node_ready() and has_focus():
			_show_arrow()

@onready var arrow: TextureRect = $Arrow
@onready var arrow_2: TextureRect = $Arrow2

var mouse_pressed := false
var accept_pressed := false
var mouse_focused := false


func _ready() -> void:
	$Label.text = label_text
	mouse_exited.connect(_on_mouse_exited)
	focus_entered.connect(_show_arrow)
	focus_exited.connect(_on_focus_exited)
	if has_focus():
		_show_arrow()
	else:
		_hide_arrows()


func _gui_input(event: InputEvent) -> void:
	# Only actual movement may take focus back from keyboard navigation.
	if event is InputEventMouseMotion and event.relative != Vector2.ZERO:
		_focus_from_mouse()
	elif event is InputEventMouseButton:
		var mouse_event := event as InputEventMouseButton
		if mouse_event.button_index == MOUSE_BUTTON_LEFT and mouse_event.pressed:
			_focus_from_mouse()
			mouse_pressed = true
			accept_event()
		elif mouse_event.button_index == MOUSE_BUTTON_LEFT and mouse_pressed:
			mouse_pressed = false
			if get_global_rect().has_point(get_global_mouse_position()):
				pressed.emit()
			accept_event()
	elif event.is_action_pressed("ui_accept") and has_focus():
		mouse_focused = false
		accept_pressed = true
		accept_event()
	elif event.is_action_released("ui_accept") and accept_pressed:
		accept_pressed = false
		pressed.emit()
		accept_event()


func _focus_from_mouse() -> void:
	mouse_focused = true
	if not has_focus():
		grab_focus()


func _on_mouse_exited() -> void:
	if mouse_focused and has_focus():
		release_focus()


func _on_focus_exited() -> void:
	mouse_focused = false
	mouse_pressed = false
	accept_pressed = false
	_hide_arrows()


func _hide_arrows() -> void:
	arrow.hide()
	arrow_2.hide()


func _show_arrow() -> void:
	arrow.visible = ars in [arrows.LEFT, arrows.BOTH]
	arrow_2.visible = ars in [arrows.RIGHT, arrows.BOTH]
