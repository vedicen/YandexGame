using Godot;
using System.Collections.Generic;

public partial class NetworkManager
{
    private readonly Dictionary<string, EnvironmentStructure> _structures = new();
    internal IEnumerable<EnvironmentStructure> Structures => _structures.Values;

    public float RegisterIsland(Node3D island, Vector2I region, int index, int seed, Resource biome, float radius)
    {
        uint salt = unchecked((uint)(seed ^ region.X * 73856093 ^ region.Y * 19349663 ^ index * 83492791));
        return RegisterStructure(new FloatingIslandStructure(island, radius, $"Dungeon_Island_{region.X}_{region.Y}_{index}",
            salt ^ 0xAC8492D1u, BiomeSpawnRule.FlagFor(biome)));
    }

    internal float RegisterStructure(EnvironmentStructure structure)
    {
        var manager = GetNodeOrNull<DungeonManager>("DungeonManager");
        string id = structure.Id;
        if (_structures.ContainsKey(id)) manager?.Unload(id);
        _structures[id] = structure;
        manager?.Register(structure);
        structure.Owner.TreeExiting += () =>
        {
            if (_structures.GetValueOrDefault(id) != structure) return;
            _structures.Remove(id);
            if (IsInstanceValid(manager) && manager.IsInsideTree() && !IsQueuedForDeletion())
                manager.Unload(id);
        };
        return manager?.Sites.GetValueOrDefault(id)?.Definition.MaxRadius ?? 0;
    }
}
