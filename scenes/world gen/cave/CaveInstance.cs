using Godot;
using System;
using System.Collections.Generic;

public partial class CaveInstance
{
    public Vector3[] GetRoomCenters() => _rooms.ToArray();

    public Godot.Collections.Array<Vector3[]> GetPaths() => new(_edges);

    private readonly Dictionary<Vector2I, float> _roofHeights = new();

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
                _roofHeights[key] = height = _settings.HeightNoise.GetNoise2D(x, z) * _settings.HeightScale;
            if (height < max.Y + 2) return false;
        }
        return true;
    }

    private IEnumerable<bool> ExtendGraph(int nodeCount, int target, RandomNumberGenerator rng)
    {
        var tips = new List<Vector3>();
        for (int i = 0; i < nodeCount; i++) tips.Add(_edges[i][^1]);
        int attempts = 0;
        while (_edges.Count < target && attempts++ < target * 40)
        {
            yield return true;
            var start = tips[rng.RandiRange(0, tips.Count - 1)];
            float length = rng.RandfRange(_settings.MinEdgeLength, _settings.MaxEdgeLength);
            var direction = Vector3.Forward.Rotated(Vector3.Up, rng.RandfRange(0, Mathf.Tau));
            float grade = Math.Min(0.09f, _settings.MaxGrade);
            var end = start + length * (direction + Vector3.Up * rng.RandfRange(-grade, grade * 0.4f));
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
            if (separation.X < _roomHalf.X * 2 + 2 && separation.Z < _roomHalf.Z * 2 + 2)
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
