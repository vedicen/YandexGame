using Godot;
using System.Collections.Generic;
using System.Linq;

internal sealed class CampGenerator
{
    internal record Placement(PackedScene Scene, Vector3 Position, float Yaw, string Key);
    internal readonly List<Placement> Blocks = new();
    internal readonly Vector2 Center;
    internal readonly CampData Data;
    internal readonly uint Seed;
    internal readonly bool HasBuildings;
    private readonly ContinentalMap _surface;
    private readonly Vector2[] _border;
    private readonly List<(Vector2 Center, float Radius)> _occupied = new();

    internal CampGenerator(CampData data, Vector2 center, ContinentalMap surface, uint seed)
    {
        Data = data;
        Center = center;
        Seed = seed;
        _surface = surface;
        using var rng = new RandomNumberGenerator { Seed = seed };
        using var curve = Perimeter(rng);
        _border = curve.GetBakedPoints().Select(p => new Vector2(p.X, p.Z)).ToArray();
        PlaceFence(curve, rng);
        int nextId = Blocks.Count;
        // Reserve the centre for the chest, even after it has been destroyed.
        if (data.Treasure != null) _occupied.Add((Vector2.Zero, 1));
        foreach (var house in data.Buildings)
        {
            if (house == null) continue;
            int count = house.Roll(rng);
            float radius = house.Footprint.Length() / 2 + Mathf.Max(0, house.Padding);
            for (int i = 0; i < count; i++)
            {
                if (!TryPosition(rng, radius, out var position)) break;
                var local = new Vector2(position.X, position.Z) - Center;
                _occupied.Add((local, radius));
                HasBuildings = true;
                var placement = new Placement(house.Scene, position, house.RandomRotation ? rng.RandfRange(0, Mathf.Tau) : 0,
                    (nextId++).ToString());
                Blocks.AddRange(Expand(placement));
            }
        }
    }

    internal static IEnumerable<Placement> Expand(Placement house)
    {
        if (!house.Scene.GetState().GetNodeGroups(0).Contains("camp_layout"))
        {
            yield return house;
            yield break;
        }

        // The marker places the block; BuildingSystem applies the primitive's own visual offset.
        var layout = house.Scene.Instantiate<Node3D>();
        var pose = new Transform3D(new Basis(Vector3.Up, house.Yaw), house.Position);
        try
        {
            foreach (Node3D marker in layout.GetChildren())
            {
                var source = marker.GetChild<BuildingSource>(0);
                yield return new(GD.Load<PackedScene>(source.SceneFilePath), pose * marker.Position,
                    house.Yaw + marker.Rotation.Y, $"{house.Key}_{marker.Name}");
            }
        }
        finally { layout.Free(); }
    }

    internal Vector3 Ground(Vector2 point) => new(point.X, _surface.HeightAt(point.X, point.Y), point.Y);

    private Curve3D Perimeter(RandomNumberGenerator rng)
    {
        int n = Mathf.Clamp(Data.CurvePointCount, 5, 64);
        var points = new Vector3[n];
        float min = Mathf.Clamp(Data.MinRadius, 3, Data.MaxRadius);
        float radius = rng.RandfRange(min, Data.MaxRadius);
        for (int i = 0; i < n; i++)
        {
            float r = radius * (1 + rng.RandfRange(-Data.RadiusVariation, Data.RadiusVariation));
            points[i] = Vector3.Right.Rotated(Vector3.Up, Mathf.Tau * i / n) * Mathf.Clamp(r, min, Data.MaxRadius);
        }
        var curve = new Curve3D { BakeInterval = 0.4f };
        for (int i = 0; i <= n; i++)
        {
            var handle = (points[(i + 1) % n] - points[(i + n - 1) % n]) / 6;
            curve.AddPoint(points[i % n], -handle, handle);
        }
        return curve;
    }

    private void PlaceFence(Curve3D curve, RandomNumberGenerator rng)
    {
        var choices = Data.Fances.Where(f => f?.Scene != null && f.Length >= 0.25f).ToArray();
        if (choices.Length == 0) return;
        float length = curve.GetBakedLength();
        float distance = 0;
        while (distance < length)
        {
            var section = choices[rng.RandiRange(0, choices.Length - 1)];
            float start = distance;
            distance += section.Length;
            if (distance > length) break;
            if (Data.FenceSpawnChance < 100 && rng.Randf() * 100 >= Data.FenceSpawnChance) continue;
            var a = curve.SampleBaked(start);
            var b = curve.SampleBaked(distance);
            var middle = (a + b) / 2;
            var position = Ground(Center + new Vector2(middle.X, middle.Z));
            Blocks.Add(new(section.Scene, position, Mathf.Atan2(a.Z - b.Z, b.X - a.X), Blocks.Count.ToString()));
        }
    }

    internal bool TryPosition(RandomNumberGenerator rng, float radius, out Vector3 position)
    {
        for (int attempt = 0; attempt < 64; attempt++)
        {
            var p = Vector2.FromAngle(rng.RandfRange(0, Mathf.Tau)) * (Mathf.Sqrt(rng.Randf()) * Data.MaxRadius);
            if (_occupied.Any(o => p.DistanceTo(o.Center) < radius + o.Radius)) continue;
            if (!Geometry2D.IsPointInPolygon(p, _border)) continue;
            float clearance = radius + Data.BorderPadding;
            bool fits = true;
            for (int i = 1; i < _border.Length; i++)
                if (p.DistanceTo(Geometry2D.GetClosestPointToSegment(p, _border[i - 1], _border[i])) < clearance)
                {
                    fits = false;
                    break;
                }
            if (!fits) continue;
            position = Ground(Center + p);
            float tolerance = Mathf.Min(0.45f, radius * Mathf.Tan(Mathf.DegToRad(Data.MaxSlope)));
            for (int i = 0; i < 8; i++)
            {
                float height = Ground(Center + p + Vector2.FromAngle(i * Mathf.Tau / 8) * radius).Y;
                if (height <= _surface.SeaLevel || Mathf.Abs(height - position.Y) > tolerance)
                    fits = false;
            }
            if (fits && position.Y > _surface.SeaLevel) return true;
        }
        position = default;
        return false;
    }
}
