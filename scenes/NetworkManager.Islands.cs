using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

public partial class NetworkManager
{
    internal void BroadcastIsland(string key, IslandState state)
    {
        if (_worldReadyPeers.Count == 0) return;
        string json = JsonSerializer.Serialize(state);
        foreach (long peer in _worldReadyPeers) Harvest.SendIsland(peer, key, json);
    }

    internal void FindIslandBuildings(Transform3D pose, TriangleMesh shell, float radius,
        Dictionary<string, float[]> mounts)
    {
        var inverse = pose.AffineInverse();
        void Mount(string id, Transform3D building)
        {
            var p = building.Origin;
            if (mounts.ContainsKey(id) || p.Y < pose.Origin.Y - radius ||
                !HarvestSystem.IslandSurface(shell, inverse, radius, p, out float top) || p.Y < top - 1.5f)
                return;
            var local = inverse * building;
            var r = local.Basis.GetEuler();
            mounts[id] = [local.Origin.X, local.Origin.Y, local.Origin.Z, r.X, r.Y, r.Z];
        }
        foreach (var block in Blocks.Instances) Mount(block.Id, block.Pose);
        foreach (var (id, node) in _buildings)
            if (IsInstanceValid(node)) Mount(id, node.GlobalTransform);
    }

    internal void MoveIslandBuildings(Transform3D pose, Dictionary<string, float[]> mounts)
    {
        foreach (var (id, p) in mounts)
        {
            var transform = pose * new Transform3D(Basis.FromEuler(new Vector3(p[3], p[4], p[5])),
                new Vector3(p[0], p[1], p[2]));
            if (_buildings.TryGetValue(id, out var building) && IsInstanceValid(building))
                building.GlobalTransform = transform;
            else Blocks.MoveBlock(id, transform);
        }
    }

    internal void CrushSurface(Func<Vector3, bool> inside, Dictionary<string, float[]> mounts)
    {
        foreach (var block in Blocks.Instances.ToArray())
            if (!mounts.ContainsKey(block.Id) && inside(block.Pose.Origin))
                block.Batch.Hit(block, block.Health, ToolType.AllTypes);
        foreach (var (id, node) in _buildings.ToArray())
        {
            if (mounts.ContainsKey(id) || !IsInstanceValid(node) || !inside(node.GlobalPosition)) continue;
            if (node.GetNodeOrNull<HealthComponent>("HealthComponent") is { } health)
                health.TakeDamage(health.MaxHealth, ToolType.AllTypes);
            else
            {
                OnBuildingDestroyed(id);
                node.QueueFree();
            }
        }
        foreach (var actor in GetTree().GetNodesInGroup("entities").OfType<AnimatedEntity>())
            if (!actor.IsQueuedForDeletion() && actor.Health is { CurrentHealth: > 0 } hp &&
                inside(actor.GlobalPosition - Vector3.Up))
                hp.TakeDamage(hp.MaxHealth, ToolType.AllTypes);
    }
}
