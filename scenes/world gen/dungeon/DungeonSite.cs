using Godot;
using System.Collections.Generic;

internal abstract class DungeonSite(DungeonData data, Vector2 center, IPlacementSurface surface, uint seed)
{
    internal record Placement(PackedScene Scene, Vector3 Position, float Yaw, string Key);
    internal readonly List<Placement> Blocks = new();
    internal DungeonData Definition => data;
    internal Vector2 Center => center;
    internal uint Seed => seed;
    internal EnvironmentStructure Structure => surface as EnvironmentStructure;
    internal Vector3 Ground(Vector2 point) => new(point.X, surface.FloorAt(point, data.RequiredHeight), point.Y);
    internal Vector3 ToWorld(Vector3 position) => Structure == null ? position : Structure.Motion * position;
    internal abstract bool TryPosition(RandomNumberGenerator rng, float radius, out Vector3 position);
}
