using Godot;
using System;
using System.Collections.Generic;

public partial class CaveInstance
{
    public Vector3[] GetRoomCenters() => _rooms.ToArray();

    public Godot.Collections.Array<Vector3[]> GetPaths() => new(_edges);

    private readonly Dictionary<Vector2I, float> _roofHeights = new();
    private readonly List<int> _levelStarts = new();
    private int _levelStart;
    private float _levelY, _band, _levelDepth, _firstY;
    public int[] GetLevelStarts() => _levelStarts.ToArray();

    private IEnumerable<bool> BuildLevels(Vector3 first, Vector3 forward, int seed, float angle,
        RandomNumberGenerator rng)
    {
        _firstY = first.Y;
        _levelDepth = Math.Max(_settings.LevelDepth, Math.Max(TunnelRadius, _roomHalf.Y) * 4 + 12);
        _band = _levelDepth * 0.22f;
        // Isolate progression rolls from branch, room and loot RNG.
        using var rolls = new RandomNumberGenerator { Seed = (uint)seed ^ 0x915BEC42u };
        int limit = Math.Clamp(_settings.MaxLevels, 1, 3);
        for (int level = 0; level < limit; level++)
        {
            _levelStart = _edges.Count - 1; // entrance or the one connector from above
            _levelStarts.Add(_levelStart);
            _levelY = _firstY - level * _levelDepth;
            GrowGraph(first, forward, _settings.BranchDepth, rng);
            int nodeCount = _edges.Count;
            ConnectBranches(rng);
            int baseCount = _edges.Count;
            if (_settings.LargeCaves)
            {
                using var expansion = new RandomNumberGenerator { Seed = (uint)(seed + level) ^ 0xD750EF53u };
                int target = _levelStart + (baseCount - _levelStart) * 3;
                foreach (var step in ExtendGraph(nodeCount, target, expansion)) yield return step;
            }
            PlaceRooms(_levelStart + 1, nodeCount, rng);
            PlaceRooms(baseCount, _edges.Count, rng);
            yield return true;
            if (level + 1 == limit || rolls.Randf() >= _settings.NextLevelChance) yield break;

            // Prefer a dead end, then other existing junctions if a cliff blocks
            // the descent. Retrying a route never rolls another level.
            var degree = new Dictionary<Vector3, int>();
            for (int i = _levelStart; i < _edges.Count; i++)
            {
                var path = _edges[i];
                degree[path[^1]] = degree.GetValueOrDefault(path[^1]) + 1;
                if (i != _levelStart) degree[path[0]] = degree.GetValueOrDefault(path[0]) + 1;
            }
            var tips = new List<Vector3>(degree.Keys);
            tips.Sort((a, b) => degree[a] != degree[b] ? degree[a].CompareTo(degree[b]) :
                b.DistanceSquaredTo(first).CompareTo(a.DistanceSquaredTo(first)));
            bool connected = false;
            foreach (var tip in tips)
            {
                var direction = (tip - first).Slide(Vector3.Up).Normalized();
                if (direction == Vector3.Zero) direction = forward;
                float drop = tip.Y - (_levelY - _levelDepth);
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    var heading = direction.Rotated(Vector3.Up, attempt * 2.399963f);
                    var end = tip + heading * (drop / Mathf.Tan(angle)) + Vector3.Down * drop;
                    var slope = SampleCurve(tip, tip.Lerp(end, 0.5f), end, Mathf.CeilToInt(tip.DistanceTo(end)));
                    if (!Underground(slope)) continue;
                    _edges.Add(slope);
                    first = end;
                    forward = heading;
                    connected = true;
                    break;
                }
                if (connected) break;
                yield return true;
            }
            if (!connected) yield break;
        }
    }

    private IEnumerable<bool> BuildWidths(int seed)
    {
        static float Ease(float t) => Mathf.SmoothStep(0, 1, Math.Clamp(t, 0, 1));

        // Keep the entrance cut and the common cross-section at junctions.
        _segments.AddRange(_entranceSegments);
        using var rng = new RandomNumberGenerator { Seed = (uint)seed ^ 0x71DA35B9u };
        float narrow = Math.Clamp(_settings.MinWidthScale, 0.7f, 1);
        float wide = Math.Clamp(_settings.MaxWidthScale, 1, 2);
        for (int edge = 1; edge < _edges.Count; edge++)
        {
            var path = _edges[edge];
            float first = rng.Randf() < 0.45f ? narrow : wide;
            float second = path.Length > 20 && rng.Randf() < 0.55f
                ? (first == narrow ? wide : narrow) : first;
            first = Mathf.Lerp(1, first, rng.RandfRange(0.55f, 1));
            second = Mathf.Lerp(1, second, rng.RandfRange(0.55f, 1));
            var widths = new float[path.Length];
            for (int i = 0; i < path.Length; i++)
            {
                float t = (float)i / (path.Length - 1);
                float target = Mathf.Lerp(first, second, Ease((t - 0.3f) / 0.4f));
                widths[i] = Mathf.Lerp(1, target, Ease(Math.Min(t, 1 - t) / 0.3f));
            }

            // Constrain the wider envelope, not just the original centreline.
            for (int i = 1; i < path.Length; i++)
            {
                float scale = Math.Max(widths[i - 1], widths[i]);
                if (scale <= 1) continue;
                var pad = new Vector3(scale, 1, scale) * TunnelRadius;
                if (HasCover(path[i - 1].Min(path[i]) - pad, path[i - 1].Max(path[i]) + pad)) continue;
                widths[i - 1] = Math.Min(1, widths[i - 1]);
                widths[i] = Math.Min(1, widths[i]);
            }
            // Ease into a restriction from either side.
            for (int i = 1; i < widths.Length; i++)
                widths[i] = Math.Min(widths[i], widths[i - 1] + 0.2f);
            for (int i = widths.Length - 2; i >= 0; i--)
                widths[i] = Math.Min(widths[i], widths[i + 1] + 0.2f);
            for (int i = 1; i < path.Length; i++)
                _segments.Add(new CaveSegment(path[i - 1], path[i], widths[i - 1], widths[i]));
            yield return true;
        }
    }

    // Sample the same metre grid as Terrain3D, even across unloaded regions.
    // Every terrain triangle over the swept bounds must clear the ceiling.
    private bool HasCover(Vector3 min, Vector3 max)
    {
        if (min.X < -4095 || min.Z < -4095 || max.X > 4094 || max.Z > 4094) return false;
        for (int x = Mathf.FloorToInt(min.X); x <= Mathf.CeilToInt(max.X); x++)
        for (int z = Mathf.FloorToInt(min.Z); z <= Mathf.CeilToInt(max.Z); z++)
        {
            var key = new Vector2I(x, z);
            if (!_roofHeights.TryGetValue(key, out float height))
                _roofHeights[key] = height = _settings.Surface.HeightAt(x, z);
            if (height < max.Y + 2) return false;
        }
        return true;
    }

    private IEnumerable<bool> ExtendGraph(int nodeCount, int target, RandomNumberGenerator rng)
    {
        var tips = new List<Vector3>();
        for (int i = _levelStart; i < nodeCount; i++) tips.Add(_edges[i][^1]);
        int attempts = 0;
        while (_edges.Count < target && attempts++ < target * 40)
        {
            yield return true;
            var start = tips[rng.RandiRange(0, tips.Count - 1)];
            float length = rng.RandfRange(_settings.MinEdgeLength, _settings.MaxEdgeLength);
            var direction = Vector3.Forward.Rotated(Vector3.Up, rng.RandfRange(0, Mathf.Tau));
            float grade = Math.Min(0.09f, _settings.MaxGrade);
            var end = start + length * (direction + Vector3.Up * rng.RandfRange(-grade, grade * 0.4f));
            end.Y = Mathf.Clamp(end.Y, _levelY - _band, _levelY + _band);
            if ((end - _meshOrigin).Slide(Vector3.Up).Length() > CaveManager.LargeReach ||
                tips.Exists(p => (p - end).Slide(Vector3.Up).LengthSquared() < 100)) continue;
            var path = WindingPath(start, end, rng);
            if (!Underground(path)) continue;
            _edges.Add(path);
            tips.Add(end);
        }
    }

    // Loop edges reuse existing endpoints. Roll once per junction / dead end.
    private void PlaceRooms(int start, int count, RandomNumberGenerator rng)
    {
        for (int i = start; i < count; i++)
        {
            if (rng.Randf() >= _settings.RoomChance) continue;
            Vector3 end = _edges[i][^1];
            var center = end + Vector3.Up * (_roomHalf.Y - TunnelRadius);
            if (CanPlaceRoom(end, center)) _rooms.Add(center);
        }
    }

    private bool CanPlaceRoom(Vector3 end, Vector3 center)
    {
        if (!HasCover(center - _roomHalf, center + _roomHalf)) return false;
        foreach (var other in _rooms)
        {
            var separation = (center - other).Abs();
            if (separation.Y < _roomHalf.Y * 2 + 2 && separation.X < _roomHalf.X * 2 + 2 && separation.Z < _roomHalf.Z * 2 + 2)
                return false;
        }
        foreach (var path in _edges)
        {
            if (path[0] == end || path[^1] == end) continue;
            foreach (var p in path)
                if (RoomDistance(p, center) < TunnelRadius + 1) return false;
        }
        return true;
    }
}
