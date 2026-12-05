using Godot;
using System.Linq;

public partial class MainMenu : Control
{
    private enum MenuScreen
    {
        Main,
        SaveSelection,
        CreateWorld,
        WorldSettings
    }

    private LineEdit _nicknameField;
    private Label _statusLabel;
    private Control _mainContent;
    private Control _saveMenu;
    private Label _saveStatus;
    private MenuScreen _currentScreen = MenuScreen.Main;
    private int _selectedSlot;
    private CheckButton _friendlyFireToggle;
    private bool _createFriendlyFire = true;
    private LineEdit _worldNameField;
    private bool _creatingWorld;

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

        if (_currentScreen == MenuScreen.WorldSettings)
            ShowSaveSelection();
        else if (_currentScreen == MenuScreen.CreateWorld)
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

    private Control CreateSlotButton(WorldSaveStore.SlotInfo slot)
    {
        if (!slot.IsOccupied)
        {
            var emptySlot = new Button
            {
                Text = "Пустой слот",
                CustomMinimumSize = new Vector2(220, 280),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            };
            emptySlot.Pressed += () =>
            {
                _selectedSlot = slot.Slot;
                ShowCreateWorld();
            };
            return emptySlot;
        }

        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(220, 280),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        StyleBoxFlat normalStyle = CreateSlotStyle(new Color(0.08f, 0.1f, 0.14f),
            new Color(0.2f, 0.24f, 0.3f));
        StyleBoxFlat hoverStyle = CreateSlotStyle(new Color(0.15f, 0.2f, 0.28f),
            new Color(0.42f, 0.62f, 0.88f));
        panel.AddThemeStyleboxOverride("panel", normalStyle);
        panel.MouseEntered += () => panel.AddThemeStyleboxOverride("panel", hoverStyle);
        panel.MouseExited += () => panel.AddThemeStyleboxOverride("panel", normalStyle);
        panel.GuiInput += @event =>
        {
            if (@event is InputEventMouseButton
                {
                    ButtonIndex: MouseButton.Left,
                    Pressed: true
                })
            {
                LoadWorld(slot.Slot);
                panel.AcceptEvent();
            }
        };
        var details = new VBoxContainer();
        details.AddThemeConstantOverride("separation", 8);
        details.MouseFilter = Control.MouseFilterEnum.Ignore;
        panel.AddChild(details);

        if (slot.IsCorrupted)
        {
            details.AddChild(new Label
            {
                Text = $"Слот {slot.Slot}\nСохранение повреждено",
                HorizontalAlignment = HorizontalAlignment.Center,
                AutowrapMode = TextServer.AutowrapMode.Word
            });
            var recreateButton = new Button { Text = "Создать заново" };
            recreateButton.Pressed += () =>
            {
                _selectedSlot = slot.Slot;
                ShowCreateWorld();
            };
            details.AddChild(recreateButton);
            return panel;
        }

        TextureRect screenshot = new()
        {
            CustomMinimumSize = new Vector2(0, 130),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            Texture = WorldSaveStore.LoadScreenshot(slot.ScreenshotPath),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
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

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 6);
        var settingsButton = new Button
        {
            Text = "Настройки",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        settingsButton.Pressed += () => ShowWorldSettings(slot.Slot);
        actions.AddChild(settingsButton);
        details.AddChild(actions);

        return panel;
    }

    private void ShowWorldSettings(int slot)
    {
        _selectedSlot = slot;
        _creatingWorld = false;
        _currentScreen = MenuScreen.WorldSettings;
        ClearSaveMenu();

        WorldSaveStore.SlotInfo slotInfo = WorldSaveStore.GetSlots()
            .FirstOrDefault(info => info.Slot == slot);
        _saveMenu = new Control { Name = "WorldSettingsMenu" };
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
        content.AddThemeConstantOverride("separation", 16);
        center.AddChild(content);
        AddWorldSettingsControls(content, slotInfo?.WorldName ?? "", slotInfo?.FriendlyFireEnabled ?? true);
        AddSaveStatus(content);

        var deleteButton = new Button
        {
            Text = "Удалить мир",
            CustomMinimumSize = new Vector2(260, 48)
        };
        var redStyle = new StyleBoxFlat { BgColor = new Color(0.72f, 0.08f, 0.1f) };
        deleteButton.AddThemeStyleboxOverride("normal", redStyle);
        deleteButton.AddThemeStyleboxOverride("hover", new StyleBoxFlat { BgColor = new Color(0.86f, 0.1f, 0.12f) });
        deleteButton.AddThemeStyleboxOverride("pressed", new StyleBoxFlat { BgColor = new Color(0.52f, 0.04f, 0.06f) });
        deleteButton.Pressed += () =>
        {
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
        content.AddChild(deleteButton);

        var backButton = new Button
        {
            Text = "Назад",
            CustomMinimumSize = new Vector2(260, 48)
        };
        backButton.Pressed += ShowSaveSelection;
        content.AddChild(backButton);
    }

    private void ShowCreateWorld()
    {
        _currentScreen = MenuScreen.CreateWorld;
        _creatingWorld = true;
        _createFriendlyFire = true;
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

        var content = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        content.AddThemeConstantOverride("separation", 16);
        center.AddChild(content);
        AddWorldSettingsControls(content, "Мой мир", _createFriendlyFire);
        AddSaveStatus(content);

        var createButton = new Button
        {
            Text = "Создать",
            CustomMinimumSize = new Vector2(240, 56)
        };
        createButton.Pressed += CreateWorld;
        content.AddChild(createButton);
    }

    private void AddWorldSettingsControls(
        VBoxContainer content,
        string worldName,
        bool friendlyFireEnabled)
    {
        content.AddChild(new Label
        {
            Text = "Настройки мира",
            HorizontalAlignment = HorizontalAlignment.Center
        });
        _worldNameField = new LineEdit
        {
            PlaceholderText = "Название мира",
            Text = worldName,
            MaxLength = WorldSaveStore.MaxWorldNameLength,
            CustomMinimumSize = new Vector2(260, 42)
        };
        _worldNameField.TextChanged += SaveWorldNameIfValid;
        content.AddChild(_worldNameField);
        var friendlyFire = new CheckButton
        {
            Text = "Огонь по игрокам",
            ButtonPressed = friendlyFireEnabled,
            CustomMinimumSize = new Vector2(260, 48)
        };
        _friendlyFireToggle = friendlyFire;
        friendlyFire.Toggled += OnFriendlyFireToggled;
        content.AddChild(friendlyFire);
    }

    private void AddSaveStatus(VBoxContainer content)
    {
        _saveStatus = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Word
        };
        content.AddChild(_saveStatus);
    }

    private void OnFriendlyFireToggled(bool enabled)
    {
        if (_creatingWorld)
        {
            _createFriendlyFire = enabled;
            return;
        }

        if (!WorldSaveStore.SetWorldFriendlyFire(_selectedSlot, enabled) && _saveStatus != null)
            _saveStatus.Text = "Не удалось сохранить настройку мира.";
    }

    private void SaveWorldNameIfValid(string value)
    {
        string worldName = value.Trim();
        if (string.IsNullOrWhiteSpace(worldName))
            return;

        if (_creatingWorld)
            return;

        if (!WorldSaveStore.SetWorldName(_selectedSlot, worldName) && _saveStatus != null)
            _saveStatus.Text = "Не удалось сохранить название мира.";
        else if (_saveStatus != null)
            _saveStatus.Text = "";
    }

    private void CreateWorld()
    {
        if (!ValidateNickname())
            return;

        string worldName = _worldNameField?.Text.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(worldName))
        {
            _saveStatus.Text = "Введите название мира.";
            return;
        }

        WorldSaveStore.PrepareNewWorld(_selectedSlot, _createFriendlyFire, worldName);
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

    private static StyleBoxFlat CreateSlotStyle(Color background, Color border)
    {
        return new StyleBoxFlat
        {
            BgColor = background,
            BorderColor = border,
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8
        };
    }
}
