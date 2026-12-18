using Godot;

[GlobalClass]
public partial class Blueprint : Resource
{
    public enum BuildCategory { Construction, Crafting }

    [Export] public BuildCategory Category { get; set; }
    [Export] public string DisplayName { get; set; } = "Строение";
    [Export] public PackedScene BuildingScene { get; set; }
    [Export] public Godot.Collections.Array<Stack> Costs { get; set; } = new();

    public bool CanAfford(InventoryComponent inventory)
    {
        if (Costs == null || inventory?.Slots == null) return false;
        foreach (Stack cost in Costs)
            if (cost?.Item == null || cost.ItemCount <= 0 ||
                InventoryService.CountItem(inventory, cost.Item) < cost.ItemCount)
                return false;
        return true;
    }
}
