using Godot;
using System;
using System.Collections.Generic;

public enum InventoryDeathDropMode
{
    AllInventory = 0,
    None = 1,
    LootTable = 2,
    LootTableAndInventory = 3,
    LootTableAndCollected = 4,
}

[GlobalClass]
public partial class InventoryComponent : Node
{
    private static uint _nextLootChestId;
    private static uint _nextLootPickupId;

    private PhysicsBody3D _owner;
    private bool _deathDropHandled;

    [Export(PropertyHint.Range, "1,100")] public int MaxSlots { get; set; } = 20;
    [Export] public Godot.Collections.Array<Stack> Slots { get; set; } = new();
    [Export] public InventoryDeathDropMode DropOnDeath { get; set; } = InventoryDeathDropMode.AllInventory;
    [Export(PropertyHint.ResourceType, "LootTable")] public Resource LootTable { get; set; }
    [Export(PropertyHint.Range, "1,100")] public int MinSlotsForDeathChest { get; set; } = 4;
    public virtual int FirstItemSlot => 0;

    /// <summary>
    /// Exclusive end of ordinary storage slots. Equipment reserves indices past this for armor.
    /// </summary>
    public virtual int ItemSlotEnd => Slots?.Count ?? 0;
    public bool IsTradeSaleStorage { get; set; }
    public event Action Changed;
    public override void _Ready()
    {
        AddToGroup("inventories");
        var originals = Slots ?? new();
        Slots = new();
        for (int i = 0; i < MaxSlots; i++)
            Slots.Add(i < originals.Count ? originals[i]?.Copy() : null);

        Callable.From(ConnectOwnerDeath).CallDeferred();
    }

    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(_owner?.State()?.Health))
            _owner.State().Health.Died -= DropOnOwnerDeath;
    }

    private void ConnectOwnerDeath()
    {
        Node current = GetParent();
        while (current != null && _owner == null)
        {
            _owner = current is Entity or StaticEntity ? (PhysicsBody3D)current : null;
            current = current.GetParent();
        }

        if (_owner?.State()?.Health == null)
            return;

        _owner.State().Health.Died += DropOnOwnerDeath;
    }

    private void DropOnOwnerDeath()
    {
        if (_deathDropHandled || DropOnDeath == InventoryDeathDropMode.None)
            return;

        // Players keep the same node across lives; each Died signal transfers its slots.
        _deathDropHandled = _owner is not Player;
        if (Multiplayer.HasMultiplayerPeer() && !Multiplayer.IsServer())
            return;

        List<Stack> loot = RollDeathLoot();
        if (loot.Count == 0)
            return;

        if (loot.Count < MinSlotsForDeathChest)
            SpawnLootPickups(loot);
        else
            SpawnLootChest(loot);
    }

    internal List<Stack> RollDeathLoot()
    {
        List<Stack> loot = new();
        if (DropOnDeath is InventoryDeathDropMode.AllInventory or InventoryDeathDropMode.LootTableAndInventory
            or InventoryDeathDropMode.LootTableAndCollected)
        {
            foreach (Stack stack in Slots)
            {
                if (stack?.Item == null) continue;
                int count = DropOnDeath == InventoryDeathDropMode.LootTableAndCollected
                    ? Math.Min(stack.Collected, stack.ItemCount) : stack.ItemCount;
                if (count > 0) loot.Add(new Stack { Item = stack.Item, ItemCount = count });
            }
        }

        if (LootTable == null || DropOnDeath is InventoryDeathDropMode.None or InventoryDeathDropMode.AllInventory)
            return loot;

        RollTable(LootTable, loot);
        return loot;
    }

    internal static void RollTable(Resource table, List<Stack> loot)
    {
        foreach (Resource entry in table.Get("entries").AsGodotArray<Resource>())
        {
            if (entry == null || entry.Get("item").As<Item>() is not Item item) continue;
            double chance = entry.Get("chance").AsDouble();
            if (chance <= 0 || (chance < 100 && Random.Shared.NextDouble() * 100 >= chance)) continue;
            int min = Math.Clamp(entry.Get("min_count").AsInt32(), 1, 999);
            int max = Math.Clamp(entry.Get("max_count").AsInt32(), min, 999);
            int remaining = Random.Shared.Next(min, max + 1);
            while (remaining > 0)
            {
                int count = Math.Min(remaining, Math.Max(1, item.MaxStackSize));
                loot.Add(new Stack { Item = item, ItemCount = count });
                remaining -= count;
            }
        }
    }

    private void ClearDroppedPlayerSlots()
    {
        if (_owner is not Player) return;
        Slots.Fill(null);
        NotifyChanged();
    }

    private void SpawnLootChest(List<Stack> loot)
    {
        Node3D container = FindLootContainer();
        if (container == null)
            return;

        PackedScene chestScene = GetNode<Global>("/root/Global").DeathLootChest;
        if (chestScene == null)
        {
            GameLogger.Error("InventoryComponent", "Cannot spawn inventory death loot: DeadChestLoot scene could not be loaded.");
            return;
        }

        Chest chest = chestScene.Instantiate<Chest>();
        InventoryComponent chestInventory =
            chest.GetNodeOrNull<InventoryComponent>("InventoryComponent");
        if (chestInventory == null)
        {
            chest.Free();
            GameLogger.Error("InventoryComponent", "Cannot spawn inventory death loot: chest has no InventoryComponent.");
            return;
        }

        chest.Name = $"DeadChestLoot_{++_nextLootChestId}";
        chest.Task = new TaskData
        {
            Type = TaskData.TaskTypes.Loot,
            State = TaskData.TaskStates.Required,
            RequiredRace = (_owner as AnimatedEntity)?.Race ?? TaskData.Races.None
        };
        chestInventory.MaxSlots = loot.Count;
        chestInventory.Slots = new Godot.Collections.Array<Stack>(loot);

        chest.Position = container.ToLocal(_owner.GlobalPosition);
        container.AddChild(chest, true);
        ClearDroppedPlayerSlots();
        if (InventoryService.Instance != null)
            InventoryService.Instance.Publish();
        else
            GameLogger.Warning("InventoryComponent", "[Loot] InventoryService is unavailable; spawned chest inventory may not replicate.");
    }

    private Node3D FindLootContainer()
    {
        Node current = _owner;
        Node3D container = null;
        while (current != null && container == null)
        {
            container = current.GetNodeOrNull<Node3D>("LootChests");
            current = current.GetParent();
        }

        if (container != null)
            return container;

        Node3D currentScene = GetTree().CurrentScene as Node3D;
        GameLogger.Warning("InventoryComponent", $"[Loot] LootChests container not found among '{_owner.GetPath()}' ancestors. Falling back to current scene root.");
        if (currentScene == null)
            GameLogger.Error("InventoryComponent", $"Cannot spawn inventory death loot for '{_owner.Name}': LootChests container and Node3D current scene root are unavailable.");

        return currentScene;
    }

    private void SpawnLootPickups(List<Stack> loot)
    {
        PackedScene pickupScene = GetNode<Global>("/root/Global").DeathLootPickup;
        if (pickupScene == null)
        {
            GameLogger.Error("InventoryComponent", "Cannot spawn inventory death loot: PickUp_obj scene could not be loaded.");
            return;
        }

        Node parent = InventoryService.Instance?.GetParent();
        if (parent == null)
        {
            parent = GetTree().CurrentScene;
            if (parent == null)
            {
                GameLogger.Error("InventoryComponent", $"Cannot spawn inventory death loot for '{_owner.Name}': InventoryService parent and current scene are unavailable.");
                return;
            }

            GameLogger.Warning("InventoryComponent", $"[Loot] InventoryService is unavailable; spawning pickups for '{_owner.Name}' under the current scene without publishing.");
        }

        for (int i = 0; i < loot.Count; i++)
        {
            PickUpObj pickup = pickupScene.Instantiate<PickUpObj>();
            pickup.Name = $"DeathLoot_{++_nextLootPickupId}";
            pickup.Slot = loot[i].Copy();
            parent.AddChild(pickup, true);
            pickup.GlobalPosition = _owner.GlobalPosition +
                new Vector3((i % 3 - 1) * 0.5f, 0, (i / 3) * 0.5f);
            if (parent is NetworkManager world) world.PublishPickup(pickup);
        }

        ClearDroppedPlayerSlots();
        InventoryService.Instance?.Publish();
    }
    public bool Valid(int index) => Slots != null && index >= 0 && index < Slots.Count;
    public void NotifyChanged() => Changed?.Invoke();
    public bool CanAdd(Item item, int count)
    {
        if (item == null || count <= 0) return false;
        int capacity = 0;
        for (int i = FirstItemSlot; i < ItemSlotEnd; i++)
        {
            var slot = Slots[i];
            capacity += slot == null
                ? Math.Max(1, item.MaxStackSize)
                : slot.Item == item ? Math.Max(0, item.MaxStackSize - slot.ItemCount) : 0;
        }
        return capacity >= count;
    }

    public int Add(Item item, int count) => AddUnits(item, count, 0);

    internal bool SplitTo(int from, InventoryComponent target, int to)
    {
        if (from < FirstItemSlot || from >= ItemSlotEnd || to < target.FirstItemSlot || to >= target.ItemSlotEnd ||
            Slots[from] is not { ItemCount: > 1 } stack || target.Slots[to] != null) return false;
        int half = stack.ItemCount / 2;
        int collected = Math.Min(half, stack.Collected);
        target.Slots[to] = new Stack { Item = stack.Item, ItemCount = half, Collected = collected };
        stack.ItemCount -= half;
        stack.Collected -= collected;
        NotifyChanged();
        if (target != this) target.NotifyChanged();
        return true;
    }

    internal int AddCollected(Item item, int count) => AddUnits(item, count, count);

    internal int AddUnits(Item item, int count, int collected)
    {
        if (item == null || count <= 0) return count;
        Slots ??= new();
        for (int pass = 0; pass < 2; pass++)
            for (int i = FirstItemSlot; i < ItemSlotEnd && count > 0; i++)
            {
                var slot = Slots[i];
                if (pass == 0 && slot?.Item != item || pass == 1 && slot != null) continue;
                int amount = Math.Min(count, Math.Max(1, item.MaxStackSize) - (slot?.ItemCount ?? 0));
                if (amount <= 0) continue;
                Slots[i] ??= new Stack { Item = item, ItemCount = 0 };
                Slots[i].ItemCount += amount;
                int moved = Math.Min(amount, collected);
                Slots[i].Collected += moved;
                collected -= moved;
                count -= amount;
            }
        NotifyChanged();
        return count;
    }
    public bool Transfer(int from, InventoryComponent target, int to)
    {
        if (target == null || !Valid(from) || !target.Valid(to) || this == target && from == to || Slots[from] == null) return false;
        var source = Slots[from];
        var dest = target.Slots[to];
        if (dest?.Item == source.Item)
        {
            int amount = Math.Min(source.ItemCount, source.Item.MaxStackSize - dest.ItemCount);
            if (amount <= 0) return false;
            dest.ItemCount += amount;
            int moved = Math.Min(amount, source.Collected);
            dest.Collected += moved;
            source.Collected -= moved;
            source.ItemCount -= amount;
            if (source.ItemCount == 0) Slots[from] = null;
        }
        else { target.Slots[to] = source; Slots[from] = dest; }
        NotifyChanged();
        if (target != this) target.NotifyChanged();
        return true;
    }
}
