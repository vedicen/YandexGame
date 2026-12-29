using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;

internal interface IHarvestBatch
{
    string Key { get; }
    internal Aabb WorldBounds { get; }
    bool CanRegrow(int attempt);
    void Apply(HarvestSystem.Change change, Vector3 direction);
}

public partial class HarvestSystem : Node
{
    public enum Stage { Standing, Stump, Removed }
    public sealed record Change(string Batch, int Attempt, Stage Stage, float Damage, double RegrowAt);

    private readonly Dictionary<(string, int), Change> _changes = new();
    private readonly Dictionary<string, IHarvestBatch> _loaded = new();
    private readonly PriorityQueue<Change, double> _regrowth = new();
    private readonly HashSet<Change> _waitingForTrees = new();
    private double _elapsed;
    internal double Elapsed => _elapsed;
    internal List<Change> Capture() => new(_changes.Values);

    internal (Node3D Source, int Attempt, Vector3 Point) Nearest(Item item, Vector3 origin,
        Func<Node, int, bool> available)
    {
        float best = float.PositiveInfinity;
        (Node3D, int, Vector3) result = default;
        foreach (var batch in _loaded.Values)
        {
            var pickup = batch as PickupHarvestBatch;
            var resource = batch as HarvestBatch;
            if ((pickup?.Drop ?? resource?.Drop) != item || batch is not Node3D node || node.IsQueuedForDeletion()) continue;
            var bounds = batch.WorldBounds;
            if (origin.DistanceSquaredTo(origin.Clamp(bounds.Position, bounds.End)) >= best) continue;
            foreach (int attempt in pickup?.Attempts ?? resource.Attempts)
            {
                var point = pickup?.WorldPosition(attempt) ?? resource.WorldPosition(attempt);
                float distance = origin.DistanceSquaredTo(point);
                if (distance >= best || !IsStanding(batch.Key, attempt) || !available(node, attempt)) continue;
                best = distance;
                result = (node, attempt, point);
            }
        }
        return result;
    }

    internal void Register(IHarvestBatch batch)
    {
        _loaded[batch.Key] = batch;
        foreach (var change in _changes.Values)
        {
            if (change.Batch != batch.Key) continue;
            batch.Apply(change, Vector3.Zero);
            // A deadline may have elapsed while this region was streamed out.
            if (Multiplayer.IsServer() && change.RegrowAt > 0 && change.RegrowAt <= _elapsed)
                _regrowth.Enqueue(change, change.RegrowAt);
        }
        if (batch is TreeHarvestBatch) RetryTreeDependents();
    }

    internal void Unregister(IHarvestBatch batch)
    {
        if (_loaded.GetValueOrDefault(batch.Key) != batch) return;
        _loaded.Remove(batch.Key);
        _waitingForTrees.RemoveWhere(change => change.Batch == batch.Key);
    }

    private void RetryTreeDependents()
    {
        // Check after earlier deadlines, so a time skip can restore a whole grove first.
        foreach (var change in _waitingForTrees)
            _regrowth.Enqueue(change, _elapsed);
        _waitingForTrees.Clear();
    }

    internal bool HasStandingTrees(Vector3 position, float radius, int required)
    {
        foreach (var batch in _loaded.Values)
        {
            if (batch is not TreeHarvestBatch trees || trees.IsQueuedForDeletion()) continue;
            required -= trees.CountStandingNearby(position, radius * radius, required);
            if (required <= 0) return true;
        }
        return false;
    }

    internal bool IsStanding(string key, int attempt) =>
        !_changes.TryGetValue((key, attempt), out var change) || change.Stage == Stage.Standing;

    internal void FindPickups(Vector3 position, HashSet<(PickupHarvestBatch, int)> results)
    {
        foreach (var batch in _loaded.Values)
            if (batch is PickupHarvestBatch pickup)
                pickup.FindNearby(position, results);
    }

    internal void RequestPickup(string key, int attempt)
    {
        if (Multiplayer.IsServer()) Collect(1, key, attempt);
        else RpcId(1, MethodName.RequestPickupFromPeer, key, attempt);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestPickupFromPeer(string key, int attempt)
    {
        if (Multiplayer.IsServer()) Collect(Multiplayer.GetRemoteSenderId(), key, attempt);
    }

    private void Collect(int peer, string key, int attempt)
    {
        var world = GetParent<NetworkManager>();
        var player = world.PlayersContainer.GetNodeOrNull<Player>(peer.ToString());
        if (player == null || player.AwaitingRespawn || string.IsNullOrEmpty(key) ||
            _loaded.GetValueOrDefault(key) is not PickupHarvestBatch batch ||
            !batch.CanCollect(attempt, player.GlobalPosition)) return;
        CollectFor(player, batch, attempt);
    }

    internal void CollectFor(AnimatedEntity player, PickupHarvestBatch batch, int attempt)
    {
        string key = batch.Key;
        if (!Multiplayer.IsServer() || _loaded.GetValueOrDefault(key) != batch ||
            !batch.CanCollect(attempt, player.GlobalPosition)) return;
        int count = GD.RandRange(batch.MinDrop, batch.MaxDrop);
        if (!player.Inventory.CanAdd(batch.Drop, count)) return;

        double deadline = batch.RegrowthDays > 0 ? _elapsed + batch.RegrowthDays * EnviromentManager.DayLength : 0;
        Commit(new Change(key, attempt, Stage.Removed, 0, deadline), Vector3.Zero);
        player.Inventory.Add(batch.Drop, count);
        InventoryService.Instance.Publish();
    }

    internal void Restore(WorldSaveStore.WorldData world)
    {
        _elapsed = world.HarvestSeconds;
        foreach (var change in world.Harvest ?? new())
            Apply(change, Vector3.Zero);
        foreach (var (key, state) in world.Islands ?? new())
            SetIsland(key, state);
    }

    internal void Advance(double seconds)
    {
        _elapsed += seconds;
        while (_regrowth.TryPeek(out var change, out double deadline) && deadline <= _elapsed)
        {
            _regrowth.Dequeue();
            if (_changes.GetValueOrDefault((change.Batch, change.Attempt)) != change ||
                !_loaded.TryGetValue(change.Batch, out var batch)) continue;
            if (!batch.CanRegrow(change.Attempt))
            {
                _waitingForTrees.Add(change);
                continue;
            }
            Commit(change with { Stage = Stage.Standing, Damage = 0, RegrowAt = 0 }, Vector3.Zero);
            if (batch is TreeHarvestBatch) RetryTreeDependents();
        }
    }

    internal bool Hit(HarvestBatch batch, int attempt, bool stump, ToolType toolKind, float hitDamage,
        Vector3 attacker, Vector3? impactLoot = null)
    {
        if (!Multiplayer.IsServer() || (toolKind != ToolType.AllTypes && toolKind != batch.RequiredTool) || hitDamage <= 0 ||
            (batch.Drop == null && !impactLoot.HasValue) || _loaded.GetValueOrDefault(batch.Key) != batch) return false;
        var key = (batch.Key, attempt);
        var current = _changes.GetValueOrDefault(key) ?? new Change(batch.Key, attempt, Stage.Standing, 0, 0);
        if (current.Stage != (stump ? Stage.Stump : Stage.Standing)) return false;
        Vector3 position = batch.WorldPosition(attempt);
        Vector3 away = (position - attacker) with { Y = 0 };
        away = away.IsZeroApprox() ? Vector3.Forward : away.Normalized();
        // Visuals are children of the batch, including on tilted islands.
        var local = batch.ToLocal(position) - batch.ToLocal(attacker);
        local.Y = 0;
        var direction = local.IsZeroApprox() ? Vector3.Forward : local.Normalized();
        float damage = current.Damage + hitDamage;
        if (stump)
            Commit(current with { Stage = Stage.Removed, RegrowAt = 0 }, direction);
        else if (damage < batch.Health)
            Commit(current with { Damage = damage }, direction);
        else
        {
            double deadline = batch.RegrowthDays > 0 ? _elapsed + batch.RegrowthDays * EnviromentManager.DayLength : 0;
            Commit(current with { Stage = batch.Stump == null ? Stage.Removed : Stage.Stump,
                Damage = 0, RegrowAt = deadline }, direction);
            if (batch.Drop != null)
            {
                int count = GD.RandRange(Math.Max(1, batch.MinDrop), Math.Max(1, Math.Max(batch.MinDrop, batch.MaxDrop)));
                var world = GetParent<NetworkManager>();
                if (impactLoot is Vector3 point) world.DropAt(batch.Drop, count, point);
                else world.DropResource(batch.Drop, count, batch.DropPosition(attempt, away));
            }
            if (batch is GravitonBatch graviton) graviton.VeinMined();
        }
        return true;
    }

    private void Apply(Change change, Vector3 direction)
    {
        var key = (change.Batch, change.Attempt);
        if (change.Stage == Stage.Standing && change.Damage == 0)
            _changes.Remove(key);
        else
            _changes[key] = change;
        if (change.RegrowAt > 0 && Multiplayer.IsServer())
            _regrowth.Enqueue(change, change.RegrowAt);
        if (_loaded.TryGetValue(change.Batch, out var batch))
            batch.Apply(change, direction);
    }

    private void Commit(Change change, Vector3 direction)
    {
        Apply(change, direction);
        GetParent<NetworkManager>().BroadcastHarvest(JsonSerializer.Serialize(change), direction);
    }

    internal void SyncPeer(long peer)
    {
        RpcId(peer, MethodName.ReceiveSnapshot, JsonSerializer.Serialize(Capture()));
        foreach (var (key, state) in Islands)
            SendIsland(peer, key, JsonSerializer.Serialize(state));
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveSnapshot(string json)
    {
        foreach (var change in JsonSerializer.Deserialize<List<Change>>(json))
            Apply(change, Vector3.Zero);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveChange(string json, Vector3 direction) =>
        Apply(JsonSerializer.Deserialize<Change>(json), direction);

    internal void SendChange(long peer, string json, Vector3 direction) =>
        RpcId(peer, MethodName.ReceiveChange, json, direction);
}
