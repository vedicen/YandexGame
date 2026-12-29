extends ColorRect

const WATER := preload("res://VFX/Water/LayeredWater.gdshader")
const TITLES := [
	"Soft Voronoi", "Distorted Voronoi", "Tropical", "Anime Ocean", "Foam Islands",
	"Liquid Marble", "Deep Lagoon", "Fractal Foam", "Flowing Current", "Painterly Ocean"
]

var grid := GridContainer.new()
var heading := Label.new()
var controls := Label.new()
var cameras: Array[Camera3D] = []
var materials: Array[ShaderMaterial] = []
var selected := -1
var clock := 3.0
var frozen := false
var depth := 0.16
var pitch := 1.02
var yaw := 0.0
var distance := 5.0


func _ready() -> void:
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
	var layout := VBoxContainer.new()
	add_child(layout)
	layout.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT, Control.PRESET_MODE_MINSIZE, 14)
	layout.add_theme_constant_override("separation", 10)
	layout.add_child(heading)
	heading.add_theme_font_size_override("font_size", 22)
	layout.add_child(grid)
	grid.size_flags_vertical = Control.SIZE_EXPAND_FILL
	grid.add_theme_constant_override("h_separation", 8)
	grid.add_theme_constant_override("v_separation", 8)
	for i in TITLES.size():
		_add_sample(i)
	layout.add_child(controls)
	controls.add_theme_font_size_override("font_size", 15)
	controls.modulate = Color("a6dae4")
	controls.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	resized.connect(_layout_grid)
	_select(-1)
	_orbit()


func _add_sample(i: int) -> void:
	var card := VBoxContainer.new()
	grid.add_child(card)
	card.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	card.size_flags_vertical = Control.SIZE_EXPAND_FILL
	var frame := SubViewportContainer.new()
	card.add_child(frame)
	frame.stretch = true
	frame.size_flags_vertical = Control.SIZE_EXPAND_FILL
	frame.mouse_default_cursor_shape = Control.CURSOR_POINTING_HAND
	frame.gui_input.connect(_sample_input.bind(i))
	var viewport := SubViewport.new()
	viewport.own_world_3d = true
	frame.add_child(viewport)
	var surface := MeshInstance3D.new()
	var plane := PlaneMesh.new()
	plane.size = Vector2(180, 180)
	surface.mesh = plane
	var mat := ShaderMaterial.new()
	mat.shader = WATER
	mat.set_shader_parameter("style", i)
	surface.material_override = mat
	materials.append(mat)
	viewport.add_child(surface)
	var camera := Camera3D.new()
	camera.fov = 49
	viewport.add_child(camera)
	cameras.append(camera)
	var caption := Button.new()
	caption.text = "%02d   %s" % [i+1, TITLES[i]]
	caption.flat = true
	caption.clip_text = true
	caption.focus_mode = Control.FOCUS_NONE
	caption.pressed.connect(_select.bind(i))
	card.add_child(caption)


func _layout_grid() -> void:
	grid.columns = 1 if selected >= 0 else (5 if size.x > size.y else 2)


func _select(index: int) -> void:
	selected = index
	for i in grid.get_child_count():
		var card := grid.get_child(i)
		card.visible = selected < 0 or i == selected
		card.get_child(1).visible = selected < 0
	_layout_grid()
	_update_labels()


func _update_labels() -> void:
	heading.text = "Вода   /   10 вариантов" if selected < 0 else "%02d   /   %s" % [selected+1, TITLES[selected]]
	controls.text = "1–0  Выбрать     Esc  Все     ПКМ  Вращать     Колесо  Зум     Пробел  %s     − / +  Глубина тени: %.2f" % [
		"Продолжить" if frozen else "Пауза", depth]


func _process(delta: float) -> void:
	if not frozen:
		clock += delta
	for mat in materials:
		mat.set_shader_parameter("preview_time", clock)


func _orbit() -> void:
	for camera in cameras:
		camera.position = Vector3(0, sin(pitch), cos(pitch)).rotated(Vector3.UP, yaw)*distance
		camera.look_at(Vector3.ZERO)


func _sample_input(event: InputEvent, i: int) -> void:
	if event is InputEventMouseButton and event.pressed and event.button_index == MOUSE_BUTTON_LEFT:
		_select(i if selected < 0 else -1)


func _input(event: InputEvent) -> void:
	if event is InputEventMouseMotion and event.button_mask & MOUSE_BUTTON_MASK_RIGHT:
		yaw -= event.relative.x*0.007
		pitch = clampf(pitch+event.relative.y*0.006, 0.54, 1.56)
		_orbit()
	if event is InputEventMouseButton and event.pressed:
		if event.button_index in [MOUSE_BUTTON_WHEEL_UP, MOUSE_BUTTON_WHEEL_DOWN]:
			distance = clampf(distance*(0.9 if event.button_index == MOUSE_BUTTON_WHEEL_UP else 1.1), 1.2, 14.0)
			_orbit()
	if event is InputEventKey and event.pressed:
		match event.keycode:
			KEY_ESCAPE:
				_select(-1)
			KEY_SPACE:
				if not event.echo:
					frozen = not frozen
			KEY_MINUS, KEY_KP_SUBTRACT, KEY_EQUAL, KEY_PLUS, KEY_KP_ADD:
				var decrease: bool = event.keycode in [KEY_MINUS, KEY_KP_SUBTRACT]
				depth = clampf(depth + (-0.02 if decrease else 0.02), 0.0, 0.6)
				for mat in materials:
					mat.set_shader_parameter("depth", depth)
			_:
				if event.keycode >= KEY_0 and event.keycode <= KEY_9:
					_select(posmod(event.keycode-KEY_1, 10))
		_update_labels()
