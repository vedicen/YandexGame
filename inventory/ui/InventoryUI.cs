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
    private TabBar _tabs;
    private Control _mainArea;
    private ScrollContainer _craftScroll;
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
        _title = layout.GetNode<Label>("TitleLabel");
        _mainArea = layout.GetNode<Control>("MainArea");
        _craftScroll = layout.GetNode<ScrollContainer>("CraftScroll");
        _recipes = _craftScroll.GetNode<GridContainer>("Body/Recipes");
        _details = _craftScroll.GetNode<CraftDetails>("Body/Details");
        _tabs = layout.GetNode<TabBar>("Tabs");
        _tabs.AddTab("Инвентарь");
        _tabs.AddTab("Крафт");
        _tabs.TabChanged += SelectTab;
        _grids = GetNode<HBoxContainer>("Root/Panel/Margin/VBox/MainArea/Scroll/Content/Grids");
        _equipmentColumn = GetNode<Control>("Root/Panel/Margin/VBox/MainArea/Scroll/Content/EquipmentColumn");
        _equipmentSlot = GetNode<ItemUI>("Root/Panel/Margin/VBox/MainArea/Scroll/Content/EquipmentColumn/EquipmentItem");
        _armorSlots[0] = GetNode<ItemUI>("Root/Panel/Margin/VBox/MainArea/Scroll/Content/EquipmentColumn/HelmetSlot");
        _armorSlots[1] = GetNode<ItemUI>("Root/Panel/Margin/VBox/MainArea/Scroll/Content/EquipmentColumn/ChestSlot");
        _armorSlots[2] = GetNode<ItemUI>("Root/Panel/Margin/VBox/MainArea/Scroll/Content/EquipmentColumn/BootsSlot");
        _moneyLabel = GetNode<Label>("Root/Panel/Margin/VBox/MoneyLabel");
        _dropZone = GetNode<DropZone>("Root");
        _tradeSidePanel = GetNode<Control>("Root/Panel/Margin/VBox/MainArea/TradeSidePanel");
        _saleGridContainer = GetNode<VBoxContainer>("Root/Panel/Margin/VBox/MainArea/TradeSidePanel/SideVBox/SaleGridContainer");
        _saleTotalLabel = GetNode<Label>("Root/Panel/Margin/VBox/MainArea/TradeSidePanel/SideVBox/SaleFooter/SaleTotal");
        _sellButton = GetNode<Button>("Root/Panel/Margin/VBox/MainArea/TradeSidePanel/SideVBox/SaleFooter/SellButton");
        _tradeGoodsGrid = GetNode<GridContainer>("Root/Panel/Margin/VBox/MainArea/TradeSidePanel/SideVBox/TradeGoodsScroll/TradeGoodsGrid");

        HBoxContainer hotbar = GetNode<HBoxContainer>("Root/Panel/Margin/VBox/Hotbar");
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
        _moneyLabel.Text = $"Деньги: {Player.Money}";
        Player.MoneyChanged += UpdateMoney;
        Player.Inventory.Changed += MarkDirty;
        GetNode<Button>("Root/Panel/Margin/VBox/CloseButton").Pressed += Player.CloseInventory;
        _sellButton.Pressed += SellStagedItems;
        _root.Hide();
    }

    private void MarkDirty() => _dirty = true;

    private void SelectTab(long index)
    {
        bool crafting = index == 1;
        _mainArea.Visible = !crafting;
        _craftScroll.Visible = crafting;
        _moneyLabel.Visible = !crafting;
        GetNode<Control>("Root/Panel/Margin/VBox/Hotbar").Visible = !crafting;
        _title.HorizontalAlignment = crafting ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        if (!crafting) _title.Text = "ЛКМ: перенос • ПКМ: использовать • Tab / Esc: закрыть";
        MarkDirty();
    }

    private void RefreshRecipes()
    {
        if (_recipes.GetChildCount() == 0 && InventoryService.Instance != null)
        {
            foreach (var recipe in InventoryService.Instance.RecipesAt(_station).OrderBy(r => r.Result.DisplayName))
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
        string title = _station == null ? "" : $"{_station.interaction_name} • ";
        _title.Text = _station is Furnace { Occupied: true } furnace
            ? title + (furnace.State.Remaining <= 0 ? "Партия готова" : "Идёт плавка • можно закрыть окно")
            : title + $"Доступно: {ready} из {_recipes.GetChildCount()}   •   ЛКМ / ПКМ — выбрать рецепт";
    }

    internal void OpenStation(CraftStation station)
    {
        Open(null);
        SetStation(station);
        _tabs.CurrentTab = 1;
        _tabs.Hide();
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
        _moneyLabel.Text = $"Деньги: {amount} золотых";
        MarkDirty();
    }

    public void OpenTrading(TradingStand stand)
    {
        SetStation(null);
        UnsubscribeFromOpenInventories();
        _chest = null;
        _tradingStand = stand;
        _tabs.CurrentTab = 0;
        _tabs.Hide();
        _tradingStand.SaleStorage.Changed += MarkDirty;
        _layoutDirty = true;
        _equipmentColumn.Hide();
        _dropZone.Hide();
        _tradeSidePanel.Show();
        GetNode<Button>("Root/Panel/Margin/VBox/CloseButton").Text = "Закрыть торговлю";
        _title.Text = "Торговля • перетащите предметы в сундук для продажи";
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
        GetNode<Button>("Root/Panel/Margin/VBox/CloseButton").Text = "Закрыть";
        _tabs.Show();
        _tabs.CurrentTab = 0;
        SelectTab(0);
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
        if (_craftScroll.Visible) RefreshRecipes();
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
        AddGrid("Рюкзак", Player.Inventory, _tradingStand != null);
        if (_chest != null) AddGrid("Сундук", _chest.Inventory);
        if (_tradingStand != null && GodotObject.IsInstanceValid(_tradingStand))
        {
            AddGrid("Сундук на продажу", _tradingStand.SaleStorage, true);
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
        _saleTotalLabel.Text = $"К продаже: {total} золотых";
        _sellButton.Disabled = total <= 0 || total > int.MaxValue;
    }

    private void SellStagedItems()
    {
        if (_tradingStand != null)
            InventoryService.Instance?.RequestTradeSale(Player, _tradingStand);
    }
}
