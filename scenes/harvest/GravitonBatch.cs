using Godot;
using System.Collections.Generic;
using System.Linq;

public enum IslandPhase { Shaking, Tilted, Falling, Landed, Surfacing, Floating }

// Immutable snapshots: a save can be written while the next physics step runs.
public sealed record IslandState(IslandPhase Phase, float Y, float AxisX, float AxisZ,
    float Angle, float Time, float Speed, float StartY, float StartAngle,
    Dictionary<string, float[]> Mounts);

public partial class GravitonBatch : HarvestBatch
{
    private const float Gravity = 4.4f;
    private const float Tilt = 8f;
    private const float Spin = 10f;
    private const float ShakeDuration = 1.2f;
    private const float FloatHeight = 1.6f;
    private Node3D _island;
    private NetworkManager _world;
    private ContinentalMap _surface;
    private float _sea;
    private Vector3 _origin;
    private Vector3[] _vertices;
    private TriangleMesh _shell;
    private float _radius;
    private IslandState _state;
    internal string Prefix => Key[..(Key.LastIndexOf(':') + 1)];

    public override void _Ready()
    {
        base._Ready();
        _island = GetParent().GetParent().GetParent<Node3D>();
        _origin = _island.GlobalPosition;
        _world = _system.GetParent<NetworkManager>();
        _surface = _world.TerrainGenerator.Get("_surface").As<ContinentalMap>();
        _sea = _surface.SeaLevel;
        SetPhysicsProcess(false);
        if (_system.Islands.TryGetValue(Key, out var saved)) RestoreMotion(saved);
    }

    internal override Vector3 DropPosition(int attempt, Vector3 away) =>
        WorldPosition(attempt) + Vector3.Down * 0.45f;

    private void PrepareMotion()
    {
        if (_shell != null) return;
        _island.Call("separate_pair");
        var mesh = _island.GetNode<MeshInstance3D>("IslandMesh").Mesh;
        _shell = mesh.GenerateTriangleMesh();
        _vertices = mesh.GetFaces().Distinct().ToArray();
        _radius = _vertices.Max(v => v.Length());
    }

    internal void VeinMined()
    {
        var left = Attempts.Where(i => _system.IsStanding(Key, i)).ToArray();
        if (left.Length > 1) return;
        PrepareMotion();
        var axis = Vector3.Right;
        if (left.Length == 1)
        {
            var away = (_origin - WorldPosition(left[0])) with { Y = 0 };
            if (!away.IsZeroApprox()) axis = Vector3.Up.Cross(away).Normalized();
        }
        var current = _state ?? new IslandState(IslandPhase.Shaking, _origin.Y, axis.X, axis.Z,
            0, 0, 0, _origin.Y, 0, new());
        var mounts = new Dictionary<string, float[]>(current.Mounts);
        _world.FindIslandBuildings(_island.GlobalTransform, _shell, _radius, mounts);
        SetMotion(current with {
            Phase = left.Length == 0 ? IslandPhase.Falling : IslandPhase.Shaking,
            Time = 0, Mounts = mounts
        });
    }

    internal void RestoreMotion(IslandState state)
    {
        PrepareMotion();
        _state = state;
        ApplyPose();
        SetPhysicsProcess(state.Phase is IslandPhase.Falling or IslandPhase.Shaking or IslandPhase.Surfacing);
    }

    private void SetMotion(IslandState state)
    {
        bool changed = _state?.Phase != state.Phase;
        _system.Islands[Key] = state;
        RestoreMotion(state);
        if (changed && Multiplayer.IsServer()) _world.BroadcastIsland(Key, state);
    }

    private Transform3D Pose(float y, float angle) => new(
        new Basis(new Vector3(_state.AxisX, 0, _state.AxisZ), Mathf.DegToRad(angle)),
        _origin with { Y = y });

    private void ApplyPose()
    {
        var pose = Pose(_state.Y, _state.Angle);
        _island.GlobalTransform = pose;
        _world.MoveIslandBuildings(pose, _state.Mounts);
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        float time = _state.Time + dt;
        switch (_state.Phase)
        {
            case IslandPhase.Shaking:
                float t = Mathf.Min(time / ShakeDuration, 1);
                float tremor = Mathf.Sin(38 * time) * (1 - t);
                SetMotion(_state with { Time = time, Angle = Tilt * Mathf.SmoothStep(0, 1, t) + tremor * 2,
                    Y = _origin.Y + 0.18f * tremor, Phase = t >= 1 ? IslandPhase.Tilted : IslandPhase.Shaking });
                break;
            case IslandPhase.Falling:
                float speed = _state.Speed + Gravity * dt;
                float y = _state.Y - (_state.Speed + speed) * dt * 0.5f;
                float angle = _state.Angle + Spin * dt;
                var next = _state with { Time = time, Y = y, Angle = angle, Speed = speed };
                if (Multiplayer.IsServer() && Contact(Pose(y, angle), out float lift, out bool water))
                {
                    next = next with { Phase = water ? IslandPhase.Surfacing : IslandPhase.Landed,
                        Time = 0, Y = y + lift, StartY = y + lift, StartAngle = angle };
                    SetMotion(next);
                    var rest = water ? Pose(_sea + FloatHeight, 0) : _island.GlobalTransform;
                    _system.Impact(this, _island.GlobalTransform, rest, _shell, _radius, speed, water, _surface, next.Mounts);
                }
                else SetMotion(next);
                break;
            case IslandPhase.Surfacing:
                // Water brakes the fall. Overshoot equilibrium by 2.5 m, then ease back up.
                float target = _sea + FloatHeight;
                float plunge = Mathf.Clamp(time / 1.1f, 0, 1);
                float rise = Mathf.Clamp((time - 1.1f) / 3, 0, 1);
                float level = Mathf.Lerp(_state.StartY, target - 2.5f, 1 - (1 - plunge) * (1 - plunge));
                level += 2.5f * Mathf.SmoothStep(0, 1, rise);
                float roll = _state.StartAngle * (1 - Mathf.SmoothStep(0, 1, plunge))
                    + 2 * Mathf.Sin(rise * Mathf.Tau * 2) * (1 - rise);
                SetMotion(_state with { Time = time, Y = level, Angle = roll, Speed = 0,
                    Phase = rise >= 1 ? IslandPhase.Floating : IslandPhase.Surfacing });
                break;
        }
    }

    private bool Contact(Transform3D pose, out float lift, out bool water)
    {
        lift = 0;
        water = false;
        float ground = _surface.HeightAt(_origin.X, _origin.Z);
        if (pose.Origin.Y > Mathf.Max(ground, _sea) + _radius * 2 + 5) return false;
        float lowest = float.PositiveInfinity;
        foreach (var vertex in _vertices)
            lowest = Mathf.Min(lowest, (pose * vertex).Y);
        if (lowest > Mathf.Max(ground, _sea) + _radius + 2) return false;
        float land = float.NegativeInfinity;
        foreach (var vertex in _vertices)
        {
            var p = pose * vertex;
            if (p.Y <= ground + _radius + 2)
                land = Mathf.Max(land, _surface.HeightAt(p.X, p.Z) - p.Y);
        }
        water = _sea - lowest > land;
        lift = Mathf.Max(land, _sea - lowest);
        return lift >= 0;
    }
}
