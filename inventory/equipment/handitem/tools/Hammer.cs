using Godot;

[GlobalClass]
public partial class Hammer : HandItem
{
    [Export] public Godot.Collections.Array<Blueprint> Blueprints { get; set; } = new();
}
