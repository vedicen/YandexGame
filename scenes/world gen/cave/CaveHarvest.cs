using Godot;

[GlobalClass]
public partial class CaveHarvest : Resource
{
    // Values are stored in biome resources and separate saved attempt IDs.
    public enum Placement { Wall = 0, Floor = 1, Ceiling = 2 }
    [Export] public PackedScene Structure { get; set; }
    [Export] public Placement Surface { get; set; }
    // Independent roll per tunnel and twice per room.
    [Export(PropertyHint.Range, "0,1,0.01")] public float Chance { get; set; } = 0.65f;
}
