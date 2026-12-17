using Godot;

[GlobalClass]
public partial class EntitySpawnRule : Resource
{
    [Export] public PackedScene Scene { get; set; }
    [Export] public bool AllBiomes { get; set; }
    // Bits match TerrainBiome.Biome, independent of terrain texture order.
    [Export(PropertyHint.Flags, "Лес:1,Поле:2,Пустыня:4,Океан:8,Пляж:16")]
    public int Biomes { get; set; }
    [Export(PropertyHint.Range, "0,2400,1")] public int StartTime { get; set; }
    [Export(PropertyHint.Range, "0,2400,1")] public int EndTime { get; set; } = EnviromentManager.DayLength;

    public bool Matches(int biome, int time)
    {
        if (Scene == null || (!AllBiomes && (Biomes & biome) == 0)) return false;
        return StartTime <= EndTime
            ? time >= StartTime && time <= EndTime
            : time >= StartTime || time <= EndTime;
    }
}
