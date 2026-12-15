using Godot;
using System.Collections.Generic;
using static HarvestSystem;

// One body per MultiMesh. Shape indices never change: felled owners are disabled.
public partial class HarvestBatch : StaticBody3D
{
    public const uint StumpLayer = 1u << 25;
    internal string Key { get; private set; }
    internal HarvestData Data { get; private set; }
    private HarvestSystem _system;
    private MultiMesh _mesh;
    private int[] _attempts;
    private Transform3D[] _original;
    private int _parts;
    private readonly Dictionary<int, StaticBody3D> _stumps = new();
    private readonly Dictionary<int, Tween> _shakes = new();

    public void Configure(HarvestSystem system, string key, HarvestData data,
        int[] attempts, Godot.Collections.Array<Transform3D> original, int parts)
    {
        _system = system;
        Key = key;
        Data = data;
        _attempts = attempts;
        _original = new Transform3D[original.Count];
        original.CopyTo(_original, 0);
        _parts = parts;
    }

    public override void _Ready()
    {
        _mesh = GetParent<MultiMeshInstance3D>().Multimesh;
        _system.Register(this);
    }

    public override void _ExitTree() => _system.Unregister(this);

    internal Vector3 WorldPosition(int attempt) =>
        ToGlobal(_original[System.Array.BinarySearch(_attempts, attempt)].Origin);

    internal bool TryHit(long shape, StaticBody3D stump, Tool tool, Vector3 attacker)
    {
        int index = stump == null ? (int)shape / _parts : stump.GetMeta("index").AsInt32();
        if (index < 0 || index >= _attempts.Length || Data.RequiredTool != tool.ToolKind) return false;
        // Jolt is flushing contact signals. Change shapes and spawn loot after the flush.
        CallDeferred(MethodName.ResolveHit, index, stump != null, tool, attacker);
        return true;
    }

    private void ResolveHit(int index, bool stump, Tool tool, Vector3 attacker)
    {
        if (IsInsideTree() && !IsQueuedForDeletion())
            _system.Hit(this, _attempts[index], stump, tool, attacker);
    }

    internal void Apply(Change change, Vector3 direction)
    {
        int index = System.Array.BinarySearch(_attempts, change.Attempt);
        if (index < 0) return;
        var original = _original[index];
        if (_shakes.Remove(index, out var shake)) shake.Kill();
        if (_stumps.Remove(index, out var old)) old.QueueFree();
        bool standing = change.Stage == Stage.Standing;
        for (int i = 0; i < _parts; i++)
            ShapeOwnerSetDisabled(ShapeFindOwner(index * _parts + i), !standing);
        _mesh.SetInstanceTransform(index, standing ? original : new Transform3D(default, original.Origin));
        if (change.Stage == Stage.Stump)
        {
            var stump = new StaticBody3D { CollisionLayer = StumpLayer, CollisionMask = 0,
                Position = original.Origin };
            stump.SetMeta("index", index);
            stump.AddChild(Data.Stump.Instantiate());
            // Tool-only target reaches the swing arc without blocking movement.
            stump.AddChild(new CollisionShape3D { Shape = new CylinderShape3D { Height = 1.7f, Radius = 0.6f },
                Position = Vector3.Up * 0.8f });
            AddChild(stump);
            _stumps[index] = stump;
        }
        if (direction == Vector3.Zero) return;
        Chips(original.Origin + Vector3.Up * (change.Stage == Stage.Removed ? 0.25f : 1f));
        Vector3 axis = Vector3.Up.Cross(direction).Normalized();
        if (standing)
        {
            var tween = CreateTween();
            _shakes[index] = tween;
            tween.TweenMethod(Callable.From<float>(t => _mesh.SetInstanceTransform(index,
                original.RotatedLocal((original.Basis.Inverse() * axis).Normalized(),
                    Mathf.Sin(t * Mathf.Tau) * 0.035f * (1 - t)))), 0f, 1f, 0.28);
            tween.TweenCallback(Callable.From(() => _shakes.Remove(index)));
        }
        else if (Data.Falls && (change.Stage == Stage.Stump || Data.Stump == null))
        {
            var falling = new MeshInstance3D { Mesh = _mesh.Mesh, Transform = original };
            AddChild(falling);
            var tween = falling.CreateTween();
            tween.TweenMethod(Callable.From<float>(angle =>
                falling.Basis = original.Basis.Rotated(axis, angle)), 0f, Mathf.Pi / 2, 1.8)
                .SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.In);
            tween.TweenProperty(falling, "position:y", original.Origin.Y - 4, 1.2).SetDelay(0.6);
            tween.TweenCallback(Callable.From(falling.QueueFree));
        }
    }

    private void Chips(Vector3 position)
    {
        var chips = new CpuParticles3D
        {
            Position = position, OneShot = true, Amount = 12, Lifetime = 0.5,
            Direction = Vector3.Up, Spread = 85, InitialVelocityMin = 2, InitialVelocityMax = 4,
            Explosiveness = 1, AngularVelocityMax = 720,
            Mesh = new BoxMesh { Size = new Vector3(0.035f, 0.09f, 0.025f),
                Material = new StandardMaterial3D { AlbedoColor = new Color("cd9252") } }
        };
        AddChild(chips);
        chips.Finished += chips.QueueFree;
        chips.Restart();
    }
}
