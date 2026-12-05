using Godot;
public partial class MainMenu : Control
{
    private enum MenuScreen
    {
        Main,
        SaveSelection,
        CreateWorld
    }

    private LineEdit _nicknameField;
    private Label _statusLabel;
    private Control _mainContent;
    private Control _saveMenu;
    private Label _saveStatus;
    private PopupPanel _slotContextMenu;
    private MenuScreen _currentScreen = MenuScreen.Main;
    private int _selectedSlot;

    public override void _Ready()
    {
        _mainContent = GetNode<Control>("CenterContainer/VBoxContainer");
        _nicknameField = GetNodeOrNull<LineEdit>("CenterContainer/VBoxContainer/NicknameField");
        _statusLabel = GetNodeOrNull<Label>("CenterContainer/VBoxContainer/StatusLabel");

        string nickname = NicknameManager.LoadOrCreate();
        if (_nicknameField != null)
        {
            _nicknameField.MaxLength = NicknameManager.MaxLength;
            _nicknameField.Text = nickname;
            _nicknameField.TextChanged += OnNicknameChanged;
        }

        GetNode<Button>("CenterContainer/VBoxContainer/CreateGameButton").Pressed += ShowSaveSelection;
        GetNode<Button>("CenterContainer/VBoxContainer/JoinGameButton").Pressed += StartJoin;
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Keycode: Key.Escape })
            return;

        if (_slotContextMenu != null)
        {
            CloseSlotContextMenu();
            GetViewport().SetInputAsHandled();
            return;
        }

        if (_currentScreen == MenuScreen.CreateWorld)
            ShowSaveSelection();
        else if (_currentScreen == MenuScreen.SaveSelection)
            ShowMainMenu();
    }

    private void OnNicknameChanged(string value)
    {
        string nickname = NicknameManager.Normalize(value);
        if (!NicknameManager.IsValidNickname(nickname))
        {
            if (_statusLabel != null)
                _statusLabel.Text = "Введите корректный никнейм.";
            return;
        }

        NicknameManager.TrySetNickname(nickname, out _);
        if (_statusLabel != null)
            _statusLabel.Text = "";
    }

    private void ShowSaveSelection()
    {
        if (!ValidateNickname())
            return;

        _currentScreen = MenuScreen.SaveSelection;
        _mainContent.Hide();
        ClearSaveMenu();

        _saveMenu = new Control { Name = "SaveMenu" };
        _saveMenu.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_saveMenu);

        var backdrop = new ColorRect
        {
            Color = new Color(0.025f, 0.035f, 0.055f, 0.96f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _saveMenu.AddChild(backdrop);

        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _saveMenu.AddChild(center);

        var content = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        content.AddThemeConstantOverride("separation", 18);
        center.AddChild(content);
        content.AddChild(new Label
        {
            Text = "Выбор мира",
            HorizontalAlignment = HorizontalAlignment.Center
        });

        var cards = new HBoxContainer();
        cards.AddThemeConstantOverride("separation", 14);
        content.AddChild(cards);

        foreach (WorldSaveStore.SlotInfo slot in WorldSaveStore.GetSlots())
            cards.AddChild(CreateSlotButton(slot));

        _saveStatus = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Word
        };
        content.AddChild(_saveStatus);
    }

    private Button CreateSlotButton(WorldSaveStore.SlotInfo slot)
    {
        var button = new Button
        {
            CustomMinimumSize = new Vector2(220, 280),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };

        if (!slot.IsOccupied)
        {
            button.Text = "Пустой слот";
            button.Pressed += () =>
            {
                _selectedSlot = slot.Slot;
                ShowCreateWorld();
            };
            return button;
        }

        button.ButtonMask = MouseButtonMask.Left;
        button.GuiInput += @event => OnOccupiedSlotGuiInput(@event, slot.Slot, button);

        if (slot.IsCorrupted)
        {
            button.Text = $"Слот {slot.Slot}\nСохранение повреждено\nНажмите, чтобы создать заново";
            button.Pressed += () =>
            {
                _selectedSlot = slot.Slot;
                ShowCreateWorld();
            };
            return button;
        }

        button.Text = "";
        var details = new VBoxContainer();
        details.AddThemeConstantOverride("separation", 8);
        details.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        details.OffsetLeft = 8;
        details.OffsetTop = 8;
        details.OffsetRight = -8;
        details.OffsetBottom = -8;
        details.MouseFilter = Control.MouseFilterEnum.Ignore;
        button.AddChild(details);

        TextureRect screenshot = new()
        {
            CustomMinimumSize = new Vector2(0, 130),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            Texture = WorldSaveStore.LoadScreenshot(slot.ScreenshotPath),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        details.AddChild(screenshot);
        details.AddChild(new Label
        {
            Text = slot.WorldName,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Word,
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
        details.AddChild(new Label
        {
            Text = slot.LastSavedUtc.ToLocalTime().ToString("g"),
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
        details.AddChild(new Label
        {
            Text = slot.SettingsSummary,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Word,
            MouseFilter = Control.MouseFilterEnum.Ignore
        });

        button.Pressed += () => LoadWorld(slot.Slot);
        return button;
    }

    private void OnOccupiedSlotGuiInput(InputEvent @event, int slot, Control slotControl)
    {
        if (@event is not InputEventMouseButton
            {
                ButtonIndex: MouseButton.Right,
                Pressed: true
            })
            return;

        ShowSlotContextMenu(slot, slotControl.GetGlobalMousePosition());
        slotControl.AcceptEvent();
    }

    private void ShowSlotContextMenu(int slot, Vector2 position)
    {
        CloseSlotContextMenu();

        _slotContextMenu = new PopupPanel
        {
            Name = "SlotContextMenu",
            Size = new Vector2I(190, 54)
        };
        var deleteButton = new Button
        {
            Text = "Удалить мир",
            CustomMinimumSize = new Vector2(180, 44),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        deleteButton.Pressed += () =>
        {
            CloseSlotContextMenu();
            if (WorldSaveStore.DeleteSlot(slot))
            {
                ShowSaveSelection();
                if (_saveStatus != null)
                    _saveStatus.Text = "Мир удалён.";
            }
            else if (_saveStatus != null)
            {
                _saveStatus.Text = "Не удалось удалить мир.";
            }
        };
        _slotContextMenu.AddChild(deleteButton);
        AddChild(_slotContextMenu);
        _slotContextMenu.Popup(new Rect2I((int)position.X, (int)position.Y, 190, 54));
    }

    private void CloseSlotContextMenu()
    {
        if (_slotContextMenu == null)
            return;

        _slotContextMenu.QueueFree();
        _slotContextMenu = null;
    }

    private void ShowCreateWorld()
    {
        _currentScreen = MenuScreen.CreateWorld;
        ClearSaveMenu();

        _saveMenu = new Control { Name = "CreateWorldMenu" };
        _saveMenu.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_saveMenu);

        var backdrop = new ColorRect
        {
            Color = new Color(0.025f, 0.035f, 0.055f, 0.96f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _saveMenu.AddChild(backdrop);

        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _saveMenu.AddChild(center);
        var createButton = new Button
        {
            Text = "Создать",
            CustomMinimumSize = new Vector2(240, 56)
        };
        createButton.Pressed += CreateWorld;
        center.AddChild(createButton);
    }

    private void CreateWorld()
    {
        if (!ValidateNickname())
            return;

        WorldSaveStore.PrepareNewWorld(_selectedSlot);
        StartGameScene();
    }

    private void LoadWorld(int slot)
    {
        if (!ValidateNickname())
            return;

        if (!WorldSaveStore.PrepareSavedWorld(slot))
        {
            ShowSaveSelection();
            if (_saveStatus != null)
                _saveStatus.Text = "Не удалось прочитать сохранение. Файл может быть повреждён.";
            return;
        }

        StartGameScene();
    }

    private void StartJoin()
    {
        if (!ValidateNickname())
            return;

        WorldSaveStore.PrepareJoin();
        StartGameScene();
    }

    private bool ValidateNickname()
    {
        if (_nicknameField == null ||
            NicknameManager.TrySetNickname(_nicknameField.Text, out _))
            return true;

        _statusLabel.Text = "Введите корректный никнейм.";
        return false;
    }

    private void StartGameScene()
    {
        Error error = GetTree().ChangeSceneToFile("res://scenes/base_scene.tscn");
        if (error != Error.Ok)
            GD.PushError($"Не удалось открыть игровой мир: {error}.");
    }

    private void ShowMainMenu()
    {
        _currentScreen = MenuScreen.Main;
        ClearSaveMenu();
        _mainContent.Show();
    }

    private void ClearSaveMenu()
    {
        if (_saveMenu == null)
            return;

        _saveMenu.QueueFree();
        _saveMenu = null;
    }
}
