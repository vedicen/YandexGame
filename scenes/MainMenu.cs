using Godot;
using System.Linq;

public partial class MainMenu : Control
{
    private enum MenuScreen
    {
        Main,
        SaveSelection,
        CreateWorld,
        WorldSettings,
        NetworkGame
    }

    private LineEdit _nicknameField;
    private Label _statusLabel;
    private Control _mainContent;
    private Control _saveMenu;
    private Label _saveStatus;
    private MenuScreen _currentScreen = MenuScreen.Main;
    private int _selectedSlot;
    private CheckButton _friendlyFireToggle;
    private CheckButton _mobSpawning;
    private CheckButton _dayNightCycle;
    private LineEdit _worldNameField;
    private LineEdit _worldSeedField;
    private SpinBox _simulationDistance;
    private bool _creatingWorld;
    private NetworkGameMenu _networkMenu;
    private SettingsMenu _settingsMenu;

    [Export] public PackedScene SaveSelectionScene { get; set; }
    [Export] public PackedScene SaveSlotScene { get; set; }
    [Export] public PackedScene WorldSetupScene { get; set; }
    [Export] public PackedScene NetworkGameMenuScene { get; set; }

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

        GetNode<Control>("CenterContainer/VBoxContainer/CreateGameButtonSlot/CreateGameButton")
            .Connect("pressed", Callable.From(ShowSaveSelection));
        GetNode<Control>("CenterContainer/VBoxContainer/JoinGameButtonSlot/JoinGameButton")
            .Connect("pressed", Callable.From(ShowNetworkMenu));
        GetNode<Control>("CenterContainer/VBoxContainer/SettingsSlot/SettingsButton")
            .Connect("pressed", Callable.From(ShowSettings));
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
        else if (_currentScreen == MenuScreen.NetworkGame)
            ShowMainMenu();
        else if (_settingsMenu != null)
            CloseSettings();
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

        _saveMenu = InstantiateMenuScene(SaveSelectionScene, "SaveSelectionScene");
        if (_saveMenu == null)
            return;

        AddChild(_saveMenu);
        _saveStatus = _saveMenu.GetNode<Label>("Center/Content/SaveStatus");
        HBoxContainer cards = _saveMenu.GetNode<HBoxContainer>("Center/Content/Slots");

        foreach (WorldSaveStore.SlotInfo slot in WorldSaveStore.GetSlots())
            AddSaveSlot(cards, slot);
    }

    private void AddSaveSlot(HBoxContainer cards, WorldSaveStore.SlotInfo slot)
    {
        Control saveSlot = InstantiateMenuScene(SaveSlotScene, "SaveSlotScene");
        if (saveSlot == null)
            return;

        cards.AddChild(saveSlot);
        Button emptyButton = saveSlot.GetNode<Button>("EmptyButton");
        PanelContainer panel = saveSlot.GetNode<PanelContainer>("CardPanel");
        TextureRect screenshot = saveSlot.GetNode<TextureRect>("CardPanel/Details/Screenshot");
        Label worldName = saveSlot.GetNode<Label>("CardPanel/Details/WorldName");
        Label lastSaved = saveSlot.GetNode<Label>("CardPanel/Details/LastSaved");
        Label settingsSummary = saveSlot.GetNode<Label>("CardPanel/Details/SettingsSummary");
        Label corruptedMessage = saveSlot.GetNode<Label>("CardPanel/Details/CorruptedMessage");
        Button settingsButton = saveSlot.GetNode<Button>("CardPanel/Details/Actions/SettingsButton");
        Button recreateButton = saveSlot.GetNode<Button>("CardPanel/Details/RecreateButton");

        if (!slot.IsOccupied)
        {
            emptyButton.Pressed += () =>
            {
                _selectedSlot = slot.Slot;
                ShowCreateWorld();
            };
            return;
        }

        emptyButton.Hide();
        panel.Show();
        StyleBox normalStyle = panel.GetThemeStylebox("panel");
        if (normalStyle.Duplicate() is StyleBoxFlat hoverStyle)
        {
            hoverStyle.BgColor = hoverStyle.BgColor.Lightened(0.08f);
            hoverStyle.BorderColor = hoverStyle.BorderColor.Lightened(0.3f);
            panel.MouseEntered += () => panel.AddThemeStyleboxOverride("panel", hoverStyle);
            panel.MouseExited += () => panel.AddThemeStyleboxOverride("panel", normalStyle);
        }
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

        if (slot.IsCorrupted)
        {
            screenshot.Hide();
            worldName.Hide();
            lastSaved.Hide();
            settingsSummary.Hide();
            settingsButton.Hide();
            corruptedMessage.Text = $"Слот {slot.Slot}\nСохранение повреждено";
            corruptedMessage.Show();
            recreateButton.Show();
            recreateButton.Pressed += () =>
            {
                _selectedSlot = slot.Slot;
                ShowCreateWorld();
            };
            return;
        }

        screenshot.Texture = WorldSaveStore.LoadScreenshot(slot.ScreenshotPath);
        worldName.Text = slot.WorldName;
        lastSaved.Text = slot.LastSavedUtc.ToLocalTime().ToString("g");
        settingsSummary.Text = slot.SettingsSummary;
        settingsButton.Pressed += () => ShowWorldSettings(slot.Slot);
    }

    private void ShowWorldSettings(int slot)
    {
        _selectedSlot = slot;
        _creatingWorld = false;
        _currentScreen = MenuScreen.WorldSettings;
        ClearSaveMenu();

        WorldSaveStore.SlotInfo slotInfo = WorldSaveStore.GetSlots()
            .FirstOrDefault(info => info.Slot == slot);
        _saveMenu = InstantiateMenuScene(WorldSetupScene, "WorldSetupScene");
        if (_saveMenu == null)
            return;

        AddChild(_saveMenu);
        ConfigureWorldSetupScreen(
            slotInfo?.WorldName ?? "",
            slotInfo?.FriendlyFireEnabled ?? true,
            slotInfo?.Seed ?? 0,
            false, slotInfo?.SimulationDistance ?? WorldSaveStore.DefaultSimulationDistance, slotInfo?.Rules);

        Button deleteButton = _saveMenu.GetNode<Button>("Center/Content/DeleteButton");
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
        _saveMenu.GetNode<Button>("Center/Content/BackButton").Pressed += ShowSaveSelection;
    }

    private void ShowCreateWorld()
    {
        _currentScreen = MenuScreen.CreateWorld;
        _creatingWorld = true;
        int seed = System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue);
        ClearSaveMenu();

        _saveMenu = InstantiateMenuScene(WorldSetupScene, "WorldSetupScene");
        if (_saveMenu == null)
            return;

        AddChild(_saveMenu);
        ConfigureWorldSetupScreen("Мой мир", true, seed, true);
        _saveMenu.GetNode<Button>("Center/Content/CreateButton").Pressed += CreateWorld;
        _saveMenu.GetNode<Button>("Center/Content/BackButton").Pressed += ShowSaveSelection;
    }

    private void ConfigureWorldSetupScreen(
        string worldName,
        bool friendlyFireEnabled,
        int seed,
        bool isCreatingWorld,
        int simulationDistance = WorldSaveStore.DefaultSimulationDistance,
        WorldSaveStore.GameRules rules = null)
    {
        var tabs = _saveMenu.GetNode<TabContainer>("Center/Content/Tabs");
        tabs.SetTabTitle(0, "Мир");
        tabs.SetTabTitle(1, "Игровые правила");
        _worldNameField = tabs.GetNode<LineEdit>("World/WorldName");
        _worldNameField.Text = worldName;
        _worldNameField.MaxLength = WorldSaveStore.MaxWorldNameLength;
        _worldNameField.TextChanged += SaveWorldNameIfValid;
        _worldSeedField = tabs.GetNode<LineEdit>("World/WorldSeed");
        _worldSeedField.Text = seed.ToString();
        _worldSeedField.Editable = isCreatingWorld;
        _simulationDistance = tabs.GetNode<SpinBox>("World/SimulationDistance");
        _simulationDistance.Value = simulationDistance;
        if (!isCreatingWorld)
            _simulationDistance.ValueChanged += value =>
            {
                if (!WorldSaveStore.SetSimulationDistance(_selectedSlot, (int)value))
                    _saveStatus.Text = "Не удалось сохранить дистанцию симуляции.";
            };
        rules ??= new WorldSaveStore.GameRules();
        _mobSpawning = tabs.GetNode<CheckButton>("Rules/MobSpawning");
        _dayNightCycle = tabs.GetNode<CheckButton>("Rules/DayNightCycle");
        _friendlyFireToggle = tabs.GetNode<CheckButton>("Rules/FriendlyFire");
        _mobSpawning.ButtonPressed = rules.AllowMobSpawning;
        _dayNightCycle.ButtonPressed = rules.DayNightCycle;
        _friendlyFireToggle.ButtonPressed = friendlyFireEnabled;
        if (!isCreatingWorld)
        {
            _mobSpawning.Toggled += SaveGameRules;
            _dayNightCycle.Toggled += SaveGameRules;
            _friendlyFireToggle.Toggled += SaveGameRules;
        }
        _saveStatus = _saveMenu.GetNode<Label>("Center/Content/SaveStatus");
        _saveMenu.GetNode<Label>("Center/Content/Title").Text = "Настройки мира";
        _saveMenu.GetNode<Button>("Center/Content/CreateButton").Visible = isCreatingWorld;
        _saveMenu.GetNode<Button>("Center/Content/DeleteButton").Visible = !isCreatingWorld;
    }

    private WorldSaveStore.GameRules ReadGameRules() => new()
    {
        AllowMobSpawning = _mobSpawning.ButtonPressed,
        DayNightCycle = _dayNightCycle.ButtonPressed
    };

    private void SaveGameRules(bool _)
    {
        _saveStatus.Text = WorldSaveStore.SetGameRules(_selectedSlot, ReadGameRules(), _friendlyFireToggle.ButtonPressed)
            ? "" : "Не удалось сохранить игровые правила.";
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

        if (!int.TryParse(_worldSeedField?.Text, out int seed))
        {
            _saveStatus.Text = "Введите корректный сид (целое число).";
            return;
        }

        WorldSaveStore.PrepareNewWorld(_selectedSlot, _friendlyFireToggle.ButtonPressed, worldName, seed,
            (int)_simulationDistance.Value, ReadGameRules());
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

    private void ShowNetworkMenu()
    {
        if (!ValidateNickname())
            return;

        _currentScreen = MenuScreen.NetworkGame;
        _mainContent.Hide();
        _networkMenu = InstantiateMenuScene(NetworkGameMenuScene, "NetworkGameMenu") as NetworkGameMenu;
        if (_networkMenu == null)
        {
            ShowMainMenu();
            return;
        }

        _networkMenu.BackPressed += ShowMainMenu;
        _networkMenu.ServerSelected += JoinServer;
        AddChild(_networkMenu);
    }

    private void ShowSettings()
    {
        if (_settingsMenu != null) return;
        _mainContent.Hide();
        PackedScene scene = GD.Load<PackedScene>("res://UI/SettingsMenu.tscn");
        _settingsMenu = scene?.Instantiate<SettingsMenu>();
        if (_settingsMenu == null)
        {
            _mainContent.Show();
            return;
        }
        _settingsMenu.Closed += () =>
        {
            _mainContent.Show();
            _settingsMenu = null;
        };
        AddChild(_settingsMenu);
    }

    private void CloseSettings()
    {
        if (_settingsMenu != null)
            _settingsMenu.CloseFromOwner();
    }

    private void JoinServer(string address)
    {
        WorldSaveStore.PrepareJoin(address);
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
            GameLogger.Error("MainMenu", $"Не удалось открыть игровой мир: {error}.");
    }

    private void ShowMainMenu()
    {
        _currentScreen = MenuScreen.Main;
        ClearSaveMenu();
        if (_networkMenu != null)
        {
            _networkMenu.QueueFree();
            _networkMenu = null;
        }
        _mainContent.Show();
    }

    private void ClearSaveMenu()
    {
        if (_saveMenu == null)
            return;

        _saveMenu.QueueFree();
        _saveMenu = null;
    }

    private Control InstantiateMenuScene(PackedScene scene, string sceneName)
    {
        if (scene == null)
        {
            GameLogger.Error("MainMenu", $"{sceneName} is required.");
            return null;
        }

        Control instance = scene.Instantiate<Control>();
        if (instance == null)
            GameLogger.Error("MainMenu", $"{sceneName} could not be instantiated as a Control.");
        return instance;
    }
}
