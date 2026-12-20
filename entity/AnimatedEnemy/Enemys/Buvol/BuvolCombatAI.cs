using Godot;

public partial class BuvolCombatAI : EnemyCombatAIComponent
{
    private const float ChargeSpeed = 16f;
    private const float ChargeDamage = 70f;
    private const double ChargeInterval = 15.0;

    private Vector3 _chargeDirection;
    private double _chargeTime;
    private double _chargeCooldown;
    private double _meleeCooldown;

    public override void _PhysicsProcess(double delta)
    {
        // Losing a target must not reset or pause the cooldown.
        _chargeCooldown = Mathf.Max(0.0, _chargeCooldown - delta);
        _meleeCooldown = Mathf.Max(0.0, _meleeCooldown - delta);
    }

    public override void StopCombat()
    {
        _chargeTime = 0;
        base.StopCombat();
    }

    public override void ProcessTarget(AnimatedEntity target, double delta)
    {
        var buvol = GetParent<AnimatedEntity>();
        if (_chargeTime > 0)
        {
            // The parent has already moved this tick. Check contact before timing out.
            for (int i = 0; i < buvol.GetSlideCollisionCount(); i++)
            {
                var collision = buvol.GetSlideCollision(i);
                for (int j = 0; j < collision.GetCollisionCount(); j++)
                {
                    if (collision.GetCollider(j) is not AnimatedEntity victim || !CanTarget(victim)) continue;
                    _chargeTime = 0;
                    _meleeCooldown = AttackCooldown;
                    StopMoving();
                    victim.Health?.TakeDamageFrom(buvol, ChargeDamage);
                    return;
                }
            }

            _chargeTime -= delta;
            if (_chargeTime <= 0 || buvol.IsOnWall())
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
            _chargeCooldown = ChargeInterval;
            buvol.FaceMoveDirection(_chargeDirection);
            buvol.PlayRun();
            RunStraight(buvol);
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
