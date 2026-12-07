extends Button

@export var label_text: String = ""

@onready var arrow: TextureRect = $Arrow


func _ready() -> void:
	$Label.text = label_text
	mouse_entered.connect(_show_arrow)
	mouse_exited.connect(_update_arrow_visibility)
	focus_entered.connect(_show_arrow)
	focus_exited.connect(_update_arrow_visibility)
	_update_arrow_visibility()


func _show_arrow() -> void:
	arrow.show()


func _update_arrow_visibility() -> void:
	arrow.visible = has_focus() or get_global_rect().has_point(get_global_mouse_position())
