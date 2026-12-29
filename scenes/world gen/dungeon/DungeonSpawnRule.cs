using Godot;

[GlobalClass]
public partial class DungeonSpawnRule : BiomeSpawnRule
{
    [Export] public DungeonData Dungeon { get; set; }
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public float SpawnChance { get; set; } = 100;
    // Terrain samples once per region; bounded structures sample once per room or island.
    [Export] public float Km2PerDungeon { get; set; } = 0.35f;
}
