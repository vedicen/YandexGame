using Godot;
using System;

// Cached once per graph edge. Voxel sampling stays in managed code.
internal readonly struct CaveSegment
{
    public readonly Vector3 Start;
    public readonly Vector3 End;
    private readonly Vector3 _delta;
    private readonly float _lengthSquared;
    private readonly float _startScale;
    private readonly float _endScale;
    private readonly Vector3 _rampSide;
    private readonly float _rampRadius;
    public float MaxScale => Math.Max(_startScale, _endScale);

    public CaveSegment(Vector3 start, Vector3 end, float startScale = 1, float endScale = 1, float rampRadius = 0)
    {
        Start = start;
        End = end;
        _startScale = startScale;
        _endScale = endScale;
        _delta = end - start;
        _rampRadius = rampRadius;
        _rampSide = rampRadius > 0 ? _delta.Cross(Vector3.Up).Normalized() : Vector3.Zero;
        _lengthSquared = _delta.LengthSquared();
    }

    public float DistanceSquared(Vector3 point)
    {
        float projection = (point - Start).Dot(_delta);
        if (_rampRadius == 0 && _startScale == 1 && _endScale == 1)
        {
            if (projection <= 0) return point.DistanceSquaredTo(Start);
            if (projection >= _lengthSquared) return point.DistanceSquaredTo(End);
            return point.DistanceSquaredTo(Start + _delta * (projection / _lengthSquared));
        }
        float t = _lengthSquared > 0 ? Math.Clamp(projection / _lengthSquared, 0, 1) : 0;
        var center = t == 1 ? End : Start + _delta * t;
        var offset = point - center;
        // Elliptical sections change the walls without lowering the floor.
        float scale = Mathf.Lerp(_startScale, _endScale, t);
        if (_rampRadius > 0)
        {
            // Only vary the transverse axis. Scaling the uphill component
            // makes bumps in the walking surface wherever the width changes.
            float lateral = offset.Dot(_rampSide);
            float side = lateral / scale;
            // A rounded, flatter floor keeps the coarse triangles walkable
            // on the inside of a turn. Keep the arched ceiling and wall radius.
            float floor = Math.Clamp(-offset.Y / (_rampRadius * 0.1f), 0, 1);
            side *= Mathf.Lerp(1, Math.Min(1, Math.Abs(side) / _rampRadius), floor);
            return (offset - _rampSide * lateral).LengthSquared() + side * side;
        }
        return (offset.X * offset.X + offset.Z * offset.Z) / (scale * scale) + offset.Y * offset.Y;
    }

    public static float DistanceToPath(Vector3 point, ReadOnlySpan<CaveSegment> segments)
    {
        float best = float.PositiveInfinity;
        foreach (ref readonly var segment in segments)
            best = MathF.Min(best, segment.DistanceSquared(point));
        return MathF.Sqrt(best);
    }
}
