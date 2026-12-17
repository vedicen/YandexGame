class_name LootEntry
extends Resource

@export var item: Item
@export_range(0, 100, 0.1, "suffix:%") var chance := 100.0
@export_range(1, 999) var min_count := 1
@export_range(1, 999) var max_count := 1
