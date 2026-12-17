using Godot;

[GlobalClass]
public partial class Stack : Resource
{
	[Export] public int ItemCount { get; set; } = 1;
	[Export] public Item Item { get; set; }
	// Number of units collected during the owner's life, excluding starting gear.
	internal int Collected { get; set; }

	public Stack Copy() => new() { Item = Item, ItemCount = ItemCount, Collected = Collected };
}
