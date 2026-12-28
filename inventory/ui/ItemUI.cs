using Godot;

public partial class ItemUI : PanelContainer
{
    public InventoryComponent Inventory;
    public Player Player;
    public int Index;
    private Node3D _pivot;
    private bool _tradeMode;
    private bool _isTradeOffer;
    private TradingStand _stand;
    private string _tradeItemPath;
    private int _tradePrice;
    private Item _displayItem;
    private Item _renderedItem;
    private bool _canAfford;
    private bool _hotbarPreview;
    private Recipe _recipe;
    internal Recipe Recipe => _recipe;
    internal CraftStation Station { get; private set; }
    internal int MaxCrafts { get; private set; }
    internal InventoryService.Requirement[] Costs { get; private set; }
    internal event System.Action<ItemUI> RecipeSelected;
    internal event System.Action<ItemUI> ItemSelected;
    private bool _selected;
    private bool _hovered;
    private bool _rotate = true;
    private Color _border;
    private Color _background;
    internal Item BoundItem => Inventory?.Valid(Index) == true ? Inventory.Slots[Index]?.Item : null;

    internal void Compact(int width, int height, bool preview = false)
    {
        _rotate = preview;
        CustomMinimumSize = new Vector2(width, height);
        var content = GetNode<VBoxContainer>("Content");
        content.AddThemeConstantOverride("separation", 0);
        content.GetNode<Control>("ModelContainer").CustomMinimumSize = new Vector2(0, height - (preview ? 6 : 24));
        var count = content.GetNode<Label>("CountLabel");
        count.Reparent(this, false);
        count.Name = "Quantity";
        count.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        count.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        count.AddThemeConstantOverride("outline_size", 4);
        count.AddThemeFontSizeOverride("font_size", 14);
        Refresh();
    }

    internal void SetSelected(bool selected)
    {
        _selected = selected;
        UpdateStyle();
    }

    private void UpdateStyle()
    {
        var style = (StyleBoxFlat)GetThemeStylebox("panel");
        style.BorderColor = _selected ? new Color("70dcff") : _hovered ? _border.Lightened(0.35f) : _border;
        style.BgColor = _selected ? new Color("23415b") : _hovered ? _background.Lightened(0.09f) : _background;
    }

    internal void BindRecipe(Player player, Recipe recipe, CraftStation station)
    {
        Player = player;
        _recipe = recipe;
        Station = station;
    }

    public void Bind(Player player, InventoryComponent inventory, int index, bool tradeMode = false)
    {
        _hotbarPreview = false;
        Player = player;
        Inventory = inventory;
        Index = index;
        _tradeMode = tradeMode;
        if (IsInsideTree()) Refresh();
    }

    public void BindHotbar(Player player, InventoryComponent inventory, int index)
    {
        _hotbarPreview = true;
        MouseFilter = MouseFilterEnum.Ignore;
        Player = player;
        Inventory = inventory;
        Index = index;
        if (IsInsideTree()) Refresh();
    }

    public void BindTradeOffer(Player player, TradingStand stand, string itemPath, Item item, int price, bool canAfford)
    {
        Player = player;
        _stand = stand;
        _tradeItemPath = itemPath;
        _tradePrice = price;
        _displayItem = item;
        _canAfford = canAfford;
        _isTradeOffer = true;
        if (IsInsideTree()) Refresh();
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        MouseEntered += () => { _hovered = true; UpdateStyle(); };
        MouseExited += () => { _hovered = false; UpdateStyle(); };
        GetNode<SubViewport>("Content/ModelContainer/ItemViewport").RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible;
        Refresh();
    }

    public void RefreshDisplay() => Refresh();

    public override void _Notification(int what)
    {
        if (what == NotificationTranslationChanged && IsNodeReady()) Refresh();
    }

    private void Refresh()
    {
        Stack slot = Inventory != null && Inventory.Valid(Index) ? Inventory.Slots[Index] : null;
        Item item = _recipe?.Result ?? (_isTradeOffer ? _displayItem : slot?.Item);
        bool canSell = !_tradeMode || item?.SalePrice > 0;
        _background = item == null || !canSell ? new Color("0d1724") : new Color("18283a").Lerp(item.LightColor, 0.06f);
        _border = item == null || !canSell ? new Color("293c50") :
            item.Rarity == Rarity.Common ? new Color("50667b") : item.LightColor;
        var style = new StyleBoxFlat
        {
            BorderWidthBottom = 2, BorderWidthTop = 2, BorderWidthLeft = 2, BorderWidthRight = 2,
            CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6, CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6
        };
        AddThemeStyleboxOverride("panel", style);
        UpdateStyle();
        var quantity = GetNodeOrNull<Label>("Quantity");
        if (quantity != null) quantity.Visible = slot?.ItemCount > 1 || _isTradeOffer;
        MouseDefaultCursorShape = item == null ? CursorShape.Arrow : CursorShape.PointingHand;
        Control content = GetNode<Control>("Content");
        if (item == null)
        {
            TooltipText = "";
            if (_renderedItem != null) ClearModel();
            _renderedItem = null;
            content.Hide();
            return;
        }

        content.Show();
        int count = _recipe?.ResultCount ?? (_isTradeOffer ? 1 : slot.ItemCount);
        if (_recipe != null)
        {
            MaxCrafts = InventoryService.Instance.MaxCrafts(Player.Inventory, _recipe, Station, out var costs);
            Costs = costs;
            SetSelected(_selected);
            TooltipText = "";
            MouseDefaultCursorShape = CursorShape.PointingHand;
        }
        else TooltipText = L10n.Format("ITEM_TIP", item.LocalizedName, item.LocalizedDescription, item.Weight) +
            (item is Weapon weapon ? L10n.Format("DAMAGE", weapon.Damage) : "") +
            (item is Armor armor ? "\n" + L10n.Format("ARMOR_DEFENSE", armor.Defense) : "") +
            $"\n{RarityName(item.Rarity)} • {count}/{item.MaxStackSize}" +
            (_isTradeOffer ? L10n.Format("PRICE", _tradePrice) :
                _tradeMode && item.SalePrice <= 0 ? Tr("NOT_FOR_SALE") :
                item is UsableItem && !_tradeMode ? Tr("USE_HINT") : "");

        _pivot = GetNode<Node3D>("Content/ModelContainer/ItemViewport/ModelPivot");
        if (_renderedItem != item)
        {
            ClearModel();
            if (item.Model != null) FrameModel(item.Model.Instantiate<Node3D>());
            OmniLight3D light = GetNode<OmniLight3D>("Content/ModelContainer/ItemViewport/ItemLight");
            light.LightColor = item.LightColor;
            light.LightEnergy = item.LightEnergy;
            _renderedItem = item;
        }
        Label nameLabel = GetNode<Label>("Content/NameLabel");
        nameLabel.Text = item.LocalizedName;
        nameLabel.Visible = !_hotbarPreview;
        (quantity ?? GetNode<Label>("Content/CountLabel")).Text = _isTradeOffer ? L10n.Format("GOLD", _tradePrice) : $"×{count}";
        Modulate = ((_recipe != null && MaxCrafts == 0) || (_isTradeOffer && !_canAfford) || !canSell)
            ? new Color(0.52f, 0.56f, 0.62f, 0.78f)
            : Colors.White;
    }

    private void FrameModel(Node3D model)
    {
        _pivot.Rotation = Vector3.Zero;
        _pivot.AddChild(model);
        Aabb? bounds = null;
        foreach (MeshInstance3D mesh in _pivot.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (mesh.Mesh == null || !mesh.Visible) continue;
            var box = mesh.GlobalTransform * mesh.GetAabb();
            bounds = bounds?.Merge(box) ?? box;
        }
        var camera = GetNode<Camera3D>("Content/ModelContainer/ItemViewport/ItemCamera");
        camera.LookAt(Vector3.Zero);
        if (bounds is not Aabb boxBounds || boxBounds.Size.IsZeroApprox()) return;
        model.Position -= boxBounds.GetCenter();
        _pivot.Rotation = new Vector3(0, -0.55f, _rotate ? 0f : -0.25f);
        camera.Projection = Camera3D.ProjectionType.Orthogonal;
        camera.Size = boxBounds.Size.Length() * 1.08f;
        camera.Position = camera.GlobalBasis.Z * (camera.Size + 1);
    }

    private void ClearModel()
    {
        _pivot ??= GetNodeOrNull<Node3D>("Content/ModelContainer/ItemViewport/ModelPivot");
        if (_pivot == null) return;
        foreach (Node child in _pivot.GetChildren())
        {
            _pivot.RemoveChild(child);
            child.QueueFree();
        }
    }

    public static string RarityName(Rarity rarity) => rarity switch {
        Rarity.Rare => L10n.Text("RARE"), Rarity.Epic => L10n.Text("EPIC"), Rarity.Mythic => L10n.Text("MYTHIC"),
        Rarity.Legendary => L10n.Text("LEGENDARY"), _ => L10n.Text("COMMON") };

    public override void _Process(double delta)
    {
        if (_rotate && _pivot != null && IsVisibleInTree()) _pivot.RotateY((float)delta * 0.8f);
    }

    public override void _GuiInput(InputEvent ev)
    {
        if (_hotbarPreview)
            return;
        if (_recipe != null)
        {
            if (Station is Furnace { Occupied: true }) return;
            if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right })
            {
                RecipeSelected?.Invoke(this);
                AcceptEvent();
            }
            return;
        }
        if (_isTradeOffer && ev is InputEventMouseButton
            { Pressed: true, ButtonIndex: MouseButton.Left, ShiftPressed: true })
        {
            if (_canAfford) InventoryService.Instance?.RequestTradeBuy(Player, _stand, _tradeItemPath);
            AcceptEvent();
            return;
        }
        if (_isTradeOffer) return;
        if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, ShiftPressed: false })
            ItemSelected?.Invoke(this);

        if (_tradeMode && Inventory?.Valid(Index) == true && Inventory.Slots[Index]?.Item?.SalePrice <= 0 &&
            ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, ShiftPressed: true })
        {
            AcceptEvent();
            return;
        }

        if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, ShiftPressed: true } &&
            Inventory != null && Player != null && InventoryService.Instance != null)
        {
            InventoryService.Instance.Send("quick_move", Player, Inventory.GetPath(), Index);
            AcceptEvent();
            return;
        }

        if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } &&
            Inventory != null && !_tradeMode)
        {
            ActivateItem();
            AcceptEvent();
        }
    }

    internal void ActivateItem()
    {
        if (BoundItem == null || _tradeMode) return;
        if (Inventory != Player.Inventory || Index < Inventory.FirstItemSlot || Index >= Inventory.ItemSlotEnd)
            InventoryService.Instance?.Send("quick_move", Player, Inventory.GetPath(), Index);
        else if (BoundItem is HandItem or Armor)
        {
            int target = BoundItem is Armor armor ? Player.Equipment.GetArmorSlotIndex(armor.Kind) : 0;
            InventoryService.Instance?.Send("move", Player, Inventory.GetPath(), Index, Player.Equipment.GetPath(), target);
        }
        else if (BoundItem is UsableItem)
            InventoryService.Instance?.Send("use", Player, Inventory.GetPath(), Index);
    }

    public override Variant _GetDragData(Vector2 position)
    {
        if (_hotbarPreview)
            return default;
        if (_isTradeOffer)
        {
            Label preview = UIDragPreview.Create(L10n.Format("OFFER_PREVIEW", _displayItem.LocalizedName, _tradePrice));
            if (preview == null)
                return default;
            SetDragPreview(preview);
            return new Godot.Collections.Dictionary
            {
                ["trade_offer"] = true,
                ["item_path"] = _tradeItemPath,
                ["stand"] = _stand.GetPath().ToString(),
                ["can_afford"] = _canAfford
            };
        }

        if (_isTradeOffer || Inventory?.Valid(Index) != true || Inventory.Slots[Index] == null ||
            _tradeMode && Inventory.Slots[Index].Item.SalePrice <= 0) return default;
        Label itemPreview = UIDragPreview.Create(Inventory.Slots[Index].Item.LocalizedName);
        if (itemPreview == null)
            return default;
        SetDragPreview(itemPreview);
        return new Godot.Collections.Dictionary
        {
            ["source"] = Inventory.GetPath().ToString(),
            ["index"] = Index,
            ["revision"] = InventoryService.Instance?.Revision ?? 0,
            ["split"] = Input.IsKeyPressed(Key.Ctrl) && Inventory.Slots[Index].ItemCount > 1 && !_tradeMode,
            ["is_hand_item"] = Inventory.Slots[Index].Item is HandItem,
            ["armor_kind"] = Inventory.Slots[Index].Item is Armor armor ? (int)armor.Kind : -1
        };
    }

    public override bool _CanDropData(Vector2 position, Variant data)
    {
        if (Inventory == null) return false;
        if (IsTradeOfferDrag(data))
            return Inventory == Player?.Inventory &&
                data.AsGodotDictionary()["stand"].AsString() == Player?.ActiveTradingStand?.GetPath().ToString() &&
                data.AsGodotDictionary()["can_afford"].AsBool();
        if (!IsStackDrag(data)) return false;
        var drag = data.AsGodotDictionary();
        if (drag.ContainsKey("split") && drag["split"].AsBool())
            return !_tradeMode && Index >= Inventory.FirstItemSlot && Index < Inventory.ItemSlotEnd && BoundItem == null;
        string sourcePath = drag["source"].AsString();

        if (Inventory == Player?.Equipment)
        {
            if (Index == 0)
                return drag.ContainsKey("is_hand_item") && drag["is_hand_item"].AsBool();
            if (Inventory is EquipmentComponent equipment && equipment.TryGetArmorSlot(Index, out ArmorSlot armorSlot))
                return drag.ContainsKey("armor_kind") && drag["armor_kind"].AsInt32() == (int)armorSlot;
        }

        if (Inventory.IsTradeSaleStorage)
        {
            if (sourcePath == Inventory.GetPath().ToString()) return true;
            if (sourcePath != Player?.Inventory?.GetPath().ToString()) return false;
            int index = drag["index"].AsInt32();
            return index >= Player.Inventory.FirstItemSlot && Player.Inventory.Valid(index) &&
                Player.Inventory.Slots[index]?.Item?.SalePrice > 0;
        }

        return true;
    }

    public static bool IsStackDrag(Variant data) => data.VariantType == Variant.Type.Dictionary &&
        data.AsGodotDictionary().ContainsKey("source") && data.AsGodotDictionary().ContainsKey("index") &&
        data.AsGodotDictionary().ContainsKey("revision");

    private static bool IsTradeOfferDrag(Variant data) => data.VariantType == Variant.Type.Dictionary &&
        data.AsGodotDictionary().ContainsKey("trade_offer") && data.AsGodotDictionary()["trade_offer"].AsBool();

    public override void _DropData(Vector2 position, Variant data)
    {
        if (IsTradeOfferDrag(data))
        {
            var offer = data.AsGodotDictionary();
            if (Inventory == Player?.Inventory && offer["can_afford"].AsBool() &&
                offer["stand"].AsString() == Player?.ActiveTradingStand?.GetPath().ToString())
                InventoryService.Instance?.RequestTradeBuy(
                    Player, Player.ActiveTradingStand, offer["item_path"].AsString());
            return;
        }
        if (Inventory == null || !IsStackDrag(data)) return;
        var drag = data.AsGodotDictionary();
        bool split = drag.ContainsKey("split") && drag["split"].AsBool();
        InventoryService.Instance?.Send(split ? "split" : "move", Player, drag["source"].AsString(), drag["index"].AsInt32(),
            Inventory.GetPath(), Index, drag["revision"].AsInt32());
    }
}
