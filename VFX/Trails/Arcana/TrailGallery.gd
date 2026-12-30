extends Node3D

const TRAIL := preload("res://VFX/Trails/SwordTrail.cs")
const SWORD := preload("res://inventory/models/sword_model.tscn")
const STYLES := [
	"SolarFlare", "StormFang", "BloodInk", "NorthernVeil", "Glacier",
	"SunScript", "Starfall", "PetalDance", "Viper", "Overdrive"
]
const TITLES := [
	"Солнечная вспышка", "Клык грозы", "Алые чернила", "Северное сияние", "Ледник",
	"Золотые руны", "Звездопад", "Танец лепестков", "Гадюка", "Перегрузка"
]
const SWING := 0.42
const HOLD := 0.64
const LIFETIME := 0.62
const STEP := 0.01

var pivots: Array[Node3D] = []
var trails: Array[MeshInstance3D] = []
var labels: Array[Button] = []
var slots: Array[Rect2] = []
var selected := -1
var frozen := false
var slow := false
var distortion := 1.0
var court := preload("HeatCourt.gd").new()
var show_court := true
var show_flames := true
var orbit := Vector2.ZERO
var probe := preload("HeatProbe.gd").new()
var capture_needed := true
var phase := 0.0
var time := 0.0
var remainder := 0.0


func _ready() -> void:
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
	add_child(court)
	add_child(probe)
	for i in STYLES.size():
		var pivot := Node3D.new()
		add_child(pivot)
		pivots.append(pivot)
		var sword := SWORD.instantiate() as Node3D
		pivot.add_child(sword)
		sword.position = Vector3(0, 0.62, 0.025)
		var tip := Marker3D.new()
		tip.position.y = 1.62
		pivot.add_child(tip)
		var trail := TRAIL.new()
		trail.TrailShader = load("res://VFX/Trails/Arcana/%s.gdshader" % STYLES[i])
		trail.TrailLifetime = LIFETIME
		trail.MaxPoints = 180
		if i == 0:
			trail.TipExtension = 0.24
		add_child(trail)
		trail.set_process(false)
		trail.Configure(sword, tip)
		if i == 0:
			probe.bind_trail(trail,sword)
		trails.append(trail)
		var button := Button.new()
		button.text = "%02d   %s" % [i+1, TITLES[i]]
		button.flat = true
		button.focus_mode = Control.FOCUS_NONE
		button.alignment = HORIZONTAL_ALIGNMENT_CENTER
		button.mouse_default_cursor_shape = Control.CURSOR_POINTING_HAND
		button.pressed.connect(_select.bind(i))
		add_child(button)
		labels.append(button)
		slots.append(Rect2())
	get_viewport().size_changed.connect(_layout)
	if "--solar" in OS.get_cmdline_user_args():
		selected = 0
	_layout()


func _select(index: int) -> void:
	selected = -1 if selected == index else index
	_layout()


func _layout() -> void:
	court.visible = selected == 0 and show_court
	orbit = Vector2.ZERO
	_rotate_view()
	var size := get_viewport().get_visible_rect().size
	var cols := 1 if selected >= 0 else (5 if size.aspect() >= 1.55 else 2)
	var rows := 1 if selected >= 0 else 10 / cols
	var cell := (size-Vector2(0,44))/Vector2(cols,rows)
	var pixels := minf(cell.x/3.6,(cell.y-36)/1.82)
	$Camera3D.size = size.y/pixels
	for i in STYLES.size():
		var show_style := selected < 0 or i == selected
		pivots[i].visible = show_style
		trails[i].visible = show_style
		labels[i].visible = show_style
		var slot := i if selected < 0 else 0
		var corner := Vector2(slot%cols, floori(float(slot)/cols))*cell+Vector2(0,44)
		slots[i] = Rect2(corner, cell)
		var center := corner+cell*0.5-Vector2(0,16)
		pivots[i].position = Vector3(center.x-size.x*0.5,size.y*0.5-center.y,0)/pixels
		pivots[i].position.y -= 0.81
		labels[i].position = corner+Vector2(0,cell.y-36)
		labels[i].size = Vector2(cell.x,32)
	trails[0].material_override.set_shader_parameter("flames",selected != 0 or show_flames)
	trails[0].material_override.set_shader_parameter("probe_extent",0.0)
	_replay()
	# Show a complete slash on first frame and after camera/layout changes.
	for j in 42:
		_advance()
	_help()


func _help() -> void:
	if selected == 0:
		$Controls.text = "D  Жар: %d%%    − / +  Сила    F  Огонь    B  Фон    ПКМ  Ракурс    Пробел  Пауза    Esc  Все" % roundi(distortion*100)
		return
	$Controls.text = "1–0  Выбрать     Esc  Все     Пробел  %s     S  %s     R  Повтор" % [
		"Продолжить" if frozen else "Пауза", "Обычная скорость" if slow else "Замедлить"]


func _replay() -> void:
	phase = 0.0
	for i in trails.size():
		pivots[i].rotation.z = 1.38
		trails[i].BeginTrail()


func _advance() -> void:
	var previous := phase
	phase += STEP
	if phase >= SWING+HOLD+LIFETIME:
		_replay()
		return
	if previous >= SWING and phase <= SWING+HOLD:
		return
	for i in trails.size():
		if previous < SWING:
			pivots[i].rotation.z = lerpf(1.38,-1.38,minf(phase/SWING,1.0))
			if phase >= SWING:
				trails[i].EndTrail()
		trails[i]._Process(STEP)


func _process(delta: float) -> void:
	if not frozen:
		var elapsed := minf(delta,0.08)*(0.28 if slow else 1.0)
		time += elapsed
		remainder += elapsed
		while remainder >= STEP:
			_advance()
			remainder -= STEP
		for trail in trails:
			trail.material_override.set_shader_parameter("preview_time", time)
	if court.visible and capture_needed and distortion > 0.0:
		var mat := trails[0].material_override as ShaderMaterial
		probe.capture(pivots[0].global_position+Vector3.UP*0.81,$Camera3D.global_basis,mat)
		capture_needed = false


func _rotate_view() -> void:
	var basis_view := Basis(Vector3.UP,orbit.x)*Basis(Vector3.RIGHT,orbit.y)
	$Camera3D.transform = Transform3D(basis_view,basis_view.z*6.0)
	capture_needed = true


func _unhandled_input(event: InputEvent) -> void:
	if selected == 0 and event is InputEventMouseMotion and event.button_mask & MOUSE_BUTTON_MASK_RIGHT:
		orbit.x = clampf(orbit.x-event.relative.x*0.006,-0.75,0.75)
		orbit.y = clampf(orbit.y-event.relative.y*0.005,-0.38,0.38)
		_rotate_view()
		return
	if event is InputEventMouseButton and event.pressed and event.button_index == MOUSE_BUTTON_LEFT:
		for i in slots.size():
			if pivots[i].visible and slots[i].has_point(event.position):
				_select(i)
				return
	if not event is InputEventKey or not event.pressed or event.echo:
		return
	match event.physical_keycode:
		KEY_B:
			if selected == 0:
				show_court = not show_court
				court.visible = show_court
				capture_needed = true
				trails[0].material_override.set_shader_parameter("probe_extent",0.0)
		KEY_F:
			if selected == 0:
				show_flames = not show_flames
				trails[0].material_override.set_shader_parameter("flames",show_flames)
		KEY_D, KEY_MINUS, KEY_EQUAL, KEY_KP_ADD, KEY_KP_SUBTRACT:
			if selected == 0:
				if event.physical_keycode == KEY_D:
					distortion = 0.0 if distortion > 0.0 else 1.0
				else:
					var down: bool = event.physical_keycode in [KEY_MINUS, KEY_KP_SUBTRACT]
					distortion = clampf(distortion+(-0.2 if down else 0.2),0.0,2.0)
				trails[0].material_override.set_shader_parameter("distortion", distortion)
		KEY_RIGHT:
			_select((selected+1)%STYLES.size())
		KEY_LEFT:
			_select(posmod(maxi(0,selected)-1,STYLES.size()))
		KEY_ESCAPE:
			_select(-1)
		KEY_SPACE:
			frozen = not frozen
		KEY_S:
			slow = not slow
		KEY_R:
			frozen = false
			_replay()
		_:
			if event.keycode >= KEY_0 and event.keycode <= KEY_9:
				var index := posmod(event.keycode-KEY_1,10)
				if index != selected:
					_select(index)
	_help()
