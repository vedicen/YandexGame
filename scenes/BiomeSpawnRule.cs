using Godot;

public enum EnvironmentKind { Terrain, Cave, Island }

[GlobalClass]
public abstract partial class BiomeSpawnRule : Resource
{
    [Export] public bool AllBiomes { get; set; }
    [Export(PropertyHint.Flags, "Лес:1,Поле:2,Пустыня:4,Океан:8,Пляж:16")]
    public int TerrainBiomes { get; set; }
    [Export(PropertyHint.Flags, "Земляная:1,Железистая:2,Глубинная:4")]
    public int CaveBiomes { get; set; }
    [Export(PropertyHint.Flags, "Лесной остров:1")]
    public int IslandBiomes { get; set; }

    internal int Mask(EnvironmentKind kind) => kind switch
    {
        EnvironmentKind.Terrain => TerrainBiomes,
        EnvironmentKind.Cave => CaveBiomes,
        EnvironmentKind.Island => IslandBiomes,
        _ => 0
    };

    public bool Allows(EnvironmentKind kind, int biome) =>
        biome != 0 && (AllBiomes || (Mask(kind) & biome) != 0);

    // Stable across inspector reordering and independent of translated names.
    internal static int FlagFor(Resource biome) => biome.ResourcePath switch
    {
        "res://scenes/biomes/caves/earth.tres" => 1,
        "res://scenes/biomes/caves/iron.tres" => 2,
        "res://scenes/biomes/caves/deep.tres" => 4,
        "res://scenes/biomes/islands/forest_island.tres" => 1,
        _ => 0
    };
}
