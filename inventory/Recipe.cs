using Godot;

[GlobalClass]
public partial class Recipe : Resource
{
    [Export] public Item Result { get; set; }
    [Export] public int ResultCount { get; set; } = 1;
    [Export] public Godot.Collections.Array<Stack> Ingredients { get; set; } = new();
}
