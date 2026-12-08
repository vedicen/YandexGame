using Godot;

public partial class PauseMenu : Control
{
    private Player _player;
    private bool _isHost;
    private bool _inputWasEnabled;

    public bool IsOpen => Visible;

    public void Configure(Player player, bool isHost)
    {
        _player = player;
        _isHost = isHost;
    }

    public override void _Ready()
    {
        GetNode<Button>("Sidebar/Margin/VBox/ContinueButton").Pressed += CloseMenu;
        GetNode<Button>("Sidebar/Margin/VBox/SaveButton").Pressed += SaveWorld;
        GetNode<Button>("Sidebar/Margin/VBox/SettingsButton").Pressed += OpenSettings;
        Button exitButton = GetNode<Button>("Sidebar/Margin/VBox/ExitButton");
        exitButton.Text = _isHost ? "Сохранить и выйти" : "Выйти";
        exitButton.Pressed += ExitWorld;
        Hide();
    }

    public void Toggle()
    {
        if (IsOpen)
            CloseMenu();
        else
            OpenMenu();
    }

    private void OpenMenu()
    {
        if (_player?.playerInputComponent == null)
            return;

        _inputWasEnabled = _player.playerInputComponent.IsInputEnabled;
        _player.playerInputComponent.SetInputEnabled(false);
        Show();
        GetNode<Button>("Sidebar/Margin/VBox/ContinueButton").GrabFocus();
    }

    private void CloseMenu()
    {
        Hide();
        if (GodotObject.IsInstanceValid(_player?.playerInputComponent))
            _player.playerInputComponent.SetInputEnabled(_inputWasEnabled);
    }

    private void OpenSettings()
    {
        Hide();
        SettingsMenu settings = GD.Load<PackedScene>("res://UI/SettingsMenu.tscn")?.Instantiate<SettingsMenu>();
        if (settings == null)
        {
            Show();
            return;
        }

        settings.Closed += () =>
        {
            Show();
            GetNode<Button>("Sidebar/Margin/VBox/ContinueButton").GrabFocus();
        };
        GetTree().CurrentScene.AddChild(settings);
    }

    private async void SaveWorld()
    {
        NetworkManager manager = GetTree().CurrentScene as NetworkManager;
        if (manager == null || (_isHost && WorldSaveStore.ActiveSlot < 1))
        {
            ShowSaveStatus("Для этого мира нет активного слота сохранения.");
            return;
        }

        Hide();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        bool saved = false;
        if (_isHost)
            saved = await manager.SaveActiveWorld();
        else
        {
            manager.RequestSaveWorld();
            saved = true;
        }

        Show();
        ShowSaveStatus(saved
            ? (_isHost ? "Мир сохранён." : "Запрос сохранения отправлен серверу.")
            : "Не удалось сохранить мир.");
    }

    private async void ExitWorld()
    {
        NetworkManager manager = GetTree().CurrentScene as NetworkManager;
        if (_isHost && manager != null && WorldSaveStore.ActiveSlot > 0)
        {
            Hide();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!await manager.SaveActiveWorld())
                GameLogger.Warning("PauseMenu", "Не удалось сохранить мир перед выходом.");
        }

        if (Multiplayer.HasMultiplayerPeer())
        {
            Multiplayer.MultiplayerPeer.Close();
            Multiplayer.MultiplayerPeer = null;
        }

        Error error = GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
        if (error != Error.Ok)
            GameLogger.Error("PauseMenu", $"Не удалось вернуться в главное меню: {error}.");
    }

    private void ShowSaveStatus(string text)
    {
        Label status = GetNodeOrNull<Label>("Sidebar/Margin/VBox/SaveStatus");
        if (status != null)
            status.Text = text;
    }
}
