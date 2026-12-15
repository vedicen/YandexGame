using Godot;
using System;

// Cached once per graph edge. Voxel sampling stays in managed code.
internal readonly struct CaveSegment
{
    private readonly Vector3 _start;
    private readonly Vector3 _end;
    private readonly Vector3 _delta;
    private readonly float _lengthSquared;

    public CaveSegment(Vector3 start, Vector3 end)
    {
        _start = start;
        _end = end;
        _delta = end - start;
        _lengthSquared = _delta.LengthSquared();
    }

    public float DistanceSquared(Vector3 point)
    {
        float projection = (point - _start).Dot(_delta);
        if (projection <= 0 || _lengthSquared == 0) return point.DistanceSquaredTo(_start);
        if (projection >= _lengthSquared) return point.DistanceSquaredTo(_end);
        return point.DistanceSquaredTo(_start + _delta * (projection / _lengthSquared));
    }

    public static float DistanceToPath(Vector3 point, ReadOnlySpan<CaveSegment> segments)
    {
        float best = float.PositiveInfinity;
        foreach (ref readonly var segment in segments)
            best = MathF.Min(best, segment.DistanceSquared(point));
        return MathF.Sqrt(best);
    }
}
