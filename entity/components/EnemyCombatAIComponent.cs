using Godot;

public partial class EnemyCombatAIComponent : Node
{
    public enum AggressionMode
    {
        Peaceful,
        Neutral,
        KillRaces,
        Angry,
        ExceptOwnRace
    }

    [Export]
    public AggressionMode Aggression
    {
        get => _aggression;
        set
        {
            if (_aggression != value) _provokedBy = null;
            _aggression = value;
        }
    }
    [Export] public Godot.Collections.Array<TaskData.Races> TargetRaces { get; set; } = new();

    private const float MaxBowAimPitch = Mathf.Pi / 4.0f;
    private const float GravityEpsilon = 0.0001f;
    private const float BowTargetHeightOffset = -0.25f;
    private const double CombatStateTransitionInterval = 0.5;

    private enum CombatState
    {
        None,
        Running,
        Shooting
    }

    private float MoveSpeed => _owner.Attributes.MoveSpeed;
    [Export] public float MeleeAttackRange { get; set; } = 1.6f;
    protected float ActiveMeleeRange => _owner.ActiveWeapon is NaturalWeapon natural
        ? natural.AttackRange : MeleeAttackRange;
    [Export] public float BowMinRange { get; set; } = 10.0f;
    [Export] public float BowMaxRange { get; set; } = 20.0f;
    [Export] public double AttackCooldown { get; set; } = 1.0;
    [Export(PropertyHint.Range, "0,100,1,suffix:%")]
    public float PotionHealthThreshold { get; set; } = 30f;

    private AnimatedEntity _owner;
    private AggressionMode _aggression;
    private AnimatedEntity _provokedBy;
    private NavigationAgent3D _navigationAgent;
    private AnimatedEntity _target;
    private Weapon _chargingWeapon;
    private double _attackCooldown;
    private double _bowChargeTime;
    private double _timeSinceCombatStateChange = CombatStateTransitionInterval;
    private CombatState _combatState;

    public override void _Ready()
    {
        _owner = GetParent() as AnimatedEntity;
        if (_owner == null)
        {
            GameLogger.Error("EnemyCombatAIComponent", "EnemyCombatAIComponent must be a child of AnimatedEntity.");
            return;
        }

        _navigationAgent = _owner.GetNodeOrNull<NavigationAgent3D>("NavigationAgent3D");
        if (_navigationAgent == null)
            GameLogger.Warning("EnemyCombatAIComponent", $"Enemy '{_owner.Name}' has no NavigationAgent3D.");

        if (BowMinRange < 0 || BowMaxRange <= BowMinRange)
            GameLogger.Error("EnemyCombatAIComponent", $"EnemyCombatAIComponent on '{_owner.Name}' requires BowMaxRange to be greater than BowMinRange.");
    }

    public override void _ValidateProperty(Godot.Collections.Dictionary property)
    {
        if (property["name"].AsString() == nameof(Aggression))
            property["hint_string"] = "Мирный,Нейтральный,Убивает расы,Яростный,Все кроме своей расы";
    }

    internal bool TryProvoke(AnimatedEntity attacker)
    {
        if (Aggression is not (AggressionMode.Neutral or AggressionMode.KillRaces) ||
            attacker == _owner || !IsInstanceValid(attacker))
            return false;
        _provokedBy = attacker;
        return true;
    }

    internal bool IsAttacker(PhysicsBody3D actor) => actor == _provokedBy;

    internal void ForgetAttacker(AnimatedEntity actor)
    {
        if (_provokedBy == actor)
            _provokedBy = null;
    }

    public bool CanTarget(AnimatedEntity target) =>
        IsInstanceValid(target) && target != _owner && Aggression switch
        {
            AggressionMode.Neutral => IsAttacker(target),
            AggressionMode.KillRaces => IsAttacker(target) ||
                (target.Race != TaskData.Races.None && TargetRaces?.Contains(target.Race) == true),
            AggressionMode.Angry => true,
            AggressionMode.ExceptOwnRace => target.Race != _owner.Race,
            _ => false
        };

    public virtual void ProcessTarget(AnimatedEntity target, double delta)
    {
        if (_owner == null || target == null)
            return;

        _attackCooldown = Mathf.Max(0.0, _attackCooldown - delta);
        _timeSinceCombatStateChange += delta;
        if (!ReferenceEquals(_target, target))
        {
            StopCombat();
            _target = target;
        }

        Vector3 offset = target.GlobalPosition - _owner.GlobalPosition;
        Vector3 horizontalOffset = new(offset.X, 0.0f, offset.Z);
        Weapon weapon = _owner.ActiveWeapon;

        if (weapon is RangedWeapon bow && bow.HasValidConfiguration)
        {
            ProcessRangedCombat(target, bow, horizontalOffset, delta);
            return;
        }

        CancelBowCharge();
        if (weapon is MeleeWeapon)
        {
            ProcessMeleeCombat(target, horizontalOffset);
            return;
        }

        StopMoving();
    }

    public virtual void StopCombat()
    {
        CancelBowCharge();
        _target = null;
        _chargingWeapon = null;
        _attackCooldown = 0.0;
        _combatState = CombatState.None;
        _timeSinceCombatStateChange = CombatStateTransitionInterval;
        _owner?.BroadcastBowAnimationState("Idle");
    }

    private void ProcessMeleeCombat(AnimatedEntity target, Vector3 horizontalOffset)
    {
        if (horizontalOffset.Length() > ActiveMeleeRange)
        {
            MoveToward(target.GlobalPosition);
            return;
        }

        StopMoving();
        _owner.FaceMoveDirection(horizontalOffset);
        if (!string.IsNullOrEmpty(_owner.ReplicatedAttack) || _attackCooldown > 0.0)
            return;

		_owner.PlayAttack1();
    }

    private void ProcessRangedCombat(
        AnimatedEntity target,
        RangedWeapon bow,
        Vector3 horizontalOffset,
        double delta)
    {
        float distance = horizontalOffset.Length();
        if (distance > BowMaxRange)
        {
            CancelBowCharge();
            MoveToward(target.GlobalPosition);
            return;
        }

        if (distance < BowMinRange)
        {
            CancelBowCharge();
            MoveAwayFrom(horizontalOffset);
            return;
        }

        StopMoving(updateAnimation: false);
        if (!TryChangeCombatState(CombatState.Shooting))
        {
            CancelBowCharge();
            return;
        }

        if (string.IsNullOrEmpty(_owner.ReplicatedAttack))
            _owner.PlayIdle();

        _owner.FaceMoveDirection(horizontalOffset);
        Vector3 targetPosition = target.GlobalPosition + Vector3.Up * BowTargetHeightOffset;
        if (!TryGetBallisticDirection(bow, targetPosition, out Vector3 shotDirection))
        {
            _owner.ReplicatedBowAimPitch = 0.0f;
            CancelBowCharge();
            return;
        }

        AimBowAt(shotDirection);

        if (!_owner.HasProjectileInInventory(bow.RequiredProjectile))
        {
            CancelBowCharge();
            return;
        }

        if (_attackCooldown > 0.0)
            return;

        if (_chargingWeapon != bow)
        {
            _chargingWeapon = bow;
            _bowChargeTime = 0.0;
            _owner.BroadcastBowAnimationState("Pulling", bow.MaxChargeTime);
        }

        _bowChargeTime += delta;
        if (_bowChargeTime < bow.MaxChargeTime)
            return;

        if (_owner.TryFireBowAt(targetPosition, (float)_bowChargeTime, shotDirection))
        {
            _attackCooldown = AttackCooldown;
            _chargingWeapon = null;
            _bowChargeTime = 0.0;
        }
        else
        {
            CancelBowCharge();
        }
    }

    private bool TryGetBallisticDirection(
        RangedWeapon bow,
        Vector3 targetPosition,
        out Vector3 direction)
    {
        Vector3 originDirection = targetPosition - _owner.GlobalPosition;
        if (originDirection.LengthSquared() <= 0.0001f)
        {
            direction = Vector3.Zero;
            return false;
        }

        originDirection = originDirection.Normalized();
        Marker3D projectileSpawn = _owner.Equipment?.GetEquippedProjectileSpawn();
        Vector3 origin = projectileSpawn != null
            ? projectileSpawn.GlobalPosition
            : _owner.GlobalPosition + Vector3.Up * 1.35f + originDirection * 0.8f;

        Vector3 displacement = targetPosition - origin;
        Vector3 horizontalDisplacement = new(displacement.X, 0.0f, displacement.Z);
        float horizontalDistance = horizontalDisplacement.Length();
        if (horizontalDistance <= 0.0001f)
        {
            direction = displacement.Normalized();
            return direction.LengthSquared() > 0.0001f;
        }

        float gravity = Mathf.Abs(_owner.GetGravity().Y);
        if (gravity <= GravityEpsilon)
        {
            direction = displacement.Normalized();
            return true;
        }

        float speed = bow.ProjectileSpeed;
        float speedSquared = speed * speed;
        float verticalDistance = displacement.Y;
        float discriminant = speedSquared * speedSquared -
            gravity * (gravity * horizontalDistance * horizontalDistance +
                2.0f * verticalDistance * speedSquared);
        float pitch = MaxBowAimPitch;
        if (discriminant >= 0.0f)
        {
            float sqrtDiscriminant = Mathf.Sqrt(discriminant);
            float denominator = gravity * horizontalDistance;
            float lowPitch = Mathf.Atan((speedSquared - sqrtDiscriminant) / denominator);
            float highPitch = Mathf.Atan((speedSquared + sqrtDiscriminant) / denominator);
            if (Mathf.Abs(lowPitch) <= MaxBowAimPitch)
                pitch = lowPitch;
            else if (Mathf.Abs(highPitch) <= MaxBowAimPitch)
                pitch = highPitch;
        }

        Vector3 horizontalDirection = horizontalDisplacement / horizontalDistance;
        direction = (horizontalDirection * Mathf.Cos(pitch) + Vector3.Up * Mathf.Sin(pitch)).Normalized();
        return true;
    }

    private void AimBowAt(Vector3 shotDirection)
    {
        Vector3 horizontalDirection = new(shotDirection.X, 0.0f, shotDirection.Z);
        float pitch = Mathf.Atan2(shotDirection.Y, horizontalDirection.Length());
        _owner.ReplicatedBowAimPitch = Mathf.Clamp(pitch, -MaxBowAimPitch, MaxBowAimPitch);
    }

    protected void MoveToward(Vector3 targetPosition)
    {
        MoveInDirection(EnemyAIComponent.PathDirection(_navigationAgent, _owner.GlobalPosition, targetPosition));
    }

    private void MoveAwayFrom(Vector3 targetOffset)
    {
        if (targetOffset.LengthSquared() <= 0.001f)
        {
            StopMoving();
            return;
        }

        MoveToward(_owner.GlobalPosition - targetOffset.Normalized() * 4f);
    }

    private void MoveInDirection(Vector3 direction)
    {
        direction.Y = 0.0f;
        if (direction.LengthSquared() <= 0.001f)
        {
            StopMoving();
            return;
        }

        direction = direction.Normalized();
        _owner.Velocity = new Vector3(
            direction.X * MoveSpeed,
            _owner.Velocity.Y,
            direction.Z * MoveSpeed);
        _owner.FaceMoveDirection(direction);
        if (TryChangeCombatState(CombatState.Running))
            _owner.PlayRunForEquippedWeapon();
    }

    protected void StopMoving(bool updateAnimation = true)
    {
        _owner.Velocity = new Vector3(0.0f, _owner.Velocity.Y, 0.0f);
        if (updateAnimation && string.IsNullOrEmpty(_owner.ReplicatedAttack))
            _owner.PlayIdle();
    }

    private bool TryChangeCombatState(CombatState nextState)
    {
        if (_combatState == nextState)
            return true;

        if (_timeSinceCombatStateChange < CombatStateTransitionInterval)
            return false;

        _combatState = nextState;
        _timeSinceCombatStateChange = 0.0;
        return true;
    }

    private void CancelBowCharge()
    {
        if (_chargingWeapon == null)
            return;

        _chargingWeapon = null;
        _bowChargeTime = 0.0;
        _owner.BroadcastBowAnimationState("Idle");
    }

    internal void TryRegenerate()
    {
        if (_owner.Health is not { CurrentHealth: > 0 } hp ||
            hp.CurrentHealth > hp.MaxHealth * PotionHealthThreshold / 100f ||
            _owner.Inventory is not { } bag || _owner.StatusEffects.IsActive("regeneration")) return;

        for (int i = bag.FirstItemSlot; i < bag.ItemSlotEnd; i++)
        {
            if (bag.Slots[i]?.Item is not UsableItem { Effect.Id: "regeneration" }) continue;
            if (!InventoryService.TryUseConsumable(_owner, i)) continue;
            InventoryService.Instance?.Publish();
            return;
        }
    }
}
