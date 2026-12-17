@abstract
class_name BaseCraft
extends Resource

# C# global classes may be absent from the editor cache during a .NET reload.
const ItemResource := preload("res://inventory/Item.cs")
const IngredientStack := preload("res://inventory/Stack.cs")

@export var result: ItemResource
@export_range(1, 999) var result_count := 1
@export var ingredients: Array[IngredientStack] = []
