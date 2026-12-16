using Godot;

[GlobalClass]
public partial class PickupHarvest : MeshInstance3D
{
    [Export] public Item Drop { get; set; }
    [Export(PropertyHint.Range, "1,999")] public int MinDrop { get; set; } = 1;
    [Export(PropertyHint.Range, "1,999")] public int MaxDrop { get; set; } = 1;
    [Export(PropertyHint.Range, "0,365,0.1")] public float RegrowthDays { get; set; }
}
