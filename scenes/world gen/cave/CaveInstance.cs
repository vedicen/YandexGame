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

    // Reserve room for the widest branch plus a solid voxel between tunnels.
    private float Clearance => TunnelRadius * (1 + Mathf.Clamp(_settings.MaxWidthScale, 1, 2)) + TunnelCellSize;

    // Test the swept path, not just its endpoints: a winding edge can cross
    // the ramp and come back out on the other side. Only the junction at the
    // far end of the landing may open onto a branch.
    private bool ClearsDescents(Vector3[] path)
    {
        float gap = Clearance;
        foreach (int index in _levelStarts)
        {
            var ramp = _edges[index];
            bool joins = path[0] == ramp[^1];
            var forward = (ramp[^1] - ramp[^2]).Slide(Vector3.Up).Normalized();
            for (int i = 1; i < path.Length; i++)
            {
                var span = new CaveSegment(path[i - 1], path[i]);
                if (joins && (path[i] - ramp[^1]).Dot(forward) < 0) return false;
                for (int j = 1; j < ramp.Length; j++)
                {
                    if (joins && j == ramp.Length - 1 && ramp[j].Y == ramp[j - 1].Y) continue;
                    if (Math.Min(path[i].Y, path[i - 1].Y) > Math.Max(ramp[j].Y, ramp[j - 1].Y) + gap ||
                        Math.Max(path[i].Y, path[i - 1].Y) < Math.Min(ramp[j].Y, ramp[j - 1].Y) - gap) continue;
                    if (TooClose(span, ramp[j - 1], ramp[j], gap + RampExtra(index, j))) return false;
                }
            }
        }
        return true;
    }

    private static bool TooClose(CaveSegment span, Vector3 a, Vector3 b, float gap)
    {
        // Samples at most 1 m apart; half a sample of padding covers the gaps.
        int steps = Math.Max(1, Mathf.CeilToInt(a.DistanceTo(b)));
        float limit = (gap + 0.5f) * (gap + 0.5f);
        for (int i = 0; i <= steps; i++)
            if (span.DistanceSquared(a.Lerp(b, (float)i / steps)) < limit) return true;
        return false;
    }

    private readonly Dictionary<int, float[]> _rampWidths = new();

    private float RampExtra(int edge, int segment)
    {
        if (!_rampWidths.TryGetValue(edge, out var widths)) return 0;
        return WidthExtra(widths, segment);
    }

    private float WidthExtra(float[] widths, int segment) =>
        TunnelRadius * (Math.Max(1, Math.Max(widths[segment - 1], widths[segment])) - 1);

    // Integrate heading rather than adding lateral offsets to a straight ramp.
    // Every step has the same grade and length regardless of how much it turns.
    private Vector3[] WindingRamp(Vector3 tip, Vector3 heading, float drop, float angle,
        RandomNumberGenerator rng, out float[] widths)
    {
        float run = drop / Mathf.Tan(angle);
        int steps = Mathf.CeilToInt(run);
        var path = new Vector3[steps + 3];
        widths = new float[path.Length];
        Array.Fill(widths, 1f);
        path[0] = tip;
        path[1] = tip + heading * _settings.LeadLength;
        float turn = Mathf.Clamp(_settings.CurveAmount / 5f, 0, 1.4f) * rng.RandfRange(0.55f, 0.9f);
        float phase = rng.RandfRange(0, Mathf.Tau);
        float waves = rng.RandfRange(1.0f, 1.55f);
        float widthPhase = rng.RandfRange(0, Mathf.Tau);
        float widthWaves = rng.RandfRange(1.4f, 2.2f);
        float narrow = Math.Clamp(_settings.MinWidthScale, 0.78f, 1);
        float wide = Math.Clamp(_settings.MaxWidthScale, 1, 1.5f);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float fade = Mathf.SmoothStep(0, 0.22f, Math.Min(t, 1 - t));
            float yaw = turn * fade * Mathf.Sin(phase + t * waves * Mathf.Tau);
            path[i + 1] = path[i] + heading.Rotated(Vector3.Up, yaw) * (run / steps);
            path[i + 1].Y = tip.Y - drop * t;
            float pulse = Mathf.Sin(widthPhase + t * widthWaves * Mathf.Tau);
            widths[i + 1] = 1 + fade * pulse * (pulse > 0 ? wide - 1 : 1 - narrow);
        }
        path[^1] = path[^2] + heading * _settings.LandingLength;
        return path;
    }

    private bool ClearRamp(Vector3[] path, float[] widths)
    {
        // The lead connects to the existing junction. Check the actual curved
        // corridor and its widest cross section from there to the landing.
        float clearance = Clearance;
        for (int j = 2; j < path.Length; j++)
        {
            var ramp = new CaveSegment(path[j - 1], path[j]);
            float extra = WidthExtra(widths, j);
            float gap = clearance + extra;
            foreach (var edge in _edges)
                for (int i = 1; i < edge.Length; i++)
                {
                    if (Math.Min(edge[i - 1].Y, edge[i].Y) > ramp.Start.Y + gap) continue;
                    if (TooClose(ramp, edge[i - 1], edge[i], gap)) return false;
                }
            foreach (var room in _rooms)
            {
                float radius = _roomHalf.Length() + TunnelRadius + TunnelCellSize + extra;
                if (ramp.DistanceSquared(room) < radius * radius) return false;
            }
        }
        return true;
    }

    private IEnumerable<bool> BuildLevels(Vector3 first, Vector3 forward, int seed, float angle,
        RandomNumberGenerator rng)
    {
        _firstY = first.Y;
        _levelDepth = Math.Max(_settings.LevelDepth, Math.Max(TunnelRadius, _roomHalf.Y) * 4 + 12);
        _band = _levelDepth * 0.22f;
        // Isolate progression rolls from branch, room and loot RNG.
        using var rolls = new RandomNumberGenerator { Seed = (uint)seed ^ 0x915BEC42u };
        using var bends = new RandomNumberGenerator { Seed = (uint)seed ^ 0xC76145E3u };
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
                    var path = WindingRamp(tip, heading, drop, angle, bends, out var widths);
                    if (!ClearRamp(path, widths) || !ClearsDescents(path) || !Underground(path, widths)) continue;
                    _rampWidths.Add(_edges.Count, widths);
                    _edges.Add(path);
                    first = path[^1];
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
        foreach (int index in _levelStarts)
        {
            var ramp = _edges[index];
            _rampWidths.TryGetValue(index, out var profile);
            for (int i = 1; i < ramp.Length; i++)
                _segments.Add(new CaveSegment(ramp[i - 1], ramp[i], profile?[i - 1] ?? 1, profile?[i] ?? 1,
                    index == 0 ? 0 : TunnelRadius));
        }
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
            if (_levelStarts.Contains(edge)) continue;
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
            if (!ClearsDescents(path) || !Underground(path)) continue;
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
        float radius = _roomHalf.Length() + TunnelRadius + TunnelCellSize;
        foreach (int index in _levelStarts)
        {
            var ramp = _edges[index];
            for (int i = 1; i < ramp.Length; i++)
            {
                float gap = radius + RampExtra(index, i);
                if (new CaveSegment(ramp[i - 1], ramp[i]).DistanceSquared(center) < gap * gap)
                    return false;
            }
        }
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
