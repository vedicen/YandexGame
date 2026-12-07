using Godot;
using System.Collections.Generic;

public partial class NPC : AnimatedEnemy
{
    [Export] public Godot.Collections.Array<string> TradeItemPaths { get; set; } = new();

    public bool IsTrading { get; private set; }
    public TradingStand ActiveTradingStand { get; private set; }
    public Player TradingPlayer { get; private set; }

    public Godot.Collections.Array<Godot.Collections.Dictionary> GetTradeCatalog()
    {
        var catalog = new Godot.Collections.Array<Godot.Collections.Dictionary>();
        var addedPaths = new HashSet<string>();
        foreach (string itemPath in TradeItemPaths)
        {
            if (string.IsNullOrWhiteSpace(itemPath) || !addedPaths.Add(itemPath))
            {
                GameLogger.Warning("NPC", $"NPC '{Name}' has an empty or duplicate trade item path '{itemPath}'.");
                continue;
            }

            if (!TradeItemDatabase.TryGet(itemPath, out TradeItemRecord entry))
            {
                GameLogger.Error("NPC", $"NPC '{Name}' references unknown trade item path '{itemPath}'.");
                continue;
            }

            catalog.Add(new Godot.Collections.Dictionary
            {
                ["item_path"] = entry.ItemPath,
                ["name"] = entry.Item.DisplayName,
                ["description"] = entry.Item.Description,
                ["price"] = entry.Price
            });
        }

        return catalog;
    }

    public bool SellsItem(string itemPath) => TradeItemPaths.Contains(itemPath);

    public bool BeginTrading(TradingStand stand, Player player)
    {
        if (IsTrading || stand == null || player == null)
            return false;

        ActiveTradingStand = stand;
        TradingPlayer = player;
        IsTrading = true;
        return true;
    }

    public void EndTrading(TradingStand stand, Player player)
    {
        if (!IsTrading || ActiveTradingStand != stand || TradingPlayer != player)
            return;

        ActiveTradingStand = null;
        TradingPlayer = null;
        IsTrading = false;
    }
}
