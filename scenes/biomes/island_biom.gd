class_name IslandBiom
extends BaseBiom

@export var rock_texture: Texture2D
@export var rock_tint := Color.WHITE
## Density is the expected count per island, rather than per terrain region.
@export var generated_structures: Array[BiomeStructureRes] = []

@export_group("Generation")
@export var radius_range := Vector2(12, 20)
@export var depth_range := Vector2(10, 18)
@export_range(0, 4, 0.1) var surface_height := 1.5
@export_range(0, 0.5, 0.01) var edge_noise := 0.25
