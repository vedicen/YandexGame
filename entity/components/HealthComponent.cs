using Godot;

public partial class HealthComponent : Node
{
    [Signal] public delegate void HealthChangedEventHandler(float currentHealth, float maxHealth);
    [Signal] public delegate void DiedEventHandler();

    [Export] public float MaxHealth { get; private set; } = 100f;
    [Export] public ToolType RequiredToolType { get; set; } = ToolType.None;
    [Export] public bool HideHealthBar { get; set; }
    private bool _toDisplayName;
    [Export]
    public bool ToDisplayName
    {
        get => _toDisplayName;
        set
        {
            _toDisplayName = value;
            (GetParent() as PhysicsBody3D)?.State()?.RefreshDisplayName();
        }
    }
    public float CurrentHealth { get; private set; }
    internal event System.Action<float, float, bool> HealthUpdated;

    private void PublishHealth(float change = 0, bool critical = false)
    {
        HealthUpdated?.Invoke(CurrentHealth, change, critical);
        EmitSignal(SignalName.HealthChanged, CurrentHealth, MaxHealth);
    }

    public override void _Ready()
    {
        CurrentHealth = MaxHealth;
    }

    public bool TakeDamageFrom(AnimatedEntity attacker, float amount, ToolType sourceToolType = ToolType.None,
        BoneHitbox hitbox = null)
    {
        var victim = GetParent() as AnimatedEntity;
        if (IsInstanceValid(attacker) && victim != null &&
            attacker.GetNodeOrNull<EnemyCombatAIComponent>("EnemyCombatAIComponent") is { } combat &&
            !combat.CanTarget(victim))
            return false;

        bool critical = victim != null && hitbox?.TargetEntity == victim &&
            hitbox.BoneName.Contains("head", System.StringComparison.OrdinalIgnoreCase);
        if (!ApplyDamage(amount, sourceToolType, critical)) return false;
        if (CurrentHealth > 0 && IsInstanceValid(attacker))
            victim?.GetNodeOrNull<EnemyAIComponent>("EnemyAIComponent")?.OnAttacked(attacker);
        return true;
    }

    public bool TakeDamage(float amount, ToolType sourceToolType = ToolType.None) =>
        ApplyDamage(amount, sourceToolType, false);

    private bool ApplyDamage(float amount, ToolType sourceToolType, bool critical)
    {
        if (sourceToolType == ToolType.AllTypes)
            return TakeDirectDamage(amount, critical, true);
        if (RequiredToolType != ToolType.None && sourceToolType != RequiredToolType)
            return false;
        float defense = (GetParent() as AnimatedEntity)?.Attributes?.Defense ?? 0;
        return TakeDirectDamage(amount * (critical ? 2f : 1f) * (20f / (20f + defense)), critical);
    }

    internal bool TakeDirectDamage(float amount, bool critical = false, bool crushing = false)
    {
        if (CurrentHealth <= 0 || amount <= 0) return false;
        if (!crushing && GetParent() is Player { IsDashing: true }) return false;
        float previous = CurrentHealth;
        CurrentHealth = Mathf.Max(previous - amount, 0);
        PublishHealth(CurrentHealth - previous, critical);

        if (CurrentHealth <= 0)
        {
            EmitSignal(SignalName.Died);
        }

        return true;
    }

    public void Heal(float amount)
    {
        float previous = CurrentHealth;
        CurrentHealth = Mathf.Min(previous + amount, MaxHealth);
        PublishHealth(CurrentHealth - previous);
    }
    public void SetReplicatedHealth(float amount)
    {
        float previousHealth = CurrentHealth;
        CurrentHealth = Mathf.Clamp(amount, 0, MaxHealth);
        PublishHealth();

        if (previousHealth > 0 && CurrentHealth <= 0)
            EmitSignal(SignalName.Died);
    }
}
