using Godot;
using System;
using System.Collections.Generic;
using Placement = CaveHarvest.Placement;

public partial class CaveInstance
{
    private int _oreSeed;
    private sealed class Deposits
    {
        public readonly List<Vector3> Positions = new();
        public readonly List<Vector3> Normals = new();
        public readonly List<int> Ids = new();
    }
    private readonly Dictionary<int, Deposits> _deposits = new();

    // Worker: project from the centreline onto the finished collision triangles.
    // No physics queries against partially loaded chunks, other deposits or players.
    private void PlanHarvest(Queue<Chunk> chunks)
    {
        if (_rules.Count == 0) return;
        var rng = new Random(_oreSeed ^ 0x47A631);
        var ceilingRng = new Random(_oreSeed ^ 0x68B723);
        var occupied = new List<Vector3>();
        for (int i = 1; i < _edges.Count; i++)
        {
            if (_levelStarts.Contains(i)) continue;
            var path = _edges[i];
            int j = rng.Next(path.Length / 4, path.Length * 3 / 4);
            var side = (path[j + 1] - path[j - 1]).Cross(Vector3.Up).Normalized();
            TryPlace(i, path[j] - _meshOrigin, rng.Next(2) == 0 ? side : -side);
        }
        for (int i = 0; i < _rooms.Count; i++)
        {
            var side = Vector3.Forward.Rotated(Vector3.Up, rng.NextSingle() * Mathf.Tau);
            TryPlace(10000 + i * 2, _rooms[i] - _meshOrigin, side, true);
            TryPlace(10001 + i * 2, _rooms[i] - _meshOrigin, -side, true);
        }

        void TryPlace(int id, Vector3 start, Vector3 side, bool room = false)
        {
            _cancel.Token.ThrowIfCancellationRequested();
            float roll = rng.NextSingle();
            float reach = Math.Max(_roomHalf.Y, TunnelRadius) + 1;
            if (_hasCeilingHarvest)
            {
                // Offset the two room rays so they don't hit the same ceiling point.
                var above = room ? start + side * (Math.Min(_roomHalf.X, _roomHalf.Z) * 0.6f) : start;
                if (Trace(chunks, above, Vector3.Up, reach, out var ceiling, out var ceilingNormal)
                    && ceilingNormal.Y < -0.55f)
                    Place(id, ceiling, ceilingNormal, Placement.Ceiling, ceilingRng.NextSingle());
            }
            if (!Trace(chunks, start, Vector3.Down, reach,
                    out var floor, out var floorNormal)) return;
            Place(id, floor, floorNormal, Placement.Floor, roll);
            var origin = floor + Vector3.Up * 1.15f;
            if (!Trace(chunks, origin, side, _roomHalf.Length() + TunnelRadius,
                    out var wall, out var normal) || Math.Abs(normal.Y) > 0.55f) return;
            Place(id, wall + normal * 0.1f, normal, Placement.Wall, roll);
        }

        void Place(int id, Vector3 center, Vector3 normal, Placement surface, float roll)
        {
            var p = center + _meshOrigin;
            int level = Math.Clamp(Mathf.RoundToInt((_firstY - p.Y) / _levelDepth), 0, _levelStarts.Count - 1);
            int biome = SelectBiome(level, MagmaAt(p));
            if (biome < 0 || occupied.Exists(v => v.DistanceSquaredTo(center) < 4)) return;
            // Separate RNG so adding harvest rules cannot move later attempts.
            int salt = surface switch { Placement.Floor => 179, Placement.Ceiling => 367, _ => 937 };
            var extra = new Random(_oreSeed ^ (id * 83492791) ^ salt);
            int selected = -1, matches = 0;
            foreach (var entry in _rules[biome].Harvest)
            {
                if (entry.Surface != surface) continue;
                if (roll < entry.Chance && extra.Next(++matches) == 0) selected = entry.Scene;
                roll = extra.NextSingle();
            }
            if (selected < 0) return;
            if (!_deposits.TryGetValue(selected, out var batch)) _deposits[selected] = batch = new();
            // Both types of harvest batch binary-search attempt IDs. A scene
            // may appear on multiple surfaces of the same cave.
            int attempt = (int)surface * 20000 + id;
            int index = ~batch.Ids.BinarySearch(attempt);
            batch.Ids.Insert(index, attempt);
            batch.Positions.Insert(index, center);
            batch.Normals.Insert(index, normal);
            occupied.Add(center);
        }
    }

    private static bool Trace(Queue<Chunk> chunks, Vector3 origin, Vector3 direction, float reach,
        out Vector3 hit, out Vector3 normal)
    {
        hit = normal = Vector3.Zero;
        bool found = false;
        foreach (var chunk in chunks)
        {
            if (!chunk.Bounds.IntersectsSegment(origin, origin + direction * reach)) continue;
            var faces = chunk.Physics;
            for (int i = 0; i < faces.Count; i += 3)
            {
                var a = faces[i];
                var u = faces[i + 1] - a;
                var v = faces[i + 2] - a;
                var p = direction.Cross(v);
                float det = u.Dot(p);
                if (Math.Abs(det) < 1e-7f) continue;
                var offset = origin - a;
                float x = offset.Dot(p) / det;
                if (x < 0 || x > 1) continue;
                var q = offset.Cross(u);
                float y = direction.Dot(q) / det;
                if (y < 0 || x + y > 1) continue;
                float distance = v.Dot(q) / det;
                if (distance <= 0 || distance >= reach) continue;
                reach = distance;
                hit = origin + direction * distance;
                normal = u.Cross(v).Normalized();
                if (normal.Dot(direction) > 0) normal = -normal;
                found = true;
            }
        }
        return found;
    }

    // Main thread, only after every chunk and the entrance are installed.
    private void SpawnHarvest()
    {
        foreach (var (index, batch) in _deposits)
        {
            var scene = _scenes[index];
            string prefix = scene.ResourcePath == "res://scenes/harvest/Granite.tscn" ? "granite" : scene.ResourcePath;
            string key = $"{prefix}:{(int)_meshOrigin.X}:{(int)_meshOrigin.Z}";
            _settings.GetNode("../TerrainGenerator").Call("spawn_harvest_batch",
                this, scene, key, batch.Positions.ToArray(), batch.Ids.ToArray(), batch.Normals.ToArray());
        }
    }
}
