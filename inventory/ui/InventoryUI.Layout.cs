using Godot;
using System.Linq;

public partial class InventoryUI
{
    private PanelContainer _inspector;
    private Button _close, _activate, _discard;
    private Label _name, _rarity, _description, _properties;
    private readonly Label[] _stats = new Label[4];
    private ItemUI _selected, _preview;
    private Item _selectionItem;
    private int _selectedGear = -1;
    private Tween _opening;
    private double _statDelay;

    private static StyleBoxFlat Surface(string fill, string edge, int x, int y)
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(fill), BorderColor = new Color(edge),
            ContentMarginLeft = x, ContentMarginRight = x, ContentMarginTop = y, ContentMarginBottom = y
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(7);
        return style;
    }

    private void BuildLayout(HBoxContainer content, HBoxContainer hotbar)
    {
        var theme = (Theme)_tabs.Theme.Duplicate();
        theme.SetFontSize("font_size", "Button", 14);
        theme.SetStylebox("normal", "Button", Surface("203246", "344b60", 10, 5));
        theme.SetStylebox("hover", "Button", Surface("2c475e", "6fa6c3", 10, 5));
        theme.SetStylebox("pressed", "Button", Surface("21506a", "72dafa", 10, 5));
        theme.SetStylebox("hover_pressed", "Button", theme.GetStylebox("pressed", "Button"));
        _tabs.Theme = theme;
        _root.Theme = theme;
        var preview = _equipmentColumn.GetNode<PanelContainer>("Preview");
        preview.AddThemeStyleboxOverride("panel", Surface("0c1724", "344b60", 1, 1));
        var character = new EquipmentPreview
        {
            Name = "Character", Player = Player, Hint = _equipmentColumn.GetNode<Label>("Hint")
        };
        character.GearSelected += SelectGear;
        preview.AddChild(character);

        var stats = _equipmentColumn.GetNode<VBoxContainer>("Stats");
        string[] keys = { "INV_HEALTH", "INV_STAMINA", "INV_STRENGTH", "INV_DEFENSE" };
        string[] colors = { "ff8888", "76e8be", "ffcf83", "89cfff" };
        for (int i = 0; i < keys.Length; i++)
        {
            var line = new HBoxContainer();
            stats.AddChild(line);
            line.AddChild(new Label { Text = keys[i], SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            _stats[i] = new Label { Modulate = new Color(colors[i]) };
            line.AddChild(_stats[i]);
        }

        hotbar.AddChild(new Label { Text = "INV_QUICK", Modulate = new Color("9bb6cf") });
        _inspector = content.GetNode<PanelContainer>("Inspector");
        _inspector.AddThemeStyleboxOverride("panel", Surface("0f1a28", "304459", 14, 12));
        var info = new VBoxContainer();
        info.AddThemeConstantOverride("separation", 9);
        _inspector.AddChild(info);
        Label TextBlock(int size, string color)
        {
            var label = new Label
            {
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                Modulate = new Color(color), HorizontalAlignment = HorizontalAlignment.Center
            };
            label.AddThemeFontSizeOverride("font_size", size);
            info.AddChild(label);
            return label;
        }
        _name = TextBlock(19, "f0f6ff");
        _rarity = TextBlock(14, "acc1d9");
        _preview = ItemScene.Instantiate<ItemUI>();
        info.AddChild(_preview);
        _preview.Compact(120, 120, preview: true);
        _description = TextBlock(14, "abc0d4");
        _description.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        _description.MaxLinesVisible = 4;
        _description.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _properties = TextBlock(15, "e3eef9");
        _activate = new Button { Name = "Activate" };
        _activate.AddThemeStyleboxOverride("normal", Surface("20566a", "4798b1", 10, 7));
        _activate.Pressed += () =>
        {
            if (_selectedGear >= 0 && Player.Equipment.Slots[_selectedGear]?.Item == _selectionItem)
                InventoryService.Instance?.Send("quick_move", Player, Player.Equipment.GetPath(), _selectedGear);
            else
                ActiveCell()?.ActivateItem();
        };
        info.AddChild(_activate);
        _discard = new Button { Text = "INV_DROP", Flat = true };
        _discard.AddThemeColorOverride("font_color", new Color("ff9692"));
        _discard.Pressed += () =>
        {
            if (ActiveCell() is ItemUI cell)
                InventoryService.Instance?.Send("drop", Player, cell.Inventory.GetPath(), cell.Index);
        };
        info.AddChild(_discard);
    }

    private void ShowLayout(bool inspecting)
    {
        _inspector.Visible = inspecting;
        _inspector.GetParent().GetNode<Control>("Divider").Visible = inspecting;
        _statDelay = 0;
        _root.Show();
        _opening?.Kill();
        _root.Modulate = new Color(1, 1, 1, 0);
        _opening = CreateTween();
        _opening.TweenProperty(_root, "modulate:a", 1f, 0.13);
    }

    private void RefreshStats(double delta)
    {
        _statDelay -= delta;
        if (_statDelay > 0) return;
        _statDelay = 0.15;
        _stats[0].Text = $"{Player.Health.CurrentHealth:0}/{Player.Health.MaxHealth:0}";
        _stats[1].Text = $"{Player.Stamina.Charges}/{Player.Stamina.Capacity}";
        _stats[2].Text = $"{Player.Attributes.Strength:0.#}";
        _stats[3].Text = $"{Player.Attributes.Defense:0.#}";
    }

    private ItemUI ActiveCell() => IsInstanceValid(_selected) && _selected.BoundItem == _selectionItem ? _selected : null;

    private void SelectCell(ItemUI cell)
    {
        if (IsInstanceValid(_selected)) _selected.SetSelected(false);
        _selectedGear = -1;
        _selectionItem = cell?.BoundItem;
        _selected = _selectionItem != null ? cell : null;
        _selected?.SetSelected(true);
        RefreshInspector();
    }

    private void SelectGear(int index)
    {
        if (IsInstanceValid(_selected)) _selected.SetSelected(false);
        _selected = null;
        _selectedGear = index;
        _selectionItem = Player.Equipment.Slots[index]?.Item;
        RefreshInspector();
    }

    private void RefreshInspector()
    {
        var bag = Player.Equipment;
        // The server can confirm the move several frames after the click.
        if (_selectedGear >= 0 && bag.Slots[_selectedGear]?.Item != _selectionItem)
        {
            var slots = _grids.GetChild(0).GetNode<GridContainer>("Slots");
            SelectCell(slots.GetChildren().OfType<ItemUI>().FirstOrDefault(c => c.BoundItem == _selectionItem));
            return;
        }
        var cell = ActiveCell();
        if (cell == null && _selectedGear < 0 && _selectionItem is HandItem or Armor)
        {
            int target = _selectionItem is Armor gear ? bag.GetArmorSlotIndex(gear.Kind) : 0;
            if (bag.Slots[target]?.Item == _selectionItem)
            {
                SelectGear(target);
                return;
            }
        }
        bool worn = _selectedGear >= 0;
        if (_selectionItem == null || (!worn && cell == null))
        {
            if (IsInstanceValid(_selected)) _selected.SetSelected(false);
            _selected = null;
            _selectionItem = null;
            _selectedGear = -1;
            _name.Text = "ITEM";
            _description.Text = "INV_INSPECT";
            _description.TooltipText = "";
            _rarity.Hide();
            _preview.Hide();
            _properties.Hide();
            _activate.Hide();
            _discard.Hide();
            return;
        }

        var item = _selectionItem;
        int index = worn ? _selectedGear : cell.Index;
        _name.Text = item.LocalizedName;
        _rarity.Show();
        _rarity.Text = ItemUI.RarityName(item.Rarity);
        _rarity.Modulate = item.LightColor;
        _preview.Show();
        _preview.BindHotbar(Player, bag, index);
        _description.Text = _description.TooltipText = item.LocalizedDescription;
        int count = bag.Slots[index].ItemCount;
        string stats = L10n.Format("INV_WEIGHT", item.Weight * count);
        if (item.SalePrice > 0) stats += "   •   " + L10n.Format("GOLD", item.SalePrice * count);
        if (item is Weapon weapon)
            stats += L10n.Format("DAMAGE", weapon.Damage) + Compare(weapon.Damage, worn ? null : (bag.Slots[0]?.Item as Weapon)?.Damage);
        if (item is Armor armor)
        {
            var current = Player.Equipment.Slots[Player.Equipment.GetArmorSlotIndex(armor.Kind)]?.Item as Armor;
            stats += "\n" + L10n.Format("ARMOR_DEFENSE", armor.Defense) + Compare(armor.Defense, worn ? null : current?.Defense);
        }
        _properties.Show();
        _properties.Text = stats;
        _activate.Visible = item is HandItem or Armor or UsableItem;
        _activate.Text = worn ? "INV_REMOVE" : item is UsableItem ? "INV_USE" : "INV_EQUIP";
        _discard.Visible = !worn;
    }

    private static string Compare(float value, float? equipped) =>
        equipped == null ? "" : $"  ({value - equipped.Value:+0.#;-0.#;0})";
}
