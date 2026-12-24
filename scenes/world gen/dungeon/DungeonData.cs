using Godot;

[GlobalClass]
public partial class DungeonData : Resource
{
    [Export] public float Km2PerDungeon { get; set; } = 0.35f;
    [Export(PropertyHint.Flags, "Лес:1,Поле:2,Пустыня:4,Океан:8,Пляж:16")]
    public int Biomes { get; set; } = 7;
    [Export] public float MaxRadius { get; set; } = 25;
    [Export] public DungeonSpawn[] EntitySpawns { get; set; } = [];
    [Export] public int MaxEntityInArea { get; set; } = 10;
    [Export] public float EntityCheckExtraRadius { get; set; } = 30;
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public float RespawnThreshold { get; set; } = 50;
    [Export] public float RespawnCooldown { get; set; } = 120;
}
