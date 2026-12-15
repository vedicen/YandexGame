using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;

public partial class HarvestSystem : Node
{
    public enum Stage { Standing, Stump, Removed }
    public sealed record Change(string Batch, int Attempt, Stage Stage, float Damage, double RegrowAt);

    private readonly Dictionary<(string, int), Change> _changes = new();
    private readonly Dictionary<string, HarvestBatch> _loaded = new();
    private readonly PriorityQueue<Change, double> _regrowth = new();
    private double _elapsed;
    internal double Elapsed => _elapsed;
    internal List<Change> Capture() => new(_changes.Values);

    internal void Register(HarvestBatch batch)
    {
        _loaded[batch.Key] = batch;
        foreach (var change in _changes.Values)
            if (change.Batch == batch.Key)
                batch.Apply(change, Vector3.Zero);
    }

    internal void Unregister(HarvestBatch batch)
    {
        if (_loaded.GetValueOrDefault(batch.Key) == batch) _loaded.Remove(batch.Key);
    }

    internal void Restore(WorldSaveStore.WorldData world)
    {
        _elapsed = world.HarvestSeconds;
        foreach (var change in world.Harvest ?? new())
            Apply(change, Vector3.Zero);
    }

    internal void Advance(double seconds)
    {
        _elapsed += seconds;
        while (_regrowth.TryPeek(out var change, out double deadline) && deadline <= _elapsed)
        {
            _regrowth.Dequeue();
            if (_changes.GetValueOrDefault((change.Batch, change.Attempt)) == change)
                Commit(change with { Stage = Stage.Standing, Damage = 0, RegrowAt = 0 }, Vector3.Zero);
        }
    }

    internal bool Hit(HarvestBatch batch, int attempt, bool stump, Tool tool, Vector3 attacker)
    {
        var data = batch.Data;
        if (!Multiplayer.IsServer() || tool.ToolKind != data.RequiredTool || tool.Damage <= 0 ||
            data.Drop == null || _loaded.GetValueOrDefault(batch.Key) != batch) return false;
        var key = (batch.Key, attempt);
        var current = _changes.GetValueOrDefault(key) ?? new Change(batch.Key, attempt, Stage.Standing, 0, 0);
        if (current.Stage != (stump ? Stage.Stump : Stage.Standing)) return false;
        Vector3 position = batch.WorldPosition(attempt);
        Vector3 away = (position - attacker) with { Y = 0 };
        away = away.IsZeroApprox() ? Vector3.Forward : away.Normalized();
        float damage = current.Damage + tool.Damage;
        if (stump)
            Commit(current with { Stage = Stage.Removed, RegrowAt = 0 }, away);
        else if (damage < data.Health)
            Commit(current with { Damage = damage }, away);
        else
        {
            double deadline = data.RegrowthDays > 0 ? _elapsed + data.RegrowthDays * EnviromentManager.DayLength : 0;
            Commit(current with { Stage = data.Stump == null ? Stage.Removed : Stage.Stump,
                Damage = 0, RegrowAt = deadline }, away);
            int count = GD.RandRange(Math.Max(1, data.MinDrop), Math.Max(1, Math.Max(data.MinDrop, data.MaxDrop)));
            GetParent<NetworkManager>().DropResource(data.Drop, count, position - away * 0.9f + Vector3.Up);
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

    internal void SyncPeer(long peer) =>
        RpcId(peer, MethodName.ReceiveSnapshot, JsonSerializer.Serialize(Capture()));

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
