class_name SmeltingCraft
extends BaseCraft

## Seconds per batch, while the world is running.
@export_range(1, 3600, 1, "suffix:s") var smelting_time := 10
