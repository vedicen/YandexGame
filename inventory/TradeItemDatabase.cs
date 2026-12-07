using Godot;
using System.Collections.Generic;
using System.Text.Json;

public sealed class TradeItemRecord
{
    public string ItemPath { get; set; } = "";
    public int Price { get; set; }
    public Item Item { get; set; }
}

public static class TradeItemDatabase
{
    private const string DatabasePath = "res://inventory/items/trade_items.json";
    private static Dictionary<string, TradeItemRecord> _records;

    public static bool TryGet(string itemPath, out TradeItemRecord record)
    {
        LoadIfNeeded();
        return _records.TryGetValue(itemPath ?? string.Empty, out record);
    }

    private static void LoadIfNeeded()
    {
        if (_records != null)
            return;

        _records = new Dictionary<string, TradeItemRecord>(System.StringComparer.Ordinal);
        using var file = FileAccess.Open(DatabasePath, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            GameLogger.Error("TradeItemDatabase", $"Could not open trade database '{DatabasePath}': {FileAccess.GetOpenError()}.");
            return;
        }

        List<TradeItemRecord> entries = JsonSerializer.Deserialize<List<TradeItemRecord>>(file.GetAsText());
        if (entries == null)
        {
            GameLogger.Error("TradeItemDatabase", $"Trade database '{DatabasePath}' is empty or invalid.");
            return;
        }

        foreach (TradeItemRecord entry in entries)
        {
            if (entry.Price <= 0 || string.IsNullOrWhiteSpace(entry.ItemPath))
            {
                GameLogger.Error("TradeItemDatabase", $"Invalid trade database entry for resource path '{entry.ItemPath}'.");
                continue;
            }

            if (_records.ContainsKey(entry.ItemPath))
            {
                GameLogger.Error("TradeItemDatabase", $"Duplicate item path '{entry.ItemPath}' in trade database.");
                continue;
            }

            entry.Item = GD.Load<Item>(entry.ItemPath);
            if (entry.Item == null)
            {
                GameLogger.Error("TradeItemDatabase", $"Could not load trade item '{entry.ItemPath}'.");
                continue;
            }

            _records.Add(entry.ItemPath, entry);
        }
    }
}
