using Godot;

[GlobalClass]
public partial class EntitySpawnTable : Resource
{
    [Export] public Godot.Collections.Array<EntitySpawnRule> Rules { get; set; } = new();
}
