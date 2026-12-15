extends Resource
class_name BiomeStructureRes

## Expected number of structure instances generated in one terrain region.
## Any non-negative float is valid: 0.25 means one extra instance in roughly
## every fourth matching region, while 12.75 means 12 or 13 per region.
@export var density: float = 1.0
@export var structure: PackedScene
@export var spawn_collisions := true
## HarvestData.cs — параметры добычи для разрушаемых объектов.
@export var harvest: Resource
