using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

// One server-owned service at a stable scene path. Clients send intent, never item data.
public partial class InventoryService : Node
{
    public static InventoryService Instance { get; private set; }
    public int Revision { get; private set; }
    private int _nextDrop;
    private Snapshot _pending;
    private readonly Dictionary<int, string> _sessions = new();
    private readonly Dictionary<int, int> _money = new();
    private readonly Dictionary<int, TradeOffer> _tradeOffers = new();
    private readonly Dictionary<int, string> _tradeSessions = new();
    private bool HasActiveMultiplayerPeer =>
        Multiplayer.HasMultiplayerPeer() &&
        Multiplayer.MultiplayerPeer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected;
    public bool IsServer => !Multiplayer.HasMultiplayerPeer() ||
        (HasActiveMultiplayerPeer && Multiplayer.IsServer());
    private sealed class TradeOffer
    {
        public string StandPath { get; set; }
        public List<string> ItemPaths { get; set; } = new();
        public int Price { get; set; }
    }

    public class SlotData { public string Item { get; set; } public int Count { get; set; } }
    public class InventoryData { public string Path { get; set; } public List<SlotData> Slots { get; set; } = new(); }
    public class Snapshot
    {
        public int Revision { get; set; }
        public List<InventoryData> Inventories { get; set; } = new();
        public Dictionary<string, WorldSaveStore.FurnaceData> Furnaces { get; set; } = new();
        public Dictionary<int, string> Sessions { get; set; } = new();
        public Dictionary<int, float> Health { get; set; } = new();
        public Dictionary<int, int> Money { get; set; } = new();
    }
    public override void _EnterTree() { Instance = this; SetMultiplayerAuthority(1); }
    public override void _ExitTree()
    {
        Multiplayer.PeerDisconnected -= Disconnected;
        if (Instance == this) Instance = null;
    }
    public override void _Ready()
    {
        LoadRecipes();
        Multiplayer.PeerDisconnected += Disconnected;
    }
    private void Disconnected(long id)
    {
        if (!IsServer) return;
        _sessions.Remove((int)id);
        _money.Remove((int)id);
        _tradeOffers.Remove((int)id);
        EndTradeForPeer((int)id);
        Callable.From(() => Publish()).CallDeferred();
    }
    public void Send(string action, Player player, string source = "", int from = -1, string target = "", int to = -1, int revision = -1)
    {
        revision = revision < 0 ? Revision : revision;
        if (IsServer) Execute(action, player, source, from, target, to, revision);
        else RpcId(1, nameof(Request), action, source, from, target, to, revision);
    }
    public void RequestSnapshot()
    {
        if (IsServer) Publish(); else RpcId(1, nameof(Request), "sync", "", -1, "", -1, Revision);
    }

    public void SendSnapshotToPeer(long peerId)
    {
        if (!IsServer || !Multiplayer.HasMultiplayerPeer()) return;
        Snapshot snapshot = CreateSnapshot();
        RpcId(peerId, nameof(Receive), JsonSerializer.Serialize(snapshot));
    }

    public void RequestBuild(Player player, Blueprint recipe, Vector3 position, float rotationY)
    {
        GameLogger.Info("InventoryService", $"[BuildDebug][Service] request received locally; server={IsServer}, " +
            $"player={player?.Name ?? "<null>"}, recipe={recipe?.DisplayName ?? "<null>"}, " +
            $"position={position}, rotationY={rotationY}.");
        if (recipe == null || player == null)
        {
            GameLogger.Warning("InventoryService", "[BuildDebug][Service] Build request ignored: player or recipe is null.");
            return;
        }
        if (IsServer)
            ProcessBuild(player, recipe.ResourcePath, position, rotationY);
        else
            RpcId(1, nameof(RequestBuildRpc), recipe.ResourcePath, position, rotationY);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestBuildRpc(string recipePath, Vector3 position, float rotationY)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        Player player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        if (player != null) ProcessBuild(player, recipePath, position, rotationY);
    }

    private void ProcessBuild(Player player, string recipePath, Vector3 position, float rotationY)
    {
        GameLogger.Info("InventoryService", $"[BuildDebug][Service] processing; server={IsServer}, player={player?.Name ?? "<null>"}, " +
            $"recipePath={recipePath}, playerPosition={player?.GlobalPosition}, buildPosition={position}.");
        if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree() ||
            player.AwaitingRespawn || player.Equipment?.EquippedHandItem is not Hammer hammer ||
            player.GlobalPosition.DistanceTo(position) > 6.0f ||
            !float.IsFinite(rotationY))
        {
            GameLogger.Warning("InventoryService", "[BuildDebug][Service] Build request rejected: invalid player, hammer, distance, or rotation.");
            return;
        }

        Blueprint recipe = hammer.Blueprints?.FirstOrDefault(item =>
            item != null && item.ResourcePath == recipePath);
        if (recipe?.BuildingScene == null || recipe.Costs == null || player.Inventory?.Slots == null)
        {
            GameLogger.Warning("InventoryService", "[BuildDebug][Service] Build request rejected: recipe, costs, or inventory is missing.");
            return;
        }

        TryBuild(player, recipe, position, rotationY);
    }

    internal bool TryBuild(AnimatedEntity player, Blueprint recipe, Vector3 position, float rotationY)
    {
        if (!IsServer || player.EquippedHandItem is not Hammer hammer ||
            !hammer.Blueprints.Contains(recipe) ||
            player.GlobalPosition.DistanceTo(position) > (player is Player ? 6f : 2.6f))
            return false;
        var requiredItems = new Dictionary<Item, int>();
        foreach (Stack cost in recipe.Costs)
        {
            if (cost?.Item == null || cost.ItemCount <= 0) return false;
            Item existingItem = requiredItems.Keys.FirstOrDefault(item => SameItem(item, cost.Item));
            requiredItems[existingItem ?? cost.Item] =
                requiredItems.GetValueOrDefault(existingItem ?? cost.Item) + cost.ItemCount;
        }
        if (requiredItems.Any(pair => CountItem(player.Inventory, pair.Key) < pair.Value))
        {
            GameLogger.Warning("InventoryService", "[BuildDebug][Service] Build request rejected: player lacks required materials.");
            return false;
        }

        NetworkManager manager = GetParent() as NetworkManager;
        if (manager == null || !manager.SpawnOwnedBuilding(recipe.BuildingScene, position, rotationY, player.Race))
        {
            GameLogger.Error("InventoryService", $"[BuildDebug][Service] Failed to spawn '{recipe.DisplayName}'; manager={manager != null}.");
            return false;
        }

        foreach (var cost in requiredItems)
            RemoveItems(player.Inventory, cost.Key, cost.Value);
        player.Inventory.NotifyChanged();
        Publish();
        GameLogger.Info("InventoryService", $"[BuildDebug][Service] built '{recipe.DisplayName}' and spent materials; inventory published.");
        return true;
    }

    internal int MoveGoods(InventoryComponent from, InventoryComponent to, Item item, int requested)
    {
        if (!IsServer || from == to || requested <= 0) return 0;
        int count = Math.Min(CountItem(from, item), requested);
        if (count == 0) return 0;
        count -= to.Add(item, count);
        if (count == 0) return 0;
        RemoveItems(from, item, count);
        from.NotifyChanged();
        Publish();
        return count;
    }

    internal static bool TryUseConsumable(AnimatedEntity actor, int index)
    {
        var inventory = actor.Inventory;
        if (!actor.Multiplayer.IsServer() || inventory == null || index < inventory.FirstItemSlot ||
            index >= inventory.ItemSlotEnd || inventory.Slots[index] is not { Item: UsableItem item, ItemCount: > 0 } stack ||
            !item.Use(actor)) return false;
        if (--stack.ItemCount == 0) inventory.Slots[index] = null;
        else stack.Collected = Math.Min(stack.Collected, stack.ItemCount);
        inventory.NotifyChanged();
        return true;
    }

    internal static int CountItem(InventoryComponent inventory, Item item)
    {
        int count = 0;
        if (inventory?.Slots == null) return count;
        for (int i = inventory.FirstItemSlot; i < inventory.ItemSlotEnd; i++)
        {
            Stack stack = inventory.Slots[i];
            if (stack?.Item != null && SameItem(stack.Item, item)) count += stack.ItemCount;
        }
        return count;
    }

    private static void RemoveItems(InventoryComponent inventory, Item item, int count)
    {
        for (int i = inventory.FirstItemSlot; i < inventory.ItemSlotEnd && count > 0; i++)
        {
            Stack stack = inventory.Slots[i];
            if (stack?.Item == null || !SameItem(stack.Item, item)) continue;
            int used = System.Math.Min(count, stack.ItemCount);
            stack.ItemCount -= used;
            count -= used;
            if (stack.ItemCount <= 0) inventory.Slots[i] = null;
        }
    }

    private static bool SameItem(Item left, Item right) => left == right ||
        (!string.IsNullOrEmpty(left?.ResourcePath) && left.ResourcePath == right?.ResourcePath);

    public void RequestTradeOffer(Player player, TradingStand stand, string itemPaths, int price)
    {
        if (IsServer) ProcessTradeOffer(player, stand, itemPaths, price);
        else RpcId(1, nameof(RequestTradeOfferRpc), stand.GetPath().ToString(), itemPaths, price);
    }

    public void BeginTradeSession(Player player, TradingStand stand)
    {
        if (IsServer) ProcessBeginTrade(player, stand);
        else RpcId(1, nameof(BeginTradeSessionRpc), stand.GetPath().ToString());
    }

    public void EndTradeSession(Player player, TradingStand stand)
    {
        if (IsServer) ProcessEndTrade(player, stand);
        else RpcId(1, nameof(EndTradeSessionRpc), stand.GetPath().ToString());
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void BeginTradeSessionRpc(string standPath)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        var player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        if (player != null) ProcessBeginTrade(player, GetNodeOrNull<TradingStand>(standPath));
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void EndTradeSessionRpc(string standPath)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        var player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        if (player != null) ProcessEndTrade(player, GetNodeOrNull<TradingStand>(standPath));
    }

    private void ProcessBeginTrade(Player player, TradingStand stand)
    {
        if (!GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(stand) ||
            !GodotObject.IsInstanceValid(stand.npc_owner) || !Near(player, stand))
            return;

        int peer = player.GetMultiplayerAuthority();
        string standPath = stand.GetPath().ToString();
        if (_tradeSessions.TryGetValue(peer, out string currentStand) && currentStand == standPath)
            return;
        if (stand.npc_owner.IsTrading)
        {
            if (stand.npc_owner.TradingPlayer == player && stand.npc_owner.ActiveTradingStand == stand)
            {
                _tradeSessions[peer] = standPath;
                return;
            }
            if (stand.npc_owner.TradingPlayer != player)
                DeliverTradeResult(peer, player, "MERCHANT_BUSY", true);
            return;
        }
        if (stand.npc_owner.BeginTrading(stand, player))
            _tradeSessions[peer] = standPath;
    }

    private void ProcessEndTrade(Player player, TradingStand stand)
    {
        if (!GodotObject.IsInstanceValid(player))
            return;
        int peer = player.GetMultiplayerAuthority();
        if (_tradeSessions.TryGetValue(peer, out string standPath) &&
            (stand == null || standPath == stand.GetPath().ToString()))
        {
            if (GodotObject.IsInstanceValid(stand))
                ReturnTradeItems(player, stand);
            _tradeSessions.Remove(peer);
            _tradeOffers.Remove(peer);
            if (GodotObject.IsInstanceValid(stand) && GodotObject.IsInstanceValid(stand.npc_owner))
                stand.npc_owner.EndTrading(stand, player);
            Publish();
        }
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveTradeClosed(int peer, string standPath)
    {
        Player player = GetParent().GetNodeOrNull<Player>($"Players/{peer}");
        TradingStand stand = GetNodeOrNull<TradingStand>(standPath);
        player?.CloseTradingFromServer(stand);
    }

    private void EndTradeForPeer(int peer)
    {
        if (!_tradeSessions.TryGetValue(peer, out string standPath))
            return;
        _tradeSessions.Remove(peer);
        var stand = GetNodeOrNull<TradingStand>(standPath);
        var player = GetParent().GetNodeOrNull<Player>($"Players/{peer}");
        if (GodotObject.IsInstanceValid(stand) && GodotObject.IsInstanceValid(player))
            ReturnTradeItems(player, stand);
        var tradingPlayer = GodotObject.IsInstanceValid(stand?.npc_owner)
            ? stand.npc_owner.TradingPlayer
            : null;
        if (tradingPlayer?.GetMultiplayerAuthority() == peer)
            stand.npc_owner.EndTrading(stand, tradingPlayer);
    }

    public void RequestTradePurchase(Player player, TradingStand stand, string itemPaths, int price, bool accepted)
    {
        if (IsServer) ProcessTradePurchase(player, stand, itemPaths, price, accepted);
        else RpcId(1, nameof(RequestTradePurchaseRpc), stand.GetPath().ToString(), itemPaths, price, accepted);
    }

    public void RequestTradeBuy(Player player, TradingStand stand, string itemPath)
    {
        if (IsServer) ProcessTradeBuy(player, stand, itemPath);
        else RpcId(1, nameof(RequestTradeBuyRpc), stand.GetPath().ToString(), itemPath);
    }

    public void RequestTradeSale(Player player, TradingStand stand)
    {
        if (IsServer) ProcessTradeSale(player, stand);
        else RpcId(1, nameof(RequestTradeSaleRpc), stand.GetPath().ToString());
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestTradeBuyRpc(string standPath, string itemPath)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        var player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        if (player != null) ProcessTradeBuy(player, GetNodeOrNull<TradingStand>(standPath), itemPath);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestTradeSaleRpc(string standPath)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        var player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        if (player != null) ProcessTradeSale(player, GetNodeOrNull<TradingStand>(standPath));
    }

    private void ProcessTradeBuy(Player player, TradingStand stand, string itemPath)
    {
        if (!CanTrade(player, stand) || !stand.npc_owner.SellsItem(itemPath) ||
            !TradeItemDatabase.TryGet(itemPath, out TradeItemRecord item)) return;

        int peer = player.GetMultiplayerAuthority();
        int balance = GetMoney(player);
        if (balance < item.Price || !player.Inventory.CanAdd(item.Item, 1) ||
            player.Inventory.Add(item.Item, 1) != 0) return;

        _money[peer] = balance - item.Price;
        Publish();
    }

    private void ProcessTradeSale(Player player, TradingStand stand)
    {
        if (!CanTrade(player, stand) || stand.SaleStorage?.Slots == null) return;
        long total = 0;
        foreach (Stack stack in stand.SaleStorage.Slots)
        {
            if (stack == null) continue;
            if (stack.Item == null || stack.Item.SalePrice <= 0 || stack.ItemCount <= 0) return;
            total += (long)stack.Item.SalePrice * stack.ItemCount;
            if (total > int.MaxValue) return;
        }
        if (total <= 0) return;

        int peer = player.GetMultiplayerAuthority();
        int balance = GetMoney(player);
        if ((long)balance + total > int.MaxValue) return;
        foreach (int index in System.Linq.Enumerable.Range(0, stand.SaleStorage.Slots.Count))
            stand.SaleStorage.Slots[index] = null;
        stand.SaleStorage.NotifyChanged();
        _money[peer] = balance + (int)total;
        Publish();
    }

    private void ReturnTradeItems(Player player, TradingStand stand)
    {
        if (stand.SaleStorage?.Slots == null || player?.Inventory?.Slots == null) return;
        bool changed = false;
        for (int i = 0; i < stand.SaleStorage.Slots.Count; i++)
        {
            Stack stack = stand.SaleStorage.Slots[i];
            if (stack?.Item == null || stack.ItemCount <= 0) continue;
            int remaining = player.Inventory.Add(stack.Item, stack.ItemCount);
            if (remaining == 0)
            {
                stand.SaleStorage.Slots[i] = null;
                changed = true;
                continue;
            }
            stack.ItemCount = remaining;
            changed = true;
            var pickup = GD.Load<PackedScene>("res://entity/interact/PickUp_obj.tscn").Instantiate<PickUpObj>();
            pickup.Name = $"TradeReturn_{++_nextDrop}";
            pickup.Slot = new Stack { Item = stack.Item, ItemCount = remaining };
            GetParent().AddChild(pickup);
            pickup.GlobalPosition = player.GlobalPosition - player.GlobalBasis.Z * 1.2f;
            GetParent<NetworkManager>()?.PublishPickup(pickup);
            stand.SaleStorage.Slots[i] = null;
        }
        if (changed) stand.SaleStorage.NotifyChanged();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestTradeOfferRpc(string standPath, string itemPaths, int price)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        var player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        var stand = GetNodeOrNull<TradingStand>(standPath);
        if (player != null) ProcessTradeOffer(player, stand, itemPaths, price);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestTradePurchaseRpc(string standPath, string itemPaths, int price, bool accepted)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        var player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        var stand = GetNodeOrNull<TradingStand>(standPath);
        if (player != null) ProcessTradePurchase(player, stand, itemPaths, price, accepted);
    }

    private bool CanTrade(Player player, TradingStand stand)
    {
        return GodotObject.IsInstanceValid(player) &&
            GodotObject.IsInstanceValid(stand) &&
            GodotObject.IsInstanceValid(stand.npc_owner) &&
            Near(player, stand) &&
            _tradeSessions.TryGetValue(player.GetMultiplayerAuthority(), out string sessionPath) &&
            sessionPath == stand.GetPath().ToString() &&
            stand.npc_owner.IsTrading &&
            stand.npc_owner.ActiveTradingStand == stand &&
            stand.npc_owner.TradingPlayer == player;
    }

    private void ProcessTradeOffer(Player player, TradingStand stand, string itemPathsText, int price)
    {
        int peer = player.GetMultiplayerAuthority();
        List<string> itemPaths = ParseTradeItemPaths(itemPathsText);
        if (itemPaths.Count == 0 || !CanTrade(player, stand) || price <= 0)
        {
            _tradeOffers.Remove(peer);
            DeliverTradeResult(peer, player, "OFFER_INVALID", false);
            return;
        }

        List<TradeItemRecord> items = new();
        long baseTotal = 0;
        bool valid = true;
        foreach (string itemPath in itemPaths)
        {
            if (!itemPath.StartsWith("res://", StringComparison.Ordinal) ||
                !stand.npc_owner.SellsItem(itemPath) ||
                !TradeItemDatabase.TryGet(itemPath, out TradeItemRecord item))
            {
                valid = false;
                break;
            }
            items.Add(item);
            baseTotal += item.Price;
        }
        if (!valid || (long)price * 10 < baseTotal * 3)
        {
            _tradeOffers.Remove(peer);
            DeliverTradeResult(peer, player, "OFFER_INVALID", false);
            return;
        }

        _tradeOffers[peer] = new TradeOffer
        {
            StandPath = stand.GetPath().ToString(),
            ItemPaths = itemPaths,
            Price = price
        };
        string itemNames = string.Join(", ", items.Select(item => item.Item.DisplayName));
        DeliverTradeOffer(peer, player, itemPathsText, price, itemNames);
    }

    private void ProcessTradePurchase(Player player, TradingStand stand, string itemPathsText, int price, bool accepted)
    {
        int peer = player.GetMultiplayerAuthority();
        List<string> itemPaths = ParseTradeItemPaths(itemPathsText);
        if (!_tradeOffers.TryGetValue(peer, out TradeOffer offer) ||
            offer.StandPath != stand?.GetPath().ToString() ||
            !offer.ItemPaths.SequenceEqual(itemPaths) || offer.Price != price)
        {
            DeliverTradeResult(peer, player, "OFFER_EXPIRED", false);
            return;
        }

        _tradeOffers.Remove(peer);
        if (!accepted)
        {
            DeliverTradeResult(peer, player, "PURCHASE_DECLINED", true);
            return;
        }

        if (!CanTrade(player, stand) ||
            !TryGetValidTradeItems(stand, itemPaths, price, out List<TradeItemRecord> items))
        {
            DeliverTradeResult(peer, player, "PURCHASE_FAILED", false);
            return;
        }

        int balance = GetMoney(player);
        if (balance < price)
        {
            DeliverTradeResult(peer, player, "NOT_ENOUGH_MONEY", false);
            return;
        }
        if (!CanAddTradeItems(player.Inventory, items))
        {
            DeliverTradeResult(peer, player, "NO_ROOM", false);
            return;
        }

        foreach (IGrouping<string, TradeItemRecord> group in items.GroupBy(item => item.Item.ResourcePath))
        {
            TradeItemRecord item = group.First();
            player.Inventory.Add(item.Item, group.Count());
        }

        _money[peer] = balance - price;
        Publish();
        DeliverTradeResult(peer, player, "PURCHASED", true);
    }

    private static List<string> ParseTradeItemPaths(string value) => (value ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToList();

    private static bool TryGetValidTradeItems(
        TradingStand stand,
        List<string> itemPaths,
        int totalPrice,
        out List<TradeItemRecord> items)
    {
        items = new();
        if (itemPaths.Count == 0 || totalPrice <= 0) return false;
        long baseTotal = 0;
        foreach (string itemPath in itemPaths)
        {
            if (!itemPath.StartsWith("res://", StringComparison.Ordinal) ||
                !stand.npc_owner.SellsItem(itemPath) ||
                !TradeItemDatabase.TryGet(itemPath, out TradeItemRecord item))
                return false;
            items.Add(item);
            baseTotal += item.Price;
        }
        return (long)totalPrice * 10 >= baseTotal * 3;
    }

    private static bool CanAddTradeItems(InventoryComponent inventory, List<TradeItemRecord> items)
    {
        if (inventory?.Slots == null) return false;
        int emptySlots = 0;
        for (int i = inventory.FirstItemSlot; i < inventory.ItemSlotEnd; i++)
            if (inventory.Slots[i] == null) emptySlots++;

        foreach (IGrouping<string, TradeItemRecord> group in items.GroupBy(item => item.Item.ResourcePath))
        {
            TradeItemRecord item = group.First();
            int remaining = group.Count();
            for (int i = inventory.FirstItemSlot; i < inventory.ItemSlotEnd && remaining > 0; i++)
            {
                Stack stack = inventory.Slots[i];
                if (stack?.Item == item.Item)
                    remaining -= Math.Min(remaining, Math.Max(0, item.Item.MaxStackSize - stack.ItemCount));
            }
            int neededSlots = (remaining + Math.Max(1, item.Item.MaxStackSize) - 1) / Math.Max(1, item.Item.MaxStackSize);
            if (neededSlots > emptySlots) return false;
            emptySlots -= neededSlots;
        }
        return true;
    }

    private int GetMoney(Player player)
    {
        int peer = player.GetMultiplayerAuthority();
        if (!_money.TryGetValue(peer, out int balance))
            _money[peer] = balance = Math.Max(0, player.StartingMoney);
        return balance;
    }

    public void RestorePlayerMoney(int peerId, int amount)
    {
        if (!IsServer)
            return;

        _money[peerId] = Math.Max(0, amount);
    }

    private void DeliverTradeOffer(int peer, Player player, string itemPaths, int price, string itemNames)
    {
        if (!HasActiveMultiplayerPeer || peer == Multiplayer.GetUniqueId())
            player.ShowTradeOffer(itemPaths, price, itemNames);
        else
            RpcId(peer, nameof(ReceiveTradeOffer), peer, itemPaths, price, itemNames);
    }

    private void DeliverTradeResult(int peer, Player player, string message, bool closeOffer)
    {
        if (!HasActiveMultiplayerPeer || peer == Multiplayer.GetUniqueId())
            player.ShowTradeResult(message, closeOffer);
        else
            RpcId(peer, nameof(ReceiveTradeResult), peer, message, closeOffer);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveTradeOffer(int peer, string itemPaths, int price, string itemNames)
    {
        GetParent().GetNodeOrNull<Player>($"Players/{peer}")?.ShowTradeOffer(itemPaths, price, itemNames);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveTradeResult(int peer, string message, bool closeOffer)
    {
        GetParent().GetNodeOrNull<Player>($"Players/{peer}")?.ShowTradeResult(message, closeOffer);
    }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void Request(string action, string source, int from, string target, int to, int revision)
    {
        if (!IsServer) return;
        int sender = Multiplayer.GetRemoteSenderId();
        var player = GetParent().GetNodeOrNull<Player>($"Players/{sender}");
        if (player != null) Execute(action, player, source, from, target, to, revision);
    }
    private bool Near(Player player, Node3D obj) => GodotObject.IsInstanceValid(obj) && player.GlobalPosition.DistanceTo(obj.GlobalPosition) <= 3.5f;

    public bool PickupForEntity(AnimatedEntity entity, PickUpObj pickup)
    {
        if (!IsServer || !GodotObject.IsInstanceValid(entity) || !entity.IsInsideTree() ||
            !GodotObject.IsInstanceValid(pickup) || !pickup.IsInsideTree() ||
            pickup.IsQueuedForDeletion() || pickup.Slot?.Item == null ||
            entity.Inventory == null ||
            entity.GlobalPosition.DistanceTo(pickup.GlobalPosition) > 3.5f)
            return false;

        Item item = pickup.Slot.Item;
        if (item is Weapon weapon)
        {
            if (entity is AnimatedEnemy enemy)
            {
                EnemyInventoryManager manager = enemy.InventoryManager;
                if (manager == null)
                {
                    GameLogger.Error("InventoryService", $"InventoryService: '{enemy.Name}' has no EnemyInventoryManager.");
                    return false;
                }

                if (!manager.TryHandleWeaponPickup(pickup))
                    return false;
            }
            else
            {
                if (!entity.IsWeaponUpgrade(weapon) || !entity.Inventory.CanAdd(item, 1))
                    return false;

                if (entity.Inventory.AddCollected(item, 1) != 0)
                    return false;

                int weaponSlot = -1;
                for (int i = entity.Inventory.FirstItemSlot; i < entity.Inventory.ItemSlotEnd; i++)
                    if (entity.Inventory.Slots[i]?.Item == item)
                    {
                        weaponSlot = i;
                        break;
                    }

                if (weaponSlot < 0 || !entity.TryEquipWeaponFromInventory(weaponSlot))
                {
                    if (weaponSlot >= 0)
                    {
                        entity.Inventory.Slots[weaponSlot] = null;
                        entity.Inventory.NotifyChanged();
                    }
                    GameLogger.Error("InventoryService", $"InventoryService: failed to equip picked-up weapon '{item.DisplayName}' for '{entity.Name}'.");
                    return false;
                }

                pickup.Slot.ItemCount--;
            }
        }
        else
        {
            int previousCount = pickup.Slot.ItemCount;
            pickup.Slot.ItemCount = entity.Inventory.AddCollected(item, previousCount);
            if (pickup.Slot.ItemCount == previousCount)
                return false;

            if (item is WeaponProjectile && entity is not AnimatedEnemy)
                entity.TryAutoEquipRangedWeaponWithAmmo();
        }

        if (pickup.Slot.ItemCount <= 0)
        {
            GetParent<NetworkManager>()?.RemovePickup(pickup);
            pickup.GetParent().RemoveChild(pickup);
            pickup.QueueFree();
        }
        else GetParent<NetworkManager>()?.RefreshPickup(pickup);

        Publish();
        return true;
    }

    public bool LootChestForEntity(AnimatedEntity entity, Chest chest)
    {
        if (!IsServer || !GodotObject.IsInstanceValid(entity) || !entity.IsInsideTree() ||
            !GodotObject.IsInstanceValid(chest) || !chest.IsInsideTree() ||
            chest.IsQueuedForDeletion() || chest.Inventory?.Slots == null ||
            entity.Inventory == null ||
            entity.GlobalPosition.DistanceTo(chest.GlobalPosition) > 3.5f)
            return false;

        TaskData task = chest.Task;
        if (task?.Type != TaskData.TaskTypes.Loot ||
            task.State != TaskData.TaskStates.InProgress ||
            !ReferenceEquals(chest.CurrentTaskOwner, entity) ||
            task.RequiredRace != TaskData.Races.None &&
                (entity.Race == TaskData.Races.None || task.RequiredRace == entity.Race))
            return false;

        bool changed = false;
        for (int i = 0; i < chest.Inventory.Slots.Count; i++)
        {
            Stack stack = chest.Inventory.Slots[i];
            if (stack?.Item == null || stack.ItemCount <= 0)
                continue;

            int previousCount = stack.ItemCount;
            int remainingCount = entity.Inventory.AddCollected(stack.Item, previousCount);
            if (remainingCount == previousCount)
                continue;

            stack.ItemCount = remainingCount;
            if (remainingCount == 0)
                chest.Inventory.Slots[i] = null;
            changed = true;
        }

        if (!changed)
            return false;

        chest.Inventory.NotifyChanged();
        Publish();
        return true;
    }

    private InventoryComponent Resolve(Player player, string path)
    {
        if (path == player.Inventory.GetPath().ToString()) return player.Inventory;
        if (_tradeSessions.TryGetValue(player.GetMultiplayerAuthority(), out var tradeStandPath))
        {
            var stand = GetNodeOrNull<TradingStand>(tradeStandPath);
            if (stand != null && Near(player, stand) && path == stand.SaleStorage?.GetPath().ToString())
                return stand.SaleStorage;
        }
        if (_sessions.TryGetValue(player.GetMultiplayerAuthority(), out var chestPath))
        {
            var chest = GetNodeOrNull<Chest>(chestPath);
            if (chest != null && Near(player, chest) && path == chest.Inventory.GetPath().ToString()) return chest.Inventory;
        }
        return null;
    }
    private void Execute(string action, Player player, string source, int from, string target, int to, int revision)
    {
        int peer = player.GetMultiplayerAuthority();
        if (action == "sync") { Publish(false); return; }
        if (action == "close") { _sessions.Remove(peer); Publish(); return; }
        if (player.AwaitingRespawn) return;
        if (action == "open")
        {
            var chest = GetNodeOrNull<Chest>(source);
            if (chest != null && Near(player, chest)) _sessions[peer] = source;
            Publish(); return;
        }
        // Reject stale drags and simultaneous requests rather than moving a different stack.
        if (revision != Revision) { Publish(false); return; }
        if (action is "craft" or "collect_smelt")
        {
            if (!_tradeSessions.ContainsKey(peer)) Craft(player, source, from, target, action == "collect_smelt");
            return;
        }
        if (action == "pickup")
        {
            var pickup = GetNodeOrNull<PickUpObj>(source);
            if (pickup?.Slot?.Item == null || pickup.IsQueuedForDeletion() || !Near(player, pickup)) return;
            pickup.Slot.ItemCount = player.Inventory.Add(pickup.Slot.Item, pickup.Slot.ItemCount);
            if (pickup.Slot.ItemCount == 0) { GetParent<NetworkManager>()?.RemovePickup(pickup); pickup.GetParent().RemoveChild(pickup); pickup.QueueFree(); }
            else GetParent<NetworkManager>()?.RefreshPickup(pickup);
            Publish(); return;
        }
        var inventory = Resolve(player, source);
        if (inventory == null || !inventory.Valid(from) || inventory.Slots[from] == null) return;
        var slot = inventory.Slots[from];
        switch (action)
        {
            case "quick_move":
                InventoryComponent quickMoveTarget;
                bool sourceIsHandSlot = inventory == player.Equipment && from == 0;
                bool sourceIsArmorSlot = inventory == player.Equipment && player.Equipment.IsArmorSlot(from);
                if (sourceIsHandSlot || sourceIsArmorSlot)
                {
                    quickMoveTarget = player.Inventory;
                }
                else if (inventory == player.Inventory)
                {
                    if (slot.Item is HandItem && !_tradeSessions.ContainsKey(peer) && !_sessions.ContainsKey(peer))
                    {
                        if (!player.Equipment.Valid(0) ||
                            player.Equipment.Slots[0]?.Item is not null and not HandItem ||
                            !inventory.Transfer(from, player.Equipment, 0))
                            return;

                        break;
                    }

                    if (slot.Item is Armor armor && !_tradeSessions.ContainsKey(peer) && !_sessions.ContainsKey(peer))
                    {
                        int armorIndex = player.Equipment.GetArmorSlotIndex(armor.Kind);
                        if (!player.Equipment.Valid(armorIndex) ||
                            !player.Equipment.AcceptsItem(armorIndex, armor) ||
                            !inventory.Transfer(from, player.Equipment, armorIndex))
                            return;

                        break;
                    }

                    if (_tradeSessions.TryGetValue(peer, out string tradeStandPath))
                    {
                        var tradeStand = GetNodeOrNull<TradingStand>(tradeStandPath);
                        if (!CanTrade(player, tradeStand) || slot.Item.SalePrice <= 0)
                            return;
                        quickMoveTarget = tradeStand.SaleStorage;
                    }
                    else
                    {
                        if (!_sessions.TryGetValue(peer, out string openChestPath)) return;

                        var openChest = GetNodeOrNull<Chest>(openChestPath);
                        if (openChest == null || !Near(player, openChest)) return;

                        quickMoveTarget = openChest.Inventory;
                    }
                }
                else
                {
                    quickMoveTarget = player.Inventory;
                }

                if (!quickMoveTarget.CanAdd(slot.Item, 1))
                    return;

                int remainingCount = quickMoveTarget.Add(slot.Item, slot.ItemCount);
                if (remainingCount == slot.ItemCount)
                    return;

                slot.ItemCount = remainingCount;
                if (remainingCount == 0)
                    inventory.Slots[from] = null;
                inventory.NotifyChanged();
                break;
            case "split":
                var splitTarget = Resolve(player, target);
                if (splitTarget == null || _tradeSessions.ContainsKey(peer) || !inventory.SplitTo(from, splitTarget, to)) return;
                break;
            case "move":
                var destination = Resolve(player, target);
                if (destination == null || !destination.Valid(to)) return;
                bool sourceIsWeaponSlot = inventory == player.Equipment && from == 0;
                if (destination.IsTradeSaleStorage &&
                    (inventory != player.Inventory && inventory != destination ||
                     sourceIsWeaponSlot ||
                     inventory != destination && slot.Item.SalePrice <= 0)) return;
                if (inventory.IsTradeSaleStorage && destination != player.Inventory && destination != inventory) return;
                if ((destination.IsTradeSaleStorage || inventory.IsTradeSaleStorage) && inventory != destination &&
                    destination.Slots[to]?.Item != null && destination.Slots[to].Item != slot.Item) return;
                Item movingItem = slot.Item;
                Item targetItem = destination.Slots[to]?.Item;
                if (inventory == player.Equipment && !player.Equipment.AcceptsItem(from, targetItem) ||
                    destination == player.Equipment && !player.Equipment.AcceptsItem(to, movingItem))
                    return;
                if (!inventory.Transfer(from, destination, to)) return;
                break;
            case "use":
                if (_tradeSessions.ContainsKey(peer) || inventory != player.Inventory || !TryUseConsumable(player, from)) return;
                break;
            case "drop":
                if (inventory != player.Inventory) return;
                var pickup = GD.Load<PackedScene>("res://entity/interact/PickUp_obj.tscn").Instantiate<PickUpObj>();
                pickup.Name = $"Drop_{++_nextDrop}";
                pickup.Slot = slot.Copy();
                GetParent().AddChild(pickup, true);
                pickup.GlobalPosition = player.GlobalPosition - player.GlobalBasis.Z * 1.2f;
                inventory.Slots[from] = null;
                inventory.NotifyChanged();
                GetParent<NetworkManager>()?.PublishPickup(pickup);
                break;
            default: return;
        }
        Publish();
    }
    private SlotData Encode(Stack slot) =>
        slot?.Item == null ? null : new() { Item = slot.Item.ResourcePath, Count = slot.ItemCount };
    private Stack Decode(SlotData slot) => slot == null ? null : new() { Item = GD.Load<Item>(slot.Item), ItemCount = slot.Count };
    public void Publish(bool increment = true)
    {
        if (!IsServer) return;
        if (increment) Revision++;
        var snapshot = CreateSnapshot();
        ApplySessions(snapshot);
        if (Multiplayer.HasMultiplayerPeer()) Rpc(nameof(Receive), JsonSerializer.Serialize(snapshot));
    }

    private Snapshot CreateSnapshot()
    {
        var snapshot = new Snapshot { Revision = Revision, Sessions = new(_sessions) };
        if (GetParent() is NetworkManager world && world.BuildingsContainer != null)
            foreach (var building in world.BuildingsContainer.GetChildren())
                if (building is Furnace furnace && !furnace.IsQueuedForDeletion())
                    snapshot.Furnaces[furnace.GetPath()] = furnace.State;
        foreach (var node in GetTree().GetNodesInGroup("inventories"))
        {
            var inventory = (InventoryComponent)node;
            var data = new InventoryData { Path = inventory.GetPath().ToString() };
            foreach (var slot in inventory.Slots) data.Slots.Add(Encode(slot));
            snapshot.Inventories.Add(data);
        }
        foreach (Player p in GetTree().GetNodesInGroup("players"))
        {
            if (p.Health != null) snapshot.Health[p.GetMultiplayerAuthority()] = p.Health.CurrentHealth;
            int balance = GetMoney(p);
            snapshot.Money[p.GetMultiplayerAuthority()] = balance;
            if (IsServer && GetParent() is NetworkManager manager &&
                manager.TryGetPlayerNickname(p.GetMultiplayerAuthority(), out string nickname))
                WorldSaveStore.SavePlayer(p, nickname, balance);
        }
        return snapshot;
    }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void Receive(string json)
    {
        _pending = JsonSerializer.Deserialize<Snapshot>(json);
        if (_pending == null) return;
        Revision = _pending.Revision;
        ApplyPending();
    }
    public override void _Process(double delta)
    {
        if (!IsServer) { if (_pending != null) ApplyPending(); return; }
        bool changed = false;
        foreach (var entry in new Dictionary<int, string>(_sessions))
        {
            var player = GetParent().GetNodeOrNull<Player>($"Players/{entry.Key}");
            var chest = GetNodeOrNull<Chest>(entry.Value);
            if (player == null || chest == null || !Near(player, chest)) { _sessions.Remove(entry.Key); changed = true; }
        }
        foreach (var entry in new Dictionary<int, string>(_tradeSessions))
        {
            var player = GetParent().GetNodeOrNull<Player>($"Players/{entry.Key}");
            var stand = GetNodeOrNull<TradingStand>(entry.Value);
            if (player != null && stand != null && Near(player, stand))
                continue;
            if (player != null)
            {
                if (GodotObject.IsInstanceValid(stand))
                {
                    int peer = player.GetMultiplayerAuthority();
                    if (!HasActiveMultiplayerPeer || peer == Multiplayer.GetUniqueId())
                        player.CloseTradingFromServer(stand);
                    else
                        RpcId(peer, nameof(ReceiveTradeClosed), peer, stand.GetPath().ToString());
                }
                ProcessEndTrade(player, stand);
            }
            else
                EndTradeForPeer(entry.Key);
        }
        if (changed) Publish();
    }
    private void ApplyPending()
    {
        var snapshot = _pending;
        bool missing = false;
        foreach (var (path, state) in snapshot.Furnaces)
        {
            var furnace = GetNodeOrNull<Furnace>(path);
            if (furnace == null) { missing = true; continue; }
            furnace.Apply(state);
        }
        foreach (var data in snapshot.Inventories)
        {
            var inventory = GetNodeOrNull<InventoryComponent>(data.Path);
            if (inventory == null) { missing = true; continue; }
            inventory.MaxSlots = data.Slots.Count;
            inventory.Slots.Clear();
            foreach (var slot in data.Slots) inventory.Slots.Add(Decode(slot));
            inventory.NotifyChanged();
        }
        ApplySessions(snapshot);
        if (!missing) _pending = null;
    }
    private void ApplySessions(Snapshot snapshot)
    {
        foreach (Player player in GetTree().GetNodesInGroup("players"))
        {
            // A missing container can keep this snapshot pending for many frames.
            // Never replay old health over a newer damage or respawn RPC.
            if (!IsServer && snapshot.Health.Remove(player.GetMultiplayerAuthority(), out float health))
                player.Health?.SetReplicatedHealth(health);
            if (snapshot.Money.TryGetValue(player.GetMultiplayerAuthority(), out int money))
            {
                if (IsServer) _money[player.GetMultiplayerAuthority()] = money;
                player.SetMoney(money);
            }
            string path = snapshot.Sessions.GetValueOrDefault(player.GetMultiplayerAuthority());
            player.SetChest(path == null ? null : GetNodeOrNull<Chest>(path));
        }
    }
}
