using Godot;
using System.Collections.Generic;

// Coarse route across unloaded surface regions. Use the local navigation mesh
// for the actual walk between samples, including avoidance of trees and walls.
internal sealed class OverlandRoute
{
    private const int Spacing = 16;
    private readonly Node _terrain;
    private readonly Vector3 _start, _goal;
    private readonly int _biomes;
    private readonly float _sea;
    private readonly Dictionary<Vector2I, Vector3> _points = new();
    private readonly Dictionary<Vector2I, Vector2I> _parents = new();
    private readonly Dictionary<Vector2I, float> _costs = new();
    private readonly PriorityQueue<Vector2I, float> _open = new();
    private readonly HashSet<Vector2I> _closed = new();
    private readonly Stack<Vector3> _route = new();
    internal bool Failed { get; private set; }
    internal bool Ready { get; private set; }
    internal Vector3 Destination { get; private set; }

    internal OverlandRoute(Node terrain, Vector3 start, Vector3 goal, int biomes)
    {
        _terrain = terrain;
        _start = start;
        _goal = goal;
        _biomes = biomes;
        _sea = terrain.Get("sea_level").AsSingle();
        _points[default] = start;
        _costs[default] = 0;
        _open.Enqueue(default, 0);
    }

    private Vector3 Sample(Vector2I cell)
    {
        if (_points.TryGetValue(cell, out var p)) return p;
        p = _start + new Vector3(cell.X, 0, cell.Y) * Spacing;
        p.Y = _terrain.Call("get_mob_floor", p).AsSingle() + 1;
        return _points[cell] = p;
    }

    internal void Advance()
    {
        for (int i = 0; i < 16; i++)
        {
            if (!_open.TryDequeue(out var cell, out _) || _closed.Count > 24000)
            {
                Failed = true;
                return;
            }
            if (!_closed.Add(cell)) continue;
            Vector3 point = _points[cell];
            if (_biomes == 0 ? point.DistanceTo(_goal) < Spacing :
                _terrain.Call("work_frontier", point, _biomes).AsBool())
            {
                Destination = _biomes == 0 ? _goal : point;
                while (cell != default)
                {
                    _route.Push(_points[cell]);
                    cell = _parents[cell];
                }
                Ready = true;
                return;
            }
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
            {
                var next = cell + new Vector2I(x, z);
                if (_closed.Contains(next)) continue;
                var p = Sample(next);
                if (!p.IsFinite() || p.Y <= _sea + 1 || Mathf.Abs(p.Y - point.Y) > 10) continue;
                float cost = _costs[cell] + point.DistanceTo(p);
                if (cost >= _costs.GetValueOrDefault(next, float.PositiveInfinity)) continue;
                _parents[next] = cell;
                _costs[next] = cost;
                _open.Enqueue(next, cost + (_biomes == 0 ? p.DistanceTo(_goal) : 0));
            }
        }
    }

    internal Vector3 Waypoint(Vector3 position)
    {
        while (_route.TryPeek(out var point))
        {
            if (point.DistanceTo(position) > 4) return point;
            _route.Pop();
        }
        return Destination;
    }
}
