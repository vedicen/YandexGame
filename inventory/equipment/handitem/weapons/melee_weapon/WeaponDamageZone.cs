
using Godot;

public partial class WeaponDamageZone : Area3D
{
    private static long _nextAttackId;
    private AnimatedEntity _attacker;
    private Weapon _weapon;
    private float _impulse;
    private bool _swingActive;
    private double _windupRemaining;
    private long _attackId;
    private bool _harvested;

    public override void _Ready()
    {
        CollisionLayer = 0;
        CollisionMask = 1u << 1;

        Monitoring = false;
        Monitorable = false;
        SetPhysicsProcess(false);

        AreaEntered += OnAreaEntered;
        BodyShapeEntered += OnHarvestContact;

        GameLogger.Info("WeaponDamageZone", $"[Combat] Damage zone ready: {GetPath()}, mask={CollisionMask}.");
    }

    public void Configure(AnimatedEntity attacker, Weapon weapon)
    {
        _attacker = attacker;
        _weapon = weapon;
        CollisionMask = weapon is Tool ? 3u | TreeHarvestBatch.StumpLayer : 3u;
    }

    public void BeginSwing()
    {
        EndSwing();

        if (!IsServerAuthority())
            return;

        // A planned harvest applies one validated hit to the reserved instance.
        // Its swing animation must not also hit neighbours or the same tree.
        if (_attacker is AnimatedEnemy enemy &&
            enemy.GetNodeOrNull<EnemyAIComponent>("EnemyAIComponent")?.Work?.UsingTool == true)
            return;

        if (_attacker == null || _weapon is not MeleeWeapon melee)
        {
            GameLogger.Info("WeaponDamageZone", "[Combat] Swing rejected: missing attacker or melee weapon.");
            return;
        }

        _impulse = _attacker.Attributes.Strength - _weapon.Weight;

        if (_impulse <= 0)
        {
            GameLogger.Info("WeaponDamageZone", "[Combat] Swing rejected: non-positive impulse.");
            return;
        }

        _harvested = false;
        _attackId = ++_nextAttackId;
        _windupRemaining = melee.WindupTime;
        if (_windupRemaining > 0)
            SetPhysicsProcess(true);
        else
            OpenDamageZone();

        GameLogger.Info("WeaponDamageZone", $"[Combat] Swing started: attacker={_attacker.Name}, " +
            $"weapon={_weapon.DisplayName}, impulse={_impulse:0.##}.");
    }

    public override void _PhysicsProcess(double delta)
    {
        _windupRemaining -= delta;
        if (_windupRemaining <= 0)
            OpenDamageZone();
    }

    private void OpenDamageZone()
    {
        SetPhysicsProcess(false);
        _swingActive = true;
        SetActive(true);
    }

    public void EndSwing()
    {
        if (_swingActive)
            GameLogger.Info("WeaponDamageZone", $"[Combat] Swing ended: remaining impulse={_impulse:0.##}.");

        SetPhysicsProcess(false);
        _windupRemaining = 0;
        _swingActive = false;
        _impulse = 0;

        SetActive(false);
    }

    private void OnHarvestContact(Rid rid, Node3D body, long shape, long localShape)
    {
        if (!_swingActive || _harvested || !IsServerAuthority()) return;
        if (body is BuildingBatch blocks)
        {
            blocks.Hit(blocks.FromShape(shape), _weapon.Damage, (_weapon as Tool)?.ToolKind ?? ToolType.None);
            _harvested = true;
            if (_weapon is NaturalWeapon) EndSwing();
            return;
        }
        if (_weapon is not Tool tool) return;
        if (body is HarvestBatch batch)
            _harvested = batch.TryHit(shape, null, tool, _attacker.GlobalPosition);
        else if (body is StaticBody3D stump && stump.GetParent() is HarvestBatch parent)
            _harvested = parent.TryHit(shape, stump, tool, _attacker.GlobalPosition);
    }

    private void OnAreaEntered(Area3D area)
    {
        if (!_swingActive || _impulse <= 0)
            return;

        if (!IsServerAuthority())
            return;

        if (area is not BoneHitbox boneHitbox)
            return;

        PhysicsBody3D target = boneHitbox.TargetEntity;
        if (target == null || target == _attacker)
            return;
        if (_attacker is Player && target is Player && !WorldSaveStore.FriendlyFireEnabled)
            return;

        HealthComponent health = target.State().Health;

        if (health == null || health.CurrentHealth <= 0)
            return;

        float damage = _weapon.Damage;
        ToolType sourceToolType = _weapon is Tool tool
            ? tool.ToolKind
            : ToolType.None;

        if (!health.TakeDamageFrom(_attacker, damage, sourceToolType, boneHitbox))
            return;

        if (target is AnimatedEntity animatedTarget)
        {
            Vector3 knockbackDirection = target.GlobalPosition - _attacker.GlobalPosition;
            knockbackDirection.Y = 0;
            if (knockbackDirection.LengthSquared() < 0.0001f)
                knockbackDirection = target.GlobalBasis.Z;
            animatedTarget.OnBoneHit(
                boneHitbox.BoneName,
                _attackId,
                knockbackDirection.Normalized());
        }

        _impulse -= (target as AnimatedEntity)?.Attributes?.Constitution ?? 0;

        GameLogger.Info("WeaponDamageZone", $"[Combat] HIT: attacker={_attacker.Name}, " +
            $"target={target.Name}, bone={boneHitbox.BoneName}, " +
            $"damage={damage:0.##}, remainingImpulse={_impulse:0.##}.");

        InventoryService.Instance?.Publish();

        if (_weapon is NaturalWeapon)
        {
            EndSwing();
            return;
        }

        if (_impulse <= 0)
        {
            _swingActive = false;
            SetActive(false);

            GameLogger.Info("WeaponDamageZone", "[Combat] Damage zone disabled: impulse depleted.");
        }
    }

    private bool IsServerAuthority() =>
        !Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer();

    private void SetActive(bool active)
    {
        SetDeferred("monitoring", active);
        SetDeferred("monitorable", active);
    }
}
