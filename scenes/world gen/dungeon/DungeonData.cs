using Godot;

[GlobalClass]
public abstract partial class DungeonData : Resource
{
    [Export] public float RequiredHeight { get; set; } = 3;
    [Export] public float MaxSlope { get; set; } = 15;
    [Export] public PackedScene Treasure { get; set; }
    [Export] public TaskData.Races Race { get; set; }
    internal abstract DungeonSite Plan(Vector2 center, IPlacementSurface surface, uint seed);
    [Export] public float MaxRadius { get; set; } = 25;
    [Export] public DungeonSpawn[] EntitySpawns { get; set; } = [];
    [Export] public int MaxEntityInArea { get; set; } = 10;
    [Export] public float EntityCheckExtraRadius { get; set; } = 30;
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public float RespawnThreshold { get; set; } = 50;
    [Export] public float RespawnCooldown { get; set; } = 120;
}
