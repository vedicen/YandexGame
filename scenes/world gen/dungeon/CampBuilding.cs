using Godot;

[GlobalClass]
public partial class CampBuilding : DungeonSpawn
{
    [Export] public Vector2 Footprint { get; set; } = new(4, 4);
    [Export] public float Padding { get; set; } = 1;
    [Export] public bool RandomRotation { get; set; } = true;
}
