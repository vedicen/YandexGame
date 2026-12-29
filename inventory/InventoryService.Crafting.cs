using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class InventoryService
{
    private const string RecipeFolder = "res://inventory/recipes/";
    private readonly Dictionary<string, Recipe> _recipes = new();
    internal IEnumerable<Recipe> RecipesAt(CraftStation station) => _recipes.Values.Where(r => r.AvailableAt(station));
    private Item _fuel;

    private void LoadRecipes()
    {
        _fuel = GD.Load<Item>("res://inventory/items/wood.tres");
        foreach (var kind in Enum.GetValues<CraftKind>())
            LoadCategory(kind, kind.ToString().ToLowerInvariant());
    }

    private void LoadCategory(CraftKind kind, string folder)
    {
        string directory = $"{RecipeFolder}{folder}/";
        var script = GD.Load<Script>($"{RecipeFolder}{folder}_craft.gd");
        foreach (string file in ResourceLoader.ListDirectory(directory))
        {
            if (!file.EndsWith(".tres") && !file.EndsWith(".res")) continue;
            var data = GD.Load<Resource>(directory + file);
            if (data == null || script == null || data.GetScript().As<Script>() != script)
            {
                GD.PushWarning($"Неверная категория рецепта: {directory}{file}");
                continue;
            }
            var recipe = new Recipe(data.ResourcePath, kind, data.Get("result").As<Item>(),
                data.Get("result_count").AsInt32(), data.Get("ingredients").AsGodotArray<Stack>(),
                kind == CraftKind.Smelting ? data.Get("smelting_time").AsInt32() : 0);
            if (recipe.Result == null || string.IsNullOrEmpty(recipe.Result.ResourcePath) ||
                (kind == CraftKind.Smelting && recipe.SmeltingTime is < 1 or > 3600) ||
                recipe.ResultCount <= 0 || recipe.Ingredients == null || recipe.Ingredients.Count == 0 ||
                recipe.Ingredients.Any(s => s?.Item == null || s.ItemCount <= 0) ||
                recipe.Ingredients.Sum(s => (long)s.ItemCount) > int.MaxValue)
            {
                GD.PushWarning($"Некорректный рецепт: {file}");
                continue;
            }
            _recipes.Add(recipe.ResourcePath, recipe);
        }
    }

    internal enum CraftStatus { Ready, Missing, Full }
    internal record struct Requirement(Item Item, int Owned, int Needed, int Seconds = 0, int Credit = 0)
    {
        public int Logs(int amount) => (int)((Math.Max(0L, (long)amount * Seconds - Credit)
            + Furnace.SecondsPerLog - 1) / Furnace.SecondsPerLog);
        public int Total(int amount) => amount * Needed + Logs(amount);
        public int Limit => Seconds == 0 ? Owned / Needed :
            (int)Math.Min(int.MaxValue, ((long)Owned * Furnace.SecondsPerLog + Credit) /
                ((long)Needed * Furnace.SecondsPerLog + Seconds));
    }

    internal int MaxCrafts(InventoryComponent inventory, Recipe recipe, CraftStation station, out Requirement[] costs)
    {
        costs = recipe.Ingredients.GroupBy(s => s.Item)
            .Select(g => new Requirement(g.Key, CountItem(inventory, g.Key), g.Sum(s => s.ItemCount))).ToArray();
        if (station is Furnace furnace)
        {
            // Wood can be both an ingredient and fuel. Count it only once.
            int index = Array.FindIndex(costs, c => SameItem(c.Item, _fuel));
            if (index < 0)
            {
                index = costs.Length;
                Array.Resize(ref costs, index + 1);
                costs[index] = new Requirement(_fuel, CountItem(inventory, _fuel), 0);
            }
            costs[index] = costs[index] with { Seconds = recipe.SmeltingTime, Credit = furnace.State.Fuel };
            if (furnace.Occupied) return 0;
            return Math.Min(costs.Min(c => c.Limit),
                int.MaxValue / Math.Max(recipe.SmeltingTime, recipe.ResultCount));
        }
        int max = Math.Min(int.MaxValue / recipe.ResultCount, costs.Min(c => c.Limit));
        // A larger order can free another slot. Capacity only decreases as we
        // reduce the order, so skip directly to the new upper bound.
        while (max > 0)
        {
            long capacity = OutputSpace(inventory, recipe.Result, costs, max) / recipe.ResultCount;
            if (capacity >= max) return max;
            max = (int)capacity;
        }
        return 0;
    }

    internal static CraftStatus CheckCraft(InventoryComponent inventory, Recipe recipe, Requirement[] costs, int amount)
    {
        if (amount <= 0 || amount > int.MaxValue / recipe.ResultCount ||
            costs.Any(c => amount > c.Limit)) return CraftStatus.Missing;
        if (recipe.Kind == CraftKind.Smelting) return CraftStatus.Ready;
        return OutputSpace(inventory, recipe.Result, costs, amount) >= recipe.ResultCount * amount
            ? CraftStatus.Ready : CraftStatus.Full;
    }

    private static long OutputSpace(InventoryComponent inventory, Item result, Requirement[] costs, int amount)
    {
        // Simulate RemoveItems in slot order: a consumed stack can free the last slot.
        var remaining = costs.ToDictionary(c => c.Item.ResourcePath, c => c.Needed * amount);
        int limit = Math.Max(1, result.MaxStackSize);
        long space = 0;
        for (int i = inventory.FirstItemSlot; i < inventory.ItemSlotEnd; i++)
        {
            Stack slot = inventory.Slots[i];
            int left = slot?.ItemCount ?? 0;
            if (slot?.Item != null && remaining.TryGetValue(slot.Item.ResourcePath, out int needed))
            {
                int used = Math.Min(needed, left);
                left -= used;
                remaining[slot.Item.ResourcePath] -= used;
            }
            if (slot == null || left == 0) space += limit;
            else if (slot.Item == result) space += Math.Max(0, limit - left);
        }
        return space;
    }

    private void Craft(Player player, string path, int amount, string stationPath, bool collect)
    {
        CraftStation station = null;
        if (!string.IsNullOrEmpty(stationPath))
        {
            station = GetNodeOrNull<CraftStation>(stationPath);
            if (station == null || station.IsQueuedForDeletion() ||
                station.GetParent() != GetParent<NetworkManager>().BuildingsContainer || !Near(player, station)) return;
        }
        var inventory = player.Inventory;
        if (!_recipes.TryGetValue(path, out var recipe) || !recipe.AvailableAt(station)) return;
        ExecuteCraft(inventory, recipe, amount, station, collect);
    }

    internal void ExecuteCraft(InventoryComponent inventory, Recipe recipe, int amount, CraftStation station, bool collect)
    {
        if (!IsServer || !recipe.AvailableAt(station)) return;
        if (collect)
        {
            if (station is not Furnace oven || oven.Available <= 0 || oven.State.Recipe != recipe.ResourcePath) return;
            int output = oven.Available * recipe.ResultCount;
            if (!inventory.CanAdd(recipe.Result, output)) return;
            oven.CollectReady();
            inventory.Add(recipe.Result, output);
            Publish();
            return;
        }
        if (amount <= 0 || amount > MaxCrafts(inventory, recipe, station, out var costs) ||
            CheckCraft(inventory, recipe, costs, amount) != CraftStatus.Ready) return;
        foreach (var cost in costs)
            RemoveItems(inventory, cost.Item, cost.Total(amount));
        if (station is Furnace furnace)
        {
            furnace.StartOrder(recipe, amount, costs.Sum(c => c.Logs(amount)));
            inventory.NotifyChanged();
        }
        else inventory.Add(recipe.Result, recipe.ResultCount * amount);
        Publish();
    }
}
