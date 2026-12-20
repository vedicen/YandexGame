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
            if (GetParent() is Entity entity)
                entity.RefreshDisplayName();
        }
    }
    public float CurrentHealth { get; private set; }

    public override void _Ready()
    {
        CurrentHealth = MaxHealth;
    }

    internal void SetMaximum(float maximum, bool initialize = false)
    {
        if (!initialize && MaxHealth == maximum) return;
        MaxHealth = maximum;
        CurrentHealth = initialize ? maximum : Mathf.Min(CurrentHealth, maximum);
        EmitSignal(SignalName.HealthChanged, CurrentHealth, MaxHealth);
    }

    public bool TakeDamageFrom(AnimatedEntity attacker, float amount, ToolType sourceToolType = ToolType.None)
    {
        var victim = GetParent() as AnimatedEntity;
        if (IsInstanceValid(attacker) && victim != null &&
            attacker.GetNodeOrNull<EnemyCombatAIComponent>("EnemyCombatAIComponent") is { } combat &&
            !combat.CanTarget(victim))
            return false;

        if (!TakeDamage(amount, sourceToolType)) return false;
        if (CurrentHealth > 0 && IsInstanceValid(attacker))
            victim?.GetNodeOrNull<EnemyAIComponent>("EnemyAIComponent")?.OnAttacked(attacker);
        return true;
    }

    public bool TakeDamage(float amount, ToolType sourceToolType = ToolType.None)
    {
        if (RequiredToolType != ToolType.None && sourceToolType != RequiredToolType)
            return false;
        float defense = (GetParent() as AnimatedEntity)?.Attributes?.Defense ?? 0;
        return TakeDirectDamage(amount * (20f / (20f + defense)));
    }

    internal bool TakeDirectDamage(float amount)
    {
        if (CurrentHealth <= 0 || amount <= 0) return false;
        CurrentHealth = Mathf.Max(CurrentHealth - amount, 0);
        EmitSignal(SignalName.HealthChanged, CurrentHealth, MaxHealth);

        if (CurrentHealth <= 0)
        {
            EmitSignal(SignalName.Died);
        }

        return true;
    }

    public void Heal(float amount)
    {
        CurrentHealth = Mathf.Min(CurrentHealth + amount, MaxHealth);
        EmitSignal(SignalName.HealthChanged, CurrentHealth, MaxHealth);
    }
    public void SetReplicatedHealth(float amount)
    {
        float previousHealth = CurrentHealth;
        CurrentHealth = Mathf.Clamp(amount, 0, MaxHealth);
        EmitSignal(SignalName.HealthChanged, CurrentHealth, MaxHealth);

        if (previousHealth > 0 && CurrentHealth <= 0)
            EmitSignal(SignalName.Died);
    }
}
