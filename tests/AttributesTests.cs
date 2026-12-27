using Godot;
using System;

public partial class AttributesTests : Node
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            Check(OS.GetUserDataDir().StartsWith("/tmp/yg-attributes-"), "Use a temporary profile");
            WorldSaveStore.PrepareNewWorld(1);
            WorldSaveStore.ConsumeStartupAction();
            var scene = GD.Load<PackedScene>("res://entity/Player/player.tscn");
            var player = scene.Instantiate<Player>();
            player.Name = "1";
            AddChild(player);
            var stats = player.Attributes;
            var hp = player.Health;
            var gear = player.Equipment;
            var effects = player.StatusEffects;
            var helmet = new Stack { Item = GD.Load<Helmet>("res://inventory/items/equips/bronze_helmet.tres") };
            int head = gear.GetArmorSlotIndex(ArmorSlot.Helmet);
            gear.Slots[1] = helmet;
            gear.NotifyChanged();
            Check(stats.Defense == 0, "Backpack must not grant defense");
            gear.Slots[1] = null;
            gear.Slots[head] = helmet;
            gear.NotifyChanged();
            gear.NotifyChanged();
            Check(stats.Defense == 5, "Repeated notifications must not stack armor");
            hp.TakeDamage(25);
            Check(hp.CurrentHealth == 80, "Five defense should block 20 percent");
            stats.SetModifier("level", Stat.Defense, ModifierOperation.Flat, 10);
            Check(GD.Load<UsableItem>("res://inventory/items/defense_potion.tres").Use(player), "Defense potion");
            hp.TakeDamage(20);
            Check(stats.Defense == 20 && hp.CurrentHealth == 70, "Twenty defense should halve damage");
            gear.Slots[head] = null;
            gear.NotifyChanged();
            Check(stats.Defense == 15, "Unequipping removes only armor");
            gear.Slots[head] = helmet;
            gear.NotifyChanged();
            stats.SetModifier("level", Stat.MoveSpeed, ModifierOperation.Flat, 2);
            stats.SetModifier("command", Stat.MoveSpeed, ModifierOperation.Percent, 20);
            stats.SetModifier("quest", Stat.MoveSpeed, ModifierOperation.Multiply, 2);
            var speed = GD.Load<StatusEffect>("res://inventory/effects/speed.tres");
            Check(GD.Load<UsableItem>("res://inventory/items/speed_potion.tres").Use(player), "Speed potion");
            effects.Apply(speed, 10);
            Check(stats.MoveSpeed == 21, "Flat, percent, multiply and refresh");
            stats.SetModifier("level", Stat.HealthRegen, ModifierOperation.Flat, 3);
            stats._PhysicsProcess(4);
            Check(Mathf.IsEqualApprox(stats.RegenPreview(0), 2.4f), "Show progress toward the next heal");
            Check(hp.CurrentHealth == 70, "No early regen");
            stats._PhysicsProcess(1);
            Check(hp.CurrentHealth == 73, "Five-second regen");
            Check(stats.RegenPreview(0) == 0, "Reset preview on heal");
            effects._PhysicsProcess(7);
            Check(WorldSaveStore.SavePlayer(player, "Tester"), "Save player");
            effects.Clear();
            stats.RemoveModifier("level", Stat.Defense);
            Check(WorldSaveStore.RestorePlayerInventory(player, "Tester"), "Restore player");
            Check(stats.Defense == 20 && stats.MoveSpeed == 21 && hp.CurrentHealth == 73, "Round trip");
            effects._PhysicsProcess(3);
            Check(Mathf.IsEqualApprox(stats.MoveSpeed, 16.8f), "Expire only speed after saved duration");
            float strengthBeforePotion = stats.Strength;
            Check(GD.Load<UsableItem>("res://inventory/items/strength_potion.tres").Use(player) &&
                stats.Strength == strengthBeforePotion + 10, "Strength potion");
            var poison = GD.Load<StatusEffect>("res://inventory/effects/poison.tres");
            for (int i = 0; i < 6; i++) effects.Apply(poison);
            effects._PhysicsProcess(1);
            Check(hp.CurrentHealth == 58, "Poison stacks up to five times and bypasses armor");
            hp.Heal(100);
            Check(hp.CurrentHealth == hp.MaxHealth, "Healing respects the health component maximum");
            hp.TakeDirectDamage(hp.MaxHealth);
            Check(hp.CurrentHealth == 0 && stats.Defense == 15, "Death clears only effects");
            var buvol = GD.Load<PackedScene>("res://entity/AnimatedEnemy/Enemys/Buvol/buvol.tscn").Instantiate<AnimatedEntity>();
            float sceneHealth = buvol.GetNode<HealthComponent>("HealthComponent").MaxHealth;
            AddChild(buvol);
            buvol.Attributes.SetModifier("level", Stat.Strength, ModifierOperation.Flat, 5);
            Check(buvol.Health.MaxHealth == sceneHealth && buvol.Health.CurrentHealth == sceneHealth,
                "Attribute initialization and recalculation must preserve the scene's health");
            GD.Print("AttributesTests: all checks passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
