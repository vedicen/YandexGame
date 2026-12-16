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
    public float MaxScale => Math.Max(_startScale, _endScale);

    public CaveSegment(Vector3 start, Vector3 end, float startScale = 1, float endScale = 1)
    {
        Start = start;
        End = end;
        _startScale = startScale;
        _endScale = endScale;
        _delta = end - start;
        _lengthSquared = _delta.LengthSquared();
    }

    public float DistanceSquared(Vector3 point)
    {
        float projection = (point - Start).Dot(_delta);
        if (_startScale == 1 && _endScale == 1)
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
