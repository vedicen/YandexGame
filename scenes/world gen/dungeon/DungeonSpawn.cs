using Godot;

[GlobalClass]
public partial class DungeonSpawn : Resource
{
    [Export] public PackedScene Scene { get; set; }
    [Export] public int MinCount { get; set; } = 1;
    [Export] public int MaxCount { get; set; } = 1;
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public float SpawnChance { get; set; } = 100;

    internal int Roll(RandomNumberGenerator rng) =>
        Scene == null || SpawnChance <= 0 || (SpawnChance < 100 && rng.Randf() * 100 >= SpawnChance)
            ? 0 : rng.RandiRange(Mathf.Max(0, MinCount), Mathf.Max(0, Mathf.Max(MinCount, MaxCount)));
}
