using Godot;

[GlobalClass]
public partial class UsableItem : VisualStuff
{
    [Export] public float Healing { get; set; } = 25;
    [Export] public StatusEffect Effect { get; set; }
    // Runs on the server. Override for other consumables; false preserves the item.
    public virtual bool Use(AnimatedEntity actor)
    {
        if (actor.Health == null || actor.Health.CurrentHealth <= 0) return false;
        if (Effect != null)
        {
            if (Effect.HealthPerTick > 0 && Effect.Modifiers.Count == 0 &&
                actor.Health.CurrentHealth >= actor.Health.MaxHealth) return false;
            return actor.StatusEffects.Apply(Effect);
        }
        if (actor.Health.CurrentHealth >= actor.Health.MaxHealth) return false;
        actor.Health.Heal(Healing);
        return true;
    }
}
