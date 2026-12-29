using Godot;
using System;

public partial class ChestSaveTests : Node
{
    public override async void _Ready()
    {
        try
        {
            Check(OS.GetUserDataDir().StartsWith("/tmp/yg-chest-", StringComparison.Ordinal),
                "Run with an isolated /tmp/yg-chest-* profile.");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var scene = GD.Load<PackedScene>("res://scenes/base_scene.tscn");
            var chest = GD.Load<PackedScene>("res://entity/interact/chest.tscn");
            var world = scene.Instantiate<NetworkManager>();
            AddChild(world);
            WorldSaveStore.PrepareNewWorld(1, seed: 1538972647);
            WorldSaveStore.ConsumeStartupAction();
            Check(world.SpawnBuilding(chest, Vector3.Zero, 0), "First chest");
            Check(world.SpawnBuilding(chest, Vector3.Right * 4, 0), "Second chest");
            var treasure = GD.Load<PackedScene>("res://entity/interact/TreasureChest.tscn");
            Check(world.SpawnOwnedBuilding(treasure, Vector3.Right * 8, 0, TaskData.Races.Elf), "Treasure spawn");
            var bag = world.GetNode<TreasureChest>("Buildings/Building_3").Inventory;
            Check(bag.Slots[0]?.ItemCount >= 3, "Missing first-spawn loot");
            bag.Slots.Fill(null);
            bag.NotifyChanged();
            var camp = GD.Load<CampData>("res://scenes/world gen/dungeon/Camp.tres");
            var worker = GD.Load<PackedScene>("res://entity/AnimatedEnemy/Enemys/Skeleton/EnemySkeleton.tscn")
                .Instantiate<AnimatedEnemy>();
            world.EnemiesContainer.AddChild(worker);
            worker.GetNode<EnemyAIComponent>("EnemyAIComponent").Work.Restore([
                new("res://entity/ai/BuildHouse.tres", 12, 4, -7, 5, null, null),
                new("res://entity/ai/DeliverWood.tres", 12, 4, -7, 21, "Building_3", null)
            ]);
            var state = new DungeonState { Built = true };
            WorldSaveStore.ActiveWorld.Dungeons["Dungeon_1_2"] = state;
            Check(state.CanSpawn(camp, 0, 0, true), "First visit");
            state.FinishWave();
            Check(!state.CanSpawn(camp, 5, 1, false), "Exactly half");
            Check(!state.CanSpawn(camp, 4, 2, true) && !state.CanSpawn(camp, 4, 200, true),
                "Must leave simulation before respawn");
            Check(!state.CanSpawn(camp, 5, 201, true), "Reset threshold");
            Check(!state.CanSpawn(camp, 4, 202, false), "No offscreen wave");
            var item = GD.Load<Item>("res://inventory/items/stone.tres");
            for (int id = 1; id <= 2; id++)
            {
                var inventory = world.GetNode<Chest>($"Buildings/Building_{id}").Inventory;
                inventory.Slots[id * 7] = new Stack { Item = item, ItemCount = id + 2 };
                inventory.NotifyChanged();
            }
            for (int cycle = 0; cycle < 2; cycle++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(WorldSaveStore.SaveWorld(world, null), "Save failed");
                world.Free();
                Check(WorldSaveStore.PrepareSavedWorld(1), "Read failed");
                WorldSaveStore.ConsumeStartupAction();
                world = scene.Instantiate<NetworkManager>();
                AddChild(world);
                WorldSaveStore.RestoreWorld(world);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var restored = world.GetNode<TreasureChest>("Buildings/Building_3");
                Check(restored.OwnerRace == TaskData.Races.Elf, "Treasure ownership lost");
                var orders = world.EnemiesContainer.GetChild(0).GetNode<EnemyAIComponent>("EnemyAIComponent").Work.Capture();
                Check(orders.Count == 2 && orders[0].Progress == 5 && orders[0].Z == -7 &&
                    orders[1].Progress == 21 && orders[1].Destination == "Building_3", "Worker progress lost");
                Check(restored.Initialized && restored.Inventory.Slots[0] == null, "Treasure refilled");
                var saved = WorldSaveStore.ActiveWorld.Dungeons["Dungeon_1_2"];
                Check(!saved.CanSpawn(camp, 4, 322, true) && saved.CanSpawn(camp, 4, 323, true),
                    "Respawn must preserve strict cooldown and unload flag");
                for (int id = 1; id <= 2; id++)
                {
                    var slots = world.GetNode<Chest>($"Buildings/Building_{id}").Inventory.Slots;
                    Check(slots.Count == 16 && slots[0] == null && slots[id * 7]?.Item == item &&
                        slots[id * 7].ItemCount == id + 2, $"Chest {id} lost items on load {cycle + 1}");
                }
            }
            GD.Print("ChestSaveTests: all checks passed.");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
