extends Node

## Opt-in companion for SolarFlare. Distant weapons keep the procedural flame only.
const Probe := preload("HeatProbe.gd")
const MAX_RANGE := 14.0
const CAPTURE_PERIOD := 1.0/15.0
static var last_capture_frame := -1
var probe: Probe
var cooldown := 0.0
var idle := 0.0
@onready var trail: MeshInstance3D = $"../SlashTrail"
@onready var guard: Node3D = $"../BladeBase"
@onready var sword: Node3D = $"../Model"


func _ready() -> void:
	# Run after SwordTrail has built the current frame's ribbon.
	process_priority = 10
	if DisplayServer.get_name() == "headless":
		set_process(false)


func _process(delta: float) -> void:
	var viewer := get_viewport().get_camera_3d()
	var center := guard.global_position
	var distance := viewer.global_position.distance_to(center) if viewer else INF
	if not viewer or distance > MAX_RANGE or distance < 0.5 or not trail.is_visible_in_tree() \
			or trail.mesh.get_surface_count() == 0 or not viewer.is_position_in_frustum(center):
		if probe:
			if idle == 0.0:
				trail.material_override.set_shader_parameter("probe_extent",0.0)
			idle += delta
			cooldown = 0.0
			if idle > 2.0:
				trail.material_override.set_shader_parameter("local_scene",null)
				probe.queue_free()
				probe = null
		return
	idle = 0.0
	cooldown -= delta
	if cooldown > 0.0 or last_capture_frame == Engine.get_process_frames():
		return
	if not probe:
		probe = Probe.new()
		add_child(probe)
		probe.bind_trail(trail,sword)
	var mat := trail.material_override as ShaderMaterial
	mat.set_shader_parameter("haze_opacity",0.84*(1.0-smoothstep(8.0,MAX_RANGE,distance)))
	probe.capture(center,viewer.global_basis,mat,viewer)
	last_capture_frame = Engine.get_process_frames()
	cooldown = CAPTURE_PERIOD
