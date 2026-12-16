using Godot;
using System;
using System.Collections.Generic;

public partial class CaveInstance
{
    private int _oreSeed;
    private float _oreChance;
    private readonly List<Vector3> _orePositions = new();
    private readonly List<int> _oreIds = new();

    // Worker: project from the centreline onto the finished collision triangles.
    // No physics queries against partially loaded chunks, other deposits or players.
    private void PlanGranite(Queue<Chunk> chunks)
    {
        var rng = new Random(_oreSeed ^ 0x47A631);
        for (int i = 1; i < _edges.Count; i++)
        {
            var path = _edges[i];
            int j = rng.Next(path.Length / 4, path.Length * 3 / 4);
            var side = (path[j + 1] - path[j - 1]).Cross(Vector3.Up).Normalized();
            TryPlace(i, path[j] - _meshOrigin, rng.Next(2) == 0 ? side : -side);
        }
        for (int i = 0; i < _rooms.Count; i++)
        {
            var side = Vector3.Forward.Rotated(Vector3.Up, rng.NextSingle() * Mathf.Tau);
            TryPlace(10000 + i * 2, _rooms[i] - _meshOrigin, side);
            TryPlace(10001 + i * 2, _rooms[i] - _meshOrigin, -side);
        }

        void TryPlace(int id, Vector3 start, Vector3 side)
        {
            _cancel.Token.ThrowIfCancellationRequested();
            if (rng.NextSingle() >= _oreChance) return;
            if (!Trace(chunks, start, Vector3.Down, Math.Max(_roomHalf.Y, TunnelRadius) + 1,
                    out var floor, out _)) return;
            var origin = floor + Vector3.Up * 1.15f;
            if (!Trace(chunks, origin, side, _roomHalf.Length() + TunnelRadius,
                    out var wall, out var normal) || Math.Abs(normal.Y) > 0.55f) return;
            var center = wall + normal * 0.1f;
            if (_orePositions.Exists(p => p.DistanceSquaredTo(center) < 4)) return;
            // IDs refer to the attempt, not the ordinal in the filtered MultiMesh.
            _oreIds.Add(id);
            _orePositions.Add(center);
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
    private void SpawnGranite()
    {
        if (_orePositions.Count == 0) return;
        string key = $"granite:{(int)_meshOrigin.X}:{(int)_meshOrigin.Z}";
        _settings.GetNode("../TerrainGenerator").Call("spawn_cave_harvest",
            this, _settings.GraniteScene, key, _orePositions.ToArray(), _oreIds.ToArray());
    }
}
