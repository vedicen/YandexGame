using Godot;

public partial class Global : Node
{
	[Export] public Shader SkeletonDissolveShader { get; set; }
	[Export] public PackedScene DeathLootChest { get; set; }
	[Export] public PackedScene DeathLootPickup { get; set; }
}
