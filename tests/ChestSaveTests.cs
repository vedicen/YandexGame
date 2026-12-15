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
