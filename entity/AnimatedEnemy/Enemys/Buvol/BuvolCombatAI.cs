using Godot;

public partial class BuvolCombatAI : EnemyCombatAIComponent
{
    private const float ChargeSpeed = 16f;
    private const float ChargeDamage = 70f;
    private const double ChargeWindup = 0.5;
    private const double ChargeInterval = 15.0;
    private const double HornGlowDuration = 2.0;
    private const float HornEmission = 3f;

    [Export] public float HornGlow { get; set; } = 1f;
    [Export] public bool IsCharging { get; set; }
    private BaseMaterial3D _hornMaterial;
    private float _appliedGlow = -1f;
    private bool _appliedCharging;

    private Vector3 _chargeDirection;
    private double _windupRemaining;
    private double _chargeTime;
    private double _chargeCooldown;
    private double _meleeCooldown;

    public override void _Ready()
    {
        base._Ready();
        // The parent instantiates its model after the combat component is ready.
        GetParent().Ready += InitializeHorns;
    }

    private void InitializeHorns()
    {
        var mesh = GetParent().GetNode("Model").FindChild("Cube", true, false) as MeshInstance3D;
        if (mesh?.Mesh == null) return;

        for (int i = 0; i < mesh.Mesh.GetSurfaceCount(); i++)
        {
            if (mesh.Mesh.SurfaceGetMaterial(i) is not BaseMaterial3D { ResourceName: "Material.005" } horns)
                continue;

            _hornMaterial = (BaseMaterial3D)horns.Duplicate();
            mesh.SetSurfaceOverrideMaterial(i, _hornMaterial);
            UpdateHornGlow();
            break;
        }
    }

    private void UpdateHornGlow()
    {
        if (IsMultiplayerAuthority())
        {
            IsCharging = _chargeTime > 0 && _windupRemaining <= 0;
            HornGlow = IsCharging ? 1f : Mathf.Clamp(1f - (float)(_chargeCooldown / HornGlowDuration), 0f, 1f);
        }

        if (_hornMaterial == null || (_appliedGlow == HornGlow && _appliedCharging == IsCharging)) return;
        _hornMaterial.EmissionEnabled = HornGlow > 0;
        _hornMaterial.Emission = IsCharging ? Colors.Red : _hornMaterial.AlbedoColor;
        _hornMaterial.EmissionEnergyMultiplier = HornEmission * HornGlow;
        _appliedGlow = HornGlow;
        _appliedCharging = IsCharging;
    }

    public override void _PhysicsProcess(double delta)
    {
        // Losing a target must not reset or pause the cooldown.
        _chargeCooldown = Mathf.Max(0.0, _chargeCooldown - delta);
        _meleeCooldown = Mathf.Max(0.0, _meleeCooldown - delta);
        UpdateHornGlow();
    }

    public override void StopCombat()
    {
        _windupRemaining = 0;
        _chargeTime = 0;
        base.StopCombat();
    }

    public override void ProcessTarget(AnimatedEntity target, double delta)
    {
        var buvol = GetParent<AnimatedEntity>();
        if (_windupRemaining > 0)
        {
            _windupRemaining -= delta;
            if (_windupRemaining > 0 && !Mathf.IsZeroApprox(_windupRemaining))
            {
                StopMoving(updateAnimation: false);
                return;
            }

            _windupRemaining = 0;
            _chargeCooldown = ChargeInterval;
            RunStraight(buvol);
            return;
        }

        if (_chargeTime > 0)
        {
            // The parent has already moved this tick. Check contact before timing out.
            bool felledTree = false;
            for (int i = 0; i < buvol.GetSlideCollisionCount(); i++)
            {
                var collision = buvol.GetSlideCollision(i);
                for (int j = 0; j < collision.GetCollisionCount(); j++)
                {
                    var collider = collision.GetCollider(j);
                    if (collider is TreeHarvestBatch trees)
                    {
                        felledTree |= trees.FellOnImpact(collision.GetColliderShapeIndex(j), buvol.GlobalPosition);
                        continue;
                    }
                    if (collider is not AnimatedEntity victim || !CanTarget(victim)) continue;
                    _chargeTime = 0;
                    _meleeCooldown = AttackCooldown;
                    StopMoving();
                    victim.Health?.TakeDamageFrom(buvol, ChargeDamage);
                    return;
                }
            }

            _chargeTime -= delta;
            // MoveAndSlide still reports the trunk as a wall on the frame it fell.
            if (_chargeTime <= 0 || (buvol.IsOnWall() && !felledTree))
            {
                _chargeTime = 0;
                StopMoving();
                return;
            }
            RunStraight(buvol);
            return;
        }

        Vector3 offset = target.GlobalPosition - buvol.GlobalPosition;
        Vector3 horizontal = offset with { Y = 0 };
        if (_chargeCooldown <= 0 && !horizontal.IsZeroApprox() && HasLineOfSight(buvol, target))
        {
            _chargeDirection = horizontal.Normalized();
            _chargeTime = (horizontal.Length() + 3f) / ChargeSpeed;
            StopMoving(updateAnimation: false);
            buvol.FaceMoveDirection(_chargeDirection);
            buvol.PlayRun();
            _windupRemaining = ChargeWindup;
            return;
        }

        if (offset.Length() > MeleeAttackRange)
        {
            MoveToward(target.GlobalPosition);
            return;
        }

        StopMoving();
        buvol.FaceMoveDirection(horizontal);
        if (_meleeCooldown > 0 || !string.IsNullOrEmpty(buvol.ReplicatedAttack) ||
            !HasLineOfSight(buvol, target)) return;

        _meleeCooldown = AttackCooldown;
        buvol.PlayAttack1();
        target.Health?.TakeDamageFrom(buvol, buvol.Attributes.Strength);
    }

    private void RunStraight(AnimatedEntity buvol)
    {
        buvol.Velocity = _chargeDirection * ChargeSpeed + Vector3.Up * buvol.Velocity.Y;
    }

    private static bool HasLineOfSight(AnimatedEntity buvol, AnimatedEntity target)
    {
        var exclude = new Godot.Collections.Array<Rid> { buvol.GetRid() };
        using var array = (Godot.Collections.Array)exclude;
        using var query = PhysicsRayQueryParameters3D.Create(buvol.GlobalPosition, target.GlobalPosition,
            buvol.CollisionMask, exclude);
        using var hit = buvol.GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count == 0 || hit["collider"].AsGodotObject() == target;
    }
}
