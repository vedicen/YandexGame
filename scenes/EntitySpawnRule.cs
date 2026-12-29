using Godot;

[GlobalClass]
public partial class EntitySpawnRule : BiomeSpawnRule
{
    [Export] public PackedScene Scene { get; set; }
    [Export(PropertyHint.Range, "0,2400,1")] public int StartTime { get; set; }
    [Export(PropertyHint.Range, "0,2400,1")] public int EndTime { get; set; } = EnviromentManager.DayLength;

    public bool Matches(int biome, int time) => MatchesIn(EnvironmentKind.Terrain, biome, time);

    public bool MatchesIn(EnvironmentKind kind, int biome, int time)
    {
        if (Scene == null || !Allows(kind, biome)) return false;
        return StartTime <= EndTime
            ? time >= StartTime && time <= EndTime
            : time >= StartTime || time <= EndTime;
    }
}
