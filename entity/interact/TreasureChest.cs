using Godot;
using System.Collections.Generic;

public partial class TreasureChest : Chest
{
    [Export(PropertyHint.ResourceType, "LootTable")] public Resource LootTable { get; set; }
    internal bool Initialized { get; set; }

    public override void _Ready()
    {
        base._Ready();
        if (Initialized || !Multiplayer.IsServer() || LootTable == null) return;
        Initialized = true;
        List<Stack> loot = new();
        InventoryComponent.RollTable(LootTable, loot);
        foreach (var stack in loot) Inventory.Add(stack.Item, stack.ItemCount);
    }
}
