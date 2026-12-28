using Godot;

public partial class InventoryGrid : VBoxContainer
{
    [Export] public PackedScene ItemScene { get; set; }
    [Export] public int Columns { get; set; } = 4;

    public string Title { get; set; }
    public InventoryComponent Inventory { get; set; }
    public int FirstSlotIndex { get; set; }
    public Player Player { get; set; }
    public bool TradeMode { get; set; }
    private bool _slotsDirty;
    private Label _heading;
    internal event System.Action<ItemUI> Selected;

    public override void _Ready()
    {
        int slotEnd = Inventory.ItemSlotEnd;
        _heading = GetNode<Label>("Title");
        _heading.AddThemeFontSizeOverride("font_size", 19);
        AddThemeConstantOverride("separation", 10);

        GridContainer slots = GetNode<GridContainer>("Slots");
        slots.Columns = Columns;
        slots.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        slots.AddThemeConstantOverride("h_separation", 8);
        slots.AddThemeConstantOverride("v_separation", 8);
        for (int i = FirstSlotIndex; i < slotEnd; i++)
        {
            ItemUI item = ItemScene.Instantiate<ItemUI>();
            item.Bind(Player, Inventory, i, TradeMode);
            slots.AddChild(item);
            item.Compact(88, TradeMode ? 80 : 92);
            item.ItemSelected += cell => Selected?.Invoke(cell);
        }
        RefreshGrid();
        Inventory.Changed += OnInventoryChanged;
    }

    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(Inventory))
            Inventory.Changed -= OnInventoryChanged;
    }

    private void OnInventoryChanged() => _slotsDirty = true;

    public override void _Process(double delta)
    {
        if (!_slotsDirty || GetViewport().GuiIsDragging()) return;
        _slotsDirty = false;
        RefreshGrid();
    }

    private void RefreshGrid()
    {
        int used = 0;
        foreach (ItemUI cell in GetNode<GridContainer>("Slots").GetChildren())
        {
            if (cell.BoundItem != null) used++;
            cell.RefreshDisplay();
        }
        _heading.Text = $"{Title}   {used}/{Inventory.ItemSlotEnd - FirstSlotIndex}";
    }
}
