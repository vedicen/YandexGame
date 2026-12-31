using Godot;
using System;
using System.Collections.Generic;

public partial class ContinentalMap
{
    // Each summit owns its routes, independently of Terrain3D's loaded regions.
    // The reach including shoulders is less than one cell, so a 3x3 halo suffices.
    private const int Cell = 512, Bin = 32, Bins = Cell / Bin;
    private const float Reach = 424f, Influence = 24f;
    private readonly Dictionary<Vector2I, Segment[]> _routes = new();
    private readonly Queue<Vector2I> _routeOrder = new();
    private readonly Dictionary<Vector2I, List<Segment>[]> _indices = new();
    private readonly Queue<Vector2I> _indexOrder = new();
    [ThreadStatic] private static (ulong Owner, Vector2I Key, List<Segment>[] Bins) _lastRoutes;
    private readonly record struct Point(Vector2 Pos, float Height);
    private readonly record struct Segment(Point A, Point B, float Start, float Length, bool River,
        float Entry, float Exit, float End);
    private readonly record struct Sample(bool Found, bool River, float Distance, float Height,
        float Width, float Along, float Across, float Grade, Vector2 Direction, float ToMouth);

    private List<Segment>[] IndexRoutes(Vector2I key)
    {
        lock (_routes)
        {
            if (_indices.TryGetValue(key, out var cached)) return cached;
            if (_indexOrder.Count >= 128) _indices.Remove(_indexOrder.Dequeue());
            _indexOrder.Enqueue(key);
            return _indices[key] = BuildIndex(key);
        }
    }

    private Segment[] Routes(Vector2I source)
    {
        lock (_routes)
        {
            if (_routes.TryGetValue(source, out var lines)) return lines;
            if (_routeOrder.Count >= 512) _routes.Remove(_routeOrder.Dequeue());
            _routeOrder.Enqueue(source);
            return _routes[source] = PlanRoutes(source);
        }
    }

    private List<Segment>[] BuildIndex(Vector2I key)
    {
        var bins = new List<Segment>[Bins * Bins];
        Vector2 origin = key * Cell;
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
        {
            var source = key + new Vector2I(x, z);
            foreach (var line in Routes(source))
            {
                Vector2 min = line.A.Pos.Min(line.B.Pos) - origin - Vector2.One * Influence;
                Vector2 max = line.A.Pos.Max(line.B.Pos) - origin + Vector2.One * Influence;
                for (int j = Math.Max(0, Mathf.FloorToInt(min.Y / Bin)); j <= Math.Min(Bins - 1, Mathf.FloorToInt(max.Y / Bin)); j++)
                for (int i = Math.Max(0, Mathf.FloorToInt(min.X / Bin)); i <= Math.Min(Bins - 1, Mathf.FloorToInt(max.X / Bin)); i++)
                    (bins[j * Bins + i] ??= new()).Add(line);
            }
        }
        return bins;
    }

    private Sample SampleRoute(Vector2 p)
    {
        if (_mountainHeight == 0) return default;
        int x = Mathf.FloorToInt(p.X / Bin), z = Mathf.FloorToInt(p.Y / Bin);
        var key = new Vector2I(Mathf.FloorToInt(p.X / Cell), Mathf.FloorToInt(p.Y / Cell));
        if (_lastRoutes.Owner != _owner || _lastRoutes.Key != key)
            _lastRoutes = (_owner, key, IndexRoutes(key));
        var lines = _lastRoutes.Bins[(z & (Bins - 1)) * Bins + (x & (Bins - 1))];
        if (lines == null) return default;
        Sample best = default;
        float nearest = Influence * Influence;
        foreach (var line in lines)
        {
            var dir = (line.B.Pos - line.A.Pos) / line.Length;
            float t = Mathf.Clamp((p - line.A.Pos).Dot(dir), 0, line.Length);
            var delta = p - (line.A.Pos + dir * t);
            float d2 = delta.LengthSquared();
            if (d2 >= nearest) continue;
            nearest = d2;
            // Cross-sections meet on the angle bisector. Interpolating on the
            // centreline alone would cause a vertical step inside a hairpin.
            float across = dir.Cross(delta);
            float entry = line.Entry * across;
            float exit = line.Length + line.Exit * across;
            float progress = Mathf.Clamp((dir.Dot(p - line.A.Pos) - entry) / Math.Max(1f, exit - entry), 0f, 1f);
            float along = line.Start + line.Length * progress;
            float width = line.River ? Mathf.Lerp(2.2f, 5.2f, Mathf.SmoothStep(0, 300, along)) : 0.88f;
            float grade = (line.A.Height - line.B.Height) / line.Length;
            float height = Mathf.Lerp(line.A.Height, line.B.Height, progress);
            if (line.River) (height, grade) = Cascade(height, grade);
            best = new(true, line.River, MathF.Sqrt(d2), height, width, along, across, grade, dir,
                line.End - along);
        }
        if (best.Found)
        {
            float irregularity = _banks.GetNoise2D(p.X, p.Y);
            if (best.River)
            {
                // A spring basin, narrow chutes and wider, quieter reaches.
                float pool = 4f * (1f - Mathf.SmoothStep(2, 14, best.Along));
                float width = best.Width + pool + 1.9f * irregularity;
                best = best with { Width = Mathf.Clamp(width, 1.65f, 8f) };
            }
            else
            {
                // Long stretches of wear, with independent erosion on either edge.
                float fray = _banks.GetNoise2D(p.X * 4.7f, p.Y * 4.7f);
                best = best with { Width = Mathf.Clamp(best.Width + 0.95f * irregularity + 0.42f * fray, 0.55f, 1.34f) };
            }
        }
        return best;
    }

    // A monotone profile with short shelves and cascades. Use absolute
    // water height so the steps continue through segment boundaries.
    private (float Height, float Grade) Cascade(float height, float grade)
    {
        float phase = (height - SeaLevel) * Mathf.Tau / 6.7f;
        return (height - 0.88f * MathF.Sin(phase),
            grade * (1f - 0.88f * Mathf.Tau / 6.7f * MathF.Cos(phase)));
    }

    public bool OnRoute(float x, float z, float margin)
    {
        var sample = SampleRoute(new Vector2(x, z));
        return sample.Found && sample.Distance <= sample.Width + margin;
    }

    public Vector3[] RouteInCell(Vector2I cell, bool river)
    {
        var points = new List<Vector3>();
        foreach (var segment in Routes(cell))
        {
            if (segment.River != river) continue;
            if (points.Count == 0) points.Add(Position(segment.A));
            points.Add(Position(segment.B));
        }
        return points.ToArray();

        Vector3 Position(Point point) => new(point.Pos.X,
            river ? Cascade(point.Height, 0).Height : point.Height, point.Pos.Y);
    }

    public float RiverLevelAt(float x, float z)
    {
        var sample = SampleRoute(new Vector2(x, z));
        return sample.River && sample.Distance <= sample.Width ? Math.Max(SeaLevel + 0.025f, sample.Height) : float.NaN;
    }

    private Segment[] PlanRoutes(Vector2I cell)
    {
        // Find a local maximum on the unmodified surface, then refine to metre precision.
        Point peak = new(default, SeaLevel + 125);
        Vector2 origin = cell * Cell;
        for (int z = 0; z < Cell; z += 32)
        for (int x = 0; x < Cell; x += 32)
        {
            var p = origin + new Vector2(x, z);
            if (ErosionAt(p.X, p.Y) <= _mountainThreshold || Field(p.X, p.Y) <= _threshold) continue;
            float y = NaturalHeight(p.X, p.Y);
            if (y > peak.Height) peak = new(p, y);
        }
        if (peak.Height <= SeaLevel + 125) return Array.Empty<Segment>();
        var coarse = peak;
        for (int step = 16; step > 0; step /= 2)
        {
            var center = peak.Pos;
            for (int z = -2; z <= 2; z++)
            for (int x = -2; x <= 2; x++)
            {
                var p = center + new Vector2(x, z) * step;
                float y = NaturalHeight(p.X, p.Y);
                if (y > peak.Height) peak = new(p, y);
            }
        }
        // A peak straddling a cell boundary has a single owner on the coarse grid.
        for (int z = -288; z <= 288; z += 32)
        for (int x = -288; x <= 288; x += 32)
        {
            var p = coarse.Pos + new Vector2(x, z);
            if (p.DistanceSquaredTo(coarse.Pos) > 288 * 288 || ErosionAt(p.X, p.Y) <= _mountainThreshold) continue;
            if (NaturalHeight(p.X, p.Y) > coarse.Height) return Array.Empty<Segment>();
        }

        var result = new List<Segment>();
        var trail = TraceTrail(peak);
        if (trail != null) AddLine(RoundBends(trail), false);
        var river = TraceRiver(peak, trail);
        if (river != null) AddLine(RoundBends(InciseValley(river)), true);
        return result.ToArray();

        void AddLine(List<Point> path, bool riverLine)
        {
            float end = 0;
            for (int i = 1; i < path.Count; i++)
                end += path[i - 1].Pos.DistanceTo(path[i].Pos);
            float length = 0;
            float entry = 0;
            for (int i = 1; i < path.Count; i++)
            {
                float span = path[i - 1].Pos.DistanceTo(path[i].Pos);
                float exit = 0;
                if (i + 1 < path.Count)
                {
                    var a = path[i].Pos - path[i - 1].Pos;
                    var b = path[i + 1].Pos - path[i].Pos;
                    exit = -MathF.Tan(a.AngleTo(b) * 0.5f);
                }
                result.Add(new(path[i - 1], path[i], length, span, riverLine, entry, exit, end));
                entry = -exit;
                length += span;
            }
        }
    }

    // Cut corners before rasterising. Heights interpolate with the cut points,
    // keeping the channel downhill and the path continuous through bends.
    private static List<Point> RoundBends(List<Point> path)
    {
        var result = new List<Point> { path[0] };
        for (int i = 1; i < path.Count - 1; i++)
        {
            Point Cut(Point to) => new(path[i].Pos.Lerp(to.Pos, 0.25f),
                Mathf.Lerp(path[i].Height, to.Height, 0.25f));
            result.Add(Cut(path[i - 1]));
            result.Add(Cut(path[i + 1]));
        }
        result.Add(path[^1]);
        return result;
    }

    private List<Point> InciseValley(List<Point> path)
    {
        // Put the stream below BOTH sides of the valley. Limit upstream
        // back-cutting, then carry depressions downstream to avoid uphill flow.
        for (int i = path.Count - 2; i >= 0; i--)
        {
            var (p, level) = path[i];
            var side = (path[i+1].Pos - p).Orthogonal();
            float rim = Math.Min(NaturalHeight(p.X + side.X, p.Y + side.Y),
                                 NaturalHeight(p.X - side.X, p.Y - side.Y));
            float cut = Mathf.Clamp(level - rim + 5, 5f, 16f);
            float y = level - cut * Mathf.SmoothStep(0f, 24f, level - SeaLevel);
            path[i] = new(p, Math.Min(y, path[i+1].Height + 13));
        }
        for (int i = 1; i < path.Count - 1; i++)
        {
            var (p, y) = path[i];
            float ceiling = path[i-1].Height - (i == 1 ? 0f : 0.1f);
            if (i == 1) path[0] = path[0] with { Height = Math.Min(y, ceiling) };
            path[i] = new(p, Math.Max(SeaLevel + 0.12f, Math.Min(y, ceiling)));
        }
        return path;
    }

    private static bool TooClose(List<Point> path, Vector2 next, int skip, float spacing)
    {
        for (int i = 0; i < path.Count - skip; i++)
            if (path[i].Pos.DistanceSquaredTo(next) < spacing * spacing) return true;
        return false;
    }

    // Descend along the contours, aiming for a 1:2 grade. Retry different exits
    // at the summit; reject dead ends rather than leaving a path into a cliff.
    private List<Point> TraceTrail(Point peak)
    {
        List<Point> best = null;
        float bestCost = float.PositiveInfinity;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            float heading = attempt * Mathf.Tau / 12;
            var path = new List<Point> { peak };
            float cost = 0;
            for (int step = 0; step < 85; step++)
            {
                var current = path[^1];
                Point next = default;
                float score = float.PositiveInfinity, direction = 0;
                int turns = step == 0 ? 0 : 5;
                for (int k = -turns; k <= turns; k++)
                {
                    float angle = heading + k * Mathf.Pi / 18;
                    var p = current.Pos + Vector2.FromAngle(angle) * 12;
                    if (p.DistanceSquaredTo(peak.Pos) > Reach * Reach || p.LengthSquared() < 90 * 90 ||
                        TooClose(path, p, 2, 24) || ShoreDistance(p.X, p.Y) < 44) continue;
                    float raw = NaturalHeight(p.X, p.Y);
                    float y = Mathf.Clamp(raw, current.Height - 6.4f, current.Height - 1.5f);
                    float error = MathF.Abs(raw - y);
                    if (error > 24) continue;
                    float rank = error + 0.32f * MathF.Abs(current.Height - raw - 5.5f) + 0.13f * Math.Abs(k);
                    if (rank >= score) continue;
                    score = rank;
                    next = new(p, y);
                    direction = angle;
                }
                if (!float.IsFinite(score)) break;
                heading = direction;
                path.Add(next);
                cost += score;
                if (next.Height > SeaLevel + 48 || MathF.Abs(next.Height - NaturalHeight(next.Pos.X, next.Pos.Y)) > 1) continue;
                if (cost < bestCost) (best, bestCost) = (path, cost);
                break;
            }
        }
        return best;
    }

    private List<Point> TraceRiver(Point peak, List<Point> trail)
    {
        List<Point> best = null;
        float bestScore = 0;
        for (int i = 0; i < 16; i++)
        {
            Vector2 dir = Vector2.FromAngle(i * Mathf.Tau / 16);
            var start = peak.Pos + dir * 96;
            float level = NaturalHeight(start.X, start.Y) - 2.5f;
            if (level < SeaLevel + 20 || start.LengthSquared() < 90 * 90 ||
                (trail != null && TooClose(trail, start, 0, 30))) continue;
            var path = new List<Point> { new(start, level) };
            float cost = 0;
            for (int step = 0; step < 50; step++)
            {
                var current = path[^1];
                float distance = ShoreDistance(current.Pos.X, current.Pos.Y);
                float bestStep = float.PositiveInfinity;
                Point next = default;
                for (int k = -5; k <= 5; k++)
                {
                    var p = current.Pos + dir.Rotated(k * Mathf.Pi / 18) * 10;
                    if (p.DistanceSquaredTo(peak.Pos) > Reach * Reach || p.LengthSquared() < 90 * 90 ||
                        (trail != null && TooClose(trail, p, 0, 30)) || TooClose(path, p, 2, 19)) continue;
                    float shore = ShoreDistance(p.X, p.Y);
                    float ground = NaturalHeight(p.X, p.Y);
                    float y = ground <= SeaLevel ? SeaLevel :
                        Mathf.Max(SeaLevel + 0.12f, Mathf.Min(current.Height - 0.08f, ground - 2.5f));
                    float drop = current.Height - y;
                    if (ground > y + 6 || drop > 12) continue;
                    // Prefer a valley to a shelf projecting out of a steep hillside.
                    var side = (p - current.Pos).Orthogonal() * 0.7f;
                    float bank = Math.Min(NaturalHeight(p.X + side.X, p.Y + side.Y),
                        NaturalHeight(p.X - side.X, p.Y - side.Y));
                    float rank = 0.55f * (shore - distance) + MathF.Abs(drop - 2) * 0.65f
                        + MathF.Max(0, ground - y - 2.5f) * 2 + 0.16f * Math.Abs(k)
                        + MathF.Max(0, y - bank);
                    if (rank >= bestStep) continue;
                    next = new(p, y);
                    bestStep = rank;
                }
                if (!float.IsFinite(bestStep)) break;
                dir = (next.Pos - current.Pos).Normalized();
                path.Add(next);
                cost += MathF.Max(0, current.Height - next.Height - 5);
                if (NaturalHeight(next.Pos.X, next.Pos.Y) > SeaLevel) continue;
                float score = path.Count * 5 - cost;
                if (path.Count >= 8 && score > bestScore) (best, bestScore) = (path, score);
                break;
            }
        }
        return best;
    }
}
