using Godot;
using System;
using System.Linq;

public partial class EnemyLootTests : Node
{
    public override async void _Ready()
    {
        try
        {
            Check(OS.GetUserDataDir().StartsWith("/tmp/yg-loot-", StringComparison.Ordinal), "Use an isolated test profile");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var scene = GD.Load<PackedScene>("res://scenes/base_scene.tscn");
            var world = scene.Instantiate<NetworkManager>();
            AddChild(world);
            WorldSaveStore.PrepareNewWorld(1, seed: 1538972647);
            WorldSaveStore.ConsumeStartupAction();
            var skeleton = GD.Load<PackedScene>("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn").Instantiate<AnimatedEnemy>();
            world.GetNode("Enemies").AddChild(skeleton);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var bag = skeleton.Inventory;
            var potion = GD.Load<UsableItem>("res://inventory/items/regeneration_potion.tres");
            var ai = skeleton.GetNode<EnemyAIComponent>("EnemyAIComponent");
            var hp = skeleton.Health;
            bag.Add(potion, 2);
            hp.SetReplicatedHealth(hp.MaxHealth * 0.4f);
            ai._PhysicsProcess(1);
            Check(InventoryService.CountItem(bag, potion) == 2, "Drank above threshold");
            hp.SetReplicatedHealth(hp.MaxHealth * 0.1f);
            float wounded = hp.CurrentHealth;
            ai._PhysicsProcess(1);
            ai._PhysicsProcess(1);
            Check(InventoryService.CountItem(bag, potion) == 1, "Must drink once while regeneration is active");
            skeleton.StatusEffects._PhysicsProcess(5);
            Check(hp.CurrentHealth == wounded + 25, "Regeneration should restore 5 HP per second");
            hp.SetReplicatedHealth(hp.MaxHealth * 0.1f);
            ai._PhysicsProcess(1);
            Check(InventoryService.CountItem(bag, potion) == 0 && skeleton.StatusEffects.IsActive("regeneration"),
                "Must be able to drink the last potion after expiry");
            skeleton.StatusEffects.Clear();
            hp.SetReplicatedHealth(hp.MaxHealth);
            Check(bag.DropOnDeath == InventoryDeathDropMode.LootTableAndCollected, "Enemy mode");
            var entries = bag.LootTable.Get("entries").AsGodotArray<Resource>();
            var bow = GD.Load<Item>("res://inventory/items/equips/bow.tres");
            Check(entries.Count == 1 && entries[0].Get("chance").AsDouble() == 25, "Skeleton chance");
            int drops = 0;
            for (int i = 0; i < 5000; i++)
            {
                var loot = bag.RollDeathLoot();
                if (loot.Count == 0) continue;
                Check(loot.Count == 1 && loot[0].Item == bow && loot[0].ItemCount == 1, "Starting gear dropped");
                drops++;
            }
            GD.Print($"Skeleton bows: {drops}/5000");
            Check(drops is > 1000 and < 1500, "Unexpected drop frequency");

            var arrows = GD.Load<WeaponProjectile>("res://inventory/items/arrow.tres");
            Check(!skeleton.CanUseWeapon((Weapon)bow), "A bow requires ammunition");
            bag.Add(arrows, 3);
            Check(skeleton.CanUseWeapon((Weapon)bow), "A skeleton with arrows must be able to use a bow");
            var chest = GD.Load<PackedScene>("res://entity/interact/chest.tscn").Instantiate<Chest>();
            world.AddChild(chest);
            chest.GlobalPosition = skeleton.GlobalPosition;
            chest.Inventory.Add(arrows, 6);
            chest.Task.State = TaskData.TaskStates.InProgress;
            chest.CurrentTaskOwner = skeleton;
            Check(InventoryService.Instance.LootChestForEntity(skeleton, chest), "Loot chest");
            Check(skeleton.TryConsumeProjectileFromInventory(arrows), "Consume one starting arrow");
            var sword = GD.Load<Item>("res://inventory/items/equips/iron_sword.tres");
            var pickup = GD.Load<PackedScene>("res://entity/interact/PickUp_obj.tscn").Instantiate<PickUpObj>();
            pickup.Slot = new Stack { Item = sword };
            world.AddChild(pickup);
            pickup.GlobalPosition = skeleton.GlobalPosition;
            Check(InventoryService.Instance.PickupForEntity(skeleton, pickup), "Pick up another sword");
            var path = world.GetPathTo(skeleton);
            Check(WorldSaveStore.SaveWorld(world, null), "Save");
            world.Free();
            Check(WorldSaveStore.PrepareSavedWorld(1), "Read");
            WorldSaveStore.ConsumeStartupAction();
            world = scene.Instantiate<NetworkManager>();
            AddChild(world);
            WorldSaveStore.RestoreWorld(world);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            skeleton = world.GetNode<AnimatedEnemy>(path);
            bag = skeleton.Inventory;
            var entry = bag.LootTable.Get("entries").AsGodotArray<Resource>()[0];
            entry.Set("chance", 0.0);
            Check(bag.RollDeathLoot().Sum(s => s.ItemCount) == 7, "Collected loot after reload");
            entry.Set("chance", 100.0);
            bag.DropOnDeath = InventoryDeathDropMode.LootTable;
            Check(bag.RollDeathLoot().Single().Item == bow, "Table only");
            bag.DropOnDeath = InventoryDeathDropMode.LootTableAndInventory;
            Check(bag.RollDeathLoot().Sum(s => s.ItemCount) == 11, "Table and full inventory");
            bag.DropOnDeath = InventoryDeathDropMode.LootTableAndCollected;
            skeleton.Health.TakeDamage(10000);
            var items = GetTree().GetNodesInGroup("pickups").OfType<PickUpObj>().Select(p => p.Slot).ToList();
            Check(items.Count == 3 && items.Single(s => s.Item == arrows).ItemCount == 6 &&
                items.Single(s => s.Item == sword).ItemCount == 1 && items.Single(s => s.Item == bow).ItemCount == 1,
                "Death must drop only collected items plus table");
            var player = GD.Load<PackedScene>("res://entity/Player/player.tscn").Instantiate<Player>();
            player.Name = "1";
            world.GetNode("Players").AddChild(player);
            player.SetPhysicsProcess(false);
            hp = player.Health;
            Check(!potion.Use(player), "No potion use at full health");
            hp.TakeDamage(40);
            Check(potion.Use(player), "Drink potion");
            await ToSignal(GetTree().CreateTimer(1.3), SceneTreeTimer.SignalName.Timeout);
            Check(hp.CurrentHealth == hp.MaxHealth - 35, "First healing tick");
            await ToSignal(GetTree().CreateTimer(4.5), SceneTreeTimer.SignalName.Timeout);
            Check(hp.CurrentHealth == hp.MaxHealth - 15, "Five healing ticks");
            GD.Print("EnemyLootTests: all checks passed.");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }
}
