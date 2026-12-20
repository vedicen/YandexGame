using Godot;
using System.Linq;

public partial class InventoryUI : CanvasLayer
{
    [Export] public PackedScene InventoryGridScene { get; set; }
    [Export] public PackedScene ItemScene { get; set; }
    [Export] public PackedScene HotbarSlotScene { get; set; }

    public Player Player;
    public bool IsOpen => _root?.Visible == true;

    private Control _root;
    private TabContainer _tabs;
    private Label _craftTitle;
    private GridContainer _recipes;
    private CraftDetails _details;
    private CraftStation _station;
    private Label _title;
    private HBoxContainer _grids;
    private Control _equipmentColumn;
    private ItemUI _equipmentSlot;
    private readonly ItemUI[] _armorSlots = new ItemUI[3];
    private DropZone _dropZone;
    private Chest _chest;
    private TradingStand _tradingStand;
    private bool _dirty;
    private bool _layoutDirty;
    private Label _moneyLabel;
    private Label _saleTotalLabel;
    private Button _sellButton;
    private GridContainer _tradeGoodsGrid;
    private Control _tradeSidePanel;
    private VBoxContainer _saleGridContainer;

    public override void _Ready()
    {
        Layer = 10;
        _root = GetNode<Control>("Root");
        var layout = GetNode<VBoxContainer>("Root/Panel/Margin/VBox");
        _tabs = layout.GetNode<TabContainer>("Tabs");
        _tabs.SetTabTitle(0, "INVENTORY");
        _tabs.SetTabTitle(1, "CRAFTING");
        _tabs.TabChanged += _ => MarkDirty();
        _craftTitle = _tabs.GetNode<Label>("Крафт/TitleLabel");
        _recipes = _tabs.GetNode<GridContainer>("Крафт/CraftScroll/Body/Recipes");
        _details = _tabs.GetNode<CraftDetails>("Крафт/CraftScroll/Body/Details");
        var inventory = _tabs.GetNode<VBoxContainer>("Инвентарь");
        _title = inventory.GetNode<Label>("TitleLabel");
        var content = inventory.GetNode<HBoxContainer>("MainArea/Scroll/Content");
        _grids = content.GetNode<HBoxContainer>("Grids");
        _equipmentColumn = content.GetNode<Control>("EquipmentColumn");
        _equipmentSlot = _equipmentColumn.GetNode<ItemUI>("EquipmentItem");
        _armorSlots[0] = _equipmentColumn.GetNode<ItemUI>("HelmetSlot");
        _armorSlots[1] = _equipmentColumn.GetNode<ItemUI>("ChestSlot");
        _armorSlots[2] = _equipmentColumn.GetNode<ItemUI>("BootsSlot");
        _moneyLabel = inventory.GetNode<Label>("MoneyLabel");
        _dropZone = GetNode<DropZone>("Root");
        _tradeSidePanel = inventory.GetNode<Control>("MainArea/TradeSidePanel");
        var trade = _tradeSidePanel.GetNode<VBoxContainer>("SideVBox");
        _saleGridContainer = trade.GetNode<VBoxContainer>("SaleGridContainer");
        _saleTotalLabel = trade.GetNode<Label>("SaleFooter/SaleTotal");
        _sellButton = trade.GetNode<Button>("SaleFooter/SellButton");
        _tradeGoodsGrid = trade.GetNode<GridContainer>("TradeGoodsScroll/TradeGoodsGrid");

        HBoxContainer hotbar = inventory.GetNode<HBoxContainer>("Hotbar");
        for (int i = 0; i < 4; i++)
        {
            HotbarSlot slot = HotbarSlotScene.Instantiate<HotbarSlot>();
            hotbar.AddChild(slot);
            slot.AllowShiftClickClear = true;
            slot.Bind(Player, i);
        }

        _dropZone.Player = Player;
        BindEquipmentSlots();
        Player.Equipment.Changed += UpdateEquipmentSlot;
        _tradeSidePanel.Hide();
        UpdateMoney(Player.Money);
        Player.MoneyChanged += UpdateMoney;
        Player.Inventory.Changed += MarkDirty;
        GetNode<Button>("Root/Panel/Margin/VBox/CloseButton").Pressed += Player.CloseInventory;
        _sellButton.Pressed += SellStagedItems;
        _root.Hide();
    }

    private void MarkDirty() => _dirty = true;

    public override void _Notification(int what)
    {
        if (what != NotificationTranslationChanged || !IsNodeReady()) return;
        UpdateMoney(Player.Money);
        _layoutDirty = true;
        _details.ClearSelection();
        ClearChildren(_recipes);
    }

    private void RefreshRecipes()
    {
        if (_recipes.GetChildCount() == 0 && InventoryService.Instance != null)
        {
            foreach (var recipe in InventoryService.Instance.RecipesAt(_station).OrderBy(r => r.Result.LocalizedName))
            {
                var cell = ItemScene.Instantiate<ItemUI>();
                cell.BindRecipe(Player, recipe, _station);
                cell.RecipeSelected += _details.SelectRecipe;
                _recipes.AddChild(cell);
            }
        }
        int ready = 0;
        foreach (ItemUI cell in _recipes.GetChildren())
        {
            cell.RefreshDisplay();
            if (_station is Furnace { Occupied: true } oven && oven.State.Recipe == cell.Recipe.ResourcePath)
                _details.SelectRecipe(cell);
            if (cell.MaxCrafts > 0) _recipes.MoveChild(cell, ready++);
        }
        _details.RefreshSelection();
        string title = _station == null ? "" : $"{Tr(_station.interaction_name)} • ";
        _craftTitle.Text = _station is Furnace { Occupied: true } furnace
            ? title + (furnace.State.Remaining <= 0 ? Tr("BATCH_READY") : Tr("SMELTING"))
            : title + L10n.Format("RECIPES_AVAILABLE", ready, _recipes.GetChildCount());
    }

    internal void OpenStation(CraftStation station)
    {
        Open(null);
        SetStation(station);
        _tabs.CurrentTab = 1;
        _tabs.TabsVisible = false;
    }

    private void SetStation(CraftStation station)
    {
        if (ReferenceEquals(_station, station)) return;
        if (_station is Furnace previous && IsInstanceValid(previous)) previous.Changed -= MarkDirty;
        _station = station;
        if (station is Furnace furnace) furnace.Changed += MarkDirty;
        _details.ClearSelection();
        ClearChildren(_recipes);
    }
    private void UpdateEquipmentSlot() => BindEquipmentSlots();

    private void BindEquipmentSlots()
    {
        _equipmentSlot.Bind(Player, Player.Equipment, 0);
        for (int i = 0; i < _armorSlots.Length; i++)
        {
            int index = Player.Equipment.GetArmorSlotIndex((ArmorSlot)i);
            _armorSlots[i].Bind(Player, Player.Equipment, index);
        }
    }
    private void UpdateMoney(int amount)
    {
        _moneyLabel.Text = L10n.Format("BALANCE", amount);
        MarkDirty();
    }

    public void OpenTrading(TradingStand stand)
    {
        SetStation(null);
        UnsubscribeFromOpenInventories();
        _chest = null;
        _tradingStand = stand;
        _tabs.CurrentTab = 0;
        _tabs.TabsVisible = false;
        _tradingStand.SaleStorage.Changed += MarkDirty;
        _layoutDirty = true;
        _equipmentColumn.Hide();
        _dropZone.Hide();
        _tradeSidePanel.Show();
        GetNode<Button>("Root/Panel/Margin/VBox/CloseButton").Text = "END_TRADE";
        _title.Text = "TRADE_HINT";
        _root.Show();
        MarkDirty();
    }

    public void Open(Chest chest)
    {
        SetStation(null);
        UnsubscribeFromOpenInventories();
        _chest = chest;
        _tradingStand = null;
        _layoutDirty = true;
        if (_chest != null) _chest.Inventory.Changed += MarkDirty;
        _root.Show();
        _equipmentColumn.Show();
        _equipmentSlot.Show();
        _dropZone.Show();
        _tradeSidePanel.Hide();
        GetNode<Button>("Root/Panel/Margin/VBox/CloseButton").Text = "CLOSE";
        _tabs.TabsVisible = true;
        _tabs.CurrentTab = 0;
        _title.Text = "INVENTORY_HINT";
        MarkDirty();
    }

    private void UnsubscribeFromOpenInventories()
    {
        if (GodotObject.IsInstanceValid(_chest)) _chest.Inventory.Changed -= MarkDirty;
        if (GodotObject.IsInstanceValid(_tradingStand?.SaleStorage)) _tradingStand.SaleStorage.Changed -= MarkDirty;
    }

    public void Close()
    {
        SetStation(null);
        UnsubscribeFromOpenInventories();
        _chest = null;
        _tradingStand = null;
        _root.Hide();
    }

    public override void _ExitTree()
    {
        if (_station is Furnace furnace && IsInstanceValid(furnace)) furnace.Changed -= MarkDirty;
        if (Player != null && GodotObject.IsInstanceValid(Player))
        {
            Player.Inventory.Changed -= MarkDirty;
            Player.Equipment.Changed -= UpdateEquipmentSlot;
            Player.MoneyChanged -= UpdateMoney;
        }
        UnsubscribeFromOpenInventories();
    }

    public override void _Process(double delta)
    {
        if (_station != null && (!IsInstanceValid(_station) || !_station.IsInsideTree() ||
            Player.GlobalPosition.DistanceTo(_station.GlobalPosition) > 3.5f))
        {
            Player.CloseInventory();
            return;
        }
        if (!_dirty || !_root.Visible || GetViewport().GuiIsDragging()) return;
        _dirty = false;
        if (_tabs.CurrentTab == 1) RefreshRecipes();
        if (!_layoutDirty)
        {
            if (_tradingStand != null && GodotObject.IsInstanceValid(_tradingStand))
            {
                UpdateSaleTotal();
                ClearChildren(_tradeGoodsGrid);
                PopulateTradeGoods();
            }
            return;
        }
        _layoutDirty = false;
        ClearChildren(_grids);
        ClearChildren(_saleGridContainer);
        ClearChildren(_tradeGoodsGrid);
        AddGrid(Tr("BACKPACK"), Player.Inventory, _tradingStand != null);
        if (_chest != null) AddGrid(Tr("BUILD_CHEST"), _chest.Inventory);
        if (_tradingStand != null && GodotObject.IsInstanceValid(_tradingStand))
        {
            AddGrid(Tr("SALE_CHEST"), _tradingStand.SaleStorage, true);
            PopulateTradeGoods();
            UpdateSaleTotal();
        }
    }

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void AddGrid(string title, InventoryComponent inventory, bool tradeMode = false)
    {
        InventoryGrid grid = InventoryGridScene.Instantiate<InventoryGrid>();
        grid.Title = title;
        grid.Inventory = inventory;
        grid.FirstSlotIndex = inventory == Player.Inventory ? inventory.FirstItemSlot : 0;
        grid.Player = Player;
        grid.TradeMode = tradeMode;
        grid.Columns = 4;
        if (inventory.IsTradeSaleStorage)
            _saleGridContainer.AddChild(grid);
        else
            _grids.AddChild(grid);
    }

    private void PopulateTradeGoods()
    {
        foreach (Godot.Collections.Dictionary offerData in _tradingStand.npc_owner.GetTradeCatalog())
        {
            string itemPath = offerData["item_path"].AsString();
            if (!TradeItemDatabase.TryGet(itemPath, out TradeItemRecord record)) continue;
            ItemUI offer = ItemScene.Instantiate<ItemUI>();
            offer.BindTradeOffer(Player, _tradingStand, itemPath, record.Item, record.Price, Player.Money >= record.Price);
            _tradeGoodsGrid.AddChild(offer);
        }
    }

    private void UpdateSaleTotal()
    {
        long total = 0;
        foreach (Stack stack in _tradingStand.SaleStorage.Slots)
            if (stack?.Item != null && stack.Item.SalePrice > 0)
                total += (long)stack.Item.SalePrice * stack.ItemCount;
        _saleTotalLabel.Text = L10n.Format("SALE_VALUE", total);
        _sellButton.Disabled = total <= 0 || total > int.MaxValue;
    }

    private void SellStagedItems()
    {
        if (_tradingStand != null)
            InventoryService.Instance?.RequestTradeSale(Player, _tradingStand);
    }
}
