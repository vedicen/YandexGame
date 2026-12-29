using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

public partial class HarvestSystem
{
    internal readonly Dictionary<string, IslandState> Islands = new();

    private void SetIsland(string key, IslandState state)
    {
        Islands[key] = state;
        if (_loaded.GetValueOrDefault(key) is GravitonBatch batch)
            batch.RestoreMotion(state);
    }

    internal void SendIsland(long peer, string key, string json) =>
        RpcId(peer, MethodName.ReceiveIsland, key, json);

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveIsland(string key, string json) =>
        SetIsland(key, JsonSerializer.Deserialize<IslandState>(json));

    internal static float LossFraction(float speed) =>
        Mathf.Lerp(0.2f, 0.9f, Mathf.Clamp((speed - 15f) / 25f, 0, 1));

    private record Target(IHarvestBatch Batch, int Attempt, Vector3 Point, bool Stump);

    internal void Impact(GravitonBatch source, Transform3D impact, Transform3D rest, TriangleMesh shell,
        float radius, float speed, bool water, ContinentalMap terrain, Dictionary<string, float[]> mounts)
    {
        if (!Multiplayer.IsServer()) return;
        var world = GetParent<NetworkManager>();
        var inverse = impact.AffineInverse();
        var restInverse = rest.AffineInverse();
        var center = impact.Origin;
        bool Crushed(Vector3 point)
        {
            if (water || point.Y > center.Y + radius ||
                new Vector2(point.X - center.X, point.Z - center.Z).LengthSquared() > radius * radius)
                return false;
            float height = terrain.HeightAt(point.X, point.Z);
            if (point.Y < height - 2) return false; // Underground caves are not surface targets.
            return IslandSurface(shell, inverse, radius, point, out float roof) && point.Y <= roof + 0.25f;
        }

        Vector3 LootPosition(Vector3 point)
        {
            float floor = Mathf.Max(terrain.SeaLevel, terrain.HeightAt(point.X, point.Z));
            if (IslandSurface(shell, restInverse, radius, point, out float top))
                floor = Mathf.Max(floor, top);
            return point with { Y = floor + 0.15f };
        }

        var onboard = new List<Target>();
        var ground = new List<Target>();
        foreach (var batch in _loaded.Values)
        {
            bool own = batch.Key.StartsWith(source.Prefix, StringComparison.Ordinal);
            if (!own && (water || batch.Key.StartsWith("island:", StringComparison.Ordinal))) continue;
            if (batch == source || batch is not Node3D body || body.IsQueuedForDeletion()) continue;
            if (!own)
            {
                var bounds = batch.WorldBounds;
                if (center.X < bounds.Position.X - radius || center.X > bounds.End.X + radius ||
                    center.Z < bounds.Position.Z - radius || center.Z > bounds.End.Z + radius) continue;
            }
            void Consider(int attempt, Vector3 p)
            {
                var stage = _changes.GetValueOrDefault((batch.Key, attempt))?.Stage ?? Stage.Standing;
                if (stage == Stage.Removed || (!own && !Crushed(p))) return;
                (own ? onboard : ground).Add(new(batch, attempt, p, stage == Stage.Stump));
            }
            if (batch is HarvestBatch solid)
                foreach (int i in solid.Attempts)
                    Consider(i, solid.WorldPosition(i));
            else if (batch is PickupHarvestBatch pickup)
                foreach (int i in pickup.Attempts)
                    Consider(i, pickup.WorldPosition(i));
        }
        int losses = Mathf.RoundToInt(onboard.Count * LossFraction(speed));
        if (onboard.Count >= 2)
            losses = Math.Clamp(losses, Mathf.CeilToInt(onboard.Count * 0.2f), Mathf.FloorToInt(onboard.Count * 0.9f));
        using var rng = new RandomNumberGenerator();
        rng.Randomize();
        for (int i = 0; i < losses; i++)
        {
            int j = rng.RandiRange(i, onboard.Count - 1);
            (onboard[i], onboard[j]) = (onboard[j], onboard[i]);
            var item = onboard[i];
            ground.Add(item with { Point = rest * (inverse * item.Point) });
        }
        foreach (var target in ground)
        {
            if (target.Batch is HarvestBatch solid)
            {
                Hit(solid, target.Attempt, target.Stump, ToolType.AllTypes, solid.Health, center,
                    LootPosition(target.Point));
            }
            else if (target.Batch is PickupHarvestBatch pickup)
            {
                // Loose branches have no health or hit animation.
                double deadline = pickup.RegrowthDays > 0 ? _elapsed + pickup.RegrowthDays * EnviromentManager.DayLength : 0;
                Commit(new Change(pickup.Key, target.Attempt, Stage.Removed, 0, deadline), Vector3.Zero);
                if (pickup.Drop != null)
                    world.DropAt(pickup.Drop, rng.RandiRange(pickup.MinDrop, pickup.MaxDrop), LootPosition(target.Point));
            }
        }
        if (!water) world.CrushSurface(Crushed, mounts);
    }

    internal static bool IslandSurface(TriangleMesh shell, Transform3D inverse, float radius, Vector3 point, out float top)
    {
        float y = inverse.AffineInverse().Origin.Y + radius + 1;
        var from = point with { Y = y };
        var hit = shell.IntersectRay(inverse * from, inverse.Basis * Vector3.Down);
        top = hit.Count == 0 ? float.NegativeInfinity :
            (inverse.AffineInverse() * hit["position"].AsVector3()).Y;
        return hit.Count != 0;
    }
}
