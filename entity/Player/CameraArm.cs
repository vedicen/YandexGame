using Godot;

public partial class CameraArm : SpringArm3D
{
    [Export(PropertyHint.Range, "1,30,0.5")] public float ReturnSpeed { get; set; } = 10f;
    [Export(PropertyHint.Range, "0,0.5,0.01")] public float RotationFactor { get; set; } = 0.3f;
    [Export(PropertyHint.Range, "0.25,1,0.01")] public float MaxRadius { get; set; } = 0.7f;
    [Export(PropertyHint.Range, "1,30,1")] public float RadiusDecay { get; set; } = 12f;
    [Export(PropertyHint.Range, "0,1.5,0.05")] public float BowShoulderOffset { get; set; } = 0.7f;
    [Export(PropertyHint.Range, "0.01,1,0.01")] public float BowTransitionTime { get; set; } = 0.2f;
    private bool _bowAiming;
    private float _bowBlend;
    private PhysicsShapeQueryParameters3D _shoulderSweep;

    public void SetBowAiming(bool aiming) => _bowAiming = aiming;

    [Export(PropertyHint.Range, "0,0.15,0.005")] public float DamageShakeStrength { get; set; } = 0.065f;
    private Tween _damageShake;

    internal void ShakeOnDamage(float fraction)
    {
        _damageShake?.Kill();
        float strength = DamageShakeStrength * Mathf.Clamp(0.35f + fraction * 2f, 0f, 1f);
        _damageShake = CreateTween().SetPauseMode(Tween.TweenPauseMode.Process);
        _damageShake.TweenMethod(Callable.From<float>(t =>
        {
            float amplitude = strength * (1f - t) * (1f - t);
            _camera.HOffset = amplitude * Mathf.Sin(t * 27f);
            _camera.VOffset = amplitude * Mathf.Cos(t * 34f);
        }), 0f, 1f, 0.22);
        _damageShake.TweenCallback(Callable.From(() => _damageShake = null));
    }
    private SphereShape3D _sphere;
    private float _baseRadius;
    private Vector3 _previousDirection;
    private Camera3D _camera;
    private PhysicsRayQueryParameters3D _ray;
    private float _distance;

    public override void _Ready()
    {
        var player = GetParent().GetParent<PhysicsBody3D>();
        AddExcludedObject(player.GetRid());
        _camera = GetNode<Camera3D>("Camera3D");
        _distance = SpringLength;
        _ray = new PhysicsRayQueryParameters3D
        {
            Exclude = new Godot.Collections.Array<Rid> { player.GetRid() },
            HitFromInside = true
        };
        bool local = player.IsMultiplayerAuthority();
        SetPhysicsProcess(local);
        SetProcess(local && Shape is SphereShape3D);
        if (local && Shape is SphereShape3D sphere)
        {
            // Scene instances share the original shape, but each camera rotates independently.
            _sphere = (SphereShape3D)sphere.Duplicate();
            Shape = _sphere;
            _shoulderSweep = new PhysicsShapeQueryParameters3D
            {
                Shape = _sphere,
                Exclude = _ray.Exclude
            };
            _baseRadius = _sphere.Radius;
            _previousDirection = GlobalBasis.Z.Normalized();
        }
    }

    public override void _Process(double delta)
    {
        // Player updates the pivot in _Process, before this child and the next sweep.
        if (delta <= 0) return;
        Vector3 direction = GlobalBasis.Z.Normalized();
        float speed = _previousDirection.AngleTo(direction) / (float)delta;
        _previousDirection = direction;
        float target = Mathf.Clamp(_baseRadius * (1 + RotationFactor * speed),
            _baseRadius, Mathf.Max(_baseRadius, MaxRadius));
        float current = _sphere.Radius;
        float radius = target >= current ? target :
            Mathf.Lerp(target, current, Mathf.Exp(-RadiusDecay * (float)delta));
        if (radius - _baseRadius < 0.0001f) radius = _baseRadius;
        if (radius != current) _sphere.Radius = radius;
    }

    public override void _PhysicsProcess(double delta)
    {
        // SpringArm3D has already swept the sphere in its internal physics step.
        float limit = Mathf.Max(0, GetHitLength());
        if (limit > 0)
        {
            // A sweep can skip a wall already overlapping the sphere at the pivot.
            _ray.From = GlobalPosition;
            _ray.To = _ray.From + GlobalBasis.Z.Normalized() * limit;
            _ray.CollisionMask = CollisionMask;
            var hit = GetWorld3D().DirectSpaceState.IntersectRay(_ray);
            if (hit.Count != 0)
            {
                float radius = (Shape as SphereShape3D)?.Radius ?? 0;
                limit = Mathf.Max(0, _ray.From.DistanceTo(hit["position"].AsVector3()) - radius - Margin);
            }
        }

        _distance = Mathf.Min(limit, _distance + ReturnSpeed * (float)delta);
        Vector3 position = Vector3.Back * _distance;
        _bowBlend = Mathf.MoveToward(_bowBlend, _bowAiming ? 1f : 0f, (float)delta / BowTransitionTime);
        float offset = BowShoulderOffset * Mathf.SmoothStep(0f, 1f, _bowBlend);
        if (offset > 0 && _shoulderSweep != null)
        {
            // The spring arm only checks the path straight back, not the shoulder shift.
            _shoulderSweep.Transform = new Transform3D(Basis.Identity, ToGlobal(position));
            _shoulderSweep.Motion = GlobalBasis.X * offset;
            _shoulderSweep.CollisionMask = CollisionMask;
            float safe = GetWorld3D().DirectSpaceState.CastMotion(_shoulderSweep)[0];
            position.X = safe < 1f ? Mathf.Max(0, offset * safe - Margin) : offset;
        }
        _camera.Position = position;
    }
}
