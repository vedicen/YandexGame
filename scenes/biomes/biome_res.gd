extends Resource
class_name BiomeRes

enum Biome { NONE = 0, FOREST = 1, FIELD = 2, DESERT = 4, OCEAN = 8, BEACH = 16 }
enum Zone { LAND, OCEAN, BEACH }
@export var biome: Biome = Biome.NONE
## Beaches span both sides of the shoreline and take precedence over climate.
@export var zone: Zone = Zone.LAND

@export var temperature_range := Vector2(0.0, 1.0)
@export var humidity_range := Vector2(0.0, 1.0)
@export var surface_texture: Texture2D
@export_range(0.01, 100.0) var texture_scale := 1.0
@export var generated_structures: Array[BiomeStructureRes] = []
