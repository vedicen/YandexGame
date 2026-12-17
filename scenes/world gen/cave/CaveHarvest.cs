using Godot;

[GlobalClass]
public partial class CaveHarvest : Resource
{
    public enum Placement { Wall, Floor }
    [Export] public PackedScene Structure { get; set; }
    [Export] public Placement Surface { get; set; }
    // Independent roll per tunnel and twice per room.
    [Export(PropertyHint.Range, "0,1,0.01")] public float Chance { get; set; } = 0.65f;
}
