class_name CaveBiom
extends BaseBiom

@export var magmaticity_range := Vector2(0.0, 1.0)
@export_flags("Level 1", "Level 2", "Level 3") var allowed_levels := 7
@export var generated_structures: Array[CaveHarvest] = []


func _init() -> void:
	texture_scale = 0.05
