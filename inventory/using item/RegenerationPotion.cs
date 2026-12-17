using Godot;

[GlobalClass]
public partial class RegenerationPotion : UsableItem
{
    public override bool Use(Player player)
    {
        var health = player.Health;
        if (health == null || health.CurrentHealth <= 0 || health.CurrentHealth >= health.MaxHealth)
            return false;

        const int ticks = 5;
        var effect = player.CreateTween().SetLoops(ticks);
        effect.TweenInterval(1);
        effect.TweenCallback(Callable.From(() =>
        {
            if (health.CurrentHealth <= 0 || player.AwaitingRespawn)
                effect.Kill();
            else
                health.Heal(Healing / ticks);
        }));
        return true;
    }
}
