using Godot;

[GlobalClass]
public partial class CampData : DungeonData
{
    [Export] public float MinRadius { get; set; } = 15;
    [Export] public int CurvePointCount { get; set; } = 12;
    [Export(PropertyHint.Range, "0,0.4,0.01")] public float RadiusVariation { get; set; } = 0.2f;
    [Export] public FanceSettings[] Fances { get; set; } = [];
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public float FenceSpawnChance { get; set; } = 80;
    [Export] public CampBuilding[] Buildings { get; set; } = [];
    [Export] public float BorderPadding { get; set; } = 2;
    [Export] public float MaxSlope { get; set; } = 15;
    [Export] public PackedScene Treasure { get; set; }
}
