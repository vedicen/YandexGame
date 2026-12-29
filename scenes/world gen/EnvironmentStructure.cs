using Godot;
using System;

// Coordinates are in the original generation frame. Missing floor or insufficient
// headroom returns NaN, including when a footprint extends beyond the surface.
internal interface IPlacementSurface
{
    float FloorAt(Vector2 p, float clearance);
}

internal abstract class EnvironmentStructure(Node3D owner, Vector3 origin, float radius, string id, uint seed)
    : IPlacementSurface
{
    internal Node3D Owner => owner;
    internal Vector3 Origin => origin;
    internal Vector2 Center => new(origin.X, origin.Z);
    internal float Radius => radius;
    internal string Id => id;
    internal uint Seed => seed;
    internal abstract EnvironmentKind Kind { get; }
    internal abstract int BiomeAt(Vector3 position);
    public abstract float FloorAt(Vector2 p, float clearance);
    internal virtual Transform3D Motion => Transform3D.Identity;
    internal virtual bool Stable => true;

    internal bool TryFloor(Vector3 point, out Vector3 floor, out int biome)
    {
        var local = Motion.AffineInverse() * point;
        var p = new Vector2(local.X, local.Z);
        floor = default;
        biome = 0;
        if (p.DistanceSquaredTo(Center) > radius * radius) return false;
        float y = FloorAt(p, 2);
        if (!float.IsFinite(y)) return false;
        local.Y = y;
        biome = BiomeAt(local);
        floor = Motion * local;
        return true;
    }
}

internal sealed class CaveStructure(CaveInstance cave, Vector3 room, float radius, string id,
    uint seed, Func<Vector2, float, float> sample) : EnvironmentStructure(cave, room, radius, id, seed)
{
    internal override EnvironmentKind Kind => EnvironmentKind.Cave;
    internal override int BiomeAt(Vector3 position) => cave.BiomeFlagAt(position);
    public override float FloorAt(Vector2 p, float clearance) => sample(p, clearance);
}

internal sealed class FloatingIslandStructure(Node3D island, float radius, string id, uint seed,
    int biome) : EnvironmentStructure(island, island.GlobalPosition, radius, id, seed)
{
    private TriangleMesh _mesh;
    internal override EnvironmentKind Kind => EnvironmentKind.Island;
    internal override int BiomeAt(Vector3 position) => biome;
    internal override Transform3D Motion => Owner.GlobalTransform * new Transform3D(Basis.Identity, -Origin);
    internal override bool Stable => Owner.GlobalBasis.Y.Dot(Vector3.Up) > 0.999f;

    public override float FloorAt(Vector2 p, float clearance)
    {
        _mesh ??= Owner.GetNode<MeshInstance3D>("IslandMesh").Mesh.GenerateTriangleMesh();
        var offset = p - Center;
        var hit = _mesh.IntersectRay(new Vector3(offset.X, 8, offset.Y), Vector3.Down);
        if (hit.Count == 0 || hit["normal"].AsVector3().Y < 0.6f) return float.NaN;
        return Origin.Y + hit["position"].AsVector3().Y;
    }
}
