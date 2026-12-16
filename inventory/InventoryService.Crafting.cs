using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class InventoryService
{
    private const string RecipeFolder = "res://inventory/recipes/";
    private readonly Dictionary<string, Recipe> _recipes = new();
    internal IEnumerable<Recipe> Recipes => _recipes.Values;

    private void LoadRecipes()
    {
        foreach (string file in ResourceLoader.ListDirectory(RecipeFolder))
        {
            if (!file.EndsWith(".tres") && !file.EndsWith(".res")) continue;
            var recipe = ResourceLoader.Load(RecipeFolder + file) as Recipe;
            if (recipe?.Result == null || string.IsNullOrEmpty(recipe.Result.ResourcePath) ||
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
    internal record struct Requirement(Item Item, int Owned, int Needed);

    internal static int MaxCrafts(InventoryComponent inventory, Recipe recipe, out Requirement[] costs)
    {
        costs = recipe.Ingredients.GroupBy(s => s.Item)
            .Select(g => new Requirement(g.Key, CountItem(inventory, g.Key), g.Sum(s => s.ItemCount))).ToArray();
        int max = Math.Min(int.MaxValue / recipe.ResultCount, costs.Min(c => c.Owned / c.Needed));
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
            costs.Any(c => amount > c.Owned / c.Needed)) return CraftStatus.Missing;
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

    private void Craft(InventoryComponent inventory, string path, int amount)
    {
        if (!_recipes.TryGetValue(path, out var recipe) || amount <= 0 ||
            amount > MaxCrafts(inventory, recipe, out var costs) ||
            CheckCraft(inventory, recipe, costs, amount) != CraftStatus.Ready) return;
        foreach (var cost in costs)
            RemoveItems(inventory, cost.Item, cost.Needed * amount);
        inventory.Add(recipe.Result, recipe.ResultCount * amount);
        Publish();
    }
}
