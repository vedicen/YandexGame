using Godot;

[GlobalClass]
public partial class UsableItem : VisualStuff
{
    [Export] public float Healing { get; set; } = 25;
    [Export] public StatusEffect Effect { get; set; }
    // Runs on the server. Override for other consumables; false preserves the item.
    public virtual bool Use(Player player)
    {
        if (player.Health == null || player.Health.CurrentHealth <= 0) return false;
        if (Effect != null)
        {
            if (Effect.HealthPerTick > 0 && Effect.Modifiers.Count == 0 &&
                player.Health.CurrentHealth >= player.Health.MaxHealth) return false;
            return player.StatusEffects.Apply(Effect);
        }
        if (player.Health.CurrentHealth >= player.Health.MaxHealth) return false;
        player.Health.Heal(Healing);
        return true;
    }
}
