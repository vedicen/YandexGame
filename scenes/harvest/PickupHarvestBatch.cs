using Godot;
using System;
using System.Collections.Generic;

// One non-physical batch per region. Only nearby instances need an interaction prompt.
public partial class PickupHarvestBatch : Node3D, IHarvestBatch
{
    private const float Reach = 2.5f;
    private HarvestSystem _system;
    private int[] _attempts;
    internal int[] Attempts => _attempts;
    internal Vector3 WorldPosition(int attempt) => ToGlobal(_poses[Array.BinarySearch(_attempts, attempt)].Origin);
    private Transform3D[] _poses;
    private MultiMesh _instances;
    private Aabb _bounds;
    Aabb IHarvestBatch.WorldBounds => GlobalTransform * _bounds;
    private readonly HashSet<int> _removed = new();
    public string Key { get; private set; }
    internal Item Drop { get; private set; }
    internal int MinDrop { get; private set; }
    internal int MaxDrop { get; private set; }
    internal float RegrowthDays { get; private set; }
    private RegrowthRule _regrowthRule;

    public void Configure(HarvestSystem system, string key, PickupHarvest source,
        int[] attempts, Godot.Collections.Array<Transform3D> poses)
    {
        _system = system;
        Key = key;
        Drop = source.Drop;
        MinDrop = Math.Max(1, source.MinDrop);
        MaxDrop = Math.Max(MinDrop, source.MaxDrop);
        RegrowthDays = source.RegrowthDays;
        _regrowthRule = source.Rule;
        _attempts = attempts;
        _poses = new Transform3D[poses.Count];
        poses.CopyTo(_poses, 0);
        _bounds = new Aabb(_poses[0].Origin, Vector3.Zero);
        foreach (var pose in _poses) _bounds = _bounds.Expand(pose.Origin);
        _bounds = _bounds.Grow(Reach);
    }

    public override void _Ready()
    {
        _instances = GetParent<MultiMeshInstance3D>().Multimesh;
        _system.Register(this);
    }

    public override void _ExitTree() => _system.Unregister(this);

    bool IHarvestBatch.CanRegrow(int attempt)
    {
        int index = Array.BinarySearch(_attempts, attempt);
        return index >= 0 && _regrowthRule.Allows(_system, ToGlobal(_poses[index].Origin));
    }

    void IHarvestBatch.Apply(HarvestSystem.Change change, Vector3 direction)
    {
        int index = Array.BinarySearch(_attempts, change.Attempt);
        if (index < 0) return;
        bool present = change.Stage == HarvestSystem.Stage.Standing;
        if (present) _removed.Remove(index);
        else _removed.Add(index);
        var pose = _poses[index];
        _instances.SetInstanceTransform(index, present ? pose : new Transform3D(default, pose.Origin));
    }

    internal void FindNearby(Vector3 position, HashSet<(PickupHarvestBatch, int)> results)
    {
        Vector3 local = ToLocal(position);
        if (!_bounds.HasPoint(local) || !IsVisibleInTree() || Drop == null) return;
        for (int i = 0; i < _poses.Length; i++)
            if (!_removed.Contains(i) && local.DistanceSquaredTo(_poses[i].Origin) <= Reach * Reach)
                results.Add((this, _attempts[i]));
    }

    internal bool CanCollect(int attempt, Vector3 position)
    {
        int index = Array.BinarySearch(_attempts, attempt);
        return index >= 0 && !_removed.Contains(index) && Drop != null &&
            ToLocal(position).DistanceSquaredTo(_poses[index].Origin) <= Reach * Reach;
    }

    internal void Collect(int attempt) => _system.RequestPickup(Key, attempt);
}
